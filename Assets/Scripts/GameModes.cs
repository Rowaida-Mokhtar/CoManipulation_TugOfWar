using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The game modes (= study conditions) and switching between them during a session.
/// Only the host loads a scene; NGO then loads the same scene on the other PC, the connection stays
/// open and the players (with their chosen characters) carry over. Switching is only allowed between
/// rounds. Used by the mode podiums at the start area (players) and by the host keys 1/2/3.
/// </summary>
public static class GameModes
{
    public struct Mode
    {
        public string scene, title, tagline;
        public Color color;
    }

    public static readonly Mode[] All =
    {
        new Mode { scene = "OpposingChest", title = "Opposing Chest", tagline = "Pull the chest to YOUR side!", color = new Color(0.71f, 0.33f, 0.11f) },
        new Mode { scene = "CoopChest",     title = "Coop Chest",     tagline = "Rescue one chest together",   color = new Color(0.18f, 0.44f, 0.58f) },
        new Mode { scene = "Baseline",      title = "Baseline",       tagline = "Each rescues a chest, as a team", color = new Color(0.30f, 0.50f, 0.36f) },
    };

    public static string CurrentScene => SceneManager.GetActiveScene().name;

    /// <summary>True between rounds (switching in the middle of a round is not allowed).</summary>
    public static bool CanSwitchNow =>
        NetworkTugOfWar.Instance == null || NetworkTugOfWar.Instance.State == NetworkTugOfWar.MatchState.Waiting;

    /// <summary>Host only: load this mode's scene for everyone. Returns true if the switch started.</summary>
    public static bool LoadOnServer(string scene)
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer || nm.SceneManager == null)
        {
            Debug.LogWarning("GameModes: only the host can switch the game (start or join a session first).");
            return false;
        }
        if (!CanSwitchNow)
        {
            Debug.Log("GameModes: a round is running - switch after the round.");
            return false;
        }
        if (scene == CurrentScene)
        {
            Debug.Log($"GameModes: already playing {scene}.");
            return false;
        }

        SceneEventProgressStatus status = nm.SceneManager.LoadScene(scene, LoadSceneMode.Single);
        Debug.Log($"GameModes: switching to {scene} ({status}).");
        return status == SceneEventProgressStatus.Started;
    }
}
