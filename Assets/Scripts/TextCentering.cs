using TMPro;
using UnityEngine;

/// <summary>
/// Keeps text made in code (clock sign, character table signs) centred on its board.
/// Text created at runtime was drawn starting at its anchor instead of around it, which pushed it
/// to the side of the board. This measures where the letters actually are and moves the text
/// object so the letters' centre sits exactly on the intended spot, whatever the cause.
/// </summary>
public static class TextCentering
{
    /// <param name="homeLocal">Where the middle of the text should be, in the text's parent space.</param>
    public static void CenterOn(TMP_Text t, Vector3 homeLocal)
    {
        if (t == null) return;
        t.transform.localPosition = homeLocal;
        t.ForceMeshUpdate();
        Bounds b = t.textBounds; // in the text object's own space
        if (b.size.sqrMagnitude < 1e-8f) return;
        Vector3 c = Vector3.Scale(new Vector3(b.center.x, b.center.y, 0f), t.transform.localScale);
        t.transform.localPosition = homeLocal - t.transform.localRotation * c;
    }
}
