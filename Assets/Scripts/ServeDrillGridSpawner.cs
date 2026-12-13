#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

public static class ServeDrillGridSpawner
{
    [MenuItem("Padel/Spawn Serve Drill Grid")]
    private static void Spawn()
    {
        GameObject prefab = Selection.activeObject as GameObject;
        if (prefab == null || PrefabUtility.GetPrefabAssetType(prefab) == PrefabAssetType.NotAPrefab)
        {
            Debug.LogError("Select the 'Serve Drill Environment' prefab in the Project window first.");
            return;
        }
        foreach (int x in new[] { -20, 0, 20 })
        foreach (int z in new[] { -50, -25, 0, 25, 50 })
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            go.transform.position = new Vector3(x, 0f, z);
            Undo.RegisterCreatedObjectUndo(go, "Spawn serve drill");
        }
    }
}
#endif