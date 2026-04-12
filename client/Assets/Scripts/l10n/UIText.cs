// ******************************************************************
//@file         UIText.cs
//@brief        TMP text包装
//@author       yufulao, yufulao@qq.com
//@createTime   2026.03.21 21:50:49 
// ******************************************************************

using System.Text;
using TMPro;
using UnityEngine;
#if UNITY_EDITOR
using Unity.Collections;
using System;
using UnityEditor;
#endif

public class UIText : TextMeshProUGUI, ISerializationCallbackReceiver
{
    [SerializeField]
    private bool isStatic;
    [SerializeField] [ReadOnly]
    private int staticTextKey;
#if UNITY_EDITOR
    // 编辑器里用于识别“这是不是复制出来的新组件”。
    // 复制组件/GO时会连同这个值一起被拷贝，但新的组件会拿到新的 local file id。
    [SerializeField] [HideInInspector]
    private long editorBoundLocalId;
    [SerializeField] [HideInInspector]
    private string editorTrackingGuid;

    private static int _suppressStaticKeyResetCounter;
    [NonSerialized]
    private bool _editorSyncQueued;
#endif

    protected override void Awake()
    {
        base.Awake();
        if (!Application.isPlaying)
        {
            return;
        }

        if (isStatic && staticTextKey == 0 && !string.IsNullOrEmpty(text))
        {
            Debug.LogError($"有静态文本未分配id, {gameObject.name}, {text}");
            return;
        }
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        if (!Application.isPlaying)
        {
#if UNITY_EDITOR
            QueueEditorSync();
#endif
        }
    }

    public void OnBeforeSerialize()
    {
#if UNITY_EDITOR
        if (Application.isPlaying || !isStatic)
        {
            return;
        }

        if (string.IsNullOrEmpty(editorTrackingGuid))
        {
            editorTrackingGuid = Guid.NewGuid().ToString("N");
        }
#endif
    }

    public void OnAfterDeserialize()
    {
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        if (Application.isPlaying)
        {
            return;
        }

        QueueEditorSync();
    }

    public static IDisposable SuppressStaticKeyResetScope()
    {
        return new StaticKeyResetScope();
    }

    public string EditorTrackingGuid => editorTrackingGuid;

    public void EditorEnsureTrackingGuid()
    {
        if (Application.isPlaying || !isStatic)
        {
            return;
        }

        if (!string.IsNullOrEmpty(editorTrackingGuid))
        {
            return;
        }

        var soSelf = new SerializedObject(this);
        soSelf.FindProperty(nameof(editorTrackingGuid)).stringValue = Guid.NewGuid().ToString("N");
        soSelf.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(this);
    }

    public void EditorResetDuplicatedStaticKey()
    {
        if (Application.isPlaying || !isStatic)
        {
            return;
        }

        var soSelf = new SerializedObject(this);
        if (staticTextKey != 0)
        {
            Debug.LogWarning($"Reset duplicated static UIText id, {staticTextKey} {gameObject.name} {text}");
            soSelf.FindProperty(nameof(staticTextKey)).intValue = 0;
        }

        soSelf.FindProperty(nameof(editorTrackingGuid)).stringValue = Guid.NewGuid().ToString("N");
        var localIdProp = soSelf.FindProperty("m_LocalIdentifierInFile");
        var currentLocalId = localIdProp?.longValue ?? 0L;
        if (currentLocalId != 0)
        {
            soSelf.FindProperty(nameof(editorBoundLocalId)).longValue = currentLocalId;
        }

        soSelf.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(this);
    }

    private void QueueEditorSync()
    {
        if (_editorSyncQueued)
        {
            return;
        }

        _editorSyncQueued = true;
        EditorApplication.delayCall += RunQueuedEditorSync;
    }

    private void RunQueuedEditorSync()
    {
        _editorSyncQueued = false;
        if (this == null || Application.isPlaying)
        {
            return;
        }

        SyncStaticKeyStateInEditor();
    }

    /// <summary>
    /// 复制 UIText 或其所在 GO 时，新对象会继承旧的 editorBoundLocalId，
    /// 但 Unity 会给它分配新的 local file id。两者不一致时即可稳定识别为“复制品”。
    /// </summary>
    private void SyncStaticKeyStateInEditor()
    {
        EditorEnsureTrackingGuid();
        var soSelf = new SerializedObject(this);
        var localIdProp = soSelf.FindProperty("m_LocalIdentifierInFile");
        var currentLocalId = localIdProp?.longValue ?? 0L;
        if (currentLocalId == 0)
        {
            return;
        }

        if (!isStatic)
        {
            return;
        }

        if (_suppressStaticKeyResetCounter > 0)
        {
            BindEditorLocalId(soSelf, currentLocalId);
            return;
        }

        BindEditorLocalId(soSelf, currentLocalId);
    }

    private void BindEditorLocalId(SerializedObject soSelf, long currentLocalId)
    {
        if (editorBoundLocalId == currentLocalId)
        {
            return;
        }

        soSelf.FindProperty(nameof(editorBoundLocalId)).longValue = currentLocalId;
        soSelf.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(this);
    }

    private sealed class StaticKeyResetScope : IDisposable
    {
        public StaticKeyResetScope()
        {
            _suppressStaticKeyResetCounter++;
        }

        public void Dispose()
        {
            _suppressStaticKeyResetCounter = Mathf.Max(0, _suppressStaticKeyResetCounter - 1);
        }
    }
#endif
}
