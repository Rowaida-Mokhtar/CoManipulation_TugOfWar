using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Jump;

/// <summary>
/// The XR Interaction Toolkit starter rig makes the player jump with the A / X button.
/// Jumping is not part of the game (and moved players off their spot), so it is switched off
/// in every scene, including scenes loaded when switching games. No setup needed.
/// </summary>
public static class DisableJumping
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Hook()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    // Fast Enter Play Mode does not raise sceneLoaded for the scene that is already open.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AfterFirstScene() => TurnOff();

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => TurnOff();

    private static void TurnOff()
    {
        foreach (JumpProvider jump in Object.FindObjectsByType<JumpProvider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (jump.enabled)
            {
                jump.enabled = false;
                Debug.Log("DisableJumping: jump (A / X button) switched off on " + jump.gameObject.name);
            }
    }
}
