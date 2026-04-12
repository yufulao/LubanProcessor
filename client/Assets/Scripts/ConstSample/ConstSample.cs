using Luban;
using UnityEngine;

public class ConstSample : MonoBehaviour
{
    public static Tables Tables;
    
    
    private void Start()
    {
        Tables = new Tables(LoadByteBuf);
        UseConst();
    }


    private void UseConst()
    {
        // ConstField
        var planetNameMoon = DefPlanet.MOON;
        var rowCfgPlanetMoon = Tables.CfgPlanet.GetOrDefault(planetNameMoon);
        Debug.LogError($"ConstField, {rowCfgPlanetMoon}");
        
        // ConstDict
        Debug.LogError("================================================");
        foreach (var kvp in Tables.CfgPlanet.PlanetType2Id)
        {
            for (var i = 0; i < kvp.Value.Count; i++)
            {
                Debug.LogError($"PlanetType2Id, {kvp.Key}   {i}   {kvp.Value[i]}");
            }
        }
        
        Debug.LogError("================================================");
        foreach (var kvp in Tables.CfgPlanet.PlanetType2RowCfg)
        {
            for (var i = 0; i < kvp.Value.Count; i++)
            {
                Debug.LogError($"PlanetType2RowCfg, {kvp.Key}   {i}   {kvp.Value[i]}");
            }
        }
        
        Debug.LogError("================================================");
        foreach (var kvp in Tables.CfgPlanet.PlanetType2Ref)
        {
            Debug.LogError($"PlanetType2Ref, {kvp.Key}   {kvp.Value}");
        }
    }
    
    private static ByteBuf LoadByteBuf(string file)
    {
        return new ByteBuf(LoadAssetSync<TextAsset>($"Assets/Res/Config/{file}.bytes").bytes);
    }
    
#if UNITY_EDITOR
    private static T LoadAssetSync<T>(string path) where T : UnityEngine.Object
    {
        return UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
    }
#endif
}