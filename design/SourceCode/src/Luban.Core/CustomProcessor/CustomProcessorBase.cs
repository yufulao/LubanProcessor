using Luban.CodeTarget;
using Luban.DataTarget;
using Luban.Datas;
using Luban.Defs;
using Luban.RawDefs;
using Luban.Types;

namespace Luban.CustomProcessor;

/// <summary>
/// 所有自定义处理器的生命周期基类，用于挂接 Luban 的各个生成阶段。
/// </summary>
public abstract class CustomProcessorBase
{
    /// <summary>
    /// 返回当前处理器是否要求在代码生成前先完成表数据加载。
    /// </summary>
    public virtual bool RequireLoadedDataBeforeCodeGeneration(CustomProcessorContext context)
    {
        return false;
    }

    /// <summary>
    /// 在 schema 加载开始前调用一次。
    /// </summary>
    public virtual void OnGenerationStart(CustomProcessorContext context)
    {
    }

    /// <summary>
    /// 原始结构装载完成后、定义编译前调用。
    /// </summary>
    public virtual void OnRawAssemblyLoaded(CustomProcessorContext context, ref RawAssembly rawAssembly)
    {
    }

    /// <summary>
    /// DefAssembly 创建后、GenerationContext 初始化前调用。
    /// </summary>
    public virtual void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
    }

    /// <summary>
    /// GenerationContext 创建并回填到上下文后调用。
    /// </summary>
    public virtual void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext)
    {
    }

    /// <summary>
    /// 开始加载表数据前调用。
    /// </summary>
    public virtual void OnDataLoadStart(CustomProcessorContext context, GenerationContext generationContext)
    {
    }

    /// <summary>
    /// 单张表加载完成后调用，可直接修改 records 和 patchRecords 的内存数据。
    /// </summary>
    public virtual void OnTableDataLoaded(CustomProcessorContext context, DefTable table, ref List<Record> records, ref List<Record> patchRecords)
    {
    }

    /// <summary>
    /// 全部表数据加载完成后、内置校验前调用。
    /// </summary>
    public virtual void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
    }

    /// <summary>
    /// 代码目标开始生成前调用。
    /// </summary>
    public virtual void OnCodeTargetStart(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 代码目标生成完成后、内置后处理前调用。
    /// </summary>
    public virtual void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 代码目标的内置后处理完成后调用。
    /// </summary>
    public virtual void OnCodeTargetPostProcessed(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 数据目标开始导出前调用。
    /// </summary>
    public virtual void OnDataTargetStart(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 数据目标导出完成后、内置后处理前调用。
    /// </summary>
    public virtual void OnDataTargetGenerated(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 数据目标的内置后处理完成后调用。
    /// </summary>
    public virtual void OnDataTargetPostProcessed(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 最终输出落盘前调用。
    /// </summary>
    public virtual void OnOutputSaving(CustomProcessorContext context, ref OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 最终输出落盘后调用。
    /// </summary>
    public virtual void OnOutputSaved(CustomProcessorContext context, OutputFileManifest manifest)
    {
    }

    /// <summary>
    /// 整个生成流程结束后调用，即使过程中抛异常也会执行。
    /// </summary>
    public virtual void OnGenerationFinished(CustomProcessorContext context)
    {
    }

    /// <summary>
    /// 在 DefAssembly 解析字段类型名时调用，允许 Processor 将自定义类型名映射为具体 TType。
    /// 返回 true 表示已处理，<paramref name="result"/> 为解析结果；返回 false 表示不处理，继续走内置逻辑。
    /// </summary>
    public virtual bool TryResolveTypeName(string typeName, bool nullable, Dictionary<string, string> tags, out TType result)
    {
        result = null;
        return false;
    }

    /// <summary>
    /// 在 SheetDataCreator 加载某个字段时调用，允许 Processor 拦截并自定义该字段的加载行为。
    /// 返回 true 表示已处理，<paramref name="result"/> 为加载结果；返回 false 表示不处理，继续走内置逻辑。
    /// </summary>
    public virtual bool TryLoadCustomField(TType type, ICustomFieldLoadContext ctx, out DType result)
    {
        result = null;
        return false;
    }
}
