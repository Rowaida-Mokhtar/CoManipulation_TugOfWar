using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Helpers for the thesis report pictures.
/// "Frame ..." items move the Scene view to a good angle; "Save Scene View Picture"
/// renders exactly what the Scene view shows (without gizmos) to a PNG in
/// Thesis/SecondInterim/figures. Works in Edit mode and in Play mode (pause first).
/// </summary>
public static class ReportScreenshots
{
    private const string Menu = "Tug Of War/Report Screenshots/";
    private static string FiguresFolder =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Thesis", "SecondInterim", "figures"));

    [MenuItem(Menu + "1. Frame Garden Overview")]
    private static void FrameOverview()
    {
        SceneView view = GetView();
        if (view == null) return;

        var controller = Object.FindAnyObjectByType<TugOfWarController>();
        Vector3 centre = Vector3.zero;
        Vector3 look = Vector3.forward;
        if (controller != null)
        {
            if (controller.pondLossZone != null) centre = controller.pondLossZone.bounds.center;
            else if (controller.playerA != null && controller.playerB != null)
                centre = (controller.playerA.position + controller.playerB.position) * 0.5f;

            if (controller.playerA != null && controller.playerB != null)
            {
                Vector3 ab = controller.playerB.position - controller.playerA.position; ab.y = 0f;
                if (ab.sqrMagnitude > 0.01f) look = Vector3.Cross(ab, Vector3.up).normalized;
            }
        }

        // Size: the garden around the pond (all renderers within 40 m of the centre).
        Bounds b = new Bounds(centre, Vector3.one * 10f);
        foreach (Renderer r in Object.FindObjectsByType<Renderer>())
        {
            if (r is ParticleSystemRenderer) continue;
            if (Vector3.Distance(r.bounds.center, centre) < 40f && r.bounds.size.magnitude < 80f)
                b.Encapsulate(r.bounds);
        }

        Quaternion rot = Quaternion.LookRotation(look) * Quaternion.Euler(50f, 0f, 0f);
        view.drawGizmos = false;
        view.LookAt(b.center, rot, Mathf.Max(b.extents.x, b.extents.z) * 0.9f);
        view.Repaint();
        Debug.Log("[Report] Scene view framed on the garden. Adjust if you like, then use 'Save Scene View Picture'.");
    }

    [MenuItem(Menu + "3. Frame Lobby (Gate Side)")]
    private static void FrameLobby() => FrameObject<GardenLobby>("garden lobby");

    [MenuItem(Menu + "Save Scene View Picture...")]
    private static void SaveSceneView()
    {
        SceneView view = GetView();
        if (view == null) return;

        Directory.CreateDirectory(FiguresFolder);
        string path = EditorUtility.SaveFilePanel("Save report picture", FiguresFolder, "garden_overview", "png");
        if (string.IsNullOrEmpty(path)) return;

        const int w = 1920, h = 1080;
        Camera src = view.camera;
        var go = new GameObject("ReportCapture") { hideFlags = HideFlags.HideAndDontSave };
        Camera cam = go.AddComponent<Camera>();
        cam.CopyFrom(src);
        cam.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
        cam.aspect = (float)w / h;
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.cullingMask = ~0;

        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        var prevActive = RenderTexture.active;
        try
        {
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            Debug.Log("[Report] Saved " + path);
            EditorUtility.RevealInFinder(path);
        }
        finally
        {
            RenderTexture.active = prevActive;
            cam.targetTexture = null;
            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(go);
        }
    }

    private static void FrameObject<T>(string label) where T : Component
    {
        SceneView view = GetView();
        if (view == null) return;
        T target = Object.FindAnyObjectByType<T>();
        if (target == null)
        {
            EditorUtility.DisplayDialog("Report Screenshots", $"No {label} found in the open scene.", "OK");
            return;
        }
        Selection.activeGameObject = target.gameObject;
        view.drawGizmos = false;
        view.FrameSelected();
        view.Repaint();
        Debug.Log($"[Report] Framed the {label}. Right-drag to turn the view, scroll to zoom, then save.");
    }

    private static SceneView GetView()
    {
        SceneView view = SceneView.lastActiveSceneView;
        if (view == null)
        {
            view = EditorWindow.GetWindow<SceneView>();
        }
        if (view == null)
            EditorUtility.DisplayDialog("Report Screenshots", "Open the Scene view tab first.", "OK");
        else
            view.Focus();
        return view;
    }
}
