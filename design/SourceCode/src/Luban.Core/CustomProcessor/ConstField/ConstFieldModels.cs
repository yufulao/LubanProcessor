using Luban.Datas;
using Luban.Defs;
using Luban.Utils;

namespace Luban.CustomProcessor;

/// <summary>
/// 描述单个 ConstField 列如何映射到源值字段和目标生成类。
/// </summary>
public sealed class ConstFieldBinding
{
    public DefTable Table { get; init; }

    public DefField ConstField { get; init; }

    public DefField ValueField { get; init; }

    public string DeclaredNamespace { get; init; }

    public string ClassName { get; init; }

    public string RelativeCodePath { get; init; }
}

/// <summary>
/// 聚合同一个生成类及其二进制数据文件所需的全部常量条目。
/// </summary>
public sealed class ConstClassData
{
    public string DeclaredNamespace { get; init; }

    public string NamespaceWithTopModule { get; init; }

    public string ClassName { get; init; }

    public string RelativeCodePath { get; set; }

    public string FullName => TypeUtil.MakeFullName(DeclaredNamespace, ClassName);

    public string FullNameWithTopModule => TypeUtil.MakeFullName(NamespaceWithTopModule, ClassName);

    public string GlobalQualifiedFullName => $"global::{FullNameWithTopModule}";

    public string DataFileName => ClassName.ToLowerInvariant();

    public List<ConstEntry> Entries { get; } = new();
}

/// <summary>
/// 描述一个生成常量成员及其运行时加载值。
/// </summary>
public sealed class ConstEntry
{
    public string Name { get; init; }

    public DefField ValueField { get; init; }

    public DType Value { get; init; }

    public string Source { get; init; }
}
