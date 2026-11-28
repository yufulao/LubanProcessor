using Luban.Utils;

namespace Luban.Cpp.CustomProcessor;

/// <summary>
/// C++ 目标自定义处理器共享的标识符校验、命名空间与换行辅助工具。
/// </summary>
internal static class CppCustomProcessorUtil
{
    public const string TargetCppSharedptrBin = "cpp-sharedptr-bin";

    private static readonly HashSet<string> s_cppKeywords = new(StringComparer.Ordinal)
    {
        "alignas", "alignof", "and", "and_eq", "asm", "atomic_cancel", "atomic_commit", "atomic_noexcept",
        "auto", "bitand", "bitor", "bool", "break", "case", "catch", "char", "char8_t", "char16_t", "char32_t",
        "class", "compl", "concept", "const", "consteval", "constexpr", "constinit", "const_cast", "continue",
        "co_await", "co_return", "co_yield", "decltype", "default", "delete", "do", "double", "dynamic_cast",
        "else", "enum", "explicit", "export", "extern", "false", "float", "for", "friend", "goto", "if", "import",
        "inline", "int", "long", "module", "mutable", "namespace", "new", "noexcept", "not", "not_eq", "nullptr",
        "operator", "or", "or_eq", "private", "protected", "public", "reflexpr", "register", "reinterpret_cast",
        "requires", "return", "short", "signed", "sizeof", "static", "static_assert", "static_cast", "struct",
        "switch", "synchronized", "template", "this", "thread_local", "throw", "true", "try", "typedef", "typeid",
        "typename", "union", "unsigned", "using", "virtual", "void", "volatile", "wchar_t", "while", "xor", "xor_eq"
    };

    /// <summary>
    /// 校验生成标识符是否为合法的 C++ 标识符且非关键字。
    /// </summary>
    public static void ValidateIdentifier(string name, string description)
    {
        if (!Luban.CustomProcessor.ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(name))
        {
            throw new Exception($"{description} has invalid C++ identifier '{name}'");
        }

        if (s_cppKeywords.Contains(name))
        {
            throw new Exception($"{description} can't use C++ keyword '{name}'");
        }
    }

    /// <summary>
    /// 输出 C++ namespace 开始语句。
    /// </summary>
    public static void AppendNamespaceBegin(List<string> lines, string namespaceName)
    {
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            return;
        }

        foreach (string segment in namespaceName.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            lines.Add($"namespace {segment} {{");
        }

        lines.Add(string.Empty);
    }

    /// <summary>
    /// 输出 C++ namespace 结束语句。
    /// </summary>
    public static void AppendNamespaceEnd(List<string> lines, string namespaceName)
    {
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            return;
        }

        lines.Add(string.Empty);
        foreach (string _ in namespaceName.Split('.', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            lines.Add("}");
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
