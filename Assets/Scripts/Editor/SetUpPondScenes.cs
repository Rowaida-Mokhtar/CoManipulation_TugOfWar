#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Menus: Tug Of War > Set Up Cooperative Chest Scene / Set Up Race Chest Scene.
/// Run each one in its own COPY of the tug-of-war scene (CoopChest.unity / RaceChest.unity), never the original.
/// - Moves Player A and Player B side by side on the shore where Player A stood, both facing the pond
///   (identical layout in both pond scenes).
/// - Puts the right game on the TugOfWarManager (and removes the other one if it is there).
///   The chests, docks and ropes are built at runtime.
/// - Adds the scene to the Build Settings.
/// Safe to run again.
/// </summary>
public static class SetUpPondScenes
{
    private const float Spacing = 1.8f; // metres between the two players

    [MenuItem("Tug Of War/Set Up Cooperative Chest Scene")]
    public static void SetUpCoop() => Run<CoopChestGame, RaceChestGame>("coop", "Cooperative Chest");

    [MenuItem("Tug Of War/Set Up Race Chest Scene")]
    public static void SetUpRace() => Run<RaceChestGame, CoopChestGame>("race", "Race Chest");

    private const string RaceScenePath = "Assets/Scenes/RaceChest.unity";
    private const string TeamRescueScenePath = "Assets/Scenes/Baseline.unity";

