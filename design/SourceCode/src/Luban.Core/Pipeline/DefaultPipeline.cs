// Copyright 2025 Code Philosophy
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using Luban.CodeTarget;
using Luban.CustomProcessor;
using Luban.DataTarget;
using Luban.Defs;
using Luban.OutputSaver;
using Luban.PostProcess;
using Luban.RawDefs;
using Luban.Schema;
using Luban.Validator;
using NLog;

namespace Luban.Pipeline;

[Pipeline("default")]
public class DefaultPipeline : IPipeline
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private LubanConfig _config;

    private PipelineArguments _args;

    private RawAssembly _rawAssembly;

    private DefAssembly _defAssembly;

    private GenerationContext _genCtx;

    private CustomProcessorContext _customProcessorCtx;

    private bool _datasLoaded;

    public DefaultPipeline()
    {
    }

    public void Run(PipelineArguments args)
    {
        _args = args;
        _config = args.Config;
        _customProcessorCtx = new CustomProcessorContext(_config, _args);
        try
        {
            CustomProcessorManager.Ins.OnGenerationStart(_customProcessorCtx);
            LoadSchema();
            PrepareGenerationContext();
            ProcessTargets();
        }
        finally
        {
            CustomProcessorManager.Ins.OnGenerationFinished(_customProcessorCtx);
        }
    }

    protected void LoadSchema()
    {
        string schemaCollectorName = _args.SchemaCollector;
        s_logger.Info("load schema. collector: {}", schemaCollectorName);
        var schemaCollector = SchemaManager.Ins.CreateSchemaCollector(schemaCollectorName);
        schemaCollector.Load(_config);
        _rawAssembly = schemaCollector.CreateRawAssembly();
        _customProcessorCtx.RawAssembly = _rawAssembly;
        CustomProcessorManager.Ins.OnRawAssemblyLoaded(_customProcessorCtx, ref _rawAssembly);
        _customProcessorCtx.RawAssembly = _rawAssembly;
    }

    protected void PrepareGenerationContext()
    {
        s_logger.Debug("prepare generation context");
        _genCtx = new GenerationContext();
        _defAssembly = new DefAssembly(_rawAssembly, _args.Target, _args.OutputTables, _config.Groups, _args.Variants);
        _customProcessorCtx.DefAssembly = _defAssembly;
        CustomProcessorManager.Ins.OnDefAssemblyCreated(_customProcessorCtx, ref _defAssembly);
        _customProcessorCtx.DefAssembly = _defAssembly;

        var generationCtxBuilder = new GenerationContextBuilder
        {
            Assembly = _defAssembly,
            IncludeTags = _args.IncludeTags,
            ExcludeTags = _args.ExcludeTags,
            TimeZone = _args.TimeZone,
            CustomProcessorContext = _customProcessorCtx,
        };
        _genCtx.Init(generationCtxBuilder);
        _customProcessorCtx.GenerationContext = _genCtx;
        CustomProcessorManager.Ins.OnGenerationContextCreated(_customProcessorCtx, _genCtx);
    }

    protected void LoadDatas()
    {
        if (_datasLoaded)
        {
            return;
        }
        _datasLoaded = true;

        CustomProcessorManager.Ins.OnDataLoadStart(_customProcessorCtx, _genCtx);
        _genCtx.LoadDatas();
        CustomProcessorManager.Ins.OnDataLoadFinished(_customProcessorCtx, _genCtx);
        DoValidate();
        ProcessL10N();
    }

    protected void DoValidate()
    {
        s_logger.Info("validation begin");
        var v = new DataValidatorContext(_defAssembly);
        v.ValidateTables(_genCtx.Tables);
        s_logger.Info("validation end");
    }

    protected void ProcessL10N()
    {
        if (_genCtx.TextProvider != null)
        {
            _genCtx.TextProvider.ProcessDatas();
        }
    }

    protected void ProcessTargets()
    {
        bool needLoadDatasBeforeCodeTargets = CustomProcessorManager.Ins.RequireLoadedDataBeforeCodeGeneration(_customProcessorCtx);
        if (needLoadDatasBeforeCodeTargets)
        {
            LoadDatas();
        }

        var tasks = new List<Task>();
        tasks.Add(Task.Run(() =>
        {
            foreach (string target in _args.CodeTargets)
            {
                // 代码目标当前不支持并行执行。
                ICodeTarget m = CodeTargetManager.Ins.CreateCodeTarget(target);
                ProcessCodeTarget(target, m);
            }
        }));

        if (!needLoadDatasBeforeCodeTargets && (_args.ForceLoadTableDatas || _args.DataTargets.Count > 0))
        {
            LoadDatas();
        }

        if (_args.DataTargets.Count > 0)
        {
            string dataExporterName = EnvManager.Current.GetOptionOrDefault("", BuiltinOptionNames.DataExporter, true, "default");
            s_logger.Debug("dataExporter: {}", dataExporterName);
            IDataExporter dataExporter = DataTargetManager.Ins.CreateDataExporter(dataExporterName);
            foreach (string mission in _args.DataTargets)
            {
                IDataTarget dataTarget = DataTargetManager.Ins.CreateDataTarget(mission);
                tasks.Add(Task.Run(() => ProcessDataTarget(mission, dataExporter, dataTarget)));
            }
        }
        Task.WaitAll(tasks.ToArray());
    }

    protected void ProcessCodeTarget(string name, ICodeTarget codeTarget)
    {
        s_logger.Info("process code target:{} begin", name);
        var outputManifest = new OutputFileManifest(name, OutputType.Code);
        GenerationContext.CurrentCodeTarget = codeTarget;
        CustomProcessorManager.Ins.OnCodeTargetStart(_customProcessorCtx, codeTarget, ref outputManifest);
        codeTarget.ValidateDefinition(_genCtx);
        codeTarget.Handle(_genCtx, outputManifest);
        CustomProcessorManager.Ins.OnCodeTargetGenerated(_customProcessorCtx, codeTarget, ref outputManifest);

        outputManifest = PostProcess(BuiltinOptionNames.CodePostprocess, outputManifest);
        CustomProcessorManager.Ins.OnCodeTargetPostProcessed(_customProcessorCtx, codeTarget, ref outputManifest);
        Save(outputManifest);
        s_logger.Info("process code target:{} end", name);
    }

    protected OutputFileManifest PostProcess(string familyName, OutputFileManifest manifest)
    {
        string name = manifest.TargetName;
        if (EnvManager.Current.TryGetOption(name, familyName, true, out string postProcessName))
        {
            var newManifest = new OutputFileManifest(name, manifest.OutputType);
            PostProcessManager.Ins.GetPostProcess(postProcessName).PostProcess(manifest, newManifest);
            return newManifest;
        }
        return manifest;
    }

    protected void ProcessDataTarget(string name, IDataExporter mission, IDataTarget dataTarget)
    {
        s_logger.Info("process data target:{} begin", name);
        var outputManifest = new OutputFileManifest(name, OutputType.Data);
        CustomProcessorManager.Ins.OnDataTargetStart(_customProcessorCtx, mission, dataTarget, ref outputManifest);
        mission.Handle(_genCtx, dataTarget, outputManifest);
        CustomProcessorManager.Ins.OnDataTargetGenerated(_customProcessorCtx, mission, dataTarget, ref outputManifest);

        var newManifest = PostProcess(BuiltinOptionNames.DataPostprocess, outputManifest);
        CustomProcessorManager.Ins.OnDataTargetPostProcessed(_customProcessorCtx, mission, dataTarget, ref newManifest);
        Save(newManifest);
        s_logger.Info("process data target:{} end", name);
    }

    private void Save(OutputFileManifest manifest)
    {
        CustomProcessorManager.Ins.OnOutputSaving(_customProcessorCtx, ref manifest);
        string name = manifest.TargetName;
        string outputSaverName = EnvManager.Current.GetOptionOrDefault(name, BuiltinOptionNames.OutputSaver, true, "local");
        var saver = OutputSaverManager.Ins.GetOutputSaver(outputSaverName);
        saver.Save(manifest);
        CustomProcessorManager.Ins.OnOutputSaved(_customProcessorCtx, manifest);
    }

}
