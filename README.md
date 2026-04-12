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
- **分层设计**：`Luban.Core`（语言无关接口）/ `Luban.CSharp`（C# 生成实现），支持扩展到其他目标语言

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

- 在 `__tables__.xlsx` 的 tags 列声明，导表生成 `partial` 文件
- 运行时 `CfgXxx.字典名[key]` 直接查找，无需遍历 `DataList.Where()`
- 支持 `one`（一对一）/ `list`（一对多）两种模式，key nullable 时自动跳过 null 行
- 基于 `partial void` 注入，无声明时编译器消除调用，零开销

### ConstField — 静态常量类提炼

- 在字段 type 列声明，将配置行的指定字段值提炼为 C# 静态常量类
- 与配表同步，导表后常量自动更新，IDE 全程类型检查和跳转
- 多表共用同一 `class` 时自动合并，走 `ByteBuf` 协议复用原生 `loader`

---

## 项目结构

```
SourceCode/src/
├── Luban.Core/
│   └── CustomProcessor/
│       ├── CustomProcessorBase.cs          # 生命周期基类
│       ├── CustomProcessorManager.cs       # 注册 & Dispatch
│       ├── CustomProcessorContext.cs       # 跨 Processor 状态容器
│       ├── ICustomFieldLoadContext.cs      # 数据加载 hook 上下文接口
│       ├── ConstDict/                      # ConstDict 公共工具（语言无关）
│       ├── ConstField/                     # ConstField 公共工具（语言无关）
│       └── L10n/                           # l10n 公共工具（语言无关）
└── Luban.CSharp/
    └── CustomProcessor/
        ├── ConstDict/ConstDictCustomProcessor.cs
        ├── ConstField/ConstFieldCustomProcessor.cs
        └── L10n/L10nCustomProcessor.cs

client/Assets/Scripts/l10n/
├── UIText.cs                               # 封装 TMP，含静态文本 + 复制防呆
└── Editor/
    └── L10nPrefabScanner.cs                # Prefab 扫描 & 回写编辑器工具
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
