using Luban.CustomProcessor;
using Luban.Datas;
using Luban.Types;
using OfficeOpenXml;

namespace Luban.CustomProcessor;

/// <summary>
/// 负责 l10n 字段的 id 分配、l10n 总表维护与业务 xlsx 回写。
///
/// 生命周期：
///   OnGenerationContextCreated  — 读 l10n.xlsx，向 Context state 注入 hook 委托
///   数据加载阶段                — SheetDataCreator 通过 Context state 取到委托，做最薄调用
///   OnDataLoadFinished          — 过期行警告
///   OnGenerationFinished        — 回写业务 xlsx id 列、保存 l10n.xlsx
/// </summary>
[CustomProcessorAttribute("l10n", Priority = 100)]
public sealed class L10nCustomProcessor : CustomProcessorBase
{
    private static readonly NLog.Logger s_logger = NLog.LogManager.GetCurrentClassLogger();

    private const string OptionFamily = "l10n";
    private const string OptionFile = "file";
    private const string OptionSheet = "sheet";
    private const string OptionScanInputFile = "scanInputFile";
    private const string OptionScanOutputFile = "scanOutputFile";

    private const int DataStartRow = 5;
    private const string ColId = "Id";
    private const string ColOriginStr = "OriginStr";
    private const string ColStatus = "Status";
    private const string StatusNeedRetranslate = "待重译";
    private const int PrefabIdStart = 900000;

    private readonly Dictionary<int, int> _idToRow = new();
    private readonly Dictionary<int, string> _idToOriginStr = new();
    private readonly Dictionary<string, int> _existingTextToId = new(StringComparer.Ordinal); // 总表已有文本→id（excel段，加载时建立）
    private readonly HashSet<int> _usedFormalIds = new();
    private int _nextFormalId = 1;
    private int _nextTempId = -1;

    private readonly HashSet<int> _scannedIds = new();
    private readonly Dictionary<int, string> _scannedIdToText = new();
    private readonly Dictionary<string, int> _newTextToFormalId = new(StringComparer.Ordinal); // 本次扫描新分配的文本→id
    private readonly Dictionary<string, List<WriteBackEntry>> _writeBackByFile = new(StringComparer.OrdinalIgnoreCase);

    private bool _l10nTableDirty;
    private ExcelPackage _l10nPackage;
    private ExcelWorksheet _l10nSheet;
    private int _idColIndex = -1;
    private int _originStrColIndex = -1;
    private int _statusColIndex = -1;
    private string _l10nFilePath;
    private string _l10nSheetName;
    private string _scanInputFilePath;
    private string _scanOutputFilePath;

    // Prefab 扫描结果（input → output）
    private List<PrefabScanEntry> _prefabScanEntries;  // 从 input json 读取
    private List<PrefabIdResult> _prefabIdResults;      // 写入 output json

    private sealed class WriteBackEntry
    {
        public string SheetName { get; init; }
        public bool OrientRow { get; init; }   // true=横表, false=纵表
        public int IdCol { get; init; }    // 横表: 1-based EPPlus列; 纵表: 1-based EPPlus行
        public int TextCol { get; init; }  // 横表: 1-based EPPlus列; 纵表: 1-based EPPlus行
        public string Text { get; init; }
        public int NewId { get; init; }
    }

    private sealed class PrefabScanEntry
    {
        [System.Text.Json.Serialization.JsonPropertyName("prefabPath")]
        public string PrefabPath { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("componentPath")]
        public string ComponentPath { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("text")]
        public string Text { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("oldId")]
        public int OldId { get; set; }
    }

    private sealed class PrefabIdResult
    {
        [System.Text.Json.Serialization.JsonPropertyName("prefabPath")]
        public string PrefabPath { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("componentPath")]
        public string ComponentPath { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public int Id { get; set; }
    }

    // ─────────────────────────────────────────────────────────────────
    // 生命周期：GenerationContextCreated — 读 l10n.xlsx 建立内存索引
    // ─────────────────────────────────────────────────────────────────

