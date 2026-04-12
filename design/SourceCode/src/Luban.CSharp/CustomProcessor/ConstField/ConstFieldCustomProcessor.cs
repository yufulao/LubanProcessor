using Luban.CodeTarget;
using Luban.CSharp.TypeVisitors;
using Luban.DataTarget;
using Luban.DataVisitors;
using Luban.Datas;
using Luban.Defs;
using Luban.Serialization;
using Luban.Types;
using Luban.Utils;
using System.Text;
using System.Text.RegularExpressions;

namespace Luban.CustomProcessor;

/// <summary>
/// 将 ConstField 声明导出为独立的代码文件和二进制文件，同时保持 Luban 原生字节流加载模型。
/// </summary>
[CustomProcessorAttribute("const-field", Priority = 100)]
public sealed class ConstFieldCustomProcessor : CustomProcessorBase
{
    private const string BindingsStateKey = "custom-processor.const-field.bindings";

    private const string ClassesStateKey = "custom-processor.const-field.classes";

    private static readonly Regex s_identifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    private static readonly HashSet<string> s_csharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in",
        "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    };

    /// <summary>
    /// 描述单个 ConstField 列如何映射到源值字段和目标生成类。
    /// </summary>
    private sealed class ConstFieldBinding
    {
        public DefTable Table { get; init; }

        public DefField ConstField { get; init; }

        public DefField ValueField { get; init; }

        public string DeclaredNamespace { get; init; }

        public string ClassName { get; init; }

        public string RelativeCodePath { get; init; }
    }

    /// <summary>
    /// 聚合同一个生成类及其二进制文件所需的全部常量条目。
    /// </summary>
    private sealed class ConstClassData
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
    private sealed class ConstEntry
    {
        public string Name { get; init; }

        public DefField ValueField { get; init; }

        public DType Value { get; init; }

        public string Source { get; init; }
    }

    /// <summary>
    /// 当存在 ConstField 绑定时，要求在代码生成前提前加载数据，因为生成代码依赖已加载的值。
    /// </summary>
    public override bool RequireLoadedDataBeforeCodeGeneration(CustomProcessorContext context)
    {
        return GetBindings(context).Count > 0;
    }

    /// <summary>
    /// 将 ConstField 类型名解析为 TString（带 marker tag），接管 DefAssembly 的类型名解析。
    /// </summary>
    public override bool TryResolveTypeName(string typeName, bool nullable, Dictionary<string, string> tags, out TType result)
    {
        if (!ConstFieldCustomProcessorUtil.IsConstFieldTypeName(typeName))
        {
            result = null;
            return false;
        }

        ConstFieldCustomProcessorUtil.MarkConstField(tags);
        result = TString.Create(nullable, tags);
        return true;
    }

    /// <summary>
    /// 收集 ConstField 绑定，并将这些合成字段从常规业务导出中隐藏。
    /// </summary>
    public override void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
        var bindings = CollectBindings(defAssembly);
        foreach (var binding in bindings)
        {
            binding.ConstField.RuntimeExport = false;
        }

