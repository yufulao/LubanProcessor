using Luban.Defs;
using Luban.Types;
using System.Text.RegularExpressions;

namespace Luban.CustomProcessor;

/// <summary>
/// 用于识别、标记和共享 ConstField 定义的公共工具。
/// </summary>
public static class ConstFieldCustomProcessorUtil
{
    /// <summary>
    /// 业务表中使用的特殊字段类型名。
    /// </summary>
    public const string TypeName = "ConstField";

    /// <summary>
    /// 在类型解析后写入的内部标记，用于后续阶段识别 ConstField。
    /// </summary>
    public const string MarkerTag = "__custom_processor_const_field";

    /// <summary>
    /// 必填标签，对应源值字段名。
    /// </summary>
    public const string ValueFieldTag = "value";

    /// <summary>
    /// 必填标签，对应生成类的完整名称。
    /// </summary>
    public const string ClassTag = "class";

    /// <summary>
    /// 可选标签，对应脚本输出的相对目录。
    /// </summary>
    public const string PathTag = "path";

    /// <summary>
    /// 上下文中缓存 ConstField 绑定列表的状态键。
    /// </summary>
    public const string BindingsStateKey = "custom-processor.const-field.bindings";

    /// <summary>
    /// 上下文中缓存聚合后常量类列表的状态键。
    /// </summary>
    public const string ClassesStateKey = "custom-processor.const-field.classes";

    private static readonly Regex s_basicIdentifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    /// <summary>
    /// 判断原始类型名是否为 ConstField。
    /// </summary>
    public static bool IsConstFieldTypeName(string typeName)
    {
        return string.Equals(typeName, TypeName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 给解析后的标签打标，便于后续阶段继续识别为 ConstField。
    /// </summary>
    public static void MarkConstField(Dictionary<string, string> tags)
    {
        tags[MarkerTag] = "1";
    }

    /// <summary>
    /// 判断编译后的 Luban 类型是否为合成出来的 ConstField 字符串类型。
    /// </summary>
    public static bool IsConstField(TType type)
    {
        return type is TString && type.HasTag(MarkerTag);
    }

    /// <summary>
    /// 判断定义字段是否为 ConstField 声明。
    /// </summary>
    public static bool IsConstField(DefField field)
    {
        return field != null && IsConstField(field.CType);
    }

    /// <summary>
    /// 校验基础标识符语法（ASCII 字母/下划线开头，后接字母/数字/下划线）。
    /// </summary>
    public static bool IsValidBasicIdentifier(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && s_basicIdentifierRegex.IsMatch(name);
    }

    /// <summary>
    /// 从处理器上下文读取缓存的绑定列表。
    /// </summary>
    public static List<ConstFieldBinding> GetBindings(CustomProcessorContext context)
    {
        if (context != null && context.TryGetState(BindingsStateKey, out List<ConstFieldBinding> bindings))
        {
            return bindings;
        }

        return new List<ConstFieldBinding>();
    }

    /// <summary>
    /// 从处理器上下文读取缓存的常量类聚合结果。
    /// </summary>
    public static List<ConstClassData> GetClasses(CustomProcessorContext context)
    {
        if (context != null && context.TryGetState(ClassesStateKey, out List<ConstClassData> classes))
        {
            return classes;
        }

        return new List<ConstClassData>();
    }
}
