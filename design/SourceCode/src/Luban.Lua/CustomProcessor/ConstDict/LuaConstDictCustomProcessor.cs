using Luban.CodeTarget;
using Luban.Datas;
using Luban.Defs;
using Luban.Lua.CustomProcessor;
using Luban.Types;
using System.Text;

namespace Luban.CustomProcessor;

/// <summary>
/// Lua（lua-lua / lua-module）目标的 ConstDict 处理器：
/// 消费核心层收集并校验后的 ConstDict 定义，基于已加载表记录在导表期预计算确定性索引表；
/// 配合 -d lua-module 时直接内嵌进 cfg_*_data.lua，独立使用 -c lua-lua -d lua 时输出独立 *_const_dict.lua。
/// </summary>
[CustomProcessorAttribute("lua-const-dict", Priority = 100)]
public sealed class LuaConstDictCustomProcessor : CustomProcessorBase
{
    private static readonly HashSet<string> s_reservedModuleMemberNames = new(StringComparer.Ordinal)
    {
        "TABLE_NAME",
        "MODE",
        "INDEX_FIELD",
        "VALUE_TYPE",
        "data",
        "list",
        "get",
        "getAll",
        "getList",
    };

    /// <summary>
    /// 当目标包含 lua-lua 且存在 ConstDict 声明时，提前加载表数据以支持导表期预计算索引。
    /// </summary>
    public override bool RequireLoadedDataBeforeCodeGeneration(CustomProcessorContext context)
    {
        return context.HasCodeTarget(LuaCustomProcessorUtil.TargetLuaCode)
            && ConstDictCustomProcessorUtil.GetDefinitions(context).Count > 0;
    }

    /// <summary>
    /// 在全部表数据加载完成后，为所有 Lua 目标构建确定性的 ConstDict 预计算模型。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (!IsAnyLuaTargetRequested(context))
        {
            return;
        }

        var tableDatas = ConstDictCustomProcessorUtil.GetExportTableDatas(context, generationContext);
        var models = new Dictionary<string, LuaTableConstDictModel>(StringComparer.Ordinal);
        foreach (var tableData in tableDatas)
        {
            ValidateTableDefinitions(tableData);
            models.Add(tableData.Table.FullName, BuildTableConstDictModel(generationContext, tableData));
        }

