// Copyright 2025 Code Philosophy
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using Luban.CodeFormat;
using Luban.CodeTarget;
using Luban.Cpp.TemplateExtensions;
using Luban.CustomProcessor;
using Luban.Defs;
using Luban.Tmpl;
using Scriban;
using Scriban.Runtime;

namespace Luban.Cpp.CodeTarget;

public abstract class CppCodeTargetBase : TemplateCodeTargetBase
{
    public override string FileHeader => CommonFileHeaders.AUTO_GENERATE_C_LIKE;

    protected override string FileSuffixName => "cpp";

    protected override ICodeStyle DefaultCodeStyle => CodeFormatManager.Ins.CppDefaultCodeStyle;

    protected override string GetFileNameWithoutExtByTypeName(string name)
    {
        return name.Replace('.', '/');
    }

    private static readonly HashSet<string> s_preservedKeyWords = new HashSet<string>
    {
        // cpp preserved key words
        "alignas", "alignof", "and", "and_eq", "asm", "atomic_cancel", "atomic_commit", "atomic_noexcept",
        "auto", "bitand", "bitor", "bool", "break", "case", "catch", "char", "char8_t", "char16_t", "char32_t",
        "class", "compl", "concept", "const", "consteval", "constexpr", "constinit", "const_cast", "continue",
        "co_await", "co_return", "co_yield", "decltype", "default", "delete", "do", "double", "dynamic_cast",
        "else", "enum", "explicit", "export", "extern", "false", "float", "for", "friend", "goto", "if", "import",
        "inline", "int", "long", "module", "mutable", "namespace", "new", "noexcept", "not", "not_eq", "nullptr",
        "operator", "or", "or_eq", "private", "protected", "public", "reflexpr", "register", "reinterpret_cast",
        "requires", "return", "short", "signed", "sizeof", "static", "static_assert", "static_cast", "struct",
        "switch", "synchronized", "template", "this", "thread_local", "throw", "true", "try", "typedef", "typeid",
        "typename", "union", "unsigned", "using", "virtual", "void", "volatile", "wchar_t", "while", "xor", "xor_eq"
    };

    protected override IReadOnlySet<string> PreservedKeyWords => s_preservedKeyWords;

    protected override void OnCreateTemplateContext(TemplateContext ctx)
    {
        ctx.PushGlobal(new CppTemplateExtension());
    }

    private OutputFile GenerateSchemaHeader(GenerationContext ctx, string outputFileName)
    {
        var enumTasks = new List<Task<string>>();
        foreach (var @enum in ctx.ExportEnums)
        {
            enumTasks.Add(Task.Run(() =>
            {
                var writer = new CodeWriter();
                GenerateEnum(ctx, @enum, writer);
                return writer.ToResult(null);
            }));
        }

        var beanTasks = new List<Task<string>>();
        foreach (var bean in ctx.ExportBeans)
        {
            beanTasks.Add(Task.Run(() =>
            {
                var writer = new CodeWriter();
                GenerateBean(ctx, bean, writer);
                return writer.ToResult(null);
            }));
        }

        var tableTasks = new List<Task<string>>();
        foreach (var table in ctx.ExportTables)
        {
            tableTasks.Add(Task.Run(() =>
            {
                var writer = new CodeWriter();
                GenerateTable(ctx, table, writer);
                return writer.ToResult(null);
            }));
        }

        var tablesWriter = new CodeWriter();
        GenerateTables(ctx, ctx.ExportTables, tablesWriter);


        Task.WaitAll(enumTasks.ToArray());
        Task.WaitAll(beanTasks.ToArray());
        Task.WaitAll(tableTasks.ToArray());

        var template = GetTemplate("schema_h");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__enum_codes", string.Join('\n', enumTasks.Select(t => t.Result))},
            { "__bean_codes", string.Join('\n', beanTasks.Select(t => t.Result))},
            { "__table_codes", string.Join('\n', tableTasks.Select(t => t.Result))},
            { "__tables_code", tablesWriter.ToResult(null)},
            { "__beans", ctx.ExportBeans},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var schemaHeader = new CodeWriter();
        schemaHeader.Write(template.Render(tplCtx));

        return CreateOutputFile(outputFileName, schemaHeader.ToResult(FileHeader));
    }

    private OutputFile GenerateSchemaCpp(GenerationContext ctx, List<DefBean> beans, string schemaHeaderFileName, string outputFileName)
    {
        var template = GetTemplate("schema_cpp");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__beans", beans},
            { "__schema_header_file", schemaHeaderFileName},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var schemaCpp = new CodeWriter();
        schemaCpp.Write(template.Render(tplCtx));

        return CreateOutputFile(outputFileName, schemaCpp.ToResult(FileHeader));
    }

    private string GetHeaderFileName(string fullName)
    {
        return $"{GetFileNameWithoutExtByTypeName(fullName)}.h";
    }

    private string GetSourceFileName(string fullName)
    {
        return $"{GetFileNameWithoutExtByTypeName(fullName)}.cpp";
    }

