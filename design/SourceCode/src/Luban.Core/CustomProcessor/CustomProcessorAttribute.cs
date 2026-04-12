namespace Luban.CustomProcessor;

/// <summary>
/// 标记一个类型为可被自动发现并注册的自定义处理器。
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class CustomProcessorAttribute : Attribute
{
    /// <summary>
    /// 创建一个用于自动注册的处理器标记。
    /// </summary>
    /// <param name="name">处理器在管理器中的唯一名称。</param>
    public CustomProcessorAttribute(string name)
    {
        Name = name;
    }

    /// <summary>
    /// 用于去重和覆盖排序的处理器唯一名称。
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 同名处理器冲突时，优先级更高者会覆盖优先级更低者。
    /// </summary>
    public int Priority { get; set; }
}