    public override void OnGenerationContextCreated(CustomProcessorContext context, GenerationContext generationContext)
    {
        var env = EnvManager.Current;
        _l10nFilePath = env.GetOptionOrDefault(OptionFamily, OptionFile, false, string.Empty);
        _l10nSheetName = env.GetOptionOrDefault(OptionFamily, OptionSheet, false, "l10n");

        var scanInput = env.GetOptionOrDefault(OptionFamily, OptionScanInputFile, false, string.Empty);
        var scanOutput = env.GetOptionOrDefault(OptionFamily, OptionScanOutputFile, false, string.Empty);
        if (!string.IsNullOrWhiteSpace(scanInput))
            _scanInputFilePath = ResolveAbsPath(scanInput);
        if (!string.IsNullOrWhiteSpace(scanOutput))
            _scanOutputFilePath = ResolveAbsPath(scanOutput);

        if (string.IsNullOrWhiteSpace(_l10nFilePath))
        {
            s_logger.Warn("[L10n] 未配置 l10n.file，跳过。请在 gen.bat 中加 -x l10n.file=Datas/l10n.xlsx");
            return;
        }

        _l10nFilePath = ResolveAbsPath(_l10nFilePath);
        LoadL10nTable();
        LoadPrefabScanInput();

        s_logger.Info("[L10n] 已初始化，l10n总表：{}（{}条），下一正式id从{}开始",
            _l10nFilePath, _usedFormalIds.Count, _nextFormalId);
    }

    // ─────────────────────────────────────────────────────────────────
    // 类型名解析 hook：将 "l10n" 类型名映射为 TInt + marker tag
    // ─────────────────────────────────────────────────────────────────

    public override bool TryResolveTypeName(string typeName, bool nullable, Dictionary<string, string> tags, out TType result)
    {
        if (!L10nCustomProcessorUtil.IsL10nTypeName(typeName))
        {
            result = null;
            return false;
        }

        L10nCustomProcessorUtil.MarkL10n(tags);
        result = TInt.Create(nullable, tags);
        return true;
    }

    // ─────────────────────────────────────────────────────────────────
    // 字段加载 hook：处理 l10n 双列结构的 id 分配与变更检测
    // ─────────────────────────────────────────────────────────────────

    public override bool TryLoadCustomField(TType type, ICustomFieldLoadContext ctx, out DType result)
    {
        if (!L10nCustomProcessorUtil.IsL10n(type) || _l10nSheet == null)
        {
            result = null;
            return false;
        }

        if (!ctx.HasSubColumn(L10nCustomProcessorUtil.IdSubColumn))
        {
            throw new Exception($"l10n field is missing subcolumn '{L10nCustomProcessorUtil.IdSubColumn}'. file={ctx.FilePath} sheet={ctx.SheetName}");
        }
        if (!ctx.HasSubColumn(L10nCustomProcessorUtil.TextSubColumn))
        {
            throw new Exception($"l10n field is missing subcolumn '{L10nCustomProcessorUtil.TextSubColumn}'. Merge the parent field header across both Id and Text columns. file={ctx.FilePath} sheet={ctx.SheetName}");
        }

        string idText = ctx.GetSubColumnText(L10nCustomProcessorUtil.IdSubColumn);
        if (type.IsNullable && (idText == null || idText == "null"))
        {
            result = null;
            return true;
        }

        int.TryParse(idText, out int currentId);
        string text = ctx.GetSubColumnText(L10nCustomProcessorUtil.TextSubColumn) ?? string.Empty;

        // 文本为空且尚未分配 id → 视为无文本，返回 0（nullable 返回 null）
        if (currentId == 0 && string.IsNullOrEmpty(text))
        {
            result = type.IsNullable ? null : DInt.ValueOf(0);
            return true;
        }

        int finalId = currentId == 0
            ? AssignNewId(ctx.FilePath, ctx.SheetName, text, ctx)
            : TrackAndReturn(currentId, text);

        result = DInt.ValueOf(finalId);
        return true;
    }

    private int TrackAndReturn(int id, string text)
    {
        TrackExistingId(id, text);
        return id;
    }

    // ─────────────────────────────────────────────────────────────────
    // 核心业务：id 分配与 originStr 变更检测
    // ─────────────────────────────────────────────────────────────────

