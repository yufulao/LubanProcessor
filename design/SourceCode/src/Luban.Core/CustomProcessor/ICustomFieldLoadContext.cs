using Luban.Datas;

namespace Luban.CustomProcessor;

/// <summary>
/// 在 Processor 处理自定义字段加载时，提供对当前单元格上下文的访问能力。
/// 由 SheetDataCreator 在调用 CustomProcessorManager.TryLoadCustomField 时实现并传入，
/// 使 Processor 能读取子列内容，而无需依赖 Luban.DataLoader.Builtin 的具体类型。
/// </summary>
public interface ICustomFieldLoadContext
{
    /// <summary>当前数据行所在的 xlsx 文件路径。</summary>
    string FilePath { get; }

    /// <summary>当前数据行所在的 sheet 名称。</summary>
    string SheetName { get; }

    /// <summary>true = 横表，false = 纵表。用于回写时判断行列方向。</summary>
    bool OrientRow { get; }

    /// <summary>
    /// 尝试读取名为 <paramref name="subColumnName"/> 的子列文本内容。
    /// 子列不存在时返回 null。
    /// </summary>
    string GetSubColumnText(string subColumnName);

    /// <summary>
    /// 判断名为 <paramref name="subColumnName"/> 的子列是否存在。
    /// </summary>
    bool HasSubColumn(string subColumnName);

    /// <summary>
    /// 获取名为 <paramref name="subColumnName"/> 的子列在原始 Excel 中的 1-based 列号（EPPlus 坐标）。
    /// 子列不存在时返回 -1。
    /// </summary>
    int GetSubColumnIndex(string subColumnName);
}

