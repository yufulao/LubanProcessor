using Luban.CodeTarget;
using Luban.CSharp.CustomProcessor;
using Luban.CSharp.TypeVisitors;
using System.Text;

namespace Luban.CustomProcessor;

/// <summary>
/// C#（cs-bin）目标的 ConstField 代码生成处理器：消费核心层聚合的 ConstClassData，
/// 输出静态常量类并在 Tables 构造函数中注入加载调用。
/// </summary>
[CustomProcessorAttribute("cs-const-field", Priority = 100)]
public sealed class CSharpConstFieldCustomProcessor : CustomProcessorBase
{
    /// <summary>
    /// 在数据聚合完成后校验 C# 标识符约束，并向 cs-bin 的 Tables 构造函数注入加载语句。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (!context.HasCodeTarget(CSharpCustomProcessorUtil.TargetCsBin))
        {
            return;
        }

        var classes = ConstFieldCustomProcessorUtil.GetClasses(context);
        foreach (var classData in classes)
        {
            ValidateClassIdentifiers(classData);
            context.AddCodeInjectionLine(
                CSharpCustomProcessorUtil.TargetCsBin,
                CustomProcessorCodeInjectionSlotNames.TablesConstructor,
                $"{classData.GlobalQualifiedFullName}.Load(loader(\"{classData.DataFileName}\"));");
        }
    }

    /// <summary>
    /// 将生成的 ConstField C# 静态类文件追加到 cs-bin 代码目标输出中。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, CSharpCustomProcessorUtil.TargetCsBin, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var classes = ConstFieldCustomProcessorUtil.GetClasses(context);
        ValidateOutputPaths(codeTarget, classes);
        foreach (var classData in classes)
        {
            manifest.AddFile(CreateCodeOutputFile(codeTarget, classData));
        }
    }

    /// <summary>
    /// 校验类名、命名空间段和成员名均符合 C# 标识符与关键字约束。
    /// </summary>
    private static void ValidateClassIdentifiers(ConstClassData classData)
    {
        CSharpCustomProcessorUtil.ValidateIdentifier(classData.ClassName, $"const class '{classData.FullName}'");
        foreach (string nsSegment in classData.DeclaredNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            CSharpCustomProcessorUtil.ValidateIdentifier(nsSegment, $"const class namespace '{classData.DeclaredNamespace}'");
        }

        foreach (var entry in classData.Entries)
        {
            CSharpCustomProcessorUtil.ValidateIdentifier(entry.Name, $"const member '{classData.FullNameWithTopModule}.{entry.Name}'");
        }
    }

    /// <summary>
    /// 校验输出路径不会互相覆盖。
    /// </summary>
    private static void ValidateOutputPaths(ICodeTarget codeTarget, List<ConstClassData> classes)
    {
        var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var classData in classes)
        {
            string outputPath = BuildOutputPath(codeTarget, classData);
            if (outputOwners.TryGetValue(outputPath, out var previousOwner))
            {
                throw new Exception($"const class '{classData.FullNameWithTopModule}' output path '{outputPath}' conflicts with '{previousOwner}'");
            }

            outputOwners.Add(outputPath, classData.FullNameWithTopModule);
        }
    }

    /// <summary>
    /// 计算常量类的 C# 相对输出路径。
    /// </summary>
    private static string BuildOutputPath(ICodeTarget codeTarget, ConstClassData classData)
    {
        string defaultRelativePath = codeTarget.GetPathFromFullName(classData.FullName);
        string fileExt = Path.GetExtension(defaultRelativePath);
        return string.IsNullOrWhiteSpace(classData.RelativeCodePath)
            ? defaultRelativePath
            : $"{classData.RelativeCodePath}/{classData.ClassName}{fileExt}";
    }

    /// <summary>
    /// 为常量类构建 C# 输出文件描述。
    /// </summary>
    private static OutputFile CreateCodeOutputFile(ICodeTarget codeTarget, ConstClassData classData)
    {
        return new OutputFile
        {
            File = BuildOutputPath(codeTarget, classData),
            Content = BuildCodeContent(codeTarget, classData),
            Encoding = codeTarget.FileEncoding,
        };
    }

    /// <summary>
    /// 构建运行时从 ByteBuf 读取全部常量值的 C# 静态类代码。
    /// </summary>
    private static string BuildCodeContent(ICodeTarget codeTarget, ConstClassData classData)
    {
        string lineEnding = CSharpCustomProcessorUtil.GetCodeLineEnding();
        var sb = new StringBuilder();
        string header = codeTarget.FileHeader ?? string.Empty;
        if (!string.IsNullOrEmpty(header))
        {
            sb.Append(header.ReplaceLineEndings(lineEnding));
        }

        sb.Append("using Luban;").Append(lineEnding);
        sb.Append(lineEnding);

        if (!string.IsNullOrWhiteSpace(classData.NamespaceWithTopModule))
        {
            sb.Append("namespace ").Append(classData.NamespaceWithTopModule).Append(lineEnding);
            sb.Append("{").Append(lineEnding);
        }

        string indent = string.IsNullOrWhiteSpace(classData.NamespaceWithTopModule) ? string.Empty : "    ";
        sb.Append(indent).Append("public static partial class ").Append(classData.ClassName).Append(lineEnding);
        sb.Append(indent).Append("{").Append(lineEnding);
        foreach (var entry in classData.Entries)
        {
            sb.Append(indent).Append("    public static ")
                .Append(entry.ValueField.CType.Apply(DeclaringTypeNameVisitor.Ins))
                .Append(' ')
                .Append(entry.Name)
                .Append(" { get; private set; }")
                .Append(lineEnding);
        }

        if (classData.Entries.Count > 0)
        {
            sb.Append(lineEnding);
        }

        sb.Append(indent).Append("    internal static void Load(ByteBuf _buf)").Append(lineEnding);
        sb.Append(indent).Append("    {").Append(lineEnding);
        sb.Append(indent).Append("        int __n = _buf.ReadSize();").Append(lineEnding);
        sb.Append(indent).Append("        if (__n != ").Append(classData.Entries.Count).Append(") throw new SerializationException(\"const class '")
            .Append(classData.FullNameWithTopModule)
            .Append("' count not match\");")
            .Append(lineEnding);
        foreach (var entry in classData.Entries)
        {
            sb.Append(indent)
                .Append("        ")
                .Append(entry.ValueField.CType.Apply(BinaryDeserializeVisitor.Ins, "_buf", entry.Name))
                .Append(lineEnding);
        }

        sb.Append(indent).Append("    }").Append(lineEnding);
        sb.Append(indent).Append("}").Append(lineEnding);

        if (!string.IsNullOrWhiteSpace(classData.NamespaceWithTopModule))
        {
            sb.Append("}").Append(lineEnding);
        }

        return sb.ToString();
    }
}
