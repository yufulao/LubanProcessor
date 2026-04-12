using Luban.Defs;
using Luban.Utils;

namespace Luban.CustomProcessor;

/// <summary>
/// 提供 ConstDict 表级声明所需的公共常量和解析工具。
/// </summary>
public static class ConstDictCustomProcessorUtil
{
    /// <summary>
    /// 表级 tags 中用于声明 ConstDict 的前缀。
    /// </summary>
    public const string TagPrefix = "ConstDict";

    /// <summary>
    /// 导出到 CfgXxx 上的成员名。
    /// </summary>
    public const string ClassTag = "class";

    /// <summary>
    /// 作为字典键的源字段名。
    /// </summary>
    public const string KeyTag = "key";

    /// <summary>
    /// 作为字典值的源字段名，特殊值 @row 表示整行对象。
    /// </summary>
    public const string ValueTag = "value";

    /// <summary>
    /// 字典构建模式，支持 one 和 list。
    /// </summary>
    public const string ModeTag = "mode";

    /// <summary>
    /// 构建阶段，支持 ctor 和 resolve。
    /// </summary>
    public const string PhaseTag = "phase";

    /// <summary>
    /// one 模式下的重复键处理策略。
    /// </summary>
    public const string ConflictTag = "conflict";

    /// <summary>
    /// 可选代码输出相对目录。
    /// </summary>
    public const string PathTag = "path";

    /// <summary>
    /// value 标签中表示整行对象的特殊值。
    /// </summary>
    public const string RowValue = "@row";

    /// <summary>
    /// one 模式。
    /// </summary>
    public const string ModeOne = "one";

    /// <summary>
    /// list 模式。
    /// </summary>
    public const string ModeList = "list";

    /// <summary>
    /// 在 CfgXxx 构造函数阶段同步构建索引。
    /// </summary>
    public const string PhaseCtor = "ctor";

    /// <summary>
    /// 在 ResolveRef 完成后构建索引。
    /// </summary>
    public const string PhaseResolve = "resolve";

    /// <summary>
    /// 重复键直接报错。
    /// </summary>
    public const string ConflictError = "error";

    /// <summary>
    /// 重复键保留第一条记录。
    /// </summary>
    public const string ConflictFirst = "first";

    /// <summary>
    /// 重复键使用最后一条记录覆盖。
    /// </summary>
    public const string ConflictLast = "last";

    /// <summary>
    /// 判断表级 tag 名是否属于 ConstDict 声明。
    /// </summary>
    public static bool IsConstDictTag(string tagName)
    {
        return !string.IsNullOrWhiteSpace(tagName)
            && (string.Equals(tagName, TagPrefix, StringComparison.OrdinalIgnoreCase)
                || tagName.StartsWith($"{TagPrefix}.", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 将单条 ConstDict 表级声明解析为内部属性字典。
    /// </summary>
    public static Dictionary<string, string> ParseConstDictOptions(string rawValue)
    {
        return DefUtil.ParseAttrs(DefUtil.TrimBracePairs(rawValue ?? string.Empty));
    }

    /// <summary>
    /// 枚举表上全部 ConstDict 声明，并按 key 的稳定顺序返回。
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> EnumerateConstDictTags(DefTable table)
    {
        if (table?.Tags == null || table.Tags.Count == 0)
        {
            yield break;
        }

        foreach (var entry in table.Tags
                     .Where(e => IsConstDictTag(e.Key))
                     .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            yield return entry;
        }
    }
}
