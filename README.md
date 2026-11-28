- [README 中文](./README.md)
- [README English](./README_EN.md)

# LubanProcessor

[![license](http://img.shields.io/badge/license-MIT-blue.svg?style=flat-square)](https://opensource.org/licenses/MIT)
[![luban](https://img.shields.io/badge/based%20on-Luban-orange?style=flat-square)](https://github.com/focus-creative-games/luban)
[![unity](https://img.shields.io/badge/Unity-2021%2B-black?style=flat-square)](https://unity.com/)

> 📖 **[配套图文说明文档](https://yufulao.cn/posts/1e7b840d/)** — 含流程图、截图和策划使用手册，理解设计思路推荐先看

基于 [Luban](https://github.com/focus-creative-games/luban) 的 **CustomProcessor 插件式扩展框架**，以及配套的 Unity 侧多语言（l10n）自动化管线。

在不修改 Luban 任何核心代码的前提下，通过生命周期 Hook 机制实现三项项目级定制功能：**多语言 Id 自动分配与双向回写**、**运行时多维索引字典**、**配置字段提炼为静态常量类**。

---

## 核心特性

### CustomProcessor 框架

- **零侵入**：Luban 核心代码一行不改，全部扩展以插件形式挂载
- **生命周期 Hook**：覆盖 schema 解析 → 数据加载 → 代码生成 → 数据生成 → 落盘全链路
- **自注册**：`[CustomProcessorAttribute]` 标注即自动注册，新增功能无需改框架
- **跨 Processor 通讯**：`CustomProcessorContext` key-value 状态容器 + 原生文件代码注入槽
- **分层设计**：`Luban.Core`（语言无关核心解析、校验与统一 `bin` 导出，`Priority = 200+`）/ `Luban.CSharp` / `Luban.Cpp` / `Luban.Lua`（各目标语言独立代码与模块生成，`Priority = 100`），原生支持 C#、C++、Lua 多语言扩展

### l10n — 多语言 Id 自动分配

- **自动分配**：策划只填文本，`Id` 列留空，导表后自动写回正式 Id
- **双向回写**：业务 Excel 的 Id 列由 EPPlus 原地写入，无需手动维护
- **文本复用**：同文本跨表自动复用同一 Id，保证翻译不重复
- **变更检测**：文本修改后自动在 `l10n.xlsx` 标记「待重译」
- **两阶段提交**：回写多文件时先全量构建内存再统一落盘，保证原子性
- **文件锁容灾**：Excel 打开时分配临时负数 Id，导表不中断，关闭后重跑写入正式 Id
- **段位隔离**：业务表 Id（1 起）与 Prefab 静态文本 Id（900000 起）物理隔离，互不复用

### l10n — Unity Prefab 静态文本自动化

- **一键扫描**：`Tools / L10n / 扫描Prefab分配静态文本Id` 菜单，自动遍历所有 Prefab
- **无缝联动**：扫描后自动唤起 `gen.bat`，导表完成后自动将 Id 写回 Prefab 组件
- **复制防呆**：基于 `m_LocalIdentifierInFile` 检测 `Ctrl+D` 复制，自动清零复制品 Id，杜绝冲突
- **Prefab Stage 护航**：扫描前强制保存脏数据，回写时同步更新 Stage 内运行时克隆体

### ConstDict — 运行时多维索引字典

- 在 `__tables__.xlsx` 的 tags 列声明，按目标语言自动输出对应实现：
  - **C#（`cs-bin`）**：生成独立 `CfgXxx.ConstDict.cs` partial 文件，零侵入主表模板，支持 `ctor` / `resolve` 与 `ref` 投影
  - **C++（`cpp-sharedptr-bin`）**：通过模板插槽注入表类成员与 `getXxx()` 查询接口
  - **Lua（`lua-lua` + `lua-module` / `lua`）**：导表期预计算确定性索引表（支持普通字段、`@row` 与 `ref` 跨表引用），内嵌进 `cfg_*_data.lua` 或输出独立 `*_const_dict.lua`
- 支持 `one`（一对一）/ `list`（一对多）两种模式，key nullable 时自动跳过 null 行

### ConstField — 静态常量类提炼

- 在字段 type 列声明，将配置行的指定字段值提炼为静态常量定义：
  - **C#（`cs-bin`）**：生成 `DefXxx.cs` 静态类 + `.bytes`，复用原生 `ByteBuf` `loader`
  - **C++（`cpp-sharedptr-bin`）**：生成 `DefXxx.h` / `DefXxx.cpp` + `.bytes`，自动注入 `Tables.h` / `Tables.cpp`
  - **Lua（`lua-lua`）**：生成独立 `snake_case.lua` 纯字面量模块（如 `def_planet.lua`），同时为每个导出枚举生成独立 `def_*.lua`（如 `def_language.lua`），可直接按模块 `require`
- 多表共用同一 `class` 时自动合并，核心层统一校验重复成员名、路径冲突与 `.bytes` 文件名唯一性

---

## 项目结构

```
SourceCode/src/
├── Luban.Core/
│   └── CustomProcessor/
│       ├── CustomProcessorBase.cs              # 生命周期基类
│       ├── CustomProcessorManager.cs           # 注册 & Dispatch（按 Priority 降序）
│       ├── CustomProcessorContext.cs           # 跨 Processor 状态容器 & 目标检测
│       ├── CustomProcessorCodeInjectionSlotNames.cs
│       ├── ICustomFieldLoadContext.cs          # 数据加载 hook 上下文接口
│       ├── ConstDict/                          # ConstDict 核心模型与校验（Priority = 200）
│       ├── ConstField/                         # ConstField 核心模型、校验与统一 bin 导出（Priority = 210）
│       └── L10n/                               # l10n 公共工具（语言无关）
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
    │   └── LuaModuleDataTarget.cs              # 对齐规范的 -d lua-module 导出目标
    └── CustomProcessor/
        ├── LuaCustomProcessorUtil.cs
        ├── ConstDict/LuaConstDictCustomProcessor.cs
        ├── ConstField/LuaConstFieldCustomProcessor.cs
        ├── Enum/LuaEnumCustomProcessor.cs
        └── Module/LuaTablesModuleCustomProcessor.cs

client/Assets/Scripts/l10n/
├── UIText.cs                                   # 封装 TMP，含静态文本 + 复制防呆
└── Editor/
    └── L10nPrefabScanner.cs                    # Prefab 扫描 & 回写编辑器工具
```

---

## 快速上手

### 1. 配置 gen.bat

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

### 2. Excel 使用 l10n 类型

字段 `##type` 填 `l10n`，每个 l10n 字段展开为 `Id` / `Text` 两列子列。`Id` 列留空，导表自动填入并回写：

```
##var    | Name          | Description
##type   | l10n          | l10n
         | Id  | Text    | Id  | Text
数据行   |     | 月球    |     | 类地行星
```

### 3. 配置 ConstDict

在 `__tables__.xlsx` 的 tags 列，括号内用 `#` 分隔选项：

```
#ConstDict.1=(class=Layer2Id#key=Layer#value=Id#mode=list)
#ConstDict.2=(class=ToastById#key=Id#value=@row#mode=one#conflict=first)
```

| 选项 | 必填 | 说明 |
|------|------|------|
| `class` | ✓ | 生成的字典属性名 |
| `key` | ✓ | key 字段名 |
| `value` | ✓ | value 字段名，`@row` 表示整行 |
| `mode` | ✓ | `one` / `list` |
| `conflict` | | key 重复策略：`error`（默认）/ `first` / `last` |
| `phase` | | 构建时机：`ctor`（默认）/ `resolve` |

### 4. 配置 ConstField

在字段的 type 列填写，该列存常量名，`value` 指定常量值来源字段：

```
ConstField#class=DefToast#value=Id
```

### 5. Prefab 静态文本

1. 文字组件使用 `UIText`，Inspector 勾选 `Is Static`，直接输入中文，`Static Text Key` 保持 `0`
2. 拼完界面后点击 **「Tools / L10n / 扫描Prefab分配静态文本Id」**，一键完成扫描、导表、回写

---

## 扩展新 Processor

```csharp
// Step 1：Luban.Core/CustomProcessor/ 下建 Util 类（语言无关常量和识别逻辑）

// Step 2：Luban.CSharp/CustomProcessor/ 下建 Processor
[CustomProcessorAttribute("my-feature", Priority = 200)]
public sealed class MyCustomProcessor : CustomProcessorBase
{
    public override void OnDefAssemblyCreated(CustomProcessorContext ctx, ref DefAssembly assembly)
    {
        // 收集带标记的表和字段声明，存入 context
        ctx.SetState("my-feature.data", collectedData);
    }

    public override void OnCodeTargetGenerated(CustomProcessorContext ctx, ICodeTarget target, ref OutputFileManifest manifest)
    {
        // 从 context 取数据，生成 partial 文件
        ctx.TryGetState("my-feature.data", out var data);
    }
}

// Step 3：跑 gen.bat，框架反射自动发现，无需改任何框架代码
```

Luban 核心与接触面仅有两处：`DefaultPipeline.cs` 中的 `Dispatch()` 调用点，以及 `TitleRowFieldLoadContext` 对 `RowColumnSheet` / `TitleRow` 的访问。版本升级时只需验证这两处，业务逻辑完全不受影响。

---

## 依赖

| 依赖 | 版本 | 用途 |
|------|------|------|
| [Luban](https://github.com/focus-creative-games/luban) | 最新 | 导表核心 |
| [EPPlus](https://github.com/EPPlusSoftware/EPPlus) | 8.x | Excel 读写（l10n 回写） |
| Unity | 2022+ | Prefab 扫描编辑器工具 |
| TextMeshPro | — | UIText 基类 |
| Newtonsoft.Json | — | Prefab Scanner JSON 序列化 |

---

## 文档

详细设计文档、策划使用手册、程序实现原理请参考博客文章：

- [配套图文说明文档（含流程图、截图、策划手册）](https://yufulao.cn/posts/1e7b840d/)
- [Luban 官方文档](https://www.datable.cn/)
- [Luban 仓库](https://github.com/focus-creative-games/luban)

---

## License

MIT
