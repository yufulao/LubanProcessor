using Luban.Types;

namespace Luban.CustomProcessor;

/// <summary>
/// 用于识别和标记 l10n 字段定义的公共工具，供 DefAssembly、SheetDataCreator 等框架层调用。
/// </summary>
public static class L10nCustomProcessorUtil
{
    /// <summary>
    /// 业务表中使用的特殊字段类型名。
    /// </summary>
    public const string TypeName = "l10n";

    /// <summary>
    /// 在类型解析后写入的内部标记 tag，用于后续加载阶段识别 l10n 字段。
    /// </summary>
    public const string MarkerTag = "__custom_processor_l10n";

    /// <summary>
    /// Excel 双列结构中 id 子列的列名。
    /// </summary>
    public const string IdSubColumn = "Id";

    /// <summary>
    /// Excel 双列结构中文本子列的列名（不导出，仅供 id 分配和变更检测使用）。
    /// </summary>
    public const string TextSubColumn = "Text";


    /// <summary>
    /// 判断原始类型名是否为 l10n。
    /// </summary>
    public static bool IsL10nTypeName(string typeName)
    {
        return string.Equals(typeName, TypeName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 给解析后的 tags 打标，便于后续加载阶段识别。
    /// </summary>
    public static void MarkL10n(Dictionary<string, string> tags)
    {
        tags.TryAdd(MarkerTag, "1");
    }

    /// <summary>
    /// 判断编译后的 Luban 类型是否为 l10n 字段（TInt + marker tag）。
    /// </summary>
    public static bool IsL10n(TType type)
    {
        return type is TInt && type.HasTag(MarkerTag);
    }
}

