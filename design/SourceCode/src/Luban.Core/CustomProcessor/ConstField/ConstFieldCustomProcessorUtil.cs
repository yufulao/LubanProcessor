using Luban.Defs;
using Luban.Types;

namespace Luban.CustomProcessor;

/// <summary>
/// 用于识别和标记 ConstField 定义的公共工具。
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
}
