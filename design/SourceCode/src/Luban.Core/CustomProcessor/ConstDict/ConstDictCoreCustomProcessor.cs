using Luban.Datas;
using Luban.Defs;
using Luban.Types;

namespace Luban.CustomProcessor;

/// <summary>
/// 语言无关的 ConstDict 核心处理器：负责表级声明收集、结构校验与加载期重复键校验。
/// 各目标语言代码/数据生成由对应的语言处理器（Priority = 100）消费上下文产物完成。
/// </summary>
[CustomProcessorAttribute("const-dict-core", Priority = 200)]
public sealed class ConstDictCoreCustomProcessor : CustomProcessorBase
{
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

    /// <summary>
    /// 收集全部表上的 ConstDict 声明并完成语言无关结构校验。
    /// </summary>
    public override void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
        var definitions = CollectDefinitions(defAssembly);
        // 预先校验同表多条声明的路径一致性，确保结构错误在早期暴露
        ConstDictCustomProcessorUtil.BuildTableDatas(definitions);
        context.SetState(ConstDictCustomProcessorUtil.DefinitionsStateKey, definitions);
    }

    /// <summary>
    /// 在全部表数据加载完成后执行语言无关的重复键约束校验。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        foreach (var tableData in ConstDictCustomProcessorUtil.GetExportTableDatas(context, generationContext))
        {
            foreach (var definition in tableData.Definitions)
            {
                ValidateLoadedData(generationContext, definition);
            }
        }
    }

    /// <summary>
    /// 扫描全部导出表上的 ConstDict 声明。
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
    /// 解析并校验单条 ConstDict 声明。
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

        ValidateBasicMemberName(table, name);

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

    private static Dictionary<string, string> NormalizeOptions(Dictionary<string, string> options)
    {
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in options)
        {
            normalized.Add(entry.Key.Trim(), entry.Value?.Trim() ?? string.Empty);
        }

        return normalized;
    }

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

    private static string GetRequiredOption(DefTable table, string tagName, Dictionary<string, string> options, string optionName)
    {
        if (!options.TryGetValue(optionName, out string value) || string.IsNullOrWhiteSpace(value))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' missing required option '#{optionName}=...'");
        }

        return value.Trim();
    }

    private static string GetOptionalOption(Dictionary<string, string> options, string optionName, string defaultValue)
    {
        if (options.TryGetValue(optionName, out string value))
        {
            return value?.Trim() ?? string.Empty;
        }

        return defaultValue;
    }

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

    private static DefField GetRequiredField(DefTable table, string fieldName, string tagName, string optionName)
    {
        var field = table.ValueTType.DefBean.GetField(fieldName);
        if (field == null)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' option '#{optionName}' field '{fieldName}' not found");
        }

        if (ConstFieldCustomProcessorUtil.IsConstField(field))
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' option '#{optionName}' field '{fieldName}' can't reference a ConstField");
        }

        if (!field.RuntimeExport)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' option '#{optionName}' field '{fieldName}' is not exported");
        }

        return field;
    }

    private static void ValidateKeyField(DefTable table, DefField keyField, string tagName)
    {
        if (keyField.CType is TDateTime or TBean or TArray or TList or TSet or TMap)
        {
            throw new Exception($"table '{table.FullName}' tag '{tagName}' key field '{keyField.Name}' has unsupported type '{keyField.Type}'");
        }
    }

    private static void ValidateBasicMemberName(DefTable table, string name)
    {
        if (!ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(name))
        {
            throw new Exception($"table '{table.FullName}' const dict member has invalid identifier '{name}'");
        }

        if (string.Equals(name, table.Name, StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' const dict member '{name}' can't be the same as table name");
        }

        if (name.StartsWith("__CustomProcessor", StringComparison.Ordinal))
        {
            throw new Exception($"table '{table.FullName}' const dict member '{name}' can't use reserved prefix '__CustomProcessor'");
        }
    }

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
    /// 校验单条定义在已加载数据上的重复键约束。
    /// </summary>
    private static void ValidateLoadedData(GenerationContext generationContext, ConstDictDefinition definition)
    {
        if (!definition.ShouldValidateDuplicates)
        {
            return;
        }

        var duplicateCheckMap = new Dictionary<DType, Record>();
        foreach (var record in generationContext.GetTableExportDataList(definition.Table))
        {
            var keyValue = record.Data.GetField(definition.KeyField.Name);
            if (keyValue == null)
            {
                // nullable key 为 null 时跳过，不计入索引
                continue;
            }

            if (duplicateCheckMap.TryGetValue(keyValue, out var previousRecord))
            {
                throw new Exception($"const dict '{definition.DisplayName}' duplicate key '{keyValue}'. current:{record.Source} previous:{previousRecord.Source}");
            }

            duplicateCheckMap.Add(keyValue, record);
        }
    }
}
