// ******************************************************************
//@file         UITextEditor.cs
//@brief        UIText自定义Inspector，在TMP面板顶部插入静态文本字段
//@author       yufulao, yufulao@qq.com
//@createTime   2026.04.07 00:00:00
// ******************************************************************

using TMPro.EditorUtilities;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(UIText), true), CanEditMultipleObjects]
public class UITextEditor : TMP_EditorPanelUI
{
    private static readonly GUIContent LABEL_IS_STATIC = new("静态文本", "勾选后此文本由L10n系统管理，id由扫描工具自动分配");
    private static readonly GUIContent LABEL_STATIC_KEY = new("StaticTextId", "由扫描工具自动分配，勿手动修改");
    private static readonly GUIContent LABEL_RESET_KEY = new("重置", "将 StaticTextId 重置为 0");

    private SerializedProperty _isStaticProp;
    private SerializedProperty _staticTextKeyProp;

    protected override void OnEnable()
    {
        base.OnEnable();
        _isStaticProp = serializedObject.FindProperty("isStatic");
        _staticTextKeyProp = serializedObject.FindProperty("staticTextKey");
    }

    public override void OnInspectorGUI()
    {
        serializedObject.Update();

        EditorGUILayout.Space(4);
        EditorGUILayout.PropertyField(_isStaticProp, LABEL_IS_STATIC);

        if (_isStaticProp.boolValue)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.PropertyField(_staticTextKeyProp, LABEL_STATIC_KEY);
            EditorGUI.EndDisabledGroup();

            if (GUILayout.Button(LABEL_RESET_KEY, GUILayout.Width(52)))
            {
                _staticTextKeyProp.intValue = 0;
            }

            EditorGUILayout.EndHorizontal();
        }

        EditorGUILayout.Space(4);

        serializedObject.ApplyModifiedProperties();

        base.OnInspectorGUI();
    }
}
