- [README 中文](./README.md)
- [README English](./README_EN.md)

# LubanProcessor

[![license](http://img.shields.io/badge/license-MIT-blue.svg?style=flat-square)](https://opensource.org/licenses/MIT)
[![luban](https://img.shields.io/badge/based%20on-Luban-orange?style=flat-square)](https://github.com/focus-creative-games/luban)
[![unity](https://img.shields.io/badge/Unity-2021%2B-black?style=flat-square)](https://unity.com/)

A **CustomProcessor plugin framework** for [Luban](https://github.com/focus-creative-games/luban), along with a Unity-side l10n automation pipeline.

Implements three project-level customizations via lifecycle hooks — **auto l10n Id assignment & bidirectional writeback**, **runtime multi-key index dictionaries**, and **config field extraction into static constant classes** — without modifying a single line of Luban's core code.

---

## Features

### CustomProcessor Framework

- **Zero-intrusion**: No changes to Luban core. All extensions are mounted as plugins
- **Lifecycle hooks**: Covers the full pipeline — schema parse → data load → code gen → data gen → file save
- **Self-registration**: Annotate with `[CustomProcessorAttribute]`, discovered by reflection automatically
- **Cross-processor communication**: `CustomProcessorContext` key-value state store + code injection slots into native generated files
- **Layered design**: `Luban.Core` (language-agnostic parsing, validation & unified `bin` emission at `Priority = 200+`) / `Luban.CSharp` / `Luban.Cpp` / `Luban.Lua` (target-specific code & module generation at `Priority = 100`), with native C#, C++, and Lua support

### l10n — Auto Id Assignment

- **Auto assign**: Writers fill in text only; `Id` column stays empty and is written back after generation
- **Bidirectional writeback**: EPPlus writes Id values in-place into business Excel files
- **Text reuse**: Same text across tables automatically reuses the same Id; no duplicate translation
- **Change detection**: Modified text triggers `l10n.xlsx` status column to be marked "needs retranslation"
- **Two-phase commit**: All files are built in memory first, then flushed atomically — no partial-write corruption
- **File lock fallback**: If Excel is open, a temporary negative Id is assigned so generation continues; correct Id is written on next run
- **Segment isolation**: Business table Ids start at 1; Prefab static text Ids start at 900000 — never cross-reused

### l10n — Unity Prefab Static Text Automation

- **One-click scan**: Menu `Tools / L10n / Scan Prefab Static Text Ids` scans all Prefabs automatically
- **Seamless pipeline**: After scan, `gen.bat` is launched automatically; Ids are written back to Prefab components on completion
- **Copy-paste guard**: Detects `Ctrl+D` duplication via `m_LocalIdentifierInFile`; auto-resets Id on copied components
- **Prefab Stage protection**: Dirty Prefab Stage is force-saved before scan; Stage runtime clone is also updated during writeback

### ConstDict — Runtime Multi-Key Index Dictionaries

- Declared in `__tables__.xlsx` tags column; automatically emits target-specific implementations:
  - **C# (`cs-bin`)**: Generates standalone `CfgXxx.ConstDict.cs` partial files supporting `ctor` / `resolve` and `ref` projections
  - **C++ (`cpp-sharedptr-bin`)**: Injects table members and `getXxx()` accessors via template injection slots
  - **Lua (`lua-lua` + `lua-module` / `lua`)**: Precomputes deterministic lookup tables at generation time (plain fields, `@row`, and cross-table `ref` projections), embedded into `cfg_*_data.lua` or emitted as standalone `*_const_dict.lua`
- Supports `one` (1:1) and `list` (1:N) modes; nullable keys auto-skip null rows

### ConstField — Static Constant Class Extraction

- Declared in a field's type column; extracts config row values into target-native constant definitions:
  - **C# (`cs-bin`)**: Generates `DefXxx.cs` static classes + `.bytes`, reusing native `ByteBuf` `loader`
  - **C++ (`cpp-sharedptr-bin`)**: Generates `DefXxx.h` / `DefXxx.cpp` + `.bytes`, auto-injected into `Tables.h` / `Tables.cpp`
  - **Lua (`lua-lua`)**: Generates standalone lowercase `snake_case.lua` literal modules (e.g. `def_planet.lua`), alongside standalone enum modules (e.g. `def_language.lua`) for direct per-module `require`
- Multiple tables sharing the same `class` name are automatically merged with unified core-layer validation

---

## Project Structure

```
SourceCode/src/
├── Luban.Core/
│   └── CustomProcessor/
│       ├── CustomProcessorBase.cs              # Lifecycle base class
│       ├── CustomProcessorManager.cs           # Registration & dispatch (by Priority desc)
│       ├── CustomProcessorContext.cs           # Cross-processor state & target queries
│       ├── CustomProcessorCodeInjectionSlotNames.cs
│       ├── ICustomFieldLoadContext.cs          # Data load hook context interface
│       ├── ConstDict/                          # Core models & validation (Priority = 200)
│       ├── ConstField/                         # Core models, validation & bin emit (Priority = 210)
│       └── L10n/                               # l10n shared utilities (language-agnostic)
├── Luban.CSharp/
│   └── CustomProcessor/
│       ├── CSharpCustomProcessorUtil.cs
│       ├── ConstDict/CSharpConstDictCustomProcessor.cs
│       ├── ConstField/CSharpConstFieldCustomProcessor.cs
│       └── L10n/L10nCustomProcessor.cs
├── Luban.Cpp/
│   └── CustomProcessor/
│       ├── CppCustomProcessorUtil.cs
│       ├── ConstDict/CppConstDictCustomProcessor.cs
│       └── ConstField/CppConstFieldCustomProcessor.cs
└── Luban.Lua/
    ├── DataTarget/
    │   └── LuaModuleDataTarget.cs              # Style-aligned -d lua-module target
    └── CustomProcessor/
        ├── LuaCustomProcessorUtil.cs
        ├── ConstDict/LuaConstDictCustomProcessor.cs
        ├── ConstField/LuaConstFieldCustomProcessor.cs
        ├── Enum/LuaEnumCustomProcessor.cs
        └── Module/LuaTablesModuleCustomProcessor.cs

client/Assets/Scripts/l10n/
├── UIText.cs                                   # TMP wrapper with static text + copy guard
└── Editor/
    └── L10nPrefabScanner.cs                    # Prefab scan & writeback editor tool
```

---

## Quick Start

### 1. Configure gen.bat

```bat
dotnet exec "%LUBAN_DLL%" ^
    -t client -c cs-bin -d bin ^
    --conf "%CONF_FILE%" ^
    -x outputCodeDir=%OUTPUT_CODE_DIR% ^
    -x outputDataDir=%OUTPUT_DATA_DIR% ^
    -x l10n.file=Datas/l10n.xlsx ^
    -x l10n.sheet=l10n ^
    -x l10n.scanInputFile=Datas/.cache/L10nScanInput.json ^
    -x l10n.scanOutputFile=Datas/.cache/L10nScanOutput.json
```

### 2. Use l10n Type in Excel

Set `##type` to `l10n`. Each l10n field expands into two sub-columns: `Id` and `Text`. Leave `Id` empty — it will be filled and written back automatically:

```
##var    | Name          | Description
##type   | l10n          | l10n
         | Id  | Text    | Id  | Text
row      |     | Moon    |     | Terrestrial planet
```

### 3. Configure ConstDict

In the tags column of `__tables__.xlsx`, options separated by `#` inside parentheses:

```
#ConstDict.1=(class=Layer2Id#key=Layer#value=Id#mode=list)
#ConstDict.2=(class=ToastById#key=Id#value=@row#mode=one#conflict=first)
```

| Option | Required | Description |
|--------|----------|-------------|
| `class` | ✓ | Generated dictionary property name |
| `key` | ✓ | Key field name |
| `value` | ✓ | Value field name; `@row` means the whole row instance |
| `mode` | ✓ | `one` / `list` |
| `conflict` | | Duplicate key strategy: `error` (default) / `first` / `last` |
| `phase` | | Build timing: `ctor` (default) / `resolve` (after ResolveRef) |

### 4. Configure ConstField

In the field's type column. The column value is the constant name; `value` specifies which field provides the constant value:

```
ConstField#class=DefToast#value=Id
```

### 5. Prefab Static Text

1. Use `UIText` for text components. Check `Is Static` in Inspector. Type the text directly. Leave `Static Text Key` as `0`
2. After finishing the UI, click **「Tools / L10n / Scan Prefab Static Text Ids」** — scan, export, and writeback all happen automatically

---

## Adding a New Processor

```csharp
// Step 1: Create a Util class under Luban.Core/CustomProcessor/ (language-agnostic constants and recognition logic)

// Step 2: Create the Processor under Luban.CSharp/CustomProcessor/
[CustomProcessorAttribute("my-feature", Priority = 200)]
public sealed class MyCustomProcessor : CustomProcessorBase
{
    public override void OnDefAssemblyCreated(CustomProcessorContext ctx, ref DefAssembly assembly)
    {
        // Collect declarations and store in context
        ctx.SetState("my-feature.data", collectedData);
    }

    public override void OnCodeTargetGenerated(CustomProcessorContext ctx, ICodeTarget target, ref OutputFileManifest manifest)
    {
        // Retrieve from context and generate partial file
        ctx.TryGetState("my-feature.data", out var data);
    }
}

// Step 3: Run gen.bat — the framework discovers it via reflection, no framework code changes needed
```

The only two touch points with Luban core are: the `Dispatch()` calls in `DefaultPipeline.cs`, and `TitleRowFieldLoadContext`'s access to `RowColumnSheet` / `TitleRow`. On version upgrades, only these two need verification — all business logic remains untouched.

---

## Dependencies

| Dependency | Version | Purpose |
|------------|---------|---------|
| [Luban](https://github.com/focus-creative-games/luban) | Latest | Export core |
| [EPPlus](https://github.com/EPPlusSoftware/EPPlus) | 8.x | Excel read/write (l10n writeback) |
| Unity | 2022+ | Prefab scan editor tool |
| TextMeshPro | — | UIText base class |
| Newtonsoft.Json | — | Prefab Scanner JSON serialization |

---

## Documentation

- [Luban Official Documentation](https://www.datable.cn/)
- [Luban Repository](https://github.com/focus-creative-games/luban)

---

## License

MIT