    private int AssignNewId(string filePath, string sheetName, string text, ICustomFieldLoadContext ctx)
    {
        if (string.IsNullOrEmpty(text))
            throw new Exception($"[L10n] AssignNewId 收到空文本，逻辑异常。file={filePath} sheet={sheetName}");

        if (IsExcelOpen(filePath))
        {
            int tempId = _nextTempId--;
            s_logger.Debug("[L10n] 文件打开中，分配临时id={} text='{}' file={}", tempId, text, filePath);
            return tempId;
        }

        int idCol  = ctx.GetSubColumnIndex(L10nCustomProcessorUtil.IdSubColumn);
        int textCol = ctx.GetSubColumnIndex(L10nCustomProcessorUtil.TextSubColumn);
        var absPath = Path.GetFullPath(filePath);

        // 优先查总表已有记录（excel 段）：文本相同直接复用已有 id，并走 TrackExistingId 更新扫描状态
        if (_existingTextToId.TryGetValue(text, out int existingId))
        {
            TrackExistingId(existingId, text);
            if (!_writeBackByFile.TryGetValue(absPath, out var existList0))
            {
                existList0 = new List<WriteBackEntry>();
                _writeBackByFile[absPath] = existList0;
            }
            existList0.Add(new WriteBackEntry { SheetName = sheetName, OrientRow = ctx.OrientRow, IdCol = idCol, TextCol = textCol, Text = text, NewId = existingId });
            s_logger.Info("[L10n] 复用总表已有id={} text='{}' file={}", existingId, text, filePath);
            return existingId;
        }

        // 其次查本次扫描中新分配过的 id
        // 注意：_newTextToFormalId 只存 excel 侧普通分配的 id，prefab 段（≥PrefabIdStart）不会写入此字典
        if (_newTextToFormalId.TryGetValue(text, out int existingFormalId))
        {
            if (existingFormalId >= PrefabIdStart)
                throw new Exception($"[L10n] 逻辑异常：_newTextToFormalId 中存在 prefab 段 id={existingFormalId}，text='{text}'");
            if (!_writeBackByFile.TryGetValue(absPath, out var existList))
            {
                existList = new List<WriteBackEntry>();
                _writeBackByFile[absPath] = existList;
            }
            existList.Add(new WriteBackEntry { SheetName = sheetName, OrientRow = ctx.OrientRow, IdCol = idCol, TextCol = textCol, Text = text, NewId = existingFormalId });
            s_logger.Info("[L10n] 复用本次新分配id={} text='{}' file={}", existingFormalId, text, filePath);
            return existingFormalId;
        }

        int formalId = AllocFormalId();
        _usedFormalIds.Add(formalId);
        _scannedIds.Add(formalId);
        _scannedIdToText[formalId] = text;
        _newTextToFormalId[text] = formalId;

        if (!_writeBackByFile.TryGetValue(absPath, out var list))
        {
            list = new List<WriteBackEntry>();
            _writeBackByFile[absPath] = list;
        }
        list.Add(new WriteBackEntry { SheetName = sheetName, OrientRow = ctx.OrientRow, IdCol = idCol, TextCol = textCol, Text = text, NewId = formalId });

        s_logger.Info("[L10n] WriteBack登记: file={} sheet='{}' idCol={} textCol={} text='{}' newId={}",
            absPath, sheetName, idCol, textCol, text, formalId);

        WriteL10nRow(formalId, text);
        _l10nTableDirty = true;

        s_logger.Info("[L10n] 分配正式id={} text='{}' file={}", formalId, text, filePath);
        return formalId;
    }

