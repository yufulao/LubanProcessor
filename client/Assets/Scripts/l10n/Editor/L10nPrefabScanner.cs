// ******************************************************************
//@file         L10nPrefabScanner.cs
//@brief        扫描所有prefab中的UIText静态文本，分配L10n id并回写
//@author       yufulao, yufulao@qq.com
//@createTime   2026.04.07 00:00:00
// ******************************************************************

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class L10nPrefabScanner
{
    public const string L10N_SCAN_INPUT_JSON = "L10nScanInput.json";
    public const string L10N_SCAN_OUTPUT_JSON = "L10nScanOutput.json";
    private const string DESIGN_ROOT = "../../design";
    private const string GEN_BAT = "../../design/gen.bat";
    private const string CACHE_DIR = "../../design/Datas/.cache";
    private const string MENU_PATH = "Tools/L10n/扫描Prefab分配静态文本Id";
    private const string GEN_DONE_FLAG = "gen.done";
    private const string TEMP_CMD_SCRIPT = "l10n_gen.cmd";
    private static string DesignRoot => Path.GetFullPath($"{Application.dataPath}/{DESIGN_ROOT}");
    private static string GenBat => Path.GetFullPath($"{Application.dataPath}/{GEN_BAT}");
    private static string CacheDir => Path.GetFullPath($"{Application.dataPath}/{CACHE_DIR}");
    private static string DoneFlag => $"{CacheDir}/{GEN_DONE_FLAG}";
    private static string TempCmdScript => $"{CacheDir}/{TEMP_CMD_SCRIPT}";


    [MenuItem(MENU_PATH)]
    public static void ScanAndAssign()
    {
        try
        {
            EnsureCurrentPrefabStageSaved();
            EditorUtility.DisplayProgressBar("L10n扫描", "收集静态文本...", 0.1f);
            var entries = CollectEntries();
            EditorUtility.ClearProgressBar();

            if (entries.Count == 0)
            {
                ClearInputJson();
                EditorUtility.DisplayDialog("L10n扫描", "未找到isStatic=true且text非空的UIText。", "确定");
                return;
            }

            ValidateEntries(entries);
            WriteInputJson(entries);

            if (!EditorUtility.DisplayDialog("L10n扫描",
                    $"已收集 {entries.Count} 条静态文本。\n\n点击确定将启动导表终端，导表完成后自动回写Prefab。",
                    "确定", "取消"))
            {
                return;
            }

            LaunchGenBat();
        }
        catch (Exception e)
        {
            EditorUtility.ClearProgressBar();
            UnityEngine.Debug.LogError($"[L10nPrefabScanner] {e.Message}\n{e.StackTrace}");
            EditorUtility.DisplayDialog("L10n扫描 错误", e.Message, "确定");
        }
    }

    /// <summary>
    /// 扫描前先保存当前打开的 prefab stage，避免未保存的文本修改未参与扫描。
    /// 保存失败时直接中止扫描。
    /// </summary>
    private static void EnsureCurrentPrefabStageSaved()
    {
        var prefabStage = PrefabStageUtility.GetCurrentPrefabStage();
        if (prefabStage == null)
        {
            AssetDatabase.SaveAssets();
            return;
        }

        var prefabRoot = prefabStage.prefabContentsRoot;
        if (prefabRoot == null)
        {
            throw new Exception("[L10nPrefabScanner] 当前 PrefabStage 没有有效的 prefabContentsRoot，已中止扫描。");
        }

        if (!prefabRoot.scene.isDirty)
        {
            AssetDatabase.SaveAssets();
            return;
        }

        if (string.IsNullOrEmpty(prefabStage.assetPath))
        {
            throw new Exception("[L10nPrefabScanner] 当前 PrefabStage 缺少有效的 assetPath，已中止扫描。");
        }

        bool savedSuccessfully;
        string saveFailureReason = null;
        try
        {
            AssetDatabase.SaveAssets();
            PrefabUtility.SaveAsPrefabAsset(prefabRoot, prefabStage.assetPath, out savedSuccessfully);
            AssetDatabase.SaveAssets();
        }
        catch (Exception ex)
        {
            savedSuccessfully = false;
            saveFailureReason = $"{ex.GetType().Name}: {ex.Message}";
            if (ex.InnerException != null)
            {
                saveFailureReason += $"\nInner: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}";
            }
        }

        if (!savedSuccessfully || prefabRoot.scene.isDirty)
        {
            var reason = string.IsNullOrEmpty(saveFailureReason)
                ? "Unity 未返回异常，但保存后 Prefab 仍未成功落盘。请检查 Console 中的 Prefab 保存报错。"
                : saveFailureReason;
            throw new Exception(
                $"[L10nPrefabScanner] 当前 Prefab 强制保存失败，已中止扫描。\n" +
                $"Prefab: {prefabStage.assetPath}\n" +
                $"原因: {reason}\n" +
                $"SaveAsPrefabAsset返回: {savedSuccessfully}\n" +
                $"保存后SceneDirty: {prefabRoot.scene.isDirty}");
        }
    }

    /// <summary>
    /// 写临时cmd脚本，用start开前台窗口执行gen.bat，完成后写done标记，注册update轮询
    /// </summary>
    private static void LaunchGenBat()
    {
        Directory.CreateDirectory(CacheDir);

        // 清理上次标记
        if (File.Exists(DoneFlag))
        {
            File.Delete(DoneFlag);
        }

        // 写临时cmd脚本：执行gen.bat，完成后写done标记
        File.WriteAllText(TempCmdScript,
            "@echo off\r\n" +
            $"cd /d \"{DesignRoot}\"\r\n" +
            $"call \"{GenBat}\"\r\n" +
            $"echo done > \"{DoneFlag}\"\r\n",
            Encoding.UTF8);

        // 照抄MCP：用start开独立前台窗口，父进程立即退出
        var psi = new ProcessStartInfo("cmd.exe",
            $"/c start \"L10n导表\" cmd.exe /c \"{TempCmdScript}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = DesignRoot
        };

        Process.Start(psi);

        // 注册update轮询done标记
        EditorApplication.update += PollGenDone;
        UnityEngine.Debug.Log("[L10nPrefabScanner] 导表终端已启动，等待完成...");
    }

    /// <summary>
    /// 轮询done标记文件，完成后执行回写
    /// </summary>
    private static void PollGenDone()
    {
        if (!File.Exists(DoneFlag))
        {
            return;
        }

        EditorApplication.update -= PollGenDone;
        File.Delete(DoneFlag);

        if (File.Exists(TempCmdScript))
        {
            File.Delete(TempCmdScript);
        }

        try
        {
            EditorUtility.DisplayProgressBar("L10n扫描", "读取导表结果，回写Prefab...", 0.7f);
            var results = ReadOutputJson();
            WriteBackToPrefabs(results);

            EditorUtility.ClearProgressBar();
            EditorUtility.DisplayDialog("L10n扫描", $"完成。共回写 {results.Count} 条id。", "确定");
        }
        catch (Exception e)
        {
            EditorUtility.ClearProgressBar();
            UnityEngine.Debug.LogError($"[L10nPrefabScanner] 回写失败: {e.Message}\n{e.StackTrace}");
            EditorUtility.DisplayDialog("L10n扫描 错误", e.Message, "确定");
        }
    }

    /// <summary>
    /// 扫描所有prefab，收集isStatic=true且text非空的UIText
    /// oldId==0或oldId小于PREFAB_ID_START：需要分配新id
    /// oldId>=PREFAB_ID_START：已分配，传入用于校验originStr是否变更
    /// </summary>
    private static List<ScanEntry> CollectEntries()
    {
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        var entries = new List<ScanEntry>();
        var guids = AssetDatabase.FindAssets("t:Prefab");

        foreach (var guid in guids)
        {
            var prefabPath = AssetDatabase.GUIDToAssetPath(guid);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
            {
                continue;
            }

            var uiTexts = prefab.GetComponentsInChildren<UIText>(true);
            foreach (var uiText in uiTexts)
            {
                var so = new SerializedObject(uiText);
                var isStaticProp = so.FindProperty("isStatic");
                var keyProp = so.FindProperty("staticTextKey");

                if (isStaticProp == null || keyProp == null)
                {
                    continue;
                }

                if (!isStaticProp.boolValue || string.IsNullOrEmpty(uiText.text))
                {
                    continue;
                }

                entries.Add(new ScanEntry
                {
                    PrefabPath = prefabPath,
                    ComponentPath = GetComponentPath(uiText.transform),
                    Text = uiText.text,
                    OldId = keyProp.intValue,
                });
            }
        }

        return entries;
    }

    /// <summary>
    /// 校验entries中是否存在同id不同text的冲突，存在则抛异常
    /// </summary>
    private static void ValidateEntries(List<ScanEntry> entries)
    {
        var idToText = new Dictionary<int, string>();
        var errors = new StringBuilder();

        foreach (var entry in entries)
        {
            if (entry.OldId == 0)
            {
                continue;
            }

            if (!idToText.TryGetValue(entry.OldId, out var existingText))
            {
                idToText[entry.OldId] = entry.Text;
                continue;
            }

            if (existingText == entry.Text)
            {
                continue;
            }

            errors.AppendLine($"id={entry.OldId} 文本冲突: '{existingText}' vs '{entry.Text}'  ({entry.PrefabPath}/{entry.ComponentPath})");
        }

        if (errors.Length == 0)
        {
            return;
        }

        throw new Exception($"发现静态文本id冲突，请先修复后重试：\n{errors}");
    }

    /// <summary>
    /// 清理残留的输入JSON，避免手动导表时PostProcessor读取旧数据
    /// </summary>
    private static void ClearInputJson()
    {
        var inputPath = $"{CacheDir}/{L10N_SCAN_INPUT_JSON}";
        if (!File.Exists(inputPath))
        {
            return;
        }

        File.Delete(inputPath);
    }

    /// <summary>
    /// 将收集结果写入输入JSON
    /// </summary>
    private static void WriteInputJson(List<ScanEntry> entries)
    {
        Directory.CreateDirectory(CacheDir);
        var json = JsonConvert.SerializeObject(entries, Formatting.Indented);
        File.WriteAllText($"{CacheDir}/{L10N_SCAN_INPUT_JSON}", json, Encoding.UTF8);
    }

    /// <summary>
    /// 读取PostProcessor输出的结果JSON
    /// </summary>
    private static List<IdResult> ReadOutputJson()
    {
        var outputPath = $"{CacheDir}/{L10N_SCAN_OUTPUT_JSON}";
        if (!File.Exists(outputPath))
        {
            throw new FileNotFoundException($"结果JSON未生成: {outputPath}");
        }

        return JsonConvert.DeserializeObject<List<IdResult>>(
            File.ReadAllText(outputPath)) ?? new List<IdResult>();
    }

    /// <summary>
    /// 将分配好的id回写到对应prefab的UIText组件
    /// </summary>
    private static void WriteBackToPrefabs(List<IdResult> results)
    {
        using var suppressScope = UIText.SuppressStaticKeyResetScope();
        var grouped = new Dictionary<string, List<IdResult>>();
        foreach (var result in results)
        {
            if (!grouped.TryGetValue(result.PrefabPath, out var list))
            {
                list = new List<IdResult>();
                grouped[result.PrefabPath] = list;
            }

            list.Add(result);
        }

        foreach (var (prefabPath, list) in grouped)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
            {
                UnityEngine.Debug.LogWarning($"[L10nPrefabScanner] 找不到prefab: {prefabPath}");
                continue;
            }

            var allUITexts = prefab.GetComponentsInChildren<UIText>(true);
            var pathToUIText = new Dictionary<string, UIText>();
            foreach (var uiText in allUITexts)
            {
                pathToUIText[GetComponentPath(uiText.transform)] = uiText;
            }

            var currentPrefabStage = PrefabStageUtility.GetCurrentPrefabStage();
            Dictionary<string, UIText> stagePathToUIText = null;
            if (currentPrefabStage != null &&
                string.Equals(NormalizeAssetPath(currentPrefabStage.assetPath), NormalizeAssetPath(prefabPath),
                    StringComparison.OrdinalIgnoreCase) &&
                currentPrefabStage.prefabContentsRoot != null)
            {
                stagePathToUIText = new Dictionary<string, UIText>();
                var stageUITexts = currentPrefabStage.prefabContentsRoot.GetComponentsInChildren<UIText>(true);
                foreach (var uiText in stageUITexts)
                {
                    stagePathToUIText[GetComponentPath(uiText.transform)] = uiText;
                }
            }

            var dirty = false;
            var stageDirty = false;
            foreach (var result in list)
            {
                if (!pathToUIText.TryGetValue(result.ComponentPath, out var uiText))
                {
                    UnityEngine.Debug.LogWarning($"[L10nPrefabScanner] 找不到节点: {result.ComponentPath} in {prefabPath}");
                    continue;
                }

                var so = new SerializedObject(uiText);
                so.FindProperty("staticTextKey").intValue = result.Id;
                var localIdProp = so.FindProperty("m_LocalIdentifierInFile");
                var boundLocalIdProp = so.FindProperty("editorBoundLocalId");
                if (localIdProp != null && boundLocalIdProp != null)
                {
                    boundLocalIdProp.longValue = localIdProp.longValue;
                }

                so.ApplyModifiedPropertiesWithoutUndo();
                dirty = true;

                if (stagePathToUIText != null &&
                    stagePathToUIText.TryGetValue(result.ComponentPath, out var stageUIText))
                {
                    var stageSo = new SerializedObject(stageUIText);
                    stageSo.FindProperty("staticTextKey").intValue = result.Id;
                    var stageLocalIdProp = stageSo.FindProperty("m_LocalIdentifierInFile");
                    var stageBoundLocalIdProp = stageSo.FindProperty("editorBoundLocalId");
                    if (stageLocalIdProp != null && stageBoundLocalIdProp != null)
                    {
                        stageBoundLocalIdProp.longValue = stageLocalIdProp.longValue;
                    }

                    stageSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(stageUIText);
                    stageDirty = true;
                }
            }

            if (!dirty)
            {
                continue;
            }

            EditorUtility.SetDirty(prefab);
            PrefabUtility.SavePrefabAsset(prefab);

            if (stageDirty)
            {
                ActiveEditorTracker.sharedTracker.ForceRebuild();
            }
        }
    }

    /// <summary>
    /// 获取节点在prefab内的相对路径
    /// </summary>
    private static string GetComponentPath(Transform t)
    {
        var sb = new StringBuilder(t.name);
        var parent = t.parent;
        while (parent != null && parent.parent != null)
        {
            sb.Insert(0, parent.name + "/");
            parent = parent.parent;
        }

        return sb.ToString();
    }

    private static string NormalizeAssetPath(string path)
    {
        return path?.Replace('\\', '/');
    }

    private class ScanEntry
    {
        [JsonProperty("prefabPath")]
        public string PrefabPath { get; set; }

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; }

        [JsonProperty("text")]
        public string Text { get; set; }

        [JsonProperty("oldId")]
        public int OldId { get; set; }
    }

    private class IdResult
    {
        [JsonProperty("prefabPath")]
        public string PrefabPath { get; set; }

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; }

        [JsonProperty("id")]
        public int Id { get; set; }
    }
}
