using Luban.CodeFormat;
using Luban.CodeTarget;
using Luban.CSharp.CustomProcessor;
using Luban.CSharp.TypeVisitors;
using Luban.Defs;
using Luban.Types;
using System.Text;

namespace Luban.CustomProcessor;

/// <summary>
/// C#（cs-bin）目标的 ConstDict 代码生成处理器：消费核心层收集的 ConstDict 定义，
/// 挂接表模板插槽并生成独立 partial 文件（CfgXxx.ConstDict.cs）。
/// </summary>
[CustomProcessorAttribute("cs-const-dict", Priority = 100)]
public sealed class CSharpConstDictCustomProcessor : CustomProcessorBase
{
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
    /// 校验 C# 成员名约束，并向 cs-bin 表模板注入构建与重建调用点。
    /// </summary>
    public override void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (!context.HasCodeTarget(CSharpCustomProcessorUtil.TargetCsBin))
        {
            return;
        }

        foreach (var tableData in ConstDictCustomProcessorUtil.GetExportTableDatas(context, generationContext))
        {
            ValidateTableDefinitions(tableData);
            AddTemplateInjectionLines(context, tableData);
        }
    }

    /// <summary>
    /// 追加 C# partial 文件输出。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, CSharpCustomProcessorUtil.TargetCsBin, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var tableDatas = ConstDictCustomProcessorUtil.GetExportTableDatas(context, context.GenerationContext);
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
    /// 校验 C# 关键字及内置表成员名冲突。
    /// </summary>
    private static void ValidateTableDefinitions(ConstDictTableData tableData)
    {
        foreach (var definition in tableData.Definitions)
        {
            CSharpCustomProcessorUtil.ValidateIdentifier(definition.Name, $"table '{definition.Table.FullName}' const dict member");
            if (s_reservedMemberNames.Contains(definition.Name))
            {
                throw new Exception($"table '{definition.Table.FullName}' const dict member '{definition.Name}' conflicts with built-in table member");
            }
        }
    }

    /// <summary>
    /// 注入 cs-bin 模板调用点。
    /// </summary>
    private static void AddTemplateInjectionLines(CustomProcessorContext context, ConstDictTableData tableData)
    {
        bool hasCtor = tableData.Definitions.Any(d => d.ShouldBuildInCtor);
        if (hasCtor)
        {
            context.AddTableCodeInjectionLine(
                CSharpCustomProcessorUtil.TargetCsBin,
                tableData.Table.FullName,
                CustomProcessorCodeInjectionSlotNames.TableConstructorInit,
                "__CustomProcessor_InitConstDicts(n);");
            string rowVarName = tableData.Table.IsSingletonTable ? "_data" : "_v";
            context.AddTableCodeInjectionLine(
                CSharpCustomProcessorUtil.TargetCsBin,
                tableData.Table.FullName,
                CustomProcessorCodeInjectionSlotNames.TableAfterValueLoaded,
                $"__CustomProcessor_OnConstDictValueLoaded({rowVarName});");
        }

        bool hasResolve = tableData.Definitions.Any(d => d.ShouldBuildInResolve);
        if (hasResolve)
        {
            context.AddTableCodeInjectionLine(
                CSharpCustomProcessorUtil.TargetCsBin,
                tableData.Table.FullName,
                CustomProcessorCodeInjectionSlotNames.TableResolveRefFinish,
                "__CustomProcessor_OnConstDictResolveRefFinished();");
        }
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

    private static OutputFile CreateCodeOutputFile(CustomProcessorContext context, ICodeTarget codeTarget, ConstDictTableData tableData)
    {
        return new OutputFile
        {
            File = BuildOutputPath(codeTarget, tableData),
            Content = BuildCodeContent(context, codeTarget, tableData),
            Encoding = codeTarget.FileEncoding,
        };
    }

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

    private static string NormalizeOutputDirectory(string outputDir)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return string.Empty;
        }

        return outputDir.Replace('\\', '/').Trim().Trim('/');
    }

    private static string BuildCodeContent(CustomProcessorContext context, ICodeTarget codeTarget, ConstDictTableData tableData)
    {
        string lineEnding = CSharpCustomProcessorUtil.GetCodeLineEnding();
        var codeStyle = context.GenerationContext.GetCodeStyle(codeTarget.Name) ?? CodeFormatManager.Ins.NoneCodeStyle;
        var ctorDefinitions = tableData.Definitions.Where(d => d.ShouldBuildInCtor).ToList();
        var resolveDefinitions = tableData.Definitions.Where(d => d.ShouldBuildInResolve).ToList();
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

    private static string GetKeyTypeName(ConstDictDefinition definition)
    {
        return definition.KeyField.CType.Apply(DeclaringTypeNameVisitor.Ins);
    }

    private static string GetStoredValueTypeName(ConstDictDefinition definition)
    {
        return GetExposedValueTypeName(definition);
    }

    private static string GetExposedValueTypeName(ConstDictDefinition definition)
    {
        if (definition.UseRowAsValue)
        {
            return definition.Table.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);
        }

        if (definition.UsesFieldRefValue)
        {
            return definition.GetFieldRefTable()!.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);
        }

        if (definition.UsesCollectionRefValue)
        {
            return GetCollectionRefValueTypeName(definition);
        }

        return definition.ValueField.CType.Apply(DeclaringTypeNameVisitor.Ins);
    }

    private static string GetCollectionRefValueTypeName(ConstDictDefinition definition)
    {
        var refTable = definition.GetCollectionRefTable()
            ?? throw new Exception($"field '{definition.ValueField?.Name}' is not a collection ref");
        string refValueTypeName = refTable.ValueTType.Apply(DeclaringTypeNameVisitor.Ins);

        return definition.ValueField.CType switch
        {
            TArray => $"{refValueTypeName}[]",
            TList => $"System.Collections.Generic.List<{refValueTypeName}>",
            TSet => $"System.Collections.Generic.HashSet<{refValueTypeName}>",
            TMap map => $"System.Collections.Generic.Dictionary<{map.KeyType.Apply(DeclaringTypeNameVisitor.Ins)}, {refValueTypeName}>",
            _ => throw new Exception($"unsupported collection ref type '{definition.ValueField.CType}'"),
        };
    }

    private static string GetDictionaryImplementationType(ConstDictDefinition definition)
    {
        string keyTypeName = GetKeyTypeName(definition);
        string valueTypeName = GetStoredValueTypeName(definition);
        return definition.IsOneMode
            ? $"System.Collections.Generic.Dictionary<{keyTypeName}, {valueTypeName}>"
            : $"System.Collections.Generic.Dictionary<{keyTypeName}, System.Collections.Generic.List<{valueTypeName}>>";
    }

    private static string GetRowMemberAccess(ICodeStyle codeStyle, string rowVarName, DefField field)
    {
        return $"{rowVarName}.{codeStyle.FormatProperty(field.Name)}";
    }

    private static string GetRowRefMemberAccess(ICodeStyle codeStyle, string rowVarName, DefField field)
    {
        return $"{rowVarName}.{codeStyle.FormatProperty(field.Name)}_Ref";
    }

    private static string GetStoredValueExpression(ICodeStyle codeStyle, ConstDictDefinition definition)
    {
        if (definition.UseRowAsValue)
        {
            return "row";
        }

        if (definition.UsesProjectedValueView)
        {
            return GetRowRefMemberAccess(codeStyle, "row", definition.ValueField);
        }

        return GetRowMemberAccess(codeStyle, "row", definition.ValueField);
    }

    private static void AppendBindingMembers(StringBuilder sb, string indent, string lineEnding, ConstDictTableData tableData)
    {
        for (int i = 0; i < tableData.Definitions.Count; i++)
        {
            var definition = tableData.Definitions[i];
            string dictionaryType = GetDictionaryImplementationType(definition);
            sb.Append(indent).Append("    private ").Append(dictionaryType).Append(' ').Append(definition.DictionaryFieldName)
                .Append(" = new ").Append(dictionaryType).Append("();").Append(lineEnding);
            sb.Append(indent).Append("    public ").Append(dictionaryType).Append(' ').Append(definition.Name)
                .Append(" => ").Append(definition.DictionaryFieldName).Append(';').Append(lineEnding);

            if (i < tableData.Definitions.Count - 1)
            {
                sb.Append(lineEnding);
            }
        }
    }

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

            if (definition.IsOneMode)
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
            sb.Append(indent).Append("            throw new SerializationException($\"const dict '").Append(definition.DisplayName)
                .Append("' duplicate key '{key}'\");").Append(lineEnding);
        }
        else if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictFirst, StringComparison.Ordinal))
        {
            sb.Append(indent).Append("            return;").Append(lineEnding);
        }

        sb.Append(indent).Append("        }").Append(lineEnding);
        sb.Append(indent).Append("        ").Append(definition.DictionaryFieldName).Append(".Add(key, value);").Append(lineEnding);
    }

    private static void AppendListModeAddBody(StringBuilder sb, string indent, string lineEnding, ConstDictDefinition definition)
    {
        sb.Append(indent).Append("        if (!").Append(definition.DictionaryFieldName).Append(".TryGetValue(key, out var values))").Append(lineEnding);
        sb.Append(indent).Append("        {").Append(lineEnding);
        sb.Append(indent).Append("            values = new System.Collections.Generic.List<").Append(GetStoredValueTypeName(definition)).Append(">();").Append(lineEnding);
        sb.Append(indent).Append("            ").Append(definition.DictionaryFieldName).Append(".Add(key, values);").Append(lineEnding);
        sb.Append(indent).Append("        }").Append(lineEnding);
        sb.Append(indent).Append("        values.Add(value);").Append(lineEnding);
    }
}