    private OutputFile GenerateSplitTablesHeader(GenerationContext ctx, string outputFileName)
    {
        var template = GetTemplate("tables_h");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__tables", ctx.ExportTables},
            { "__table_header_files", ctx.ExportTables.Select(table => GetHeaderFileName(table.FullName)).ToList()},
            { "__custom_processor_tables_header_include_lines", ctx.CustomProcessorContext?.GetCodeInjectionLines(Name, CustomProcessorCodeInjectionSlotNames.TablesHeaderIncludes) ?? Array.Empty<string>()},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(outputFileName, writer.ToResult(FileHeader));
    }

    private OutputFile GenerateSplitTablesCpp(GenerationContext ctx, string headerFileName, string outputFileName)
    {
        var template = GetTemplate("tables_cpp");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__tables", ctx.ExportTables},
            { "__tables_header_file", headerFileName},
            { "__custom_processor_tables_constructor_lines", ctx.CustomProcessorContext?.GetCodeInjectionLines(Name, Luban.CustomProcessor.CustomProcessorCodeInjectionSlotNames.TablesConstructor) ?? Array.Empty<string>()},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(outputFileName, writer.ToResult(FileHeader));
    }

    private OutputFile GenerateSplitEnumHeader(GenerationContext ctx, DefEnum @enum)
    {
        var enumWriter = new CodeWriter();
        GenerateEnum(ctx, @enum, enumWriter);

        var template = GetTemplate("enum_h");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__enum", @enum},
            { "__enum_code", enumWriter.ToResult(null)},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(GetHeaderFileName(@enum.FullName), writer.ToResult(FileHeader));
    }

    private OutputFile GenerateSplitBeanHeader(GenerationContext ctx, DefBean bean)
    {
        var beanWriter = new CodeWriter();
        GenerateBean(ctx, bean, beanWriter);

        var template = GetTemplate("bean_h");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__bean", bean},
            { "__beans", ctx.ExportBeans},
            { "__bean_code", beanWriter.ToResult(null)},
            { "__enum_header_files", ctx.ExportEnums.Select(@enum => GetHeaderFileName(@enum.FullName)).ToList()},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(GetHeaderFileName(bean.FullName), writer.ToResult(FileHeader));
    }

    private OutputFile GenerateSplitBeanCpp(GenerationContext ctx, DefBean bean)
    {
        var template = GetTemplate("bean_cpp");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__bean", bean},
            { "__bean_header_file", GetHeaderFileName(bean.FullName)},
            { "__bean_header_files", ctx.ExportBeans.Select(item => GetHeaderFileName(item.FullName)).ToList()},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(GetSourceFileName(bean.FullName), writer.ToResult(FileHeader));
    }

    private OutputFile GenerateSplitTableHeader(GenerationContext ctx, DefTable table)
    {
        var tableWriter = new CodeWriter();
        GenerateTable(ctx, table, tableWriter);

        var template = GetTemplate("table_h");
        var tplCtx = CreateTemplateContext(template);
        var extraEnvs = new ScriptObject
        {
            { "__ctx", ctx},
            { "__top_module", ctx.Target.TopModule },
            { "__table", table},
            { "__table_code", tableWriter.ToResult(null)},
            { "__value_bean_header_file", GetHeaderFileName(table.ValueTType.DefBean.FullName)},
            { "__enum_header_files", ctx.ExportEnums.Select(@enum => GetHeaderFileName(@enum.FullName)).ToList()},
            { "__code_style", CodeStyle},
        };
        tplCtx.PushGlobal(extraEnvs);
        var writer = new CodeWriter();
        writer.Write(template.Render(tplCtx));
        return CreateOutputFile(GetHeaderFileName(table.FullName), writer.ToResult(FileHeader));
    }

    public override void Handle(GenerationContext ctx, OutputFileManifest manifest)
    {
        if (!TemplateManager.Ins.TryGetTemplate($"{TemplateDir}/tables_h", out _))
        {
            string schemaHeaderFile = EnvManager.Current.GetOptionOrDefault(Name, "outputHeaderFile", true, "schema.h");
            string schemaCppFile = EnvManager.Current.GetOptionOrDefault(Name, "outputCppFile", true, "schema.cpp");
            manifest.AddFile(GenerateSchemaHeader(ctx, schemaHeaderFile));
            manifest.AddFile(GenerateSchemaCpp(ctx, ctx.ExportBeans, schemaHeaderFile, schemaCppFile));
            return;
        }

        manifest.AddFile(GenerateSplitTablesHeader(ctx, "Tables.h"));
        manifest.AddFile(GenerateSplitTablesCpp(ctx, "Tables.h", "Tables.cpp"));

        foreach (var @enum in ctx.ExportEnums)
        {
            manifest.AddFile(GenerateSplitEnumHeader(ctx, @enum));
        }

        var beanTasks = ctx.ExportBeans.Select(bean => Task.Run(() =>
        {
            return new[]
            {
                GenerateSplitBeanHeader(ctx, bean),
                GenerateSplitBeanCpp(ctx, bean),
            };
        })).ToList();

        var tableTasks = ctx.ExportTables.Select(table => Task.Run(() =>
        {
            return GenerateSplitTableHeader(ctx, table);
        })).ToList();

        Task.WaitAll(beanTasks.ToArray());
        Task.WaitAll(tableTasks.ToArray());

        foreach (var task in beanTasks)
        {
            foreach (var file in task.Result)
            {
                manifest.AddFile(file);
            }
        }

        foreach (var task in tableTasks)
        {
            manifest.AddFile(task.Result);
        }
    }
}
