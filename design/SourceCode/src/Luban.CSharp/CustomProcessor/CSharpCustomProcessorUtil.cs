using Luban.Utils;

namespace Luban.CSharp.CustomProcessor;

/// <summary>
/// C# 目标自定义处理器共享的标识符校验与输出辅助工具。
/// </summary>
internal static class CSharpCustomProcessorUtil
{
    public const string TargetCsBin = "cs-bin";

    private static readonly HashSet<string> s_csharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in",
        "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    };

    /// <summary>
    /// 校验生成标识符是否为合法的 C# 标识符且非关键字。
    /// </summary>
    public static void ValidateIdentifier(string name, string description)
    {
        if (!Luban.CustomProcessor.ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(name))
        {
            throw new Exception($"{description} has invalid C# identifier '{name}'");
        }

        if (s_csharpKeywords.Contains(name))
        {
            throw new Exception($"{description} can't use C# keyword '{name}'");
        }
    }

    /// <summary>
    /// 获取当前生成代码使用的换行风格。
    /// </summary>
    public static string GetCodeLineEnding()
    {
        string endings = EnvManager.Current.GetOptionOrDefault("code", BuiltinOptionNames.LineEnding, true, string.Empty).ToLowerInvariant();
        return StringUtil.GetLineEnding(endings);
    }
}
