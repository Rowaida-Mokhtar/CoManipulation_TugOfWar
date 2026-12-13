#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Menu: Tug Of War > Clean Up Old Menu In All Scenes.
/// The very first (local, two-players-on-one-keyboard) prototype had a menu canvas: name inputs for
/// Player 1 / Player 2, a START GAME and a PLAY AGAIN button, and a result text that says
/// "PLAYER A LOSES!" by default. The networked game does not use the inputs or buttons, so they are
/// switched off in every scene. The result text is KEPT, because the game still shows its status
/// messages there ("Walk to your glowing circle", "YOU WIN!", ...); only its default text is cleared
/// so "PLAYER A LOSES!" never appears. Each scene is opened, cleaned and saved.
/// </summary>
public static class CleanUpOldMenu
{
    [MenuItem("Tug Of War/Clean Up Old Menu In All Scenes")]
    public static void Run()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        string current = EditorSceneManager.GetActiveScene().path;

        int scenes = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Scenes" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            TugOfWarController c = Object.FindAnyObjectByType<TugOfWarController>();
            if (c == null) continue;

            bool changed = false;
            foreach (GameObject go in new[] { c.player1NameObject, c.player2NameObject, c.startGameButtonObject, c.playAgainButtonObject })
                changed |= Hide(go);
            if (c.player1NameInput != null) changed |= Hide(c.player1NameInput.gameObject);
            if (c.player2NameInput != null) changed |= Hide(c.player2NameInput.gameObject);

            if (c.losingMessage != null && (c.losingMessage.text != "" || c.losingMessage.gameObject.activeSelf))
            {
                Undo.RecordObject(c.losingMessage, "Clear result text");
                c.losingMessage.text = "";
                c.losingMessage.gameObject.SetActive(false); // the game switches it on when it has a message
                EditorUtility.SetDirty(c.losingMessage);
                changed = true;
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                scenes++;
            }
        }

        if (!string.IsNullOrEmpty(current) && System.IO.File.Exists(current))
            EditorSceneManager.OpenScene(current, OpenSceneMode.Single);

        EditorUtility.DisplayDialog("Clean Up Old Menu",
            scenes > 0 ? $"Cleaned the old menu in {scenes} scene(s)." : "Nothing left to clean.", "OK");
    }

    private static bool Hide(GameObject go)
    {
        if (go == null || !go.activeSelf) return false;
        go.SetActive(false);
        EditorUtility.SetDirty(go);
        return true;
    }
}
#endif
