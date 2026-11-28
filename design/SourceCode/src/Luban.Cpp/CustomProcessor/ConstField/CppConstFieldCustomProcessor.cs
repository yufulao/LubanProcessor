using Luban.CodeTarget;
using Luban.Cpp.CustomProcessor;
using Luban.Cpp.TypeVisitors;
using Luban.Types;
using Luban.Utils;

namespace Luban.CustomProcessor;

/// <summary>
/// C++（cpp-sharedptr-bin）目标的 ConstField 代码生成处理器：消费核心层聚合的 ConstClassData，
/// 输出独立的 .h/.cpp 文件并向 Tables.h / Tables.cpp 注入包含与加载调用。
/// </summary>
[CustomProcessorAttribute("cpp-const-field", Priority = 100)]
public sealed class CppConstFieldCustomProcessor : CustomProcessorBase
{
    /// <summary>
    /// 在数据聚合完成后校验 C++ 标识符约束，并向 cpp-sharedptr-bin 的 Tables 注入包含与加载调用。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (!context.HasCodeTarget(CppCustomProcessorUtil.TargetCppSharedptrBin))
        {
            return;
        }

        var classes = ConstFieldCustomProcessorUtil.GetClasses(context);
        foreach (var classData in classes)
        {
            ValidateClassIdentifiers(classData);
            string cppHeaderPath = $"{BuildOutputPathWithoutExtension(classData)}.h";
            string cppQualifiedClassName = TypeUtil.MakeCppFullName(classData.NamespaceWithTopModule, classData.ClassName);
            context.AddCodeInjectionLine(
                CppCustomProcessorUtil.TargetCppSharedptrBin,
                CustomProcessorCodeInjectionSlotNames.TablesHeaderIncludes,
                $"#include \"{cppHeaderPath}\"");
            context.AddCodeInjectionLine(
                CppCustomProcessorUtil.TargetCppSharedptrBin,
                CustomProcessorCodeInjectionSlotNames.TablesConstructor,
                $"buf.clear(); if (!loader(buf, \"{classData.DataFileName}\")) {{ return false; }} if (!{cppQualifiedClassName}::Load(buf)) {{ return false; }}");
        }
    }

    /// <summary>
    /// 将生成的 ConstField C++ 头文件和源文件追加到 cpp-sharedptr-bin 代码目标输出中。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, CppCustomProcessorUtil.TargetCppSharedptrBin, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var classes = ConstFieldCustomProcessorUtil.GetClasses(context);
        ValidateOutputPaths(classes);
        foreach (var classData in classes)
        {
            manifest.AddFile(CreateHeaderOutputFile(codeTarget, classData));
            manifest.AddFile(CreateSourceOutputFile(codeTarget, classData));
        }
    }

    private static void ValidateClassIdentifiers(ConstClassData classData)
    {
        CppCustomProcessorUtil.ValidateIdentifier(classData.ClassName, $"const class '{classData.FullName}'");
        foreach (string nsSegment in classData.DeclaredNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            CppCustomProcessorUtil.ValidateIdentifier(nsSegment, $"const class namespace '{classData.DeclaredNamespace}'");
        }

        foreach (var entry in classData.Entries)
        {
            CppCustomProcessorUtil.ValidateIdentifier(entry.Name, $"const member '{classData.FullNameWithTopModule}.{entry.Name}'");
        }
    }

    private static void ValidateOutputPaths(List<ConstClassData> classes)
    {
        var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var classData in classes)
        {
            string basePath = BuildOutputPathWithoutExtension(classData);
            if (outputOwners.TryGetValue(basePath, out var previousOwner))
            {
                throw new Exception($"const class '{classData.FullNameWithTopModule}' cpp output path '{basePath}' conflicts with '{previousOwner}'");
            }

            outputOwners.Add(basePath, classData.FullNameWithTopModule);
        }
    }

    private static string BuildOutputPathWithoutExtension(ConstClassData classData)
    {
        if (!string.IsNullOrWhiteSpace(classData.RelativeCodePath))
        {
            return $"{classData.RelativeCodePath}/{classData.ClassName}";
        }

        string namespacePath = classData.DeclaredNamespace.Replace('.', '/').Trim('/');
        return string.IsNullOrWhiteSpace(namespacePath)
            ? classData.ClassName
            : $"{namespacePath}/{classData.ClassName}";
    }

    private static OutputFile CreateHeaderOutputFile(ICodeTarget codeTarget, ConstClassData classData)
    {
        return new OutputFile
        {
            File = $"{BuildOutputPathWithoutExtension(classData)}.h",
            Content = BuildHeaderContent(codeTarget, classData),
            Encoding = codeTarget.FileEncoding,
        };
    }

    private static OutputFile CreateSourceOutputFile(ICodeTarget codeTarget, ConstClassData classData)
    {
        return new OutputFile
        {
            File = $"{BuildOutputPathWithoutExtension(classData)}.cpp",
            Content = BuildSourceContent(codeTarget, classData),
            Encoding = codeTarget.FileEncoding,
        };
    }

    private static string BuildHeaderContent(ICodeTarget codeTarget, ConstClassData classData)
    {
        string lineEnding = CppCustomProcessorUtil.GetCodeLineEnding();
        var lines = new List<string>();
        string header = codeTarget.FileHeader ?? string.Empty;
        if (!string.IsNullOrEmpty(header))
        {
            lines.Add(header.ReplaceLineEndings(lineEnding).TrimEnd('\r', '\n'));
        }

        lines.Add("#pragma once");
        lines.Add(string.Empty);
        lines.Add("#include \"CfgBean.h\"");
        foreach (string includeFile in CollectConstHeaderIncludes(classData))
        {
            lines.Add($"#include \"{includeFile}\"");
        }

        lines.Add(string.Empty);
        CppCustomProcessorUtil.AppendNamespaceBegin(lines, classData.NamespaceWithTopModule);
        lines.Add($"class {classData.ClassName}");
        lines.Add("{");
        lines.Add("public:");
        foreach (var entry in classData.Entries)
        {
            string cppTypeName = entry.ValueField.CType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
            lines.Add($"    static {cppTypeName} {entry.Name};");
        }

        lines.Add(string.Empty);
        lines.Add("    static bool Load(::luban::ByteBuf& _buf);");
        lines.Add("};");
        CppCustomProcessorUtil.AppendNamespaceEnd(lines, classData.NamespaceWithTopModule);
        lines.Add(string.Empty);
        return string.Join(lineEnding, lines);
    }

    private static string BuildSourceContent(ICodeTarget codeTarget, ConstClassData classData)
    {
        string lineEnding = CppCustomProcessorUtil.GetCodeLineEnding();
        var lines = new List<string>();
        string header = codeTarget.FileHeader ?? string.Empty;
        if (!string.IsNullOrEmpty(header))
        {
            lines.Add(header.ReplaceLineEndings(lineEnding).TrimEnd('\r', '\n'));
        }

        lines.Add($"#include \"{BuildOutputPathWithoutExtension(classData)}.h\"");
        lines.Add(string.Empty);
        CppCustomProcessorUtil.AppendNamespaceBegin(lines, classData.NamespaceWithTopModule);
        foreach (var entry in classData.Entries)
        {
            string cppTypeName = entry.ValueField.CType.Apply(CppSharedptrDeclaringTypeNameVisitor.Ins);
            lines.Add($"{cppTypeName} {classData.ClassName}::{entry.Name} = {{}};");
        }

        if (classData.Entries.Count > 0)
        {
            lines.Add(string.Empty);
        }

        lines.Add($"bool {classData.ClassName}::Load(::luban::ByteBuf &_buf) {{");
        lines.Add("    ::luban::int32 n = 0;");
        lines.Add("    if (!_buf.readSize(n)) { return false; }");
        lines.Add($"    if (n != {classData.Entries.Count}) {{ return false; }}");
        foreach (var entry in classData.Entries)
        {
            string deserializeStmt = entry.ValueField.CType.Apply(CppSharedptrDeserializeVisitor.Ins, "_buf", entry.Name, 0);
            lines.Add($"    {deserializeStmt}");
        }

        lines.Add("    return true;");
        lines.Add("}");
        CppCustomProcessorUtil.AppendNamespaceEnd(lines, classData.NamespaceWithTopModule);
        lines.Add(string.Empty);
        return string.Join(lineEnding, lines);
    }

    private static List<string> CollectConstHeaderIncludes(ConstClassData classData)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in classData.Entries)
        {
            CollectTypeIncludes(result, entry.ValueField.CType);
        }

        return result.ToList();
    }

    private static void CollectTypeIncludes(SortedSet<string> result, TType type)
    {
        switch (type)
        {
            case TEnum @enum:
                result.Add($"{TypeUtil.MakeFullName(@enum.DefEnum.Namespace, @enum.DefEnum.Name).Replace('.', '/')}.h");
                return;
            case TBean bean:
                result.Add($"{TypeUtil.MakeFullName(bean.DefBean.Namespace, bean.DefBean.Name).Replace('.', '/')}.h");
                return;
            case TArray array:
                CollectTypeIncludes(result, array.ElementType);
                return;
            case TList list:
                CollectTypeIncludes(result, list.ElementType);
                return;
            case TSet set:
                CollectTypeIncludes(result, set.ElementType);
                return;
            case TMap map:
                CollectTypeIncludes(result, map.KeyType);
                CollectTypeIncludes(result, map.ValueType);
                return;
            default:
                return;
        }
    }
}