    private void TrackExistingId(int id, string text)
    {
        // 记录本次扫描命中
        if (!_scannedIds.Add(id))
        {
            // 同一 id 在本次扫描中出现过——检测 text 冲突
            if (_scannedIdToText.TryGetValue(id, out string prevText) && prevText != text)
            {
                throw new Exception(
                    $"[L10n] id={id} 存在两个不同文本值，请手动修复。\n  文本1: \"{prevText}\"\n  文本2: \"{text}\"");
            }
            return;
        }

        _scannedIdToText[id] = text;

        // originStr 变更检测：id 已有记录且 text 和 originStr 不符
        if (_originStrColIndex > 0 && _idToOriginStr.TryGetValue(id, out string recorded) && recorded != text)
        {
            if (_idToRow.TryGetValue(id, out int l10nRow))
            {
                _l10nSheet.Cells[l10nRow, _originStrColIndex].Value = text;
                if (_statusColIndex > 0)
                    _l10nSheet.Cells[l10nRow, _statusColIndex].Value = StatusNeedRetranslate;
                _idToOriginStr[id] = text;
                _l10nTableDirty = true;
                s_logger.Info("[L10n] originStr变更，标记待重译：id={} '{}' → '{}'", id, recorded, text);
            }
        }

        // id 存在于扫描但不在总表（行被手动删除） → 恢复
        if (!_idToRow.ContainsKey(id) && !string.IsNullOrEmpty(text))
        {
            _usedFormalIds.Add(id);
            WriteL10nRow(id, text);
            _l10nTableDirty = true;
            s_logger.Info("[L10n] l10n行已恢复（手动删除）：id={} text='{}'", id, text);
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // 生命周期：DataLoadFinished — 过期行警告
    // ─────────────────────────────────────────────────────────────────

    public override void OnDataLoadFinished(CustomProcessorContext context, GenerationContext generationContext)
    {
        if (_l10nSheet == null) return;

        foreach (var id in _idToRow.Keys)
        {
            if (id >= PrefabIdStart) continue;  // 不管 Prefab 段
            if (!_scannedIds.Contains(id))
            {
                s_logger.Warn("[L10n] id={} originStr='{}' 本次未被任何业务表引用，可能已过期，请确认后手动删除",
                    id, _idToOriginStr.GetValueOrDefault(id, string.Empty));
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // 生命周期：GenerationFinished — 回写 xlsx
    // ─────────────────────────────────────────────────────────────────

    public override void OnGenerationFinished(CustomProcessorContext context)
    {
        try
        {
            if (_l10nSheet == null) return;
            WriteBackBusinessExcels();
            ProcessPrefabScanEntries();
            if (_l10nTableDirty)
            {
                _l10nPackage.SaveAs(new FileInfo(_l10nFilePath));
                s_logger.Info("[L10n] l10n总表已保存：{}", _l10nFilePath);
            }
        }
        finally
        {
            _l10nPackage?.Dispose();
            _l10nPackage = null;
            _l10nSheet = null;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // 读取 l10n 总表
    // ─────────────────────────────────────────────────────────────────

    private void LoadL10nTable()
    {
        ExcelPackage.License.SetNonCommercialPersonal("Luban");

        bool exists = File.Exists(_l10nFilePath);
        _l10nPackage = exists
            ? new ExcelPackage(new FileInfo(_l10nFilePath))
            : new ExcelPackage();

        _l10nSheet = _l10nPackage.Workbook.Worksheets[_l10nSheetName]
                     ?? _l10nPackage.Workbook.Worksheets.Add(_l10nSheetName);

        EnsureL10nHeader();

        _idColIndex = GetColIndex(ColId);
        _originStrColIndex = GetColIndex(ColOriginStr);
        _statusColIndex = GetColIndex(ColStatus);

        int rows = _l10nSheet.Dimension?.Rows ?? 0;
        for (int row = DataStartRow; row <= rows; row++)
        {
            var idVal = _l10nSheet.Cells[row, _idColIndex].Value;
            if (idVal == null) continue;
            if (!int.TryParse(idVal.ToString(), out int id) || id <= 0) continue;

            _usedFormalIds.Add(id);
            _idToRow[id] = row;

            if (_originStrColIndex > 0)
            {
                var originStr = _l10nSheet.Cells[row, _originStrColIndex].Value?.ToString() ?? string.Empty;
                _idToOriginStr[id] = originStr;
                // 只为 excel 段建立反向索引，prefab 段不参与 excel 侧复用
                if (id < PrefabIdStart && !string.IsNullOrEmpty(originStr))
                    _existingTextToId.TryAdd(originStr, id);
            }

            // 只追踪 Excel 段的最大 id 作为下一个分配起点
            if (id < PrefabIdStart && id >= _nextFormalId)
            {
                _nextFormalId = id + 1;
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────
    // 向 l10n 总表写一行（内存操作，延迟保存）
    // ─────────────────────────────────────────────────────────────────

    private void WriteL10nRow(int id, string originStr)
    {
        // 在 Excel 段内按 id 升序找插入位置
        int rows = _l10nSheet.Dimension?.Rows ?? 0;
        int insertRow = -1;

        for (int r = DataStartRow; r <= rows; r++)
        {
            var val = _l10nSheet.Cells[r, _idColIndex].Value;
            if (val == null) continue;
            if (!int.TryParse(val.ToString(), out int rowId)) continue;

            if (rowId > id)
            {
                insertRow = r;
                break;
            }
        }

        int newRow;
        if (insertRow > 0)
        {
            _l10nSheet.InsertRow(insertRow, 1);
            newRow = insertRow;
            // 修正内存行号索引
            var keys = new List<int>(_idToRow.Keys);
            foreach (var k in keys)
            {
                if (_idToRow[k] >= insertRow)
                    _idToRow[k]++;
            }
        }
        else
        {
            newRow = (rows == 0 ? DataStartRow - 1 : rows) + 1;
        }

        _l10nSheet.Cells[newRow, _idColIndex].Value = id;
        if (_originStrColIndex > 0)
            _l10nSheet.Cells[newRow, _originStrColIndex].Value = originStr;

        _idToRow[id] = newRow;
        _idToOriginStr[id] = originStr;
    }

    // ─────────────────────────────────────────────────────────────────
    // 回写业务 xlsx
    // ─────────────────────────────────────────────────────────────────

    private void WriteBackBusinessExcels()
    {
        if (_writeBackByFile.Count == 0) return;

        // 第一阶段：对所有文件完成内存构建和校验，收集待提交的 package
        // 任何一个文件构建失败，立即 Dispose 所有已打开的 package，不写任何文件
        var pendingPackages = new List<(string FilePath, ExcelPackage Pkg)>();
        try
        {
            foreach (var (filePath, entries) in _writeBackByFile)
            {
                var (pkg, dirty) = BuildWriteBackPackage(filePath, entries);
                if (dirty)
                    pendingPackages.Add((filePath, pkg));
                else
                    pkg.Dispose();
            }
        }
        catch (Exception ex)
        {
            foreach (var (_, pkg) in pendingPackages)
                pkg.Dispose();
            s_logger.Error(ex, "[L10n] 回写预校验失败，所有业务xlsx均未写入");
            throw;
        }

        // 第二阶段：全部构建成功，统一落盘
        foreach (var (filePath, pkg) in pendingPackages)
        {
            try
            {
                pkg.Save();
                s_logger.Info("[L10n] 已回写正式id至：{}", filePath);
            }
            catch (Exception ex)
            {
                s_logger.Error(ex, "[L10n] 回写业务xlsx保存失败：{}", filePath);
                throw;
            }
            finally
            {
                pkg.Dispose();
            }
        }
    }

    /// <summary>
    /// 打开指定 xlsx，将待回写的 id 写入内存中的 ExcelPackage，返回 (package, isDirty)。
    /// 仅操作内存，不调用 Save，校验失败直接抛异常。
    /// </summary>
    private (ExcelPackage Pkg, bool Dirty) BuildWriteBackPackage(string filePath, List<WriteBackEntry> entries)
    {
        var pkg = new ExcelPackage(new FileInfo(filePath));
        bool dirty = false;

        foreach (var group in entries.GroupBy(e => e.SheetName, StringComparer.OrdinalIgnoreCase))
        {
            var ws = string.IsNullOrEmpty(group.Key)
                ? FindFirstValidSheet(pkg)
                : pkg.Workbook.Worksheets[group.Key];
            if (ws == null) { s_logger.Warn("[L10n] 找不到sheet '{}' in {}，跳过", group.Key, filePath); continue; }

            var byColPair = group.GroupBy(e => (e.OrientRow, e.IdCol, e.TextCol));
            int totalRows = ws.Dimension?.Rows ?? 0;
            int totalCols = ws.Dimension?.Columns ?? 0;

            foreach (var colGroup in byColPair)
            {
                bool orientRow = colGroup.Key.OrientRow;
                int idIdx   = colGroup.Key.IdCol;
                int textIdx = colGroup.Key.TextCol;
                if (idIdx <= 0 || textIdx <= 0) continue;

                // 同文本可能出现多次（相同 id），GroupBy 去重后再建字典
                var textToId = colGroup
                    .GroupBy(e => e.Text, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First().NewId, StringComparer.Ordinal);

                s_logger.Info("[L10n] 回写扫描: sheet='{}' orientRow={} idIdx={} textIdx={} 待匹配: [{}]",
                    ws.Name, orientRow, idIdx, textIdx, string.Join(", ", textToId.Keys.Select(k => $"'{k}'")));

                if (orientRow)
                {
                    for (int r = 1; r <= totalRows; r++)
                    {
                        var idVal = ws.Cells[r, idIdx].Value;
                        int.TryParse(idVal?.ToString(), out int existingId);
                        if (existingId != 0) continue;

                        string cellText = ws.Cells[r, textIdx].Value?.ToString() ?? string.Empty;
                        if (string.IsNullOrEmpty(cellText)) continue;
                        s_logger.Info("[L10n]   行{}: cellText='{}' 匹配={}", r, cellText, textToId.ContainsKey(cellText));
                        if (!textToId.TryGetValue(cellText, out int newId)) continue;

                        ws.Cells[r, idIdx].Value = newId;
                        dirty = true;
                    }
                }
                else
                {
                    for (int c = 1; c <= totalCols; c++)
                    {
                        var idVal = ws.Cells[idIdx, c].Value;
                        int.TryParse(idVal?.ToString(), out int existingId);
                        if (existingId != 0) continue;

                        string cellText = ws.Cells[textIdx, c].Value?.ToString() ?? string.Empty;
                        if (string.IsNullOrEmpty(cellText)) continue;
                        s_logger.Info("[L10n]   列{}: cellText='{}' 匹配={}", c, cellText, textToId.ContainsKey(cellText));
                        if (!textToId.TryGetValue(cellText, out int newId)) continue;

                        ws.Cells[idIdx, c].Value = newId;
                        dirty = true;
                    }
                }
            }
        }

        return (pkg, dirty);
    }


    // ─────────────────────────────────────────────────────────────────
    // Prefab 扫描：读 input json，处理后写 output json
    // ─────────────────────────────────────────────────────────────────

    private void LoadPrefabScanInput()
    {
        if (string.IsNullOrEmpty(_scanInputFilePath) || !File.Exists(_scanInputFilePath))
            return;

        var json = File.ReadAllText(_scanInputFilePath, System.Text.Encoding.UTF8);
        _prefabScanEntries = System.Text.Json.JsonSerializer.Deserialize<List<PrefabScanEntry>>(json)
                             ?? new List<PrefabScanEntry>();
        _prefabIdResults = new List<PrefabIdResult>(_prefabScanEntries.Count);
        s_logger.Info("[L10n] 读取Prefab扫描输入：{} 条", _prefabScanEntries.Count);

        // 计算 prefab 段下一个可用 id
        var nextPrefabId = PrefabIdStart;
        foreach (var id in _idToRow.Keys)
        {
            if (id >= PrefabIdStart && id >= nextPrefabId)
                nextPrefabId = id + 1;
        }

        // prefab 段内文本→id 复用表（只在 prefab 段内复用，不复用 excel 段）
        // 先从总表已有 prefab 段记录建立反向索引，与 excel 侧 _existingTextToId 逻辑对称
        var prefabTextToId = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, originStr) in _idToOriginStr)
        {
            if (id >= PrefabIdStart && !string.IsNullOrEmpty(originStr))
                prefabTextToId.TryAdd(originStr, id);
        }

        // 再把本次扫描中已有正式 prefab id 的条目追加/覆盖到复用表（优先用扫描到的最新 id）
        foreach (var entry in _prefabScanEntries)
        {
            if (entry.OldId < PrefabIdStart)
                continue;
            if (string.IsNullOrEmpty(entry.Text))
            {
                s_logger.Warn("[L10n] Prefab条目 text 为空，跳过：prefab={} component={}", entry.PrefabPath, entry.ComponentPath);
                continue;
            }

            TrackExistingId(entry.OldId, entry.Text);

            if (!prefabTextToId.ContainsKey(entry.Text))
                prefabTextToId[entry.Text] = entry.OldId;
        }

        // 再处理所有条目，已有 id 的直接用，需要分配的从复用表或新分配
        foreach (var entry in _prefabScanEntries)
        {
            if (string.IsNullOrEmpty(entry.Text))
            {
                s_logger.Warn("[L10n] Prefab条目 text 为空，跳过分配：prefab={} component={}", entry.PrefabPath, entry.ComponentPath);
                continue;
            }
            int assignedId;
            if (entry.OldId >= PrefabIdStart)
            {
                assignedId = entry.OldId;
            }
            else
            {
                // 同文本在 prefab 段内复用
                if (prefabTextToId.TryGetValue(entry.Text, out int reuseId))
                {
                    assignedId = reuseId;
                    TrackExistingId(assignedId, entry.Text);
                    s_logger.Info("[L10n] Prefab复用id={} text='{}' prefab={}", assignedId, entry.Text, entry.PrefabPath);
                }
                else
                {
                    // 分配新 prefab id
                    while (_usedFormalIds.Contains(nextPrefabId)) nextPrefabId++;
                    assignedId = nextPrefabId++;
                    _usedFormalIds.Add(assignedId);
                    _scannedIds.Add(assignedId);
                    _scannedIdToText[assignedId] = entry.Text;
                    prefabTextToId[entry.Text] = assignedId;
                    WriteL10nRow(assignedId, entry.Text);
                    _l10nTableDirty = true;
                    s_logger.Info("[L10n] Prefab分配id={} text='{}' prefab={}", assignedId, entry.Text, entry.PrefabPath);
                }
            }

            _prefabIdResults.Add(new PrefabIdResult
            {
                PrefabPath = entry.PrefabPath,
                ComponentPath = entry.ComponentPath,
                Id = assignedId
            });
        }
    }

    private void ProcessPrefabScanEntries()
    {
        if (_prefabIdResults == null || _prefabIdResults.Count == 0 || string.IsNullOrEmpty(_scanOutputFilePath))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(_scanOutputFilePath)!);
        var json = System.Text.Json.JsonSerializer.Serialize(_prefabIdResults,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_scanOutputFilePath, json, System.Text.Encoding.UTF8);
        s_logger.Info("[L10n] Prefab扫描结果已写入：{}", _scanOutputFilePath);
    }

    // ─────────────────────────────────────────────────────────────────
    // 辅助方法
    // ─────────────────────────────────────────────────────────────────

    private int AllocFormalId()
    {
        while (_usedFormalIds.Contains(_nextFormalId)) _nextFormalId++;
        return _nextFormalId++;
    }

    private static bool IsExcelOpen(string filePath)
    {
        string lockFile = Path.Combine(Path.GetDirectoryName(filePath) ?? ".", "~$" + Path.GetFileName(filePath));
        return File.Exists(lockFile);
    }

    private void EnsureL10nHeader()
    {
        if (!string.IsNullOrEmpty(_l10nSheet.Cells[1, 1].Value?.ToString())) return;
        _l10nSheet.Cells[1, 1].Value = ColId;
        _l10nSheet.Cells[1, 2].Value = ColOriginStr;
        _l10nSheet.Cells[1, 3].Value = ColStatus;
    }

    private int GetColIndex(string colName)
    {
        int cols = _l10nSheet.Dimension?.Columns ?? 0;
        for (int c = 1; c <= cols; c++)
            if (string.Equals(_l10nSheet.Cells[1, c].Value?.ToString()?.Trim(), colName, StringComparison.OrdinalIgnoreCase))
                return c;
        int newCol = cols == 0 ? 1 : cols + 1;
        _l10nSheet.Cells[1, newCol].Value = colName;
        return newCol;
    }

    private static ExcelWorksheet FindFirstValidSheet(ExcelPackage pkg)
    {
        foreach (var ws in pkg.Workbook.Worksheets)
            if (ws.Dimension != null) return ws;
        return null;
    }


    private static string ResolveAbsPath(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        string confDir = Path.GetDirectoryName(GenerationContext.GetInputDataPath()) ?? ".";
        return Path.GetFullPath(Path.Combine(confDir, path));
    }
}