    /// <summary>
    /// Copies the race scene (players already side by side at the pond) to Baseline.unity, swaps the
    /// race for the Team Rescue baseline (own chest each, one shared goal, no winner), saves it and adds
    /// it to the Build Settings. The race scene itself is not changed.
    /// </summary>
    [MenuItem("Tug Of War/Create Baseline Scene (Team Rescue)")]
    public static void CreateTeamRescue()
    {
        const string title = "Baseline (Team Rescue)";
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(TeamRescueScenePath) == null)
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(RaceScenePath) == null)
            {
                EditorUtility.DisplayDialog(title, "Could not find " + RaceScenePath +
                    ". Set up the race scene first (Tug Of War > Set Up Race Chest Scene).", "OK");
                return;
            }
            if (!AssetDatabase.CopyAsset(RaceScenePath, TeamRescueScenePath))
            {
                EditorUtility.DisplayDialog(title, "Could not copy the race scene.", "OK");
                return;
            }
        }

        var scene = EditorSceneManager.OpenScene(TeamRescueScenePath, OpenSceneMode.Single);
        TugOfWarController controller = Object.FindAnyObjectByType<TugOfWarController>();
        if (controller == null)
        {
            EditorUtility.DisplayDialog(title, "No TugOfWarController found in the Baseline scene.", "OK");
            return;
        }

        foreach (PondChestGame g in controller.GetComponents<PondChestGame>())
            if (!(g is TeamRescueGame)) Object.DestroyImmediate(g, true);
        if (controller.GetComponent<TeamRescueGame>() == null)
            controller.gameObject.AddComponent<TeamRescueGame>();

        var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        if (!list.Exists(s => s.path == TeamRescueScenePath))
        {
            list.Add(new EditorBuildSettingsScene(TeamRescueScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        EditorUtility.DisplayDialog(title,
            "Baseline scene (Team Rescue) is ready and open.\n\nEach player pulls their own chest; the team succeeds only " +
            "if both chests are on the dock within 30 s. No winner, no loser. The race scene was not changed.", "OK");
    }

    private const string TugScenePath = "Assets/Scenes/TugOfWarPrototype_NetworkTest.unity";
    private const string OpposingScenePath = "Assets/Scenes/OpposingChest.unity";

    /// <summary>
    /// Copies the tug-of-war scene to OpposingChest.unity, adds the chest visual (chest in the middle,
    /// one rope from its front and one from its back), saves it and adds it to the Build Settings.
    /// The original tug-of-war scene is not changed. Players stay facing each other across the pond.
    /// </summary>
    [MenuItem("Tug Of War/Create Opposing Chest Scene")]
    public static void CreateOpposing()
    {
        const string title = "Opposing Chest";
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(OpposingScenePath) == null)
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(TugScenePath) == null)
            {
                EditorUtility.DisplayDialog(title, "Could not find " + TugScenePath + " (the old rope-only scene was deleted). OpposingChest.unity already exists, so this menu is no longer needed.", "OK");
                return;
            }
            if (!AssetDatabase.CopyAsset(TugScenePath, OpposingScenePath))
            {
                EditorUtility.DisplayDialog(title, "Could not copy the tug-of-war scene.", "OK");
                return;
            }
        }

        var scene = EditorSceneManager.OpenScene(OpposingScenePath, OpenSceneMode.Single);
        TugOfWarController controller = Object.FindAnyObjectByType<TugOfWarController>();
        if (controller == null)
        {
            EditorUtility.DisplayDialog(title, "No TugOfWarController found in OpposingChest.", "OK");
            return;
        }

        // Only the chest visual: no cooperative/race game in this scene.
        foreach (PondChestGame g in controller.GetComponents<PondChestGame>())
            Object.DestroyImmediate(g, true);
        if (controller.GetComponent<OpposingChestVisual>() == null)
            controller.gameObject.AddComponent<OpposingChestVisual>();

        var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        if (!list.Exists(s => s.path == OpposingScenePath))
        {
            list.Add(new EditorBuildSettingsScene(OpposingScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        EditorUtility.DisplayDialog(title,
            "OpposingChest scene is ready and open.\n\nPress Play to see the chest in the pond with a rope " +
            "from its front and its back. The original tug-of-war scene was not changed.", "OK");
    }

    private static void Run<TGame, TOther>(string sceneHint, string title)
        where TGame : PondChestGame where TOther : PondChestGame
    {
        TugOfWarController controller = Object.FindAnyObjectByType<TugOfWarController>();
        if (controller == null || controller.playerA == null || controller.playerB == null)
        {
            EditorUtility.DisplayDialog(title, "Open a copy of the tug-of-war scene first.", "OK");
            return;
        }

        var scene = controller.gameObject.scene;
        if (scene.name.ToLower().Contains("tugofwar"))
        {
            EditorUtility.DisplayDialog(title,
                $"The open scene is '{scene.name}', the tug-of-war game.\n\n" +
                "This would turn it into a chest game. Open the CoopChest or RaceChest scene instead.", "OK");
            return;
        }
        if (!scene.name.ToLower().Contains(sceneHint) &&
            !EditorUtility.DisplayDialog(title,
                $"The open scene is '{scene.name}'.\nThis moves the players for the {title} game.\n\n" +
                "Only do this in the right COPY of the scene. Continue?", "Continue", "Cancel"))
            return;

        // Player positions: only move them if they are not already side by side
        // (running it twice must not shift them again).
        Vector3 pondCentre = controller.pondLossZone != null
            ? controller.pondLossZone.bounds.center
            : controller.playerB.position;
        if (!AlreadySideBySide(controller, pondCentre))
        {
            Vector3 shore = controller.playerA.position;
            Vector3 forward = pondCentre - shore; forward.y = 0f;
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward); // facing the pond: A on the left, B on the right
            Quaternion facing = Quaternion.LookRotation(forward, Vector3.up);

            Undo.RecordObject(controller.playerA, "Place Player A");
            Undo.RecordObject(controller.playerB, "Place Player B");
            controller.playerA.SetPositionAndRotation(shore - right * (Spacing * 0.5f), facing);
            controller.playerB.SetPositionAndRotation(shore + right * (Spacing * 0.5f), facing);
        }

        GameObject manager = controller.gameObject;
        TOther other = manager.GetComponent<TOther>();
        if (other != null) Undo.DestroyObjectImmediate(other);
        TGame game = manager.GetComponent<TGame>();
        if (game == null) game = Undo.AddComponent<TGame>(manager);

        // Build Settings: add this scene once.
        var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        if (!list.Exists(s => s.path == scene.path) && !string.IsNullOrEmpty(scene.path))
        {
            list.Add(new EditorBuildSettingsScene(scene.path, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        EditorUtility.SetDirty(game);
        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = controller.playerA.gameObject;
        SceneView.lastActiveSceneView?.FrameSelected();

        EditorUtility.DisplayDialog(title,
            "Done!\n\n- Player A and Player B stand side by side on the shore, facing the pond.\n" +
            $"- {typeof(TGame).Name} is on TugOfWarManager (chests, docks and ropes appear in Play mode).\n" +
            "- The scene is in the Build Settings.\n\nPress Ctrl+S to save the scene.", "OK");
    }

    // Side by side = close together (tug-of-war spots are ~11 m apart, across the pond)
    // AND the pond is clearly in front of them, not between them.
    private static bool AlreadySideBySide(TugOfWarController c, Vector3 pondCentre)
    {
        Vector3 ab = c.playerB.position - c.playerA.position; ab.y = 0f;
        Vector3 toPond = pondCentre - (c.playerA.position + c.playerB.position) * 0.5f; toPond.y = 0f;
        if (ab.magnitude > Spacing * 2f || toPond.magnitude < 1f) return false;
        return Mathf.Abs(Vector3.Dot(ab.normalized, toPond.normalized)) < 0.3f;
    }
}
#endif
