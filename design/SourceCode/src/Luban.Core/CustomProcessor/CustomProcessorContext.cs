using Luban.Defs;
using Luban.Pipeline;
using Luban.RawDefs;
using Luban.Schema;
using System.Collections.Concurrent;

namespace Luban.CustomProcessor;

/// <summary>
/// 在整个自定义处理器生命周期中共享的运行时上下文。
/// </summary>
public class CustomProcessorContext
{
    private const string GlobalCodeTarget = "*";

    private readonly ConcurrentDictionary<string, object> _states = new();

    private readonly Dictionary<(string CodeTarget, string SlotName), List<string>> _codeInjectionLines = new();

    private readonly object _codeInjectionLock = new();

    private readonly Dictionary<(string CodeTarget, string TableFullName, string SlotName), List<string>> _tableCodeInjectionLines = new();

    private readonly object _tableCodeInjectionLock = new();

    /// <summary>
    /// 为当前 Luban 运行创建共享上下文。
    /// </summary>
    public CustomProcessorContext(LubanConfig config, PipelineArguments arguments)
    {
        Config = config;
        Arguments = arguments;
    }

    /// <summary>
    /// 当前运行使用的 Luban 配置。
    /// </summary>
    public LubanConfig Config { get; }

    /// <summary>
    /// 当前运行解析出的命令行参数。
    /// </summary>
    public PipelineArguments Arguments { get; }

    /// <summary>
    /// 当前流程使用的可变 RawAssembly。
    /// </summary>
    public RawAssembly RawAssembly { get; set; }

    /// <summary>
    /// 当前流程使用的可变 DefAssembly。
    /// </summary>
    public DefAssembly DefAssembly { get; set; }

    /// <summary>
    /// GenerationContext 创建后回填的当前上下文。
    /// </summary>
    public GenerationContext GenerationContext { get; set; }

    /// <summary>
    /// 保存供后续生命周期复用的自定义状态。
    /// </summary>
    public void SetState(string key, object value)
    {
        _states[key] = value;
    }

    /// <summary>
    /// 尝试读取指定类型的状态，不存在时不抛异常。
    /// </summary>
    public bool TryGetState<T>(string key, out T value)
    {
        if (_states.TryGetValue(key, out object boxed) && boxed is T typedValue)
        {
            value = typedValue;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// 读取指定类型的状态，不存在时抛异常。
    /// </summary>
    public T GetState<T>(string key)
    {
        if (!TryGetState(key, out T value))
        {
            throw new KeyNotFoundException($"custom processor state '{key}' not found");
        }

        return value;
    }

    /// <summary>
    /// 读取现有状态，若不存在则延迟创建一次。
    /// </summary>
    public T GetOrAddState<T>(string key, Func<T> factory)
    {
        return (T)_states.GetOrAdd(key, _ => factory());
    }

    /// <summary>
    /// 向指定代码目标或全局代码目标的插槽追加一行代码注入内容。
    /// </summary>
    public void AddCodeInjectionLine(string codeTargetName, string slotName, string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_codeInjectionLock)
        {
            var key = (NormalizeCodeTargetName(codeTargetName), slotName);
            if (!_codeInjectionLines.TryGetValue(key, out var lines))
            {
                lines = new List<string>();
                _codeInjectionLines.Add(key, lines);
            }

            lines.Add(line);
        }
    }

    /// <summary>
    /// 获取指定插槽的全局和目标级代码注入内容。
    /// </summary>
    public IReadOnlyList<string> GetCodeInjectionLines(string codeTargetName, string slotName)
    {
        lock (_codeInjectionLock)
        {
            var result = new List<string>();
            if (_codeInjectionLines.TryGetValue((GlobalCodeTarget, slotName), out var globalLines))
            {
                result.AddRange(globalLines);
            }

            if (_codeInjectionLines.TryGetValue((NormalizeCodeTargetName(codeTargetName), slotName), out var targetLines))
            {
                result.AddRange(targetLines);
            }

            return result;
        }
    }

    /// <summary>
    /// 向指定代码目标下某张表的插槽追加一行代码注入内容。
    /// </summary>
    public void AddTableCodeInjectionLine(string codeTargetName, string tableFullName, string slotName, string line)
    {
        if (string.IsNullOrWhiteSpace(tableFullName) || string.IsNullOrWhiteSpace(slotName) || string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_tableCodeInjectionLock)
        {
            var key = (NormalizeCodeTargetName(codeTargetName), tableFullName, slotName);
            if (!_tableCodeInjectionLines.TryGetValue(key, out var lines))
            {
                lines = new List<string>();
                _tableCodeInjectionLines.Add(key, lines);
            }

            lines.Add(line);
        }
    }

    /// <summary>
    /// 获取指定表插槽的全局和目标级代码注入内容。
    /// </summary>
    public IReadOnlyList<string> GetTableCodeInjectionLines(string codeTargetName, string tableFullName, string slotName)
    {
        if (string.IsNullOrWhiteSpace(tableFullName) || string.IsNullOrWhiteSpace(slotName))
        {
            return Array.Empty<string>();
        }

        lock (_tableCodeInjectionLock)
        {
            var result = new List<string>();
            if (_tableCodeInjectionLines.TryGetValue((GlobalCodeTarget, tableFullName, slotName), out var globalLines))
            {
                result.AddRange(globalLines);
            }

            if (_tableCodeInjectionLines.TryGetValue((NormalizeCodeTargetName(codeTargetName), tableFullName, slotName), out var targetLines))
            {
                result.AddRange(targetLines);
            }

            return result;
        }
    }

    /// <summary>
    /// 判断当前运行是否请求了指定代码目标。
    /// </summary>
    public bool HasCodeTarget(string codeTargetName)
    {
        if (string.IsNullOrWhiteSpace(codeTargetName) || Arguments?.CodeTargets == null)
        {
            return false;
        }

        return Arguments.CodeTargets.Any(t => string.Equals(t, codeTargetName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 判断当前运行是否请求了指定数据目标。
    /// </summary>
    public bool HasDataTarget(string dataTargetName)
    {
        if (string.IsNullOrWhiteSpace(dataTargetName) || Arguments?.DataTargets == null)
        {
            return false;
        }

        return Arguments.DataTargets.Any(t => string.Equals(t, dataTargetName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 将空代码目标名标准化为全局目标标记。
    /// </summary>
    private static string NormalizeCodeTargetName(string codeTargetName)
    {
        return string.IsNullOrWhiteSpace(codeTargetName) ? GlobalCodeTarget : codeTargetName;
    }
}
