using Luban.DataTarget;
using Luban.DataVisitors;
using Luban.Datas;
using Luban.Defs;
using Luban.Serialization;
using Luban.Types;
using Luban.Utils;

namespace Luban.CustomProcessor;

/// <summary>
/// 语言无关的 ConstField 核心处理器：负责类型解析、绑定收集、数据聚合校验及统一二进制数据导出。
/// 各目标语言代码生成由对应的语言处理器（Priority = 100）消费上下文产物完成。
/// </summary>
[CustomProcessorAttribute("const-field-core", Priority = 210)]
public sealed class ConstFieldCoreCustomProcessor : CustomProcessorBase
{
    /// <summary>
    /// 当存在 ConstField 绑定时，要求在代码生成前提前加载数据，因为各语言生成代码依赖已加载的常量成员。
    /// </summary>
    public override bool RequireLoadedDataBeforeCodeGeneration(CustomProcessorContext context)
    {
        return ConstFieldCustomProcessorUtil.GetBindings(context).Count > 0;
    }

    /// <summary>
    /// 将 ConstField 类型名解析为带 marker tag 的 TString。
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
    /// 收集 ConstField 绑定，并将合成字段从常规业务表导出中隐藏。
    /// </summary>
    public override void OnDefAssemblyCreated(CustomProcessorContext context, ref DefAssembly defAssembly)
    {
        var bindings = CollectBindings(defAssembly);
        foreach (var binding in bindings)
        {
            binding.ConstField.RuntimeExport = false;
        }

        context.SetState(ConstFieldCustomProcessorUtil.BindingsStateKey, bindings);
    }

    /// <summary>
    /// 在业务表数据全部可用后，聚合每个常量类对应的导出数据并执行语言无关校验。
    /// </summary>
    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        var bindings = ConstFieldCustomProcessorUtil.GetBindings(context);
        if (bindings.Count == 0)
        {
            context.SetState(ConstFieldCustomProcessorUtil.ClassesStateKey, new List<ConstClassData>());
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

                ValidateBasicIdentifier(constName, $"const member '{classData.FullNameWithTopModule}.{constName}'");
                if (string.Equals(constName, classData.ClassName, StringComparison.Ordinal))
                {
                    throw new Exception($"const member '{classData.FullNameWithTopModule}.{constName}' can't be the same as class name");
                }

                DType value = record.Data.GetField(binding.ValueField.Name);
                if (!binding.ValueField.CType.IsNullable && value == null)
                {
                    throw new Exception($"const class '{classData.FullNameWithTopModule}' member '{constName}' value is null but field '{binding.ValueField.Name}' is not nullable, source:{record.Source}");
                }

                classData.Entries.Add(new ConstEntry
                {
                    Name = constName,
                    ValueField = binding.ValueField,
                    Value = value,
                    Source = record.Source,
                });
            }
        }

        var orderedClasses = classes.Values
            .OrderBy(c => c.FullNameWithTopModule, StringComparer.Ordinal)
            .ToList();
        ValidateDataFileNames(orderedClasses);
        context.SetState(ConstFieldCustomProcessorUtil.ClassesStateKey, orderedClasses);
    }

    /// <summary>
    /// 统一向二进制数据目标（bin）追加 ConstField 字节流文件，避免 C#/C++ 等多语言处理器重复导出。
    /// </summary>
    public override void OnDataTargetGenerated(CustomProcessorContext context, IDataExporter dataExporter, IDataTarget dataTarget, ref OutputFileManifest manifest)
    {
        if (!string.Equals(manifest.TargetName, "bin", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string ext = EnvManager.Current.GetOptionOrDefault(manifest.TargetName, BuiltinOptionNames.OutputDataExtension, false, "bytes");
        foreach (var classData in ConstFieldCustomProcessorUtil.GetClasses(context))
        {
            manifest.AddFile(CreateBinaryOutputFile(classData, ext));
        }
    }

    /// <summary>
    /// 扫描全部表中的 ConstField 声明，并校验其标签与结构约束。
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

                string declaredNamespace = TypeUtil.GetNamespace(classFullName);
                string className = TypeUtil.GetName(classFullName);
                ValidateBasicIdentifier(className, $"const class '{classFullName}'");
                foreach (string nsSegment in declaredNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries))
                {
                    ValidateBasicIdentifier(nsSegment, $"const class namespace '{declaredNamespace}'");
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
    /// 校验语言无关的基础标识符语法。
    /// </summary>
    private static void ValidateBasicIdentifier(string name, string description)
    {
        if (!ConstFieldCustomProcessorUtil.IsValidBasicIdentifier(name))
        {
            throw new Exception($"{description} has invalid identifier '{name}'");
        }
    }

    /// <summary>
    /// 为常量类构建二进制数据文件描述。
    /// </summary>
    private static OutputFile CreateBinaryOutputFile(ConstClassData classData, string fileExt)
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

        public void Accept(DBool type, ByteBuf x) => x.WriteBool(type.Value);

        public void Accept(DByte type, ByteBuf x) => x.WriteByte(type.Value);

        public void Accept(DShort type, ByteBuf x) => x.WriteShort(type.Value);

        public void Accept(DInt type, ByteBuf x) => x.WriteInt(type.Value);

        public void Accept(DLong type, ByteBuf x) => x.WriteLong(type.Value);

        public void Accept(DFloat type, ByteBuf x) => x.WriteFloat(type.Value);

        public void Accept(DDouble type, ByteBuf x) => x.WriteDouble(type.Value);

        public void Accept(DEnum type, ByteBuf x) => x.WriteInt(type.Value);

        public void Accept(DString type, ByteBuf x) => x.WriteString(type.Value);

        public void Accept(DDateTime type, ByteBuf x) => x.WriteLong(type.UnixTimeOfCurrentContext());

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

        public void Accept(DArray type, ByteBuf x) => WriteList(type.Datas, x);

        public void Accept(DList type, ByteBuf x) => WriteList(type.Datas, x);

        public void Accept(DSet type, ByteBuf x) => WriteList(type.Datas, x);

        public void Accept(DMap type, ByteBuf x)
        {
            x.WriteSize(type.DataMap.Count);
            foreach (var pair in type.DataMap)
            {
                pair.Key.Apply(this, x);
                pair.Value.Apply(this, x);
            }
        }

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
