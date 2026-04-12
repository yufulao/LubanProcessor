using Luban.CustomProcessor;
using Luban.DataLoader.Builtin.Excel;

namespace Luban.DataLoader.Builtin.CustomProcessor;

/// <summary>
/// 将 RowColumnSheet + TitleRow 适配为 ICustomFieldLoadContext，
/// 供 CustomProcessorManager.TryLoadCustomField 调用时使用。
/// </summary>
internal sealed class TitleRowFieldLoadContext : ICustomFieldLoadContext
{
    private readonly RowColumnSheet _sheet;
    private readonly TitleRow _row;

    public TitleRowFieldLoadContext(RowColumnSheet sheet, TitleRow row)
    {
        _sheet = sheet;
        _row = row;
    }

    public string FilePath => _sheet.UrlWithoutParams;

    public string SheetName => _sheet.SheetName;

    public bool OrientRow => _sheet.OrientRow;

    public string GetSubColumnText(string subColumnName)
    {
        return _row.GetSubTitleNamedRow(subColumnName)?.Current?.ToString();
    }

    public bool HasSubColumn(string subColumnName)
    {
        return _row.GetSubTitleNamedRow(subColumnName) != null;
    }

    public int GetSubColumnIndex(string subColumnName)
    {
        var sub = _row.GetSubTitleNamedRow(subColumnName);
        if (sub == null) return -1;
        // FromIndex 是转置后（即 RowColumnSheet 视角）的 0-based 列号。
        // 横表：转置后列 == Excel 原始列，EPPlus 1-based = FromIndex + 1
        // 纵表：转置后列 == Excel 原始行，EPPlus 1-based 行 = FromIndex + 1
        // 两种情况下计算方式相同，但含义不同，由 OrientRow 区分。
        return sub.SelfTitle.FromIndex + 1;
    }
}
