using Luban.CodeTarget;
using Luban.DataTarget;
using Luban.Datas;
using Luban.Defs;
using Luban.RawDefs;
using Luban.Types;
using System.Reflection;

namespace Luban.CustomProcessor;

/// <summary>
/// 负责注册并派发当前 Luban 进程中的所有自定义处理器。
/// </summary>
public sealed class CustomProcessorManager
{
    private static readonly NLog.Logger s_logger = NLog.LogManager.GetCurrentClassLogger();

    private sealed class CustomProcessorInfo
    {
        public CustomProcessorAttribute Attribute { get; init; }

        public CustomProcessorBase Processor { get; init; }
    }

    private readonly object _lock = new();

    private readonly Dictionary<string, CustomProcessorInfo> _processors = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _dispatchLock = new();

    /// <summary>
    /// 流水线使用的单例入口。
    /// </summary>
    public static CustomProcessorManager Ins { get; } = new();

    /// <summary>
    /// 清空当前已注册的处理器。
    /// </summary>
    public void Init()
    {
        lock (_lock)
        {
            _processors.Clear();
        }
    }

    /// <summary>
    /// 扫描指定程序集，并注册其中带有标记的自定义处理器类型。
    /// </summary>
    public void ScanRegisterAssembly(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface || !typeof(CustomProcessorBase).IsAssignableFrom(type))
            {
                continue;
            }

            var attr = type.GetCustomAttribute<CustomProcessorAttribute>();
            if (attr == null)
            {
                continue;
            }

            var processor = (CustomProcessorBase)Activator.CreateInstance(type);
            RegisterProcessor(attr, processor);
        }
    }

    /// <summary>
    /// 注册单个处理器，并按优先级处理同名冲突。
    /// </summary>
    private void RegisterProcessor(CustomProcessorAttribute attr, CustomProcessorBase processor)
    {
        lock (_lock)
        {
            if (_processors.TryGetValue(attr.Name, out var existing))
            {
                if (existing.Attribute.Priority >= attr.Priority)
                {
                    s_logger.Warn("customProcessor:{} priority:{} is ignored by priority:{}", attr.Name, attr.Priority, existing.Attribute.Priority);
                    return;
                }

                s_logger.Info("customProcessor:{} priority:{} is overrided by priority:{}", attr.Name, existing.Attribute.Priority, attr.Priority);
            }

            _processors[attr.Name] = new CustomProcessorInfo { Attribute = attr, Processor = processor };
        }
    }

    /// <summary>
    /// 返回按派发顺序排序后的稳定处理器列表。
    /// </summary>
    private List<CustomProcessorInfo> GetCustomProcessors()
    {
        lock (_lock)
        {
            return _processors.Values
                .OrderByDescending(p => p.Attribute.Priority)
                .ThenBy(p => p.Attribute.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// 按执行顺序向所有处理器派发不带 ref 参数的钩子。
    /// </summary>
    private void Dispatch(Action<CustomProcessorBase> action)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                action(processor.Processor);
            }
        }
    }

    /// <summary>
    /// 检查是否有处理器要求在代码生成前先完成数据加载。
    /// </summary>
    public bool RequireLoadedDataBeforeCodeGeneration(CustomProcessorContext context)
    {
        lock (_dispatchLock)
        {
            return GetCustomProcessors().Any(p => p.Processor.RequireLoadedDataBeforeCodeGeneration(context));
        }
    }

    /// <summary>
    /// 派发生成开始钩子。
    /// </summary>
    public void OnGenerationStart(CustomProcessorContext context) => Dispatch(p => p.OnGenerationStart(context));

    /// <summary>
    /// 派发原始结构加载完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnRawAssemblyLoaded(CustomProcessorContext context, ref RawAssembly rawAssembly)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnRawAssemblyLoaded(context, ref rawAssembly);
            }
        }
    }

    /// <summary>
    /// 派发 DefAssembly 创建完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnDefAssemblyCreated(context, ref defAssembly);
            }
        }
    }

    /// <summary>
    /// 派发 GenerationContext 创建完成钩子。
    /// </summary>
    public void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext) => Dispatch(p => p.OnGenerationContextCreated(context, generationContext));

    /// <summary>
    /// 派发表数据加载开始钩子。
    /// </summary>
    public void OnDataLoadStart(CustomProcessorContext context, GenerationContext generationContext) => Dispatch(p => p.OnDataLoadStart(context, generationContext));

    /// <summary>
    /// 派发单表数据加载完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnTableDataLoaded(CustomProcessorContext context, DefTable table, ref List<Record> records, ref List<Record> patchRecords)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnTableDataLoaded(context, table, ref records, ref patchRecords);
            }
        }
    }

    /// <summary>
    /// 派发全部数据加载完成钩子。
    /// </summary>
    public void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext) => Dispatch(p => p.OnDataLoadFinished(context, generationContext));

    /// <summary>
    /// 派发代码目标开始钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnCodeTargetStart(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnCodeTargetStart(context, codeTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发代码目标生成完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnCodeTargetGenerated(context, codeTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发代码目标后处理完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnCodeTargetPostProcessed(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnCodeTargetPostProcessed(context, codeTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发数据目标开始钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnDataTargetStart(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnDataTargetStart(context, dataExporter, dataTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发数据目标生成完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnDataTargetGenerated(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnDataTargetGenerated(context, dataExporter, dataTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发数据目标后处理完成钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnDataTargetPostProcessed(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnDataTargetPostProcessed(context, dataExporter, dataTarget, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发输出保存前钩子，并允许处理器通过 ref 修改对象。
    /// </summary>
    public void OnOutputSaving(CustomProcessorContext context, ref OutputFileManifest manifest)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                processor.Processor.OnOutputSaving(context, ref manifest);
            }
        }
    }

    /// <summary>
    /// 派发输出保存完成钩子。
    /// </summary>
    public void OnOutputSaved(CustomProcessorContext context, OutputFileManifest manifest) => Dispatch(p => p.OnOutputSaved(context, manifest));

    /// <summary>
    /// 派发整个生成流程结束钩子。
    /// </summary>
    public void OnGenerationFinished(CustomProcessorContext context) => Dispatch(p => p.OnGenerationFinished(context));

    /// <summary>
    /// 遍历所有 Processor，尝试将自定义类型名解析为 TType。
    /// 第一个返回 true 的 Processor 的结果即为最终结果。
    /// </summary>
    public bool TryResolveTypeName(string typeName, bool nullable, Dictionary<string, string> tags, out TType result)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                if (processor.Processor.TryResolveTypeName(typeName, nullable, tags, out result))
                {
                    return true;
                }
            }
        }
        result = null;
        return false;
    }

    /// <summary>
    /// 遍历所有 Processor，尝试自定义加载当前字段。
    /// 第一个返回 true 的 Processor 的结果即为最终结果。
    /// </summary>
    public bool TryLoadCustomField(TType type, ICustomFieldLoadContext ctx, out DType result)
    {
        lock (_dispatchLock)
        {
            foreach (var processor in GetCustomProcessors())
            {
                if (processor.Processor.TryLoadCustomField(type, ctx, out result))
                {
                    return true;
                }
            }
        }
        result = null;
        return false;
    }
}
