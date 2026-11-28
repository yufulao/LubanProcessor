using Luban.CodeTarget;
using Luban.CustomProcessor;
using Luban.Datas;
using Luban.Defs;
using Luban.Lua.DataVisitors;
using Luban.Types;
using Luban.Utils;
using System.Text;

namespace Luban.Lua.CustomProcessor;

/// <summary>
/// Lua 目标自定义处理器与模块导出共享的命名规范、选项解析、标识符校验与路径冲突检测工具。
/// </summary>
internal static class LuaCustomProcessorUtil
{
    public const string TargetLuaCode = "lua-lua";

    public const string TargetLuaData = "lua";

    public const string TargetLuaModuleData = "lua-module";

    public const string OptionScope = "lua";

    public const string OptionRequireFunc = "requireFunc";

    public const string OptionModulePrefix = "modulePrefix";

    public const string OptionGenerateTablesModule = "generateTablesModule";

    public const string OptionFlattenDefPath = "flattenDefPath";

    public const string OptionTablesFileName = "tablesFileName";

    public const string ConstDictModelsStateKey = "custom-processor.lua.const-dict.models";

    private const string CodeOutputOwnersStateKey = "custom-processor.lua.code-output-owners";

    private const string DefModulesStateKey = "custom-processor.lua.def-modules";

    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> s_luaKeywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if",
        "in", "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
    };

    /// <summary>
    /// 将 PascalCase / 缩写混排名称规范转换为全小写 snake_case（例如 CfgBGM -> cfg_bgm、DefSFXType -> def_sfx_type）。
    /// </summary>
    public static string ToSnakeCase(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char ch = name[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (sb.Length > 0 && sb[^1] != '_')
                {
                    sb.Append('_');
                }
                continue;
            }

            if (char.IsUpper(ch))
            {
                bool hasPrev = i > 0 && sb.Length > 0 && sb[^1] != '_';
                bool prevLowerOrDigit = hasPrev && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]));
                bool nextLower = (i + 1 < name.Length) && char.IsLower(name[i + 1]);
                bool prevUpper = hasPrev && char.IsUpper(name[i - 1]);
                if (prevLowerOrDigit || (prevUpper && nextLower))
                {
                    sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(ch));
                continue;
            }

            sb.Append(ch);
        }

        while (sb.Length > 0 && sb[^1] == '_')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    /// <summary>
    /// 将 snake_case 模块名转换为 camelCase 局部变量名（例如 cfg_ref_data -> cfgRefData）。
    /// </summary>
    public static string ToCamelCase(string snakeName)
    {
        if (string.IsNullOrWhiteSpace(snakeName))
        {
            return string.Empty;
        }

        var parts = snakeName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(snakeName.Length);
        sb.Append(parts[0].ToLowerInvariant());
        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i];
            sb.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1)
            {
                sb.Append(part[1..].ToLowerInvariant());
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 构建数据表在对齐模式下的模块名（例如 CfgPlanet -> cfg_planet_data）。
    /// </summary>
    public static string BuildTableModuleName(DefTable table)
    {
        return $"{ToSnakeCase(table.Name)}_data";
    }

    /// <summary>
    /// 读取 Lua 模块加载函数名（默认 require，可通过 -x lua.requireFunc=require_ex 覆盖）。
    /// </summary>
    public static string GetRequireFunc()
    {
        string func = EnvManager.Current.GetOptionOrDefault(OptionScope, OptionRequireFunc, true, "require").Trim();
        return string.IsNullOrWhiteSpace(func) ? "require" : func;
    }

    /// <summary>
    /// 读取 Lua 模块导入前缀（默认空，可通过 -x lua.modulePrefix=data 配置）。
    /// </summary>
    public static string GetModulePrefix()
    {
        return EnvManager.Current.GetOptionOrDefault(OptionScope, OptionModulePrefix, true, string.Empty).Trim().Trim('.');
    }

    /// <summary>
    /// 是否将 def_*.lua 展平输出到根目录（忽略 #path 子目录）。
    /// </summary>
    public static bool ShouldFlattenDefPath()
    {
        string raw = EnvManager.Current.GetOptionOrDefault(OptionScope, OptionFlattenDefPath, true, "false").Trim();
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1";
    }

    /// <summary>
    /// 是否在 lua-lua 输出中生成 tables_data.lua 模块索引文件。
    /// </summary>
    public static bool ShouldGenerateTablesModule(CustomProcessorContext context)
    {
        if (context.HasDataTarget(TargetLuaModuleData))
        {
            return true;
        }

        string raw = EnvManager.Current.GetOptionOrDefault(OptionScope, OptionGenerateTablesModule, true, "false").Trim();
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1";
    }

    /// <summary>
    /// 读取 tables 模块输出文件名（默认 tables_data.lua）。
    /// </summary>
    public static string GetTablesFileName()
    {
        string fileName = EnvManager.Current.GetOptionOrDefault(OptionScope, OptionTablesFileName, true, "tables_data.lua").Trim().Replace('\\', '/').Trim('/');
        return string.IsNullOrWhiteSpace(fileName) ? "tables_data.lua" : fileName;
    }

    /// <summary>
    /// 读取 lua-lua 输出的 schema 文件名（复用 Luban 内置 outputFile 选项，默认 schema.lua）。
    /// </summary>
    public static string GetSchemaFileName(string codeTargetName)
    {
        string fileName = EnvManager.Current.GetOptionOrDefault(codeTargetName, "outputFile", true, "schema.lua").Trim().Replace('\\', '/').Trim('/');
        return string.IsNullOrWhiteSpace(fileName) ? "schema.lua" : fileName;
    }

    /// <summary>
    /// 将相对 .lua 文件路径转换为 Lua 模块路径（如 def_panel.lua -> def_panel）。
    /// </summary>
    public static string FilePathToModuleName(string relativeFilePath)
    {
        string normalized = relativeFilePath.Replace('\\', '/').Trim('/');
        if (normalized.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^4];
        }

        return normalized.Replace('/', '.');
    }

    /// <summary>
    /// 为模块名拼接 lua.modulePrefix 前缀。
    /// </summary>
    public static string BuildModuleImportPath(string relativeModuleName)
    {
        string cleanModule = relativeModuleName.Trim().Trim('.');
        string prefix = GetModulePrefix();
        return string.IsNullOrWhiteSpace(prefix) ? cleanModule : $"{prefix}.{cleanModule}";
    }

    /// <summary>
    /// 计算常量类或枚举的 Lua 相对输出文件路径（全小写 snake_case.lua）。
    /// </summary>
    public static string BuildDefRelativeFilePath(string className, string relativeCodePath)
    {
        string fileName = $"{ToSnakeCase(className)}.lua";
        if (ShouldFlattenDefPath() || string.IsNullOrWhiteSpace(relativeCodePath))
        {
            return fileName;
        }

        var normalizedSegments = relativeCodePath
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(ToSnakeCase)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        return normalizedSegments.Count == 0
            ? fileName
            : $"{string.Join('/', normalizedSegments)}/{fileName}";
    }

    /// <summary>
    /// 校验标识符合法且不是 Lua 保留关键字。
    /// </summary>
    public static void ValidateIdentifier(string name, string description)
    {
        if (!ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(name))
        {
            throw new Exception($"{description} has invalid Lua identifier '{name}'");
        }

        if (s_luaKeywords.Contains(name))
        {
            throw new Exception($"{description} can't use Lua keyword '{name}'");
        }
    }

    /// <summary>
    /// 将字段名格式化为合法的 Lua 表字段键（合法非关键字标识符直接输出原名，否则使用 ["..."] 形式）。
    /// </summary>
    public static string FormatLuaFieldKey(string fieldName)
    {
        if (ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(fieldName) && !s_luaKeywords.Contains(fieldName))
        {
            return fieldName;
        }

        string escaped = DataUtil.EscapeLuaStringWithQuote(fieldName);
        return escaped.StartsWith("[", StringComparison.Ordinal)
            ? $"[ {escaped} ]"
            : $"[{escaped}]";
    }

    /// <summary>
    /// 将 DType 格式化为安全的 Lua 表键（例如 [100]、["foo"]、[ [[bar]] ]）。
    /// </summary>
    public static string FormatLuaTableKey(DType key)
    {
        string keyLiteral = key.Apply(ToLuaLiteralVisitor.Ins);
        return keyLiteral.StartsWith("[", StringComparison.Ordinal)
            ? $"[ {keyLiteral} ]"
            : $"[{keyLiteral}]";
    }

    /// <summary>
    /// 将 DType 格式化为安全的 Lua 表索引访问表达式（例如 data[100]、data[ [[bar]] ]）。
    /// </summary>
    public static string FormatLuaIndexAccess(string tableExpr, DType key)
    {
        return $"{tableExpr}{FormatLuaTableKey(key)}";
    }

    /// <summary>
    /// 将 DType 格式化为 Lua 字面量（null 映射为 nil）。
    /// </summary>
    public static string FormatLuaLiteral(DType? value)
    {
        return value == null ? "nil" : value.Apply(ToLuaLiteralVisitor.Ins);
    }

    /// <summary>
    /// 将 Luban 类型映射为 EmmyLua 注解类型名。
    /// </summary>
    public static string FormatEmmyLuaType(TType type)
    {
        string baseType = type switch
        {
            TBool => "boolean",
            TByte or TShort or TInt or TLong or TEnum or TDateTime => "integer",
            TFloat or TDouble => "number",
            TString => "string",
            TBean bean => bean.DefBean.FullName,
            TArray array => $"{FormatEmmyLuaType(array.ElementType)}[]",
            TList list => $"{FormatEmmyLuaType(list.ElementType)}[]",
            TSet set => $"{FormatEmmyLuaType(set.ElementType)}[]",
            TMap map => $"table<{FormatEmmyLuaType(map.KeyType)}, {FormatEmmyLuaType(map.ValueType)}>",
            _ => "any",
        };
        return type.IsNullable ? $"{baseType}|nil" : baseType;
    }

    /// <summary>
    /// 获取 Lua 生成文件使用的换行风格（未显式配置时默认 LF）。
    /// </summary>
    public static string GetLuaLineEnding()
    {
        string endings = EnvManager.Current.GetOptionOrDefault("code", BuiltinOptionNames.LineEnding, true, string.Empty).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(endings))
        {
            endings = EnvManager.Current.GetOptionOrDefault("data", BuiltinOptionNames.LineEnding, true, string.Empty).ToLowerInvariant();
        }

        return string.IsNullOrWhiteSpace(endings) ? "\n" : StringUtil.GetLineEnding(endings);
    }

    /// <summary>
    /// 清理单行注释中的换行字符，保证 EmmyLua 注释格式有效。
    /// </summary>
    public static string EscapeSingleLineComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return string.Empty;
        }

        return comment.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    /// <summary>
    /// 确保 schema 输出路径已登记到代码输出冲突表，防止其他 Lua 文件与其同名覆盖。
    /// </summary>
    public static void EnsureSchemaOutputPathRegistered(CustomProcessorContext context, ICodeTarget codeTarget)
    {
        var owners = context.GetOrAddState(CodeOutputOwnersStateKey, () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        string schemaFile = GetSchemaFileName(codeTarget.Name);
        owners.TryAdd(schemaFile, $"schema({codeTarget.Name})");
    }

    /// <summary>
    /// 登记 Lua 代码输出相对路径，若发生重名冲突则立刻抛出异常（Fail-Closed）。
    /// </summary>
    public static void RegisterLuaCodeOutputPath(CustomProcessorContext context, ICodeTarget codeTarget, string relativePath, string owner)
    {
        EnsureSchemaOutputPathRegistered(context, codeTarget);
        var owners = context.GetOrAddState(CodeOutputOwnersStateKey, () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        string normalized = relativePath.Replace('\\', '/').Trim('/');
        if (owners.TryGetValue(normalized, out string? existingOwner))
        {
            throw new Exception($"lua output path '{normalized}' of '{owner}' conflicts with '{existingOwner}'");
        }

        owners.Add(normalized, owner);
    }

    /// <summary>
    /// 记录导出的 Def 模块（ConstField / DefEnum），供 tables_data.lua 汇总索引。
    /// </summary>
    public static void RegisterLuaDefModule(CustomProcessorContext context, string defName, string importPath)
    {
        var defModules = context.GetOrAddState(DefModulesStateKey, () => new Dictionary<string, string>(StringComparer.Ordinal));
        if (defModules.TryGetValue(defName, out string? existingPath) && !string.Equals(existingPath, importPath, StringComparison.Ordinal))
        {
            throw new Exception($"lua def module '{defName}' conflicts between '{existingPath}' and '{importPath}'");
        }

        defModules[defName] = importPath;
    }

    /// <summary>
    /// 读取已记录的全部 Def 模块映射。
    /// </summary>
    public static IReadOnlyDictionary<string, string> GetLuaDefModules(CustomProcessorContext context)
    {
        if (context.TryGetState(DefModulesStateKey, out Dictionary<string, string>? defModules) && defModules != null)
        {
            return defModules;
        }

        return new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
