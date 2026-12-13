using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Keeps ONE NetworkManager while the game switches between condition scenes.
///
/// Every condition scene contains a NetworkManager (with the Host/Join panel), saved SWITCHED OFF.
/// When a scene loads and no NetworkManager is running yet (the first scene you press Play in, or the
/// first scene of a build), this switches that scene's NetworkManager on; it then survives scene loads.
/// Scenes loaded later (switching game) keep theirs switched off and it is removed quietly, so it never
/// starts and never disturbs the running connection.
///
/// Fallback: if a scene still has its NetworkManager switched ON, the extra one is switched off and
/// removed as soon as it is created.
/// </summary>
public static class NetworkManagerKeeper
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Hook()
    {
        NetworkManager.OnInstantiated -= OnNewManager;
        NetworkManager.OnInstantiated += OnNewManager;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    /// <summary>
    /// The scene that is open when Play starts does not always send "sceneLoaded" (e.g. with fast
    /// "Enter Play Mode" settings), so also check every scene that is already loaded once it is ready.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CheckOpenScenes()
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.isLoaded) OnSceneLoaded(s, LoadSceneMode.Single);
        }
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            NetworkManager nm = root.GetComponentInChildren<NetworkManager>(true);
            if (nm == null || nm.gameObject.activeSelf) continue;

            if (NetworkManager.Singleton == null)
            {
                nm.gameObject.SetActive(true); // the first scene: this becomes the session's manager
            }
            else
            {
                // A game switch: one is already running. This one never started, so removing it is silent.
                Object.Destroy(nm.gameObject);
            }
        }
    }

    private static void OnNewManager(NetworkManager created)
    {
        NetworkManager keep = NetworkManager.Singleton;
        if (keep == null || keep == created) return; // the first one: it becomes the session's manager

        Debug.Log($"NetworkManagerKeeper: keeping the running NetworkManager; switching off the extra one in scene '{created.gameObject.scene.name}'.");
        created.gameObject.SetActive(false); // before its OnEnable: it never registers itself
    }
}
