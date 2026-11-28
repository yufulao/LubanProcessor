namespace Luban.CustomProcessor;

/// <summary>
/// 对自定义处理器开放的内置代码注入插槽名。
/// </summary>
public static class CustomProcessorCodeInjectionSlotNames
{
    /// <summary>
    /// 向生成的 Tables 头文件（如 C++ Tables.h）中注入额外的 #include 语句。
    /// </summary>
    public const string TablesHeaderIncludes = "tables.header.includes";

    /// <summary>
    /// 向生成的 Tables 管理器构造函数中注入语句。
    /// </summary>
    public const string TablesConstructor = "tables.constructor";

    /// <summary>
    /// 向生成的单表类中注入额外成员定义。
    /// </summary>
    public const string TableMembers = "table.members";

    /// <summary>
    /// 向生成的单表类构造函数初始化阶段注入语句。
    /// </summary>
    public const string TableConstructorInit = "table.constructor.init";

    /// <summary>
    /// 向生成的单表类每条记录反序列化完成后注入语句。
    /// </summary>
    public const string TableAfterValueLoaded = "table.constructor.after_value_loaded";

    /// <summary>
    /// 向生成的单表类构造函数结束前注入语句。
    /// </summary>
    public const string TableConstructorFinish = "table.constructor.finish";

    /// <summary>
    /// 向生成的单表类 ResolveRef 结束后注入语句。
    /// </summary>
    public const string TableResolveRefFinish = "table.resolve_ref.finish";
}
