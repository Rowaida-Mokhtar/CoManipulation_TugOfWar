#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Menu: Tug Of War > Remove Old Mirror From All Scenes.
/// The character choice now happens at a table beside the gate (CharacterStation), so the old mirror board
/// by the gate is deleted from every scene in Assets/Scenes. Each scene is opened, cleaned and saved.
/// </summary>
public static class RemoveOldMirror
{
    [MenuItem("Tug Of War/Remove Old Mirror From All Scenes")]
    public static void Run()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        string current = EditorSceneManager.GetActiveScene().path;

        int removed = 0, scenes = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Scenes" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            int here = 0;
            foreach (GameObject rootObj in scene.GetRootGameObjects())
                foreach (MirrorStation m in rootObj.GetComponentsInChildren<MirrorStation>(true))
                {
                    Object.DestroyImmediate(m.gameObject);
                    here++;
                }
            if (here > 0)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                removed += here;
                scenes++;
            }
        }

        if (!string.IsNullOrEmpty(current))
            EditorSceneManager.OpenScene(current, OpenSceneMode.Single);

        EditorUtility.DisplayDialog("Remove Old Mirror",
            removed > 0 ? $"Removed the mirror from {scenes} scene(s)." : "No mirror found in any scene.", "OK");
    }
}
#endif