        context.SetState(BindingsStateKey, bindings);
    }

    /// <summary>
    /// 在业务表数据全部可用后，构建每个常量类对应的导出内容。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        var bindings = GetBindings(context);
        if (bindings.Count == 0)
        {
            context.SetState(ClassesStateKey, new List<ConstClassData>());
            return;
        }

        var exportTables = generationContext.ExportTables.ToHashSet();
        var classes = new Dictionary<string, ConstClassData>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (!exportTables.Contains(binding.Table))
            {
                continue;
            }

            foreach (var record in generationContext.GetTableExportDataList(binding.Table))
            {
                string constName = GetConstName(record, binding);
                if (string.IsNullOrWhiteSpace(constName))
                {
                    continue;
                }

                var classData = GetOrCreateClassData(context, classes, binding);
                if (classData.Entries.Any(e => e.Name == constName))
                {
                    throw new Exception($"duplicate const member '{classData.FullNameWithTopModule}.{constName}', source:{record.Source}");
                }

                ValidateIdentifier(constName, $"const member '{classData.FullNameWithTopModule}.{constName}'");
                if (string.Equals(constName, classData.ClassName, StringComparison.Ordinal))
                {
                    throw new Exception($"const member '{classData.FullNameWithTopModule}.{constName}' can't be the same as class name");
                }

                classData.Entries.Add(new ConstEntry
                {
                    Name = constName,
                    ValueField = binding.ValueField,
                    Value = record.Data.GetField(binding.ValueField.Name),
                    Source = record.Source,
                });
            }
        }

        var orderedClasses = classes.Values.OrderBy(c => c.FullNameWithTopModule, StringComparer.Ordinal).ToList();
        ValidateDataFileNames(orderedClasses);
        foreach (var classData in orderedClasses)
        {
            context.AddCodeInjectionLine("cs-bin", CustomProcessorCodeInjectionSlotNames.TablesConstructor, $"{classData.GlobalQualifiedFullName}.Load(loader(\"{classData.DataFileName}\"));");
        }

        context.SetState(ClassesStateKey, orderedClasses);
    }

    /// <summary>
    /// 将生成的 ConstField 代码文件追加到 C# 二进制代码目标输出中。
    /// </summary>
    public override void OnCodeTargetGenerated(CustomProcessorContext context, ICodeTarget codeTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(codeTarget.Name, "cs-bin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var classData in GetClasses(context))
        {
            manifest.AddFile(CreateCodeOutputFile(codeTarget, classData));
        }
    }

    /// <summary>
    /// 将生成的 ConstField 二进制数据文件追加到 Luban 的二进制数据目标输出中。
    /// </summary>
    public override void OnDataTargetGenerated(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(manifest.TargetName, "bin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string ext = EnvManager.Current.GetOptionOrDefault(manifest.TargetName, BuiltinOptionNames.OutputDataExtension, false, "bytes");
        foreach (var classData in GetClasses(context))
        {
            manifest.AddFile(CreateDataOutputFile(classData, ext));
        }
    }

    /// <summary>
    /// 从处理器上下文读取缓存的绑定信息。
    /// </summary>
    private static List<ConstFieldBinding> GetBindings(CustomProcessorContext context)
    {
        if (context.TryGetState(BindingsStateKey, out List<ConstFieldBinding> bindings))
        {
            return bindings;
        }

        return new List<ConstFieldBinding>();
    }

    /// <summary>
    /// 从处理器上下文读取缓存的生成类数据。
    /// </summary>
    private static List<ConstClassData> GetClasses(CustomProcessorContext context)
    {
        if (context.TryGetState(ClassesStateKey, out List<ConstClassData> classes))
        {
            return classes;
        }

        return new List<ConstClassData>();
    }

    /// <summary>
    /// 扫描全部导出表中的 ConstField 声明，并校验其标签配置。
    /// </summary>
    private static List<ConstFieldBinding> CollectBindings(DefAssembly defAssembly)
    {
        var bindings = new List<ConstFieldBinding>();
        foreach (var table in defAssembly.GetAllTables())
        {
            foreach (var field in table.ValueTType.DefBean.HierarchyFields)
            {
                if (!ConstFieldCustomProcessorUtil.IsConstField(field))
                {
                    continue;
                }

                string valueFieldName = GetRequiredConstFieldTag(field, ConstFieldCustomProcessorUtil.ValueFieldTag);
                string classFullName = GetRequiredConstFieldTag(field, ConstFieldCustomProcessorUtil.ClassTag);
                string relativeCodePath = NormalizeRelativeCodePath(field.CType.GetTag(ConstFieldCustomProcessorUtil.PathTag), field);

                var valueField = table.ValueTType.DefBean.GetField(valueFieldName);
                if (valueField == null)
                {
                    throw new Exception($"const field '{field}' value field '{valueFieldName}' not found");
                }

                if (ReferenceEquals(valueField, field))
                {
                    throw new Exception($"const field '{field}' value field can't reference itself");
                }

                if (ConstFieldCustomProcessorUtil.IsConstField(valueField))
                {
                    throw new Exception($"const field '{field}' value field '{valueFieldName}' can't also be ConstField");
                }

                var declaredNamespace = TypeUtil.GetNamespace(classFullName);
                var className = TypeUtil.GetName(classFullName);
                ValidateIdentifier(className, $"const class '{classFullName}'");
                foreach (var nsSegment in declaredNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries))
                {
                    ValidateIdentifier(nsSegment, $"const class namespace '{declaredNamespace}'");
                }

                bindings.Add(new ConstFieldBinding
                {
                    Table = table,
                    ConstField = field,
                    ValueField = valueField,
                    DeclaredNamespace = declaredNamespace,
                    ClassName = className,
                    RelativeCodePath = relativeCodePath,
                });
            }
        }

        return bindings;
    }

    /// <summary>
    /// 读取 ConstField 的必填标签，缺失时抛出明确的结构错误。
    /// </summary>
    private static string GetRequiredConstFieldTag(DefField field, string tagName)
    {
        string value = field.CType.GetTag(tagName)?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new Exception($"const field '{field}' missing required tag '#{tagName}=...'");
        }

        return value;
    }

    /// <summary>
    /// 校验并规范化 ConstField 上配置的可选相对输出路径。
    /// </summary>
    private static string NormalizeRelativeCodePath(string path, DefField field)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string normalizedPath = path.Replace('\\', '/').Trim();
        if (Path.IsPathRooted(normalizedPath))
        {
            throw new Exception($"const field '{field}' tag '#path' must be a relative path");
        }

        return normalizedPath.Trim('/');
    }

    /// <summary>
    /// 从一条记录的 ConstField 列中读取要生成的成员名。
    /// </summary>
    private static string GetConstName(Record record, ConstFieldBinding binding)
    {
        var constFieldData = record.Data.GetField(binding.ConstField.Name);
        if (constFieldData == null)
        {
            return string.Empty;
        }

        if (constFieldData is not DString constNameData)
        {
            throw new Exception($"const field '{binding.ConstField}' value must be string, source:{record.Source}");
        }

        return constNameData.Value.Trim();
    }

    /// <summary>
    /// 创建或合并一个生成类桶，并校验共享路径配置是否一致。
    /// </summary>
    private static ConstClassData GetOrCreateClassData(CustomProcessorContext context, Dictionary<string, ConstClassData> classes, ConstFieldBinding binding)
    {
        string namespaceWithTopModule = TypeUtil.MakeNamespace(context.GenerationContext.TopModule, binding.DeclaredNamespace);
        string fullNameWithTopModule = TypeUtil.MakeFullName(namespaceWithTopModule, binding.ClassName);
        if (!classes.TryGetValue(fullNameWithTopModule, out var classData))
        {
            classData = new ConstClassData
            {
                DeclaredNamespace = binding.DeclaredNamespace,
                NamespaceWithTopModule = namespaceWithTopModule,
                ClassName = binding.ClassName,
                RelativeCodePath = binding.RelativeCodePath,
            };
            classes.Add(fullNameWithTopModule, classData);
            return classData;
        }

        if (string.IsNullOrWhiteSpace(classData.RelativeCodePath))
        {
            classData.RelativeCodePath = binding.RelativeCodePath;
        }
        else if (!string.IsNullOrWhiteSpace(binding.RelativeCodePath) && !string.Equals(classData.RelativeCodePath, binding.RelativeCodePath, StringComparison.Ordinal))
        {
            throw new Exception($"const class '{classData.FullNameWithTopModule}' has conflicting '#path' definitions: '{classData.RelativeCodePath}' and '{binding.RelativeCodePath}'");
        }

        return classData;
    }

    /// <summary>
    /// 确保小写归一化后的二进制文件名仍然唯一。
    /// </summary>
    private static void ValidateDataFileNames(List<ConstClassData> classes)
    {
        var dataFiles = new Dictionary<string, ConstClassData>(StringComparer.OrdinalIgnoreCase);
        foreach (var classData in classes)
        {
            if (!dataFiles.TryAdd(classData.DataFileName, classData))
            {
                throw new Exception($"const class '{classData.FullNameWithTopModule}' conflicts data file name '{classData.DataFileName}' with '{dataFiles[classData.DataFileName].FullNameWithTopModule}'");
            }
        }
    }

    /// <summary>
    /// 校验生成标识符，确保输出仍是合法的 C# 代码。
    /// </summary>
    private static void ValidateIdentifier(string name, string description)
    {
        if (string.IsNullOrWhiteSpace(name) || !s_identifierRegex.IsMatch(name))
        {
            throw new Exception($"{description} has invalid C# identifier '{name}'");
        }

        if (s_csharpKeywords.Contains(name))
        {
            throw new Exception($"{description} can't use C# keyword '{name}'");
        }
    }

    /// <summary>
    /// 为常量类构建一个生成代码文件描述。
    /// </summary>
    private static OutputFile CreateCodeOutputFile(ICodeTarget codeTarget, ConstClassData classData)
    {
        string defaultRelativePath = codeTarget.GetPathFromFullName(classData.FullName);
        string fileExt = Path.GetExtension(defaultRelativePath);
        string outputPath = string.IsNullOrWhiteSpace(classData.RelativeCodePath)
            ? defaultRelativePath
            : $"{classData.RelativeCodePath}/{classData.ClassName}{fileExt}";

        return new OutputFile
        {
            File = outputPath,
            Content = BuildCodeContent(codeTarget, classData),
            Encoding = codeTarget.FileEncoding,
        };
    }

    /// <summary>
    /// 构建运行时从 ByteBuf 读取全部常量值的静态类代码。
    /// </summary>
    private static string BuildCodeContent(ICodeTarget codeTarget, ConstClassData classData)
    {
        string lineEnding = GetCodeLineEnding();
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

    /// <summary>
    /// 获取当前生成代码使用的换行风格。
    /// </summary>
    private static string GetCodeLineEnding()
    {
        string endings = EnvManager.Current.GetOptionOrDefault("code", BuiltinOptionNames.LineEnding, true, "").ToLowerInvariant();
        return StringUtil.GetLineEnding(endings);
    }

    /// <summary>
    /// 为常量类构建一个生成二进制文件描述。
    /// </summary>
    private static OutputFile CreateDataOutputFile(ConstClassData classData, string fileExt)
    {
        var buffer = new ByteBuf();
        buffer.WriteSize(classData.Entries.Count);
        foreach (var entry in classData.Entries)
        {
            WriteValue(buffer, entry.ValueField, entry.Value, classData);
        }

        return new OutputFile
        {
            File = $"{classData.DataFileName}.{fileExt}",
            Content = buffer.CopyData(),
        };
    }

    /// <summary>
    /// 按 Luban 原生二进制规则将单个常量值写入 ByteBuf。
    /// </summary>
    private static void WriteValue(ByteBuf buffer, DefField valueField, DType value, ConstClassData classData)
    {
        if (valueField.CType.IsNullable)
        {
            if (value != null)
            {
                buffer.WriteBool(true);
                value.Apply(ConstFieldBinaryDataVisitor.Ins, buffer);
            }
            else
            {
                buffer.WriteBool(false);
            }

            return;
        }

        if (value == null)
        {
            throw new Exception($"const class '{classData.FullNameWithTopModule}' member '{valueField.Name}' value is null but field is not nullable");
        }

        value.Apply(ConstFieldBinaryDataVisitor.Ins, buffer);
    }

    /// <summary>
    /// 按 Luban 内置二进制约定将 DType 写入 ByteBuf。
    /// </summary>
    private sealed class ConstFieldBinaryDataVisitor : IDataActionVisitor<ByteBuf>
    {
        public static ConstFieldBinaryDataVisitor Ins { get; } = new();

        public void Accept(DBool type, ByteBuf x)
        {
            x.WriteBool(type.Value);
        }

        public void Accept(DByte type, ByteBuf x)
        {
            x.WriteByte(type.Value);
        }

        public void Accept(DShort type, ByteBuf x)
        {
            x.WriteShort(type.Value);
        }

        public void Accept(DInt type, ByteBuf x)
        {
            x.WriteInt(type.Value);
        }

        public void Accept(DLong type, ByteBuf x)
        {
            x.WriteLong(type.Value);
        }

        public void Accept(DFloat type, ByteBuf x)
        {
            x.WriteFloat(type.Value);
        }

        public void Accept(DDouble type, ByteBuf x)
        {
            x.WriteDouble(type.Value);
        }

        public void Accept(DEnum type, ByteBuf x)
        {
            x.WriteInt(type.Value);
        }

        public void Accept(DString type, ByteBuf x)
        {
            x.WriteString(type.Value);
        }

        public void Accept(DDateTime type, ByteBuf x)
        {
            x.WriteLong(type.UnixTimeOfCurrentContext());
        }

        public void Accept(DBean type, ByteBuf x)
        {
            var bean = type.Type;
            if (bean.IsAbstractType)
            {
                x.WriteInt(type.ImplType.Id);
            }

            var defFields = type.ImplType.HierarchyFields;
            int index = 0;
            foreach (var field in type.Fields)
            {
                var defField = (DefField)defFields[index++];
                if (!defField.NeedExport())
                {
                    continue;
                }

                if (defField.CType.IsNullable)
                {
                    if (field != null)
                    {
                        x.WriteBool(true);
                        field.Apply(this, x);
                    }
                    else
                    {
                        x.WriteBool(false);
                    }
                }
                else
                {
                    field.Apply(this, x);
                }
            }
        }

        public void Accept(DArray type, ByteBuf x)
        {
            WriteList(type.Datas, x);
        }

        public void Accept(DList type, ByteBuf x)
        {
            WriteList(type.Datas, x);
        }

        public void Accept(DSet type, ByteBuf x)
        {
            WriteList(type.Datas, x);
        }

        public void Accept(DMap type, ByteBuf x)
        {
            x.WriteSize(type.DataMap.Count);
            foreach (var pair in type.DataMap)
            {
                pair.Key.Apply(this, x);
                pair.Value.Apply(this, x);
            }
        }

        /// <summary>
        /// 将一个有序序列按 Luban 规则写入 ByteBuf。
        /// </summary>
        private void WriteList(List<DType> datas, ByteBuf x)
        {
            x.WriteSize(datas.Count);
            foreach (var data in datas)
            {
                data.Apply(this, x);
            }
        }
    }
}
