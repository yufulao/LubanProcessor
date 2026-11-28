using Luban.CodeFormat;
using Luban.Cpp.CustomProcessor;
using Luban.Cpp.TypeVisitors;
using Luban.Defs;

namespace Luban.CustomProcessor;

/// <summary>
/// C++（cpp-sharedptr-bin）目标的 ConstDict 代码生成处理器：消费核心层收集的 ConstDict 定义，
/// 通过表模板插槽在表类内部生成零额外依赖的索引字典成员与加载钩子。
/// </summary>
[CustomProcessorAttribute("cpp-const-dict", Priority = 100)]
public sealed class CppConstDictCustomProcessor : CustomProcessorBase
{
    private static readonly HashSet<string> s_reservedMemberNames = new(StringComparer.Ordinal)
    {
        "getDataMap",
        "getDataList",
        "getRaw",
        "get",
        "data",
        "load",
    };

    /// <summary>
    /// 校验 C++ 成员名约束，并向 cpp-sharedptr-bin 表模板注入索引成员及加载钩子。
    /// </summary>
    public override void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (!context.HasCodeTarget(CppCustomProcessorUtil.TargetCppSharedptrBin))
        {
            return;
        }

        foreach (var tableData in ConstDictCustomProcessorUtil.GetExportTableDatas(context, generationContext))
        {
            ValidateTableDefinitions(tableData);
            AddTemplateInjectionLines(context, tableData);
        }
    }

    private static void ValidateTableDefinitions(ConstDictTableData tableData)
    {
        foreach (var definition in tableData.Definitions)
        {
            CppCustomProcessorUtil.ValidateIdentifier(definition.Name, $"table '{definition.Table.FullName}' const dict member");
            if (s_reservedMemberNames.Contains(definition.Name) || s_reservedMemberNames.Contains($"get{definition.Name}"))
            {
                throw new Exception($"table '{definition.Table.FullName}' const dict member '{definition.Name}' conflicts with built-in C++ table member");
            }
        }
    }

    private static void AddTemplateInjectionLines(CustomProcessorContext context, ConstDictTableData tableData)
    {
        var ctorDefinitions = tableData.Definitions
            .Where(d => d.ShouldBuildInCtor)
            .ToList();
        if (ctorDefinitions.Count == 0)
        {
            return;
        }

        foreach (string line in BuildMemberLines(context, tableData, ctorDefinitions))
        {
            context.AddTableCodeInjectionLine(
                CppCustomProcessorUtil.TargetCppSharedptrBin,
                tableData.Table.FullName,
                CustomProcessorCodeInjectionSlotNames.TableMembers,
                line);
        }

        context.AddTableCodeInjectionLine(
            CppCustomProcessorUtil.TargetCppSharedptrBin,
            tableData.Table.FullName,
            CustomProcessorCodeInjectionSlotNames.TableConstructorInit,
            "__CustomProcessor_InitConstDicts(n);");

        string rowVarName = tableData.Table.IsSingletonTable ? "_data" : "_v";
        context.AddTableCodeInjectionLine(
            CppCustomProcessorUtil.TargetCppSharedptrBin,
            tableData.Table.FullName,
            CustomProcessorCodeInjectionSlotNames.TableAfterValueLoaded,
            $"__CustomProcessor_OnConstDictValueLoaded({rowVarName});");
    }

    private static List<string> BuildMemberLines(CustomProcessorContext context, ConstDictTableData tableData, List<ConstDictDefinition> definitions)
    {
        var result = new List<string>();
        var codeStyle = context.GenerationContext.GetCodeStyle(CppCustomProcessorUtil.TargetCppSharedptrBin) ?? CodeFormatManager.Ins.CppDefaultCodeStyle;
        string rowTypeName = tableData.Table.ValueTType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
        string rowParameterTypeName = $"const {rowTypeName}&";

        foreach (var definition in definitions)
        {
            string dictionaryTypeName = GetDictionaryImplementationType(definition);
            result.Add($"{dictionaryTypeName} {definition.DictionaryFieldName};");
            result.Add("public:");
            result.Add($"const {dictionaryTypeName}& get{definition.Name}() const {{ return {definition.DictionaryFieldName}; }}");
            result.Add("private:");
        }

        result.Add("void __CustomProcessor_InitConstDicts(::luban::int32 capacity)");
        result.Add("{");
        result.Add("    size_t dict_capacity = static_cast<size_t>(capacity);");
        foreach (var definition in definitions)
        {
            result.Add($"    {definition.DictionaryFieldName}.reserve(dict_capacity);");
        }
        result.Add("}");

        result.Add($"void __CustomProcessor_OnConstDictValueLoaded({rowParameterTypeName} row)");
        result.Add("{");
        foreach (var definition in definitions)
        {
            result.Add($"    {definition.AddMethodName}(row);");
        }
        result.Add("}");

        foreach (var definition in definitions)
        {
            AppendAddMethodLines(result, codeStyle, rowParameterTypeName, definition);
        }

        return result;
    }

    private static void AppendAddMethodLines(List<string> result, ICodeStyle codeStyle, string rowParameterTypeName, ConstDictDefinition definition)
    {
        string keyTypeName = definition.KeyField.CType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
        string valueTypeName = GetStoredValueTypeName(definition);
        string keyExpression = GetRowMemberAccess(codeStyle, "row", definition.KeyField);
        string valueExpression = GetStoredValueExpression(codeStyle, definition);

        result.Add($"void {definition.AddMethodName}({rowParameterTypeName} row)");
        result.Add("{");
        result.Add($"    {keyTypeName} key = {keyExpression};");
        if (definition.KeyField.CType.IsNullable)
        {
            result.Add("    if (key == nullptr) return;");
        }
        result.Add($"    {valueTypeName} value = {valueExpression};");

        if (definition.IsOneMode)
        {
            AppendOneModeAddBody(result, definition);
        }
        else
        {
            AppendListModeAddBody(result, definition, valueTypeName);
        }

        result.Add("}");
    }

    private static void AppendOneModeAddBody(List<string> result, ConstDictDefinition definition)
    {
        if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictLast, StringComparison.Ordinal))
        {
            result.Add($"    {definition.DictionaryFieldName}[key] = value;");
            return;
        }

        result.Add($"    auto it = {definition.DictionaryFieldName}.find(key);");
        result.Add($"    if (it != {definition.DictionaryFieldName}.end()) return;");
        result.Add($"    {definition.DictionaryFieldName}.emplace(key, value);");
    }

    private static void AppendListModeAddBody(List<string> result, ConstDictDefinition definition, string valueTypeName)
    {
        result.Add($"    auto it = {definition.DictionaryFieldName}.find(key);");
        result.Add($"    if (it == {definition.DictionaryFieldName}.end())");
        result.Add("    {");
        result.Add($"        auto ret_code = {definition.DictionaryFieldName}.emplace(key, ::luban::Vector<{valueTypeName}>());");
        result.Add("        it = ret_code.first;");
        result.Add("    }");
        result.Add("    it->second.emplace_back(value);");
    }

    private static string GetDictionaryImplementationType(ConstDictDefinition definition)
    {
        string keyTypeName = definition.KeyField.CType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
        string valueTypeName = GetStoredValueTypeName(definition);
        return definition.IsOneMode
            ? $"::luban::HashMap<{keyTypeName}, {valueTypeName}>"
            : $"::luban::HashMap<{keyTypeName}, ::luban::Vector<{valueTypeName}>>";
    }

    private static string GetStoredValueTypeName(ConstDictDefinition definition)
    {
        return definition.UseRowAsValue
            ? definition.Table.ValueTType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins)
            : definition.ValueField.CType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
    }

    private static string GetRowMemberAccess(ICodeStyle codeStyle, string rowVarName, DefField field)
    {
        return $"{rowVarName}->{codeStyle.FormatField(field.Name)}";
    }

    private static string GetStoredValueExpression(ICodeStyle codeStyle, ConstDictDefinition definition)
    {
        return definition.UseRowAsValue
            ? "row"
            : GetRowMemberAccess(codeStyle, "row", definition.ValueField);
    }
}
