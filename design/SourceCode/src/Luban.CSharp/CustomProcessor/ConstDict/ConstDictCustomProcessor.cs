using Luban;
using Luban.CodeFormat;
using Luban.CodeTarget;
using Luban.CSharp.TypeVisitors;
using Luban.Datas;
using Luban.Defs;
using Luban.Types;
using Luban.Utils;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Luban.CustomProcessor;

/// <summary>
/// 将表级 ConstDict 声明转换为 CfgXxx 的运行时索引字典。
/// </summary>
[CustomProcessorAttribute("const-dict", Priority = 100)]
public sealed class ConstDictCustomProcessor : CustomProcessorBase
{
    private const string DefinitionsStateKey = "custom-processor.const-dict.definitions";

    private static readonly Regex s_identifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    private static readonly HashSet<string> s_allowedOptionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ConstDictCustomProcessorUtil.ClassTag,
        ConstDictCustomProcessorUtil.KeyTag,
        ConstDictCustomProcessorUtil.ValueTag,
        ConstDictCustomProcessorUtil.ModeTag,
        ConstDictCustomProcessorUtil.PhaseTag,
        ConstDictCustomProcessorUtil.ConflictTag,
        ConstDictCustomProcessorUtil.PathTag,
    };

    private static readonly HashSet<string> s_csharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in",
        "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    };

    private static readonly HashSet<string> s_reservedMemberNames = new(StringComparer.Ordinal)
    {
        "Data",
        "DataList",
        "DataMap",
        "Get",
        "GetOrDefault",
        "ResolveRef",
    };

    /// <summary>
    /// 描述一条 ConstDict 声明。
    /// </summary>
    private sealed class ConstDictDefinition
    {
        public DefTable Table { get; init; }

        public string TagName { get; init; }

        public string Name { get; init; }

        public DefField KeyField { get; init; }

        public DefField ValueField { get; init; }

        public string Mode { get; init; }

        public string Phase { get; init; }

        public string Conflict { get; init; }

        public string RelativeCodePath { get; init; }

        public bool UseRowAsValue => ValueField == null;

        public string DictionaryFieldName => $"_constDict_{Name}";

        public string ViewFieldName => $"_constDictView_{Name}";

        public string AddMethodName => $"__CustomProcessor_AddConstDict_{Name}";

        public string ValueAccessorMethodName => $"__CustomProcessor_GetConstDictValue_{Name}";

        public string ProjectListMethodName => $"__CustomProcessor_ProjectConstDictList_{Name}";

        public string ViewTypeName => $"__CustomProcessor_ConstDictView_{Name}";
    }

    /// <summary>
    /// 聚合同一张表上的全部 ConstDict 声明。
    /// </summary>
    private sealed class ConstDictTableData
    {
        public DefTable Table { get; init; }

        public string RelativeCodePath { get; init; }

        public List<ConstDictDefinition> Definitions { get; } = new();
    }

    /// <summary>
    /// 收集全部声明。
    /// </summary>
    public override void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
        context.SetState(DefinitionsStateKey, CollectDefinitions(defAssembly));
    }

    /// <summary>
    /// 挂接模板调用点。
    /// </summary>
    public override void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext)
    {
        foreach (var tableData in GetExportTableDatas(context, generationContext))
        {
            AddTemplateInjectionLines(context, tableData);
        }
    }

    /// <summary>
    /// 执行数据校验。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        foreach (var tableData in GetExportTableDatas(context, generationContext))
        {
            ValidateLoadedData(generationContext, tableData);
        }
    }

    /// <summary>
    /// 追加 partial 文件输出。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, "cs-bin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var tableDatas = GetExportTableDatas(context, context.GenerationContext);
        if (tableDatas.Count == 0)
        {
            return;
        }

        ValidateOutputPaths(codeTarget, tableDatas);
        foreach (var tableData in tableDatas)
        {
            manifest.AddFile(CreateCodeOutputFile(context, codeTarget, tableData));
        }
    }

    /// <summary>
    /// 读取缓存的声明列表。
    /// </summary>
    private static List<ConstDictDefinition> GetDefinitions(CustomProcessorContext context)
    {
        if (context.TryGetState(DefinitionsStateKey, out List<ConstDictDefinition> definitions))
        {
            return definitions;
        }

        return new List<ConstDictDefinition>();
    }

    /// <summary>
    /// 获取当前导出表对应的 ConstDict 聚合结果。
    /// </summary>
    private static List<ConstDictTableData> GetExportTableDatas(CustomProcessorContext context, GenerationContext generationContext)
    {
        var exportTables = generationContext.ExportTables.ToHashSet();
        return BuildTableDatas(GetDefinitions(context))
            .Where(t => exportTables.Contains(t.Table))
            .ToList();
    }

    /// <summary>
    /// 按表聚合 ConstDict 声明。
    /// </summary>
    private static List<ConstDictTableData> BuildTableDatas(List<ConstDictDefinition> definitions)
    {
        var result = new List<ConstDictTableData>();
        foreach (var group in definitions.GroupBy(d => d.Table).OrderBy(g => g.Key.FullName, StringComparer.Ordinal))
        {
            var tableData = new ConstDictTableData
            {
                Table = group.Key,
                RelativeCodePath = ResolveRelativeCodePath(group),
            };
            tableData.Definitions.AddRange(group.OrderBy(d => d.TagName, StringComparer.OrdinalIgnoreCase));
            result.Add(tableData);
        }

        return result;
    }

    /// <summary>
    /// 收集全部表上的 ConstDict 声明并完成结构校验。
    /// </summary>
    private static List<ConstDictDefinition> CollectDefinitions(DefAssembly defAssembly)
    {
        var definitions = new List<ConstDictDefinition>();
        foreach (var table in defAssembly.GetAllTables().OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            var tableNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in ConstDictCustomProcessorUtil.EnumerateConstDictTags(table))
            {
                var definition = CreateDefinition(table, entry.Key, entry.Value);
                if (!tableNames.Add(definition.Name))
                {
                    throw new Exception($"table '{table.FullName}' has duplicate const dict member name '{definition.Name}'");
                }

                definitions.Add(definition);
            }
        }

        return definitions;
    }

    /// <summary>
    /// 创建单条 ConstDict 定义。
    /// </summary>
    private static ConstDictDefinition CreateDefinition(DefTable table, string tagName, string rawValue)
    {
        var options = NormalizeOptions(ConstDictCustomProcessorUtil.ParseConstDictOptions(rawValue));
        ValidateOptionKeys(table, tagName, options);

        string name = GetRequiredOption(table, tagName, options, ConstDictCustomProcessorUtil.ClassTag);
        string keyFieldName = GetRequiredOption(table, tagName, options, ConstDictCustomProcessorUtil.KeyTag);
        string valueFieldName = GetRequiredOption(table, tagName, options, ConstDictCustomProcessorUtil.ValueTag);
        string mode = NormalizeMode(table, tagName, GetOptionalOption(options, ConstDictCustomProcessorUtil.ModeTag, ConstDictCustomProcessorUtil.ModeOne));
        string phase = NormalizePhase(table, tagName, GetOptionalOption(options, ConstDictCustomProcessorUtil.PhaseTag, ConstDictCustomProcessorUtil.PhaseCtor));
        string conflict = NormalizeConflict(table, tagName, mode, GetOptionalOption(options, ConstDictCustomProcessorUtil.ConflictTag, string.Empty));
        string relativeCodePath = NormalizeRelativeCodePath(GetOptionalOption(options, ConstDictCustomProcessorUtil.PathTag, string.Empty), table, tagName);

        ValidateMemberName(table, name);

        var keyField = GetRequiredField(table, keyFieldName, tagName, ConstDictCustomProcessorUtil.KeyTag);
        ValidateKeyField(table, keyField, tagName);

        DefField valueField = null;
        if (!string.Equals(valueFieldName, ConstDictCustomProcessorUtil.RowValue, StringComparison.OrdinalIgnoreCase))
        {
            valueField = GetRequiredField(table, valueFieldName, tagName, ConstDictCustomProcessorUtil.ValueTag);
        }

        return new ConstDictDefinition
        {
            Table = table,
            TagName = tagName,
            Name = name,
            KeyField = keyField,
            ValueField = valueField,
            Mode = mode,
            Phase = phase,
            Conflict = conflict,
            RelativeCodePath = relativeCodePath,
        };
    }

    /// <summary>
    /// 规范化选项字典为大小写不敏感结构。
    /// </summary>
    private static Dictionary<string, string> NormalizeOptions(Dictionary<string, string> options)
    {
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in options)
        {
            normalized.Add(entry.Key.Trim(), entry.Value?.Trim() ?? string.Empty);
        }

        return normalized;
    }

    /// <summary>
    /// 校验声明中没有未知选项。
    /// </summary>
    private static void ValidateOptionKeys(DefTable table, string tagName, Dictionary<string, string> options)
    {
        foreach (string optionName in options.Keys)
        {
            if (!s_allowedOptionNames.Contains(optionName))
            {
                throw new Exception($"table '{table.FullName}' tag '{tagName}' contains unknown option '{optionName}'");
            }
        }
    }

    /// <summary>
    /// 读取必填选项。
    /// </summary>
    private static string GetRequiredOption(DefTable table, string tagName, Dictionary<string, string> options, string optionName)
    {
        if (!options.TryGetValue(optionName, out string value) || string.IsNullOrWhiteSpace(value))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' missing required option '#{optionName}=...'");
        }

        return value.Trim();
    }

    /// <summary>
    /// 读取可选选项。
    /// </summary>
    private static string GetOptionalOption(Dictionary<string, string> options, string optionName, string defaultValue)
    {
        if (options.TryGetValue(optionName, out string value))
        {
            return value?.Trim() ?? string.Empty;
        }

        return defaultValue;
    }

    /// <summary>
    /// 规范化 mode。
    /// </summary>
    private static string NormalizeMode(DefTable table, string tagName, string mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
        {
            normalized = ConstDictCustomProcessorUtil.ModeOne;
        }

        if (!string.Equals(normalized, ConstDictCustomProcessorUtil.ModeOne, StringComparison.Ordinal)
            && !string.Equals(normalized, ConstDictCustomProcessorUtil.ModeList, StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' has invalid mode '{mode}'");
        }

        return normalized;
    }

    /// <summary>
    /// 规范化 phase。
    /// </summary>
    private static string NormalizePhase(DefTable table, string tagName, string phase)
    {
        string normalized = (phase ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
        {
            normalized = ConstDictCustomProcessorUtil.PhaseCtor;
        }

        if (!string.Equals(normalized, ConstDictCustomProcessorUtil.PhaseCtor, StringComparison.Ordinal)
            && !string.Equals(normalized, ConstDictCustomProcessorUtil.PhaseResolve, StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' has invalid phase '{phase}'");
        }

        return normalized;
    }

    /// <summary>
    /// 规范化 conflict。
    /// </summary>
    private static string NormalizeConflict(DefTable table, string tagName, string mode, string conflict)
    {
        string normalized = (conflict ?? string.Empty).Trim().ToLowerInvariant();
        if (string.Equals(mode, ConstDictCustomProcessorUtil.ModeList, StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                throw new Exception($"table '{table.FullName}' tag '{tagName}' mode=list can't declare conflict");
            }

            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(normalized))
        {
            normalized = ConstDictCustomProcessorUtil.ConflictError;
        }

        if (!string.Equals(normalized, ConstDictCustomProcessorUtil.ConflictError, StringComparison.Ordinal)
            && !string.Equals(normalized, ConstDictCustomProcessorUtil.ConflictFirst, StringComparison.Ordinal)
            && !string.Equals(normalized, ConstDictCustomProcessorUtil.ConflictLast, StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' has invalid conflict '{conflict}'");
        }

        return normalized;
    }

    /// <summary>
    /// 读取指定字段并确保该字段会参与运行时导出。
    /// </summary>
    private static DefField GetRequiredField(DefTable table, string fieldName, string tagName, string optionName)
    {
        var field = table.ValueTType.DefBean.GetField(fieldName);
        if (field == null)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' option '#{optionName}' field '{fieldName}' not found");
        }

        if (!field.RuntimeExport)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' option '#{optionName}' field '{fieldName}' is not exported");
        }

        return field;
    }

    /// <summary>
    /// 校验 key 字段可以作为 Dictionary 键使用。
    /// nullable key 是允许的，运行时会跳过 null 值。
    /// </summary>
    private static void ValidateKeyField(DefTable table, DefField keyField, string tagName)
    {

        if (keyField.CType is TDateTime or TBean or TArray or TList or TSet or TMap)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' key field '{keyField.Name}' has unsupported type '{keyField.Type}'");
        }
    }

    /// <summary>
    /// 校验导出成员名合法。
    /// </summary>
    private static void ValidateMemberName(DefTable table, string name)
    {
        ValidateIdentifier(name, $"table '{table.FullName}' const dict member");

        if (string.Equals(name, table.Name, StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' const dict member '{name}' can't be the same as table name");
        }

        if (name.StartsWith("__CustomProcessor", StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' const dict member '{name}' can't use reserved prefix '__CustomProcessor'");
        }

        if (s_reservedMemberNames.Contains(name))
        {
            throw new Exception($"table '{table.FullName}' const dict member '{name}' conflicts with built-in table member");
        }
    }

    /// <summary>
    /// 校验 C# 标识符合法。
    /// </summary>
    private static void ValidateIdentifier(string name, string description)
    {
        if (string.IsNullOrWhiteSpace(name) || !s_identifierRegex.IsMatch(name))
        {
            throw new Exception($"{description} has invalid C# identifier '{name}'");
        }

        if (s_csharpKeywords.Contains(name))
        {
            throw new Exception($"{description} can't use C# keyword '{name}'");
        }
    }

    /// <summary>
    /// 规范化输出目录。
    /// </summary>
    private static string NormalizeRelativeCodePath(string path, DefTable table, string tagName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string normalized = path.Replace('\\', '/').Trim();
        if (Path.IsPathRooted(normalized))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' path must be relative");
        }

        return normalized.Trim('/');
    }

    /// <summary>
    /// 合并同表多条声明上的 path 配置。
    /// </summary>
    private static string ResolveRelativeCodePath(IGrouping<DefTable, ConstDictDefinition> group)
    {
        string relativeCodePath = string.Empty;
        foreach (var definition in group)
        {
            if (string.IsNullOrWhiteSpace(definition.RelativeCodePath))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(relativeCodePath))
            {
                relativeCodePath = definition.RelativeCodePath;
                continue;
            }

            if (!string.Equals(relativeCodePath, definition.RelativeCodePath, StringComparison.Ordinal))
            {
                throw new Exception($"table '{group.Key.FullName}' has conflicting const dict paths '{relativeCodePath}' and '{definition.RelativeCodePath}'");
            }
        }

        return relativeCodePath;
    }

    /// <summary>
    /// 注入模板调用点。
    /// </summary>
    private static void AddTemplateInjectionLines(CustomProcessorContext context, ConstDictTableData tableData)
    {
        bool hasCtor = tableData.Definitions.Any(ShouldBuildInCtor);
        if (hasCtor)
        {
            context.AddTableCodeInjectionLine("cs-bin", tableData.Table.FullName, CustomProcessorCodeInjectionSlotNames.TableConstructorInit, "__CustomProcessor_InitConstDicts(n);");
            string rowVarName = tableData.Table.IsSingletonTable ? "_data" : "_v";
            context.AddTableCodeInjectionLine("cs-bin", tableData.Table.FullName, CustomProcessorCodeInjectionSlotNames.TableAfterValueLoaded, $"__CustomProcessor_OnConstDictValueLoaded({rowVarName});");
        }

        bool hasResolve = tableData.Definitions.Any(ShouldBuildInResolve);
        if (hasResolve)
        {
            context.AddTableCodeInjectionLine("cs-bin", tableData.Table.FullName, CustomProcessorCodeInjectionSlotNames.TableResolveRefFinish, "__CustomProcessor_OnConstDictResolveRefFinished();");
        }
    }

    /// <summary>
    /// 判断当前定义是否为 one 模式。
    /// </summary>
    private static bool IsOneMode(ConstDictDefinition definition)
    {
        return string.Equals(definition.Mode, ConstDictCustomProcessorUtil.ModeOne, StringComparison.Ordinal);
    }

    /// <summary>
    /// 判断 value 是否直接引用了其它配置表对象。
    /// </summary>
    private static bool UsesFieldRefValue(ConstDictDefinition definition)
    {
        return !definition.UseRowAsValue
            && definition.ValueField != null
            && !definition.ValueField.CType.IsCollection
            && GetFieldRefTable(definition.ValueField) != null;
    }

    /// <summary>
    /// 判断 value 是否为引用集合。
    /// </summary>
    private static bool UsesCollectionRefValue(ConstDictDefinition definition)
    {
        return !definition.UseRowAsValue
            && definition.ValueField != null
            && definition.ValueField.CType.IsCollection
            && GetCollectionRefTable(definition.ValueField) != null;
    }

    /// <summary>
    /// 判断当前定义是否需要通过行对象做投影视图。
    /// </summary>
    private static bool UsesProjectedValueView(ConstDictDefinition definition)
    {
        return UsesFieldRefValue(definition) || UsesCollectionRefValue(definition);
    }

    /// <summary>
    /// 判断当前定义是否应在反序列化阶段同步构建索引。
    /// </summary>
    private static bool ShouldBuildInCtor(ConstDictDefinition definition)
    {
        return !UsesProjectedValueView(definition)
            && string.Equals(definition.Phase, ConstDictCustomProcessorUtil.PhaseCtor, StringComparison.Ordinal);
    }

    /// <summary>
    /// 判断当前定义是否需要在 ResolveRef 结束后重建快照字典。
    /// </summary>
    private static bool ShouldBuildInResolve(ConstDictDefinition definition)
    {
        return UsesProjectedValueView(definition)
            || string.Equals(definition.Phase, ConstDictCustomProcessorUtil.PhaseResolve, StringComparison.Ordinal);
    }

    /// <summary>
    /// 获取普通 ref 字段对应的目标表。
    /// </summary>
    private static DefTable GetFieldRefTable(DefField field)
    {
        if (field == null || field.CType.IsCollection)
        {
            return null;
        }

        if (field.CType.GetTag("ref") is not string refTag || string.IsNullOrWhiteSpace(refTag))
        {
            return null;
        }

        return field.Assembly.GetCfgTable(refTag.Replace("?", ""));
    }

    /// <summary>
    /// 获取集合 ref 字段对应的目标表。
    /// </summary>
    private static DefTable GetCollectionRefTable(DefField field)
    {
        if (field == null || !field.CType.IsCollection)
        {
            return null;
        }

        string refTag = field.CType.GetTag("ref");
        if (string.IsNullOrWhiteSpace(refTag))
        {
            refTag = field.CType.ElementType.GetTag("ref");
        }

        if (string.IsNullOrWhiteSpace(refTag))
        {
            return null;
        }

        return field.Assembly.GetCfgTable(refTag.Replace("?", ""));
    }

    /// <summary>
    /// 执行加载期数据校验。
    /// </summary>
    private static void ValidateLoadedData(GenerationContext generationContext, ConstDictTableData tableData)
    {
        foreach (var definition in tableData.Definitions)
        {
            ValidateLoadedData(generationContext, definition);
        }
    }

    /// <summary>
    /// 校验单条定义在已加载数据上的约束。
    /// </summary>
    private static void ValidateLoadedData(GenerationContext generationContext, ConstDictDefinition definition)
    {
        Dictionary<DType, Record> duplicateCheckMap = ShouldValidateDuplicates(definition)
            ? new Dictionary<DType, Record>()
            : null;

        foreach (var record in generationContext.GetTableExportDataList(definition.Table))
        {
            var keyValue = record.Data.GetField(definition.KeyField.Name);
            if (keyValue == null)
            {
                // nullable key 为 null 时跳过，不计入索引
                continue;
            }

            if (duplicateCheckMap == null)
            {
                continue;
            }

            if (duplicateCheckMap.TryGetValue(keyValue, out var previousRecord))
            {
                throw new Exception($"const dict '{GetDefinitionDisplayName(definition)}' duplicate key '{keyValue}'. current:{record.Source} previous:{previousRecord.Source}");
            }

            duplicateCheckMap.Add(keyValue, record);
        }
    }

    /// <summary>
    /// 判断当前定义是否需要在导表阶段校验重复键。
    /// </summary>
    private static bool ShouldValidateDuplicates(ConstDictDefinition definition)
    {
        return string.Equals(definition.Mode, ConstDictCustomProcessorUtil.ModeOne, StringComparison.Ordinal)
            && string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictError, StringComparison.Ordinal);
    }

    /// <summary>
    /// 获取定义的人类可读名称。
    /// </summary>
    private static string GetDefinitionDisplayName(ConstDictDefinition definition)
    {
        return $"{definition.Table.FullNameWithTopModule}.{definition.Name}";
    }

    /// <summary>
    /// 校验 partial 输出路径不会互相覆盖。
    /// </summary>
    private static void ValidateOutputPaths(ICodeTarget codeTarget, List<ConstDictTableData> tableDatas)
    {
        var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tableData in tableDatas)
        {
            string outputPath = BuildOutputPath(codeTarget, tableData);
            if (outputOwners.TryGetValue(outputPath, out var previousOwner))
            {
                throw new Exception($"const dict output '{outputPath}' of table '{tableData.Table.FullName}' conflicts with table '{previousOwner}'");
            }

            outputOwners.Add(outputPath, tableData.Table.FullName);
        }
    }

    /// <summary>
    /// 创建单张表的 partial 输出文件。
    /// </summary>
    private static OutputFile CreateCodeOutputFile(CustomProcessorContext context, ICodeTarget codeTarget, ConstDictTableData tableData)
    {
        return new OutputFile
        {
            File = BuildOutputPath(codeTarget, tableData),
            Content = BuildCodeContent(context, codeTarget, tableData),
            Encoding = codeTarget.FileEncoding,
        };
    }

    /// <summary>
    /// 构建输出文件相对路径。
    /// </summary>
    private static string BuildOutputPath(ICodeTarget codeTarget, ConstDictTableData tableData)
    {
        string defaultRelativePath = codeTarget.GetPathFromFullName(tableData.Table.FullName);
        string fileExtension = Path.GetExtension(defaultRelativePath);
        string fileName = $"{tableData.Table.Name}.ConstDict{fileExtension}";
        string outputDir = string.IsNullOrWhiteSpace(tableData.RelativeCodePath)
            ? NormalizeOutputDirectory(Path.GetDirectoryName(defaultRelativePath))
            : tableData.RelativeCodePath;

        return string.IsNullOrWhiteSpace(outputDir) ? fileName : $"{outputDir}/{fileName}";
    }

    /// <summary>
    /// 规范化默认输出目录。
    /// </summary>
    private static string NormalizeOutputDirectory(string outputDir)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return string.Empty;
        }

        return outputDir.Replace('\\', '/').Trim().Trim('/');
    }

    /// <summary>
    /// 构建 partial 代码内容。
    /// </summary>
    private static string BuildCodeContent(CustomProcessorContext context, ICodeTarget codeTarget, ConstDictTableData tableData)
    {
        string lineEnding = GetCodeLineEnding();
        var codeStyle = context.GenerationContext.GetCodeStyle(codeTarget.Name) ?? CodeFormatManager.Ins.NoneCodeStyle;
        var ctorDefinitions = tableData.Definitions
            .Where(ShouldBuildInCtor)
            .ToList();
        var resolveDefinitions = tableData.Definitions
            .Where(ShouldBuildInResolve)
            .ToList();
        string rowTypeName = tableData.Table.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);
        string namespaceName = tableData.Table.NamespaceWithTopModule;
        string indent = string.IsNullOrWhiteSpace(namespaceName) ? string.Empty : "    ";

        var sb = new StringBuilder();
        string header = codeTarget.FileHeader ?? string.Empty;
        if (!string.IsNullOrEmpty(header))
        {
            sb.Append(header.ReplaceLineEndings(lineEnding));
        }

        sb.Append("using Luban;").Append(lineEnding).Append(lineEnding);
        if (!string.IsNullOrWhiteSpace(namespaceName))
        {
            sb.Append("namespace ").Append(namespaceName).Append(lineEnding);
            sb.Append('{').Append(lineEnding);
        }

        sb.Append(indent).Append("public partial class ").Append(tableData.Table.Name).Append(lineEnding);
        sb.Append(indent).Append('{').Append(lineEnding);
        AppendBindingMembers(sb, indent, lineEnding, tableData);

        if (tableData.Definitions.Count > 0)
        {
            sb.Append(lineEnding).Append(lineEnding);
        }

        bool needLineBreak = false;
        if (ctorDefinitions.Count > 0)
        {
            AppendCtorMethods(sb, indent, lineEnding, ctorDefinitions, rowTypeName);
            needLineBreak = true;
        }

        if (resolveDefinitions.Count > 0)
        {
            if (needLineBreak)
            {
                sb.Append(lineEnding);
            }

            AppendResolveMethod(sb, indent, lineEnding, tableData, resolveDefinitions);
            needLineBreak = true;
        }

        if (tableData.Definitions.Count > 0)
        {
            if (needLineBreak)
            {
                sb.Append(lineEnding);
            }

            AppendAddMethods(sb, indent, lineEnding, codeStyle, rowTypeName, tableData);
        }

        sb.Append(lineEnding);
        sb.Append(indent).Append('}').Append(lineEnding);
        if (!string.IsNullOrWhiteSpace(namespaceName))
        {
            sb.Append('}').Append(lineEnding);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 获取 key 的 C# 类型名。
    /// </summary>
    private static string GetKeyTypeName(ConstDictDefinition definition)
    {
        return definition.KeyField.CType.Apply(DeclaringTypeNameVisitor.Ins);
    }

    /// <summary>
    /// 获取字典内部实际存储的 value 类型。
    /// </summary>
    private static string GetStoredValueTypeName(ConstDictDefinition definition)
    {
        return GetExposedValueTypeName(definition);
    }

    /// <summary>
    /// 获取对外暴露的 value 类型。
    /// </summary>
    private static string GetExposedValueTypeName(ConstDictDefinition definition)
    {
        if (definition.UseRowAsValue)
        {
            return definition.Table.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);
        }

        if (UsesFieldRefValue(definition))
        {
            return GetFieldRefTable(definition.ValueField)!.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);
        }

        if (UsesCollectionRefValue(definition))
        {
            return GetCollectionRefValueTypeName(definition.ValueField);
        }

        return definition.ValueField.CType.Apply(DeclaringTypeNameVisitor.Ins);
    }

    /// <summary>
    /// 获取集合 ref 字段最终暴露的集合类型。
    /// </summary>
    private static string GetCollectionRefValueTypeName(DefField field)
    {
        var refTable = GetCollectionRefTable(field)
            ?? throw new Exception($"field '{field?.Name}' is not a collection ref");
        string refValueTypeName = refTable.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);

        return field.CType switch
        {
            TArray => $"{refValueTypeName}[]",
            TList => $"System.Collections.Generic.List<{refValueTypeName}>",
            TSet => $"System.Collections.Generic.HashSet<{refValueTypeName}>",
            TMap map => $"System.Collections.Generic.Dictionary<{map.KeyType.Apply(DeclaringTypeNameVisitor.Ins)}, {refValueTypeName}>",
            _ => throw new Exception($"unsupported collection ref type '{field.CType}'"),
        };
    }

    /// <summary>
    /// 获取 Dictionary 的实际字段类型。
    /// </summary>
    private static string GetDictionaryImplementationType(ConstDictDefinition definition)
    {
        string keyTypeName = GetKeyTypeName(definition);
        string valueTypeName = GetStoredValueTypeName(definition);
        return IsOneMode(definition)
            ? $"System.Collections.Generic.Dictionary<{keyTypeName}, {valueTypeName}>"
            : $"System.Collections.Generic.Dictionary<{keyTypeName}, System.Collections.Generic.List<{valueTypeName}>>";
    }

    /// <summary>
    /// 获取对外暴露的只读类型。
    /// </summary>
    private static string GetDictionaryExposeType(ConstDictDefinition definition)
    {
        return GetDictionaryImplementationType(definition);
    }

    /// <summary>
    /// 获取行对象上的普通字段访问表达式。
    /// </summary>
    private static string GetRowMemberAccess(ICodeStyle codeStyle, string rowVarName, DefField field)
    {
        return $"{rowVarName}.{codeStyle.FormatProperty(field.Name)}";
    }

    /// <summary>
    /// 获取行对象上的 ref 字段访问表达式。
    /// </summary>
    private static string GetRowRefMemberAccess(ICodeStyle codeStyle, string rowVarName, DefField field)
    {
        return $"{rowVarName}.{codeStyle.FormatProperty(field.Name)}_Ref";
    }

    /// <summary>
    /// 获取字典内部写入时使用的 value 表达式。
    /// </summary>
    private static string GetStoredValueExpression(ICodeStyle codeStyle, ConstDictDefinition definition)
    {
        if (definition.UseRowAsValue)
        {
            return "row";
        }

        if (UsesProjectedValueView(definition))
        {
            return GetProjectedValueAccessExpression(codeStyle, "row", definition);
        }

        return GetRowMemberAccess(codeStyle, "row", definition.ValueField);
    }

    /// <summary>
    /// 获取投影视图对单行取值时使用的表达式。
    /// </summary>
    private static string GetProjectedValueAccessExpression(ICodeStyle codeStyle, string rowVarName, ConstDictDefinition definition)
    {
        return GetRowRefMemberAccess(codeStyle, rowVarName, definition.ValueField);
    }

    /// <summary>
    /// 输出字典字段和公开属性。
    /// </summary>
    private static void AppendBindingMembers(StringBuilder sb, string indent, string lineEnding, ConstDictTableData tableData)
    {
        for (int i = 0; i < tableData.Definitions.Count; i++)
        {
            var definition = tableData.Definitions[i];
            string dictionaryType = GetDictionaryImplementationType(definition);
            sb.Append(indent).Append("    private ").Append(dictionaryType).Append(' ').Append(definition.DictionaryFieldName)
                .Append(" = new ").Append(dictionaryType).Append("();").Append(lineEnding);
            sb.Append(indent).Append("    public ").Append(GetDictionaryExposeType(definition)).Append(' ').Append(definition.Name)
                .Append(" => ").Append(definition.DictionaryFieldName).Append(';').Append(lineEnding);

            if (i < tableData.Definitions.Count - 1)
            {
                sb.Append(lineEnding);
            }
        }
    }

    /// <summary>
    /// 输出 ctor 阶段的初始化与逐行插入方法。
    /// </summary>
    private static void AppendCtorMethods(StringBuilder sb, string indent, string lineEnding, List<ConstDictDefinition> definitions, string rowTypeName)
    {
        sb.Append(indent).Append("    private void __CustomProcessor_InitConstDicts(int capacity)").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        foreach (var definition in definitions)
        {
            sb.Append(indent).Append("        ").Append(definition.DictionaryFieldName).Append(" = new ")
                .Append(GetDictionaryImplementationType(definition)).Append("(capacity);").Append(lineEnding);
        }
        sb.Append(indent).Append("    }").Append(lineEnding).Append(lineEnding);

        sb.Append(indent).Append("    private void __CustomProcessor_OnConstDictValueLoaded(").Append(rowTypeName).Append(" row)").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        foreach (var definition in definitions)
        {
            sb.Append(indent).Append("        ").Append(definition.AddMethodName).Append("(row);").Append(lineEnding);
        }
        sb.Append(indent).Append("    }").Append(lineEnding);
    }

    /// <summary>
    /// 输出 ResolveRef 阶段的重建方法。
    /// </summary>
    private static void AppendResolveMethod(StringBuilder sb, string indent, string lineEnding, ConstDictTableData tableData, List<ConstDictDefinition> definitions)
    {
        string capacityExpression = tableData.Table.IsSingletonTable ? "1" : "_dataList.Count";

        sb.Append(indent).Append("    private void __CustomProcessor_OnConstDictResolveRefFinished()").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        foreach (var definition in definitions)
        {
            sb.Append(indent).Append("        ").Append(definition.DictionaryFieldName).Append(" = new ")
                .Append(GetDictionaryImplementationType(definition)).Append('(').Append(capacityExpression).Append(");").Append(lineEnding);
        }

        if (tableData.Table.IsSingletonTable)
        {
            foreach (var definition in definitions)
            {
                sb.Append(indent).Append("        ").Append(definition.AddMethodName).Append("(_data);").Append(lineEnding);
            }
        }
        else
        {
            sb.Append(indent).Append("        foreach (var row in _dataList)").Append(lineEnding);
            sb.Append(indent).Append("        {").Append(lineEnding);
            foreach (var definition in definitions)
            {
                sb.Append(indent).Append("            ").Append(definition.AddMethodName).Append("(row);").Append(lineEnding);
            }
            sb.Append(indent).Append("        }").Append(lineEnding);
        }

        sb.Append(indent).Append("    }").Append(lineEnding);
    }

    /// <summary>
    /// 输出每条定义对应的插入方法。
    /// </summary>
    private static void AppendAddMethods(StringBuilder sb, string indent, string lineEnding, ICodeStyle codeStyle, string rowTypeName, ConstDictTableData tableData)
    {
        for (int i = 0; i < tableData.Definitions.Count; i++)
        {
            var definition = tableData.Definitions[i];
            sb.Append(indent).Append("    private void ").Append(definition.AddMethodName).Append('(').Append(rowTypeName).Append(" row)").Append(lineEnding);
            sb.Append(indent).Append("    {").Append(lineEnding);
            sb.Append(indent).Append("        ").Append(GetKeyTypeName(definition)).Append(" key = ")
                .Append(GetRowMemberAccess(codeStyle, "row", definition.KeyField)).Append(';').Append(lineEnding);

            // nullable key：为 null 时跳过本行
            if (definition.KeyField.CType.IsNullable)
            {
                sb.Append(indent).Append("        if (key == null) return;").Append(lineEnding);
            }

            sb.Append(indent).Append("        ").Append(GetStoredValueTypeName(definition)).Append(" value = ")
                .Append(GetStoredValueExpression(codeStyle, definition))
                .Append(';').Append(lineEnding);

            if (IsOneMode(definition))
            {
                AppendOneModeAddBody(sb, indent, lineEnding, definition);
            }
            else
            {
                AppendListModeAddBody(sb, indent, lineEnding, definition);
            }

            sb.Append(indent).Append("    }").Append(lineEnding);
            if (i < tableData.Definitions.Count - 1)
            {
                sb.Append(lineEnding);
            }
        }
    }

    /// <summary>
    /// 输出 one 模式的插入逻辑。
    /// </summary>
    private static void AppendOneModeAddBody(StringBuilder sb, string indent, string lineEnding, ConstDictDefinition definition)
    {
        if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictLast, StringComparison.Ordinal))
        {
            sb.Append(indent).Append("        ").Append(definition.DictionaryFieldName).Append("[key] = value;").Append(lineEnding);
            return;
        }

        sb.Append(indent).Append("        if (").Append(definition.DictionaryFieldName).Append(".ContainsKey(key))").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);

        if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictError, StringComparison.Ordinal))
        {
            sb.Append(indent).Append("            throw new SerializationException($\"const dict '").Append(GetDefinitionDisplayName(definition))
                .Append("' duplicate key '{key}'\");").Append(lineEnding);
        }
        else if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictFirst, StringComparison.Ordinal))
        {
            sb.Append(indent).Append("            return;").Append(lineEnding);
        }

        sb.Append(indent).Append("        }").Append(lineEnding);
        sb.Append(indent).Append("        ").Append(definition.DictionaryFieldName).Append(".Add(key, value);").Append(lineEnding);
    }

    /// <summary>
    /// 输出 list 模式的插入逻辑。
    /// </summary>
    private static void AppendListModeAddBody(StringBuilder sb, string indent, string lineEnding, ConstDictDefinition definition)
    {
        sb.Append(indent).Append("        if (!").Append(definition.DictionaryFieldName).Append(".TryGetValue(key, out var values))").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            values = new System.Collections.Generic.List<").Append(GetStoredValueTypeName(definition)).Append(">();").Append(lineEnding);
        sb.Append(indent).Append("            ").Append(definition.DictionaryFieldName).Append(".Add(key, values);").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding);
        sb.Append(indent).Append("        values.Add(value);").Append(lineEnding);
    }

    /// <summary>
    /// 输出引用值需要的投影视图辅助代码。
    /// </summary>
    private static void AppendProjectedValueHelpers(StringBuilder sb, string indent, string lineEnding, ICodeStyle codeStyle, string ownerTypeName, string rowTypeName, List<ConstDictDefinition> definitions)
    {
        for (int i = 0; i < definitions.Count; i++)
        {
            var definition = definitions[i];
            AppendProjectedValueAccessorMethod(sb, indent, lineEnding, codeStyle, rowTypeName, definition);
            sb.Append(lineEnding).Append(lineEnding);

            if (IsOneMode(definition))
            {
                AppendProjectedOneViewType(sb, indent, lineEnding, ownerTypeName, definition);
            }
            else
            {
                AppendProjectedListProjectMethod(sb, indent, lineEnding, ownerTypeName, rowTypeName, definition);
                sb.Append(lineEnding).Append(lineEnding);
                AppendProjectedListViewType(sb, indent, lineEnding, ownerTypeName, definition);
            }

            if (i < definitions.Count - 1)
            {
                sb.Append(lineEnding).Append(lineEnding);
            }
        }
    }

    /// <summary>
    /// 输出单行投影取值方法。
    /// </summary>
    private static void AppendProjectedValueAccessorMethod(StringBuilder sb, string indent, string lineEnding, ICodeStyle codeStyle, string rowTypeName, ConstDictDefinition definition)
    {
        sb.Append(indent).Append("    private static ").Append(GetExposedValueTypeName(definition)).Append(' ').Append(definition.ValueAccessorMethodName)
            .Append('(').Append(rowTypeName).Append(" row) => ")
            .Append(GetProjectedValueAccessExpression(codeStyle, "row", definition)).Append(';').Append(lineEnding);
    }

    /// <summary>
    /// 输出 list 模式的批量投影方法。
    /// </summary>
    private static void AppendProjectedListProjectMethod(StringBuilder sb, string indent, string lineEnding, string ownerTypeName, string rowTypeName, ConstDictDefinition definition)
    {
        string exposedValueTypeName = GetExposedValueTypeName(definition);
        sb.Append(indent).Append("    private static System.Collections.Generic.List<").Append(exposedValueTypeName).Append("> ")
            .Append(definition.ProjectListMethodName).Append("(System.Collections.Generic.List<").Append(rowTypeName).Append("> rows)").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        sb.Append(indent).Append("        var values = new System.Collections.Generic.List<").Append(exposedValueTypeName).Append(">(rows.Count);").Append(lineEnding);
        sb.Append(indent).Append("        foreach (var row in rows)").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            values.Add(").Append(ownerTypeName).Append('.').Append(definition.ValueAccessorMethodName).Append("(row));").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding);
        sb.Append(indent).Append("        return values;").Append(lineEnding);
        sb.Append(indent).Append("    }").Append(lineEnding);
    }

    /// <summary>
    /// 输出 one 模式的投影视图类型。
    /// </summary>
    private static void AppendProjectedOneViewType(StringBuilder sb, string indent, string lineEnding, string ownerTypeName, ConstDictDefinition definition)
    {
        string keyTypeName = GetKeyTypeName(definition);
        string exposedValueTypeName = GetExposedValueTypeName(definition);
        string dictionaryFieldName = definition.DictionaryFieldName;

        sb.Append(indent).Append("    private sealed class ").Append(definition.ViewTypeName).Append(" : System.Collections.Generic.IReadOnlyDictionary<")
            .Append(keyTypeName).Append(", ").Append(exposedValueTypeName).Append('>').Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        sb.Append(indent).Append("        private readonly ").Append(ownerTypeName).Append(" _owner;").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public ").Append(definition.ViewTypeName).Append('(').Append(ownerTypeName).Append(" owner)").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            _owner = owner;").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public int Count => _owner.").Append(dictionaryFieldName).Append(".Count;").Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerable<").Append(keyTypeName).Append("> Keys => _owner.").Append(dictionaryFieldName).Append(".Keys;").Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerable<").Append(exposedValueTypeName).Append("> Values").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            get").Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                foreach (var row in _owner.").Append(dictionaryFieldName).Append(".Values)").Append(lineEnding);
        sb.Append(indent).Append("                {").Append(lineEnding);
        sb.Append(indent).Append("                    yield return ").Append(ownerTypeName).Append('.').Append(definition.ValueAccessorMethodName).Append("(row);").Append(lineEnding);
        sb.Append(indent).Append("                }").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public ").Append(exposedValueTypeName).Append(" this[").Append(keyTypeName).Append(" key] => ")
            .Append(ownerTypeName).Append('.').Append(definition.ValueAccessorMethodName).Append("(_owner.").Append(dictionaryFieldName).Append("[key]);").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public bool ContainsKey(").Append(keyTypeName).Append(" key) => _owner.").Append(dictionaryFieldName).Append(".ContainsKey(key);").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public bool TryGetValue(").Append(keyTypeName).Append(" key, out ").Append(exposedValueTypeName).Append(" value)").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            if (_owner.").Append(dictionaryFieldName).Append(".TryGetValue(key, out var row))").Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                value = ").Append(ownerTypeName).Append('.').Append(definition.ValueAccessorMethodName).Append("(row);").Append(lineEnding);
        sb.Append(indent).Append("                return true;").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("            value = default;").Append(lineEnding);
        sb.Append(indent).Append("            return false;").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<").Append(keyTypeName).Append(", ").Append(exposedValueTypeName).Append(">> GetEnumerator()").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            foreach (var pair in _owner.").Append(dictionaryFieldName).Append(')').Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                yield return new System.Collections.Generic.KeyValuePair<").Append(keyTypeName).Append(", ").Append(exposedValueTypeName).Append(">(pair.Key, ")
            .Append(ownerTypeName).Append('.').Append(definition.ValueAccessorMethodName).Append("(pair.Value));").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();").Append(lineEnding);
        sb.Append(indent).Append("    }").Append(lineEnding);
    }

    /// <summary>
    /// 输出 list 模式的投影视图类型。
    /// </summary>
    private static void AppendProjectedListViewType(StringBuilder sb, string indent, string lineEnding, string ownerTypeName, ConstDictDefinition definition)
    {
        string keyTypeName = GetKeyTypeName(definition);
        string exposedValueTypeName = GetExposedValueTypeName(definition);
        string dictionaryFieldName = definition.DictionaryFieldName;

        sb.Append(indent).Append("    private sealed class ").Append(definition.ViewTypeName).Append(" : System.Collections.Generic.IReadOnlyDictionary<")
            .Append(keyTypeName).Append(", System.Collections.Generic.List<").Append(exposedValueTypeName).Append(">>").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        sb.Append(indent).Append("        private readonly ").Append(ownerTypeName).Append(" _owner;").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public ").Append(definition.ViewTypeName).Append('(').Append(ownerTypeName).Append(" owner)").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            _owner = owner;").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public int Count => _owner.").Append(dictionaryFieldName).Append(".Count;").Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerable<").Append(keyTypeName).Append("> Keys => _owner.").Append(dictionaryFieldName).Append(".Keys;").Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerable<System.Collections.Generic.List<").Append(exposedValueTypeName).Append(">> Values").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            get").Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                foreach (var rows in _owner.").Append(dictionaryFieldName).Append(".Values)").Append(lineEnding);
        sb.Append(indent).Append("                {").Append(lineEnding);
        sb.Append(indent).Append("                    yield return ").Append(ownerTypeName).Append('.').Append(definition.ProjectListMethodName).Append("(rows);").Append(lineEnding);
        sb.Append(indent).Append("                }").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.List<").Append(exposedValueTypeName).Append("> this[").Append(keyTypeName).Append(" key] => ")
            .Append(ownerTypeName).Append('.').Append(definition.ProjectListMethodName).Append("(_owner.").Append(dictionaryFieldName).Append("[key]);").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public bool ContainsKey(").Append(keyTypeName).Append(" key) => _owner.").Append(dictionaryFieldName).Append(".ContainsKey(key);").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public bool TryGetValue(").Append(keyTypeName).Append(" key, out System.Collections.Generic.List<").Append(exposedValueTypeName).Append("> value)").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            if (_owner.").Append(dictionaryFieldName).Append(".TryGetValue(key, out var rows))").Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                value = ").Append(ownerTypeName).Append('.').Append(definition.ProjectListMethodName).Append("(rows);").Append(lineEnding);
        sb.Append(indent).Append("                return true;").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("            value = null;").Append(lineEnding);
        sb.Append(indent).Append("            return false;").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        public System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<").Append(keyTypeName).Append(", System.Collections.Generic.List<").Append(exposedValueTypeName).Append(">>> GetEnumerator()").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            foreach (var pair in _owner.").Append(dictionaryFieldName).Append(')').Append(lineEnding);
        sb.Append(indent).Append("            {").Append(lineEnding);
        sb.Append(indent).Append("                yield return new System.Collections.Generic.KeyValuePair<").Append(keyTypeName).Append(", System.Collections.Generic.List<").Append(exposedValueTypeName).Append(">>(pair.Key, ")
            .Append(ownerTypeName).Append('.').Append(definition.ProjectListMethodName).Append("(pair.Value));").Append(lineEnding);
        sb.Append(indent).Append("            }").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding).Append(lineEnding);
        sb.Append(indent).Append("        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();").Append(lineEnding);
        sb.Append(indent).Append("    }").Append(lineEnding);
    }

    /// <summary>
    /// 获取代码输出使用的换行风格。
    /// </summary>
    private static string GetCodeLineEnding()
    {
        string endings = EnvManager.Current.GetOptionOrDefault("code", BuiltinOptionNames.LineEnding, true, string.Empty).ToLowerInvariant();
        return StringUtil.GetLineEnding(endings);
    }
}
