using Luban.Defs;

namespace Luban.CustomProcessor;

/// <summary>
/// 描述一条表级 ConstDict 声明及其语言无关语义属性。
/// </summary>
public sealed class ConstDictDefinition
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

    public string DisplayName => $"{Table.FullNameWithTopModule}.{Name}";

    public string DictionaryFieldName => $"_constDict_{Name}";

    public string ViewFieldName => $"_constDictView_{Name}";

    public string AddMethodName => $"__CustomProcessor_AddConstDict_{Name}";

    public string ValueAccessorMethodName => $"__CustomProcessor_GetConstDictValue_{Name}";

    public string ProjectListMethodName => $"__CustomProcessor_ProjectConstDictList_{Name}";

    public string ViewTypeName => $"__CustomProcessor_ConstDictView_{Name}";

    /// <summary>
    /// 判断当前定义是否为 one 模式。
    /// </summary>
    public bool IsOneMode => string.Equals(Mode, ConstDictCustomProcessorUtil.ModeOne, StringComparison.Ordinal);

    /// <summary>
    /// 判断 value 是否直接引用了其它配置表对象。
    /// </summary>
    public bool UsesFieldRefValue => !UseRowAsValue
        && ValueField != null
        && !ValueField.CType.IsCollection
        && GetFieldRefTable() != null;

    /// <summary>
    /// 判断 value 是否为引用集合。
    /// </summary>
    public bool UsesCollectionRefValue => !UseRowAsValue
        && ValueField != null
        && ValueField.CType.IsCollection
        && GetCollectionRefTable() != null;

    /// <summary>
    /// 判断当前定义是否需要通过 ref 字段解析目标配置对象。
    /// </summary>
    public bool UsesProjectedValueView => UsesFieldRefValue || UsesCollectionRefValue;

    /// <summary>
    /// 判断当前定义是否应在反序列化构造函数阶段同步构建索引。
    /// </summary>
    public bool ShouldBuildInCtor => !UsesProjectedValueView
        && string.Equals(Phase, ConstDictCustomProcessorUtil.PhaseCtor, StringComparison.Ordinal);

    /// <summary>
    /// 判断当前定义是否需要在 ResolveRef 结束后重建快照字典。
    /// </summary>
    public bool ShouldBuildInResolve => UsesProjectedValueView
        || string.Equals(Phase, ConstDictCustomProcessorUtil.PhaseResolve, StringComparison.Ordinal);

    /// <summary>
    /// 判断当前定义是否需要在导表阶段校验重复键。
    /// </summary>
    public bool ShouldValidateDuplicates => IsOneMode
        && string.Equals(Conflict, ConstDictCustomProcessorUtil.ConflictError, StringComparison.Ordinal);

    /// <summary>
    /// 获取普通 ref 字段对应的目标表。
    /// </summary>
    public DefTable GetFieldRefTable()
    {
        return ConstDictCustomProcessorUtil.GetFieldRefTable(ValueField);
    }

    /// <summary>
    /// 获取集合 ref 字段对应的目标表。
    /// </summary>
    public DefTable GetCollectionRefTable()
    {
        return ConstDictCustomProcessorUtil.GetCollectionRefTable(ValueField);
    }
}

/// <summary>
/// 聚合同一张表上的全部 ConstDict 声明。
/// </summary>
public sealed class ConstDictTableData
{
    public DefTable Table { get; init; }

    public string RelativeCodePath { get; init; }

    public List<ConstDictDefinition> Definitions { get; } = new();
}