        context.SetState(LuaCustomProcessorUtil.ConstDictModelsStateKey, models);
    }

    /// <summary>
    /// 当仅使用 stock `-c lua-lua -d lua`（未启用 `-d lua-module`）时，输出独立的 `*_const_dict.lua` 模块。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, LuaCustomProcessorUtil.TargetLuaCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (context.HasDataTarget(LuaCustomProcessorUtil.TargetLuaModuleData))
        {
            // -d lua-module 会直接将 ConstDict 内嵌到 cfg_*_data.lua，避免产生冗余文件
            return;
        }

        if (!context.TryGetState(LuaCustomProcessorUtil.ConstDictModelsStateKey, out Dictionary<string, LuaTableConstDictModel>? models)
            || models == null
            || models.Count == 0)
        {
            return;
        }

        foreach (var model in models.Values.OrderBy(m => m.Table.FullName, StringComparer.Ordinal))
        {
            string fileName = $"{LuaCustomProcessorUtil.ToSnakeCase(model.Table.Name)}_const_dict.lua";
            LuaCustomProcessorUtil.RegisterLuaCodeOutputPath(context, codeTarget, fileName, $"ConstDict:{model.Table.FullName}");
            manifest.AddFile(new OutputFile
            {
                File = fileName,
                Content = BuildStandaloneConstDictFileContent(model),
                Encoding = LuaCustomProcessorUtil.Utf8NoBom,
            });
        }
    }

    /// <summary>
    /// 供 LuaModuleDataTarget 查询某张表的预计算 ConstDict 模型。
    /// </summary>
    internal static LuaTableConstDictModel? TryGetTableModel(CustomProcessorContext? context, string tableFullName)
    {
        if (context != null
            && context.TryGetState(LuaCustomProcessorUtil.ConstDictModelsStateKey, out Dictionary<string, LuaTableConstDictModel>? models)
            && models != null
            && models.TryGetValue(tableFullName, out LuaTableConstDictModel? model))
        {
            return model;
        }

        return null;
    }

    /// <summary>
    /// 将单条 ConstDict 块渲染为标准的 4 空格缩进 Lua local 表定义。
    /// </summary>
    internal static void AppendConstDictBlockLua(StringBuilder sb, LuaConstDictBlock block, string lineEnding)
    {
        if (block.Entries.Count == 0)
        {
            sb.Append("local ").Append(block.Name).Append(" = {}").Append(lineEnding);
            return;
        }

        sb.Append("local ").Append(block.Name).Append(" = {").Append(lineEnding);
        foreach (var entry in block.Entries)
        {
            if (block.IsOneMode)
            {
                sb.Append("    ")
                    .Append(entry.KeyExpression)
                    .Append(" = ")
                    .Append(entry.ValueExpressions[0])
                    .Append(',')
                    .Append(lineEnding);
                continue;
            }

            sb.Append("    ").Append(entry.KeyExpression).Append(" = {").Append(lineEnding);
            foreach (string valueExpr in entry.ValueExpressions)
            {
                sb.Append("        ").Append(valueExpr).Append(',').Append(lineEnding);
            }
            sb.Append("    },").Append(lineEnding);
        }
        sb.Append('}').Append(lineEnding);
    }

    private static bool IsAnyLuaTargetRequested(CustomProcessorContext context)
    {
        return context.HasCodeTarget(LuaCustomProcessorUtil.TargetLuaCode)
            || context.HasDataTarget(LuaCustomProcessorUtil.TargetLuaData)
            || context.HasDataTarget(LuaCustomProcessorUtil.TargetLuaModuleData);
    }

    private static void ValidateTableDefinitions(ConstDictTableData tableData)
    {
        foreach (var definition in tableData.Definitions)
        {
            LuaCustomProcessorUtil.ValidateIdentifier(definition.Name, $"table '{definition.Table.FullName}' const dict member");
            if (s_reservedModuleMemberNames.Contains(definition.Name))
            {
                throw new Exception($"table '{definition.Table.FullName}' const dict member '{definition.Name}' conflicts with built-in Lua table module member");
            }
        }
    }

    private static LuaTableConstDictModel BuildTableConstDictModel(GenerationContext generationContext, ConstDictTableData tableData)
    {
        var model = new LuaTableConstDictModel { Table = tableData.Table };
        var refImportsByTable = new Dictionary<string, LuaConstDictRefImport>(StringComparer.Ordinal);
        var records = generationContext.GetTableExportDataList(tableData.Table);

        foreach (var definition in tableData.Definitions)
        {
            var block = new LuaConstDictBlock
            {
                Name = definition.Name,
                IsOneMode = definition.IsOneMode,
                EmmyLuaFieldType = BuildEmmyLuaDictFieldType(definition),
            };

            var entryByKey = new Dictionary<DType, LuaConstDictEntry>();
            for (int rowIndex = 0; rowIndex < records.Count; rowIndex++)
            {
                var record = records[rowIndex];
                var keyValue = record.Data.GetField(definition.KeyField.Name);
                if (keyValue == null)
                {
                    // nullable key 为 null 时跳过本行，与 C#/C++ 行为严格对齐
                    continue;
                }

                string valueExpr = BuildLuaValueExpression(definition, record, rowIndex, refImportsByTable);
                if (definition.IsOneMode)
                {
                    if (entryByKey.TryGetValue(keyValue, out var existingEntry))
                    {
                        if (string.Equals(definition.Conflict, ConstDictCustomProcessorUtil.ConflictLast, StringComparison.Ordinal))
                        {
                            existingEntry.ValueExpressions[0] = valueExpr;
                        }
                        // conflict=first 保持首条记录；conflict=error 已由 ConstDictCoreCustomProcessor 拦截
                        continue;
                    }

                    var newEntry = new LuaConstDictEntry
                    {
                        KeyExpression = LuaCustomProcessorUtil.FormatLuaTableKey(keyValue),
                        ValueExpressions = new List<string> { valueExpr },
                    };
                    entryByKey.Add(keyValue, newEntry);
                    block.Entries.Add(newEntry);
                }
                else
                {
                    if (!entryByKey.TryGetValue(keyValue, out var listEntry))
                    {
                        listEntry = new LuaConstDictEntry
                        {
                            KeyExpression = LuaCustomProcessorUtil.FormatLuaTableKey(keyValue),
                            ValueExpressions = new List<string>(),
                        };
                        entryByKey.Add(keyValue, listEntry);
                        block.Entries.Add(listEntry);
                    }

                    listEntry.ValueExpressions.Add(valueExpr);
                }
            }

            model.Blocks.Add(block);
        }

        model.RefImports.AddRange(refImportsByTable.Values.OrderBy(r => r.LocalAlias, StringComparer.Ordinal));
        return model;
    }

    private static string BuildLuaValueExpression(
        ConstDictDefinition definition,
        Record record,
        int rowIndex,
        Dictionary<string, LuaConstDictRefImport> refImportsByTable)
    {
        if (definition.UseRowAsValue)
        {
            if (definition.Table.IsSingletonTable)
            {
                return "data";
            }

            if (definition.Table.IsMapTable)
            {
                var rowKey = record.Data.GetField(definition.Table.Index);
                return LuaCustomProcessorUtil.FormatLuaIndexAccess("data", rowKey);
            }

            return $"data[{rowIndex + 1}]";
        }

        DType? fieldValue = record.Data.GetField(definition.ValueField.Name);
        if (fieldValue == null)
        {
            return "nil";
        }

        if (definition.UsesFieldRefValue)
        {
            DefTable refTable = definition.GetFieldRefTable()
                ?? throw new Exception($"const dict '{definition.DisplayName}' ref table not found");
            if (!refTable.IsMapTable)
            {
                throw new Exception($"const dict '{definition.DisplayName}' ref target table '{refTable.FullName}' must be a map table in Lua");
            }

            string refAlias = GetOrAddRefImport(refTable, refImportsByTable);
            return LuaCustomProcessorUtil.FormatLuaIndexAccess($"{refAlias}.data", fieldValue);
        }

        if (definition.UsesCollectionRefValue)
        {
            DefTable refTable = definition.GetCollectionRefTable()
                ?? throw new Exception($"const dict '{definition.DisplayName}' collection ref table not found");
            if (!refTable.IsMapTable)
            {
                throw new Exception($"const dict '{definition.DisplayName}' collection ref target table '{refTable.FullName}' must be a map table in Lua");
            }

            string refAlias = GetOrAddRefImport(refTable, refImportsByTable);
            return BuildCollectionRefLuaExpression(refAlias, fieldValue);
        }

        return LuaCustomProcessorUtil.FormatLuaLiteral(fieldValue);
    }

    private static string BuildCollectionRefLuaExpression(string refAlias, DType collectionValue)
    {
        return collectionValue switch
        {
            DArray array => BuildSequenceRefLuaExpression(refAlias, array.Datas),
            DList list => BuildSequenceRefLuaExpression(refAlias, list.Datas),
            DSet set => BuildSequenceRefLuaExpression(refAlias, set.Datas),
            DMap map => BuildMapRefLuaExpression(refAlias, map),
            _ => throw new Exception($"unsupported lua collection ref data '{collectionValue.GetType().Name}'"),
        };
    }

    private static string BuildSequenceRefLuaExpression(string refAlias, List<DType> items)
    {
        if (items.Count == 0)
        {
            return "{}";
        }

        var parts = items.Select(item => item == null
            ? "nil"
            : LuaCustomProcessorUtil.FormatLuaIndexAccess($"{refAlias}.data", item));
        return "{ " + string.Join(", ", parts) + " }";
    }

    private static string BuildMapRefLuaExpression(string refAlias, DMap map)
    {
        if (map.DataMap.Count == 0)
        {
            return "{}";
        }

        var parts = map.DataMap.Select(pair =>
        {
            string keyExpr = LuaCustomProcessorUtil.FormatLuaTableKey(pair.Key);
            string valueExpr = pair.Value == null
                ? "nil"
                : LuaCustomProcessorUtil.FormatLuaIndexAccess($"{refAlias}.data", pair.Value);
            return $"{keyExpr} = {valueExpr}";
        });
        return "{ " + string.Join(", ", parts) + " }";
    }

    private static string GetOrAddRefImport(DefTable refTable, Dictionary<string, LuaConstDictRefImport> refImportsByTable)
    {
        if (refImportsByTable.TryGetValue(refTable.FullName, out var existing))
        {
            return existing.LocalAlias;
        }

        string moduleName = LuaCustomProcessorUtil.BuildTableModuleName(refTable);
        string importPath = LuaCustomProcessorUtil.BuildModuleImportPath(moduleName);
        string alias = LuaCustomProcessorUtil.ToCamelCase(moduleName);
        refImportsByTable.Add(refTable.FullName, new LuaConstDictRefImport
        {
            RefTable = refTable,
            LocalAlias = alias,
            ModuleImportPath = importPath,
        });
        return alias;
    }

    private static string BuildEmmyLuaDictFieldType(ConstDictDefinition definition)
    {
        string keyType = LuaCustomProcessorUtil.FormatEmmyLuaType(definition.KeyField.CType);
        string valueType = GetEmmyLuaValueType(definition);
        return definition.IsOneMode
            ? $"table<{keyType}, {valueType}>"
            : $"table<{keyType}, {valueType}[]>";
    }

    private static string GetEmmyLuaValueType(ConstDictDefinition definition)
    {
        if (definition.UseRowAsValue)
        {
            return definition.Table.ValueTType.DefBean.FullName;
        }

        if (definition.UsesFieldRefValue)
        {
            return definition.GetFieldRefTable()!.ValueTType.DefBean.FullName;
        }

        if (definition.UsesCollectionRefValue)
        {
            string refBeanName = definition.GetCollectionRefTable()!.ValueTType.DefBean.FullName;
            return definition.ValueField.CType switch
            {
                TMap map => $"table<{LuaCustomProcessorUtil.FormatEmmyLuaType(map.KeyType)}, {refBeanName}>",
                _ => $"{refBeanName}[]",
            };
        }

        return LuaCustomProcessorUtil.FormatEmmyLuaType(definition.ValueField.CType);
    }

    private static string BuildStandaloneConstDictFileContent(LuaTableConstDictModel model)
    {
        string lineEnding = LuaCustomProcessorUtil.GetLuaLineEnding();
        string requireFunc = LuaCustomProcessorUtil.GetRequireFunc();
        var sb = new StringBuilder();
        sb.Append("-- Auto-generated by Luban LuaConstDictCustomProcessor. Do not edit manually.").Append(lineEnding);
        sb.Append("---@class ").Append(model.Table.Name).Append("ConstDictModule").Append(lineEnding);
        foreach (var block in model.Blocks)
        {
            sb.Append("---@field ").Append(block.Name).Append(' ').Append(block.EmmyLuaFieldType).Append(lineEnding);
        }
        sb.Append(lineEnding);

        bool needsOwnData = model.Blocks.Any(b => b.Entries.Any(e => e.ValueExpressions.Any(v => v == "data" || v.StartsWith("data[", StringComparison.Ordinal))));
        if (needsOwnData)
        {
            string ownModuleImport = LuaCustomProcessorUtil.BuildModuleImportPath(model.Table.OutputDataFile);
            sb.Append("local data = ").Append(requireFunc).Append("(\"").Append(ownModuleImport).Append("\")").Append(lineEnding);
        }

        foreach (var refImport in model.RefImports)
        {
            string rawRefImport = LuaCustomProcessorUtil.BuildModuleImportPath(refImport.RefTable.OutputDataFile);
            sb.Append("local ").Append(refImport.LocalAlias).Append(" = { data = ").Append(requireFunc).Append("(\"").Append(rawRefImport).Append("\") }").Append(lineEnding);
        }

        if (needsOwnData || model.RefImports.Count > 0)
        {
            sb.Append(lineEnding);
        }

        foreach (var block in model.Blocks)
        {
            AppendConstDictBlockLua(sb, block, lineEnding);
            sb.Append(lineEnding);
        }

        sb.Append("return {").Append(lineEnding);
        foreach (var block in model.Blocks)
        {
            sb.Append("    ").Append(block.Name).Append(" = ").Append(block.Name).Append(',').Append(lineEnding);
        }
        sb.Append('}').Append(lineEnding);
        return sb.ToString();
    }
}
