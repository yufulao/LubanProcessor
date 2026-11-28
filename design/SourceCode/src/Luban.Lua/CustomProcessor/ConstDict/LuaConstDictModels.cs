using Luban.Defs;

namespace Luban.Lua.CustomProcessor;

/// <summary>
/// 描述 Lua ConstDict 引用的外部配置表模块导入信息。
/// </summary>
internal sealed class LuaConstDictRefImport
{
    public required DefTable RefTable { get; init; }

    public required string LocalAlias { get; init; }

    public required string ModuleImportPath { get; init; }
}

/// <summary>
/// 描述单个键在 Lua ConstDict 中的映射条目。
/// </summary>
internal sealed class LuaConstDictEntry
{
    public required string KeyExpression { get; init; }

    public required List<string> ValueExpressions { get; init; }
}

/// <summary>
/// 描述单条 ConstDict 在 Lua 模块中的预计算输出结构。
/// </summary>
internal sealed class LuaConstDictBlock
{
    public required string Name { get; init; }

    public required bool IsOneMode { get; init; }

    public required string EmmyLuaFieldType { get; init; }

    public List<LuaConstDictEntry> Entries { get; } = new();
}

/// <summary>
/// 聚合单张表在 Lua 中所需的全部 ConstDict 定义与引用导入。
/// </summary>
internal sealed class LuaTableConstDictModel
{
    public required DefTable Table { get; init; }

    public List<LuaConstDictRefImport> RefImports { get; } = new();

    public List<LuaConstDictBlock> Blocks { get; } = new();
}
