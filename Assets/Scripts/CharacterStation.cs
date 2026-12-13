using TMPro;
using UnityEngine;

/// <summary>
/// Character choice beside the garden gate (replaces the old mirror board).
///
/// - Players start at the gate (Spawn A / Spawn B), turned to face a small wooden table on the
///   open grass beside the path.
/// - All characters from AvatarCatalog stand on the table as small figurines on a two-step stand.
///   Touch one with either hand to become that character (shared over the network).
///   Your choice stands on a golden ring and turns slowly.
/// - (The green READY signs were removed: players go to a game through the game podiums.)
/// - Character changes are only allowed before a match.
///
/// Added automatically by GardenLobby in every scene, so all conditions start the same way.
/// </summary>
public class CharacterStation : MonoBehaviour
{
    [Header("Table")]
    [Tooltip("Open grass beside the path (measured from garden.glb). The table stands between the gate spawns and this point.")]
    public Vector3 towardOpenGrass = new Vector3(-18.5f, 0f, 11.5f); // table + pedestals go this way from the start points (open lawn)
    [Tooltip("Distance (metres) from the middle of the two start points to the table's front edge.")]
    public float distanceFromStart = 0.45f; // close enough to reach the figurines with an outstretched arm
    public float tableHeight = 0.8f;
    [Tooltip("Trees and bushes of the garden model closer than this (metres) to the start area are hidden, so nothing blocks the table or the game pedestals.")]
    public float clearRadius = 4.5f;

    [Header("Figurines")]
    [Tooltip("Height of each small character on the table (metres).")]
    public float figurineHeight = 0.32f;
    [Tooltip("How close (metres) a hand must come to a figurine to choose it.")]
    public float touchDistance = 0.12f;

    public static CharacterStation Instance { get; private set; }

    private Transform root;                 // on the table top, +Z toward the players
    private Transform[] figurines;
    private Vector3[] figurineHome;
    private float[] figurineScale;
    private bool[] armed;
    private Transform ring;
    private Transform[] readySigns;
    private bool[] readyArmed;

    private const int PerRow = 5;
    private const float Spacing = 0.22f;
    private const float TableDepth = 0.6f;

    private void Awake() => Instance = this;
    private void OnDestroy() { if (Instance == this) Instance = null; }

    private void Start()
    {
        GardenLobby lobby = GetComponent<GardenLobby>();
        if (lobby == null || !lobby.useLobby || lobby.spawnA == null || lobby.spawnB == null)
        {
            Debug.Log("CharacterStation: no lobby start points - no character table.");
            enabled = false;
            return;
        }

        Vector3 start = (lobby.spawnA.position + lobby.spawnB.position) * 0.5f;
        float ground = start.y;
        Vector3 toGrass = towardOpenGrass - start; toGrass.y = 0f;
        toGrass = toGrass.sqrMagnitude > 0.01f ? toGrass.normalized : Flat(lobby.spawnA.forward);

        // Table centre: in front of the players, toward the open grass; its front (+Z) faces them.
        Vector3 centre = start + toGrass * (distanceFromStart + TableDepth * 0.5f);
        root = new GameObject("Character Table").transform;
        root.SetPositionAndRotation(new Vector3(centre.x, ground + tableHeight, centre.z),
                                    Quaternion.LookRotation(-toGrass, Vector3.up));

        ClearTreesAround(start + toGrass * 1.3f);
        BuildTable(ground);
        BuildStand();
        BuildFigurines();
        BuildReadySigns();
        BuildModePodiums();
        BuildPickZones(); // the laser (the rig's own ray) + trigger or grip

        // Players start facing the table (the spawns stay where they are, only turned).
        foreach (Transform s in new[] { lobby.spawnA, lobby.spawnB })
        {
            Vector3 look = Flat(centre - s.position);
            if (look.sqrMagnitude > 0.0001f) s.rotation = Quaternion.LookRotation(look, Vector3.up);
        }

        // Before anyone presses Host/Join, the view would be wherever the XR rig was saved in the scene
        // (in some scenes inside a tree). Put it at the start point right away; hosting places it again.
        Unity.Netcode.NetworkManager nm = Unity.Netcode.NetworkManager.Singleton;
        if (nm == null || !nm.IsListening)
            StartCoroutine(PlaceViewAtStart(lobby.spawnA));
    }

    private System.Collections.IEnumerator PlaceViewAtStart(Transform start)
    {
        Unity.XR.CoreUtils.XROrigin rig = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (rig == null || rig.Camera == null || start == null) yield break;

        // Wait (up to 2 s) until the headset has given the camera a real head position.
        for (float t = 0f; t < 2f && rig.Camera.transform.localPosition.sqrMagnitude < 0.01f; t += Time.deltaTime)
            yield return null;

        Unity.Netcode.NetworkManager nm = Unity.Netcode.NetworkManager.Singleton;
        if (nm != null && nm.IsListening) yield break; // already hosting/joined: the player code places the rig

        Vector3 facing = Flat(start.forward);
        rig.MatchOriginUpCameraForward(Vector3.up, facing);
        float eye = rig.Camera.transform.position.y - rig.Origin.transform.position.y;
        rig.MoveCameraToWorldLocation(start.position + Vector3.up * eye);
    }

    /// <summary>
    /// Hides the garden model's trees and bushes near the start area (players, table, pedestals),
    /// plus the leaf clumps that belong to a hidden tree (separate meshes above its trunk).
    /// </summary>
    private void ClearTreesAround(Vector3 centre)
    {
        Transform garden = null;
        foreach (GameObject go in gameObject.scene.GetRootGameObjects())
            if (go.name.ToLowerInvariant().Contains("garden")) { garden = go.transform; break; }
        if (garden == null) return;

        Renderer[] all = garden.GetComponentsInChildren<Renderer>(true);
        var hiddenTrees = new System.Collections.Generic.List<Bounds>();
        int hidden = 0;

        foreach (Renderer r in all)
        {
            string n = r.name.ToLowerInvariant();
            bool tree = n.StartsWith("tree");
            if (!tree && !n.StartsWith("bush")) continue;
            if (FlatDistance(centre, r.bounds) > clearRadius) continue;
            if (tree) hiddenTrees.Add(r.bounds);
            r.gameObject.SetActive(false);
            hidden++;
        }

        // Leaf clumps (Leaves… / Icosphere…) standing over a hidden tree's trunk area.
        foreach (Renderer r in all)
        {
            string n = r.name.ToLowerInvariant();
            if (!r.gameObject.activeSelf || !(n.StartsWith("leaves") || n.StartsWith("icosphere"))) continue;
            Vector3 c = r.bounds.center;
            foreach (Bounds t in hiddenTrees)
                if (c.x >= t.min.x && c.x <= t.max.x && c.z >= t.min.z && c.z <= t.max.z && r.bounds.min.y > 1f)
                {
                    r.gameObject.SetActive(false);
                    hidden++;
                    break;
                }
        }
        Debug.Log($"CharacterStation: hid {hidden} tree / bush parts around the start area.");
    }

    // Distance on the ground from a point to the nearest edge of a box (0 if inside).
    private static float FlatDistance(Vector3 p, Bounds b)
    {
        float dx = Mathf.Max(b.min.x - p.x, 0f, p.x - b.max.x);
        float dz = Mathf.Max(b.min.z - p.z, 0f, p.z - b.max.z);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward; }

    // ---------------- Building ----------------

    private void BuildTable(float ground)
    {
        Color top = new Color(0.55f, 0.36f, 0.18f), legs = new Color(0.4f, 0.25f, 0.12f);
        float w = PerRow * Spacing + 0.85f; // room for the stand and a READY sign on each side
        LocalBox("Table top", new Vector3(0f, -0.025f, 0f), new Vector3(w, 0.05f, TableDepth), top);
        float legH = tableHeight - 0.05f;
        foreach (float sx in new[] { -1f, 1f })
            foreach (float sz in new[] { -1f, 1f })
                LocalBox("Table leg", new Vector3(sx * (w * 0.5f - 0.06f), -0.05f - legH * 0.5f, sz * (TableDepth * 0.5f - 0.06f)),
                         new Vector3(0.07f, legH, 0.07f), legs);
    }

    private void BuildStand()
    {
        Color wood = new Color(0.5f, 0.32f, 0.16f), dark = new Color(0.38f, 0.23f, 0.11f);
        float w = PerRow * Spacing + 0.1f;
        LocalBox("Stand back step", new Vector3(0f, 0.06f, -0.13f), new Vector3(w, 0.12f, 0.2f), dark);
        LocalBox("Stand front step", new Vector3(0f, 0.015f, 0.07f), new Vector3(w, 0.03f, 0.2f), wood);

        Color post = new Color(0.36f, 0.22f, 0.1f), board = new Color(0.22f, 0.13f, 0.06f), trim = new Color(0.85f, 0.65f, 0.25f);
        // A plaque on the FRONT of the table (like a shop counter), so nothing above the figurines
        // blocks the view of the game pedestals behind the table.
        float boardY = -0.1f, boardZ = TableDepth * 0.5f + 0.014f;
        Transform signBoard = new GameObject("Character sign").transform;
        signBoard.SetParent(root, false);
        signBoard.localPosition = new Vector3(0f, boardY, boardZ);
        SignBox(signBoard, "Board", Vector3.zero, new Vector3(w, 0.17f, 0.02f), board);
        SignBox(signBoard, "Trim top", new Vector3(0f, 0.09f, 0f), new Vector3(w + 0.02f, 0.012f, 0.03f), trim);
        SignBox(signBoard, "Trim bottom", new Vector3(0f, -0.09f, 0f), new Vector3(w + 0.02f, 0.012f, 0.03f), trim);
        SignLabel(signBoard, "Title", new Vector3(0f, 0.025f, 0.014f), 0.36f, "Choose your character", w - 0.1f);
        TextMeshPro hint = SignLabel(signBoard, "Hint", new Vector3(0f, -0.045f, 0.014f), 0.18f,
                                     "Point the laser at one and pull the trigger", w - 0.1f);
        hint.fontStyle = FontStyles.Normal;
        hint.color = new Color(0.95f, 0.88f, 0.7f);

        // Small name tag that floats above the figurine the laser is on.
        hoverTag = new GameObject("Hover tag").transform;
        hoverTag.SetParent(root, false);
        SignBox(hoverTag, "Tag board", Vector3.zero, new Vector3(0.2f, 0.06f, 0.012f), board);
        hoverTagText = SignLabel(hoverTag, "Tag text", new Vector3(0f, 0f, 0.008f), 0.2f, "Character 1", 0.19f);
        hoverTag.gameObject.SetActive(false);

        // Live readout on the front edge of the table (for testing only; off by default).
        statusHome = new Vector3(0f, 0.03f, TableDepth * 0.5f - 0.03f);
        statusLabel = Label("Status readout", statusHome, 0.22f, "...");
        statusLabel.color = new Color(1f, 0.95f, 0.6f);
        statusLabel.gameObject.SetActive(showReadout);
    }

    private Transform hoverTag;
    private TextMeshPro hoverTagText;
    private int hoverTagFor = -1;

    [Tooltip("Show a small live readout on the table (what the table detects). For testing.")]
    public bool showReadout = false;
    private TextMeshPro statusLabel;
    private Vector3 statusHome;
    private float nextStatus;

    private void SetStatus(string s)
    {
        if (statusLabel == null || Time.time < nextStatus) return;
        nextStatus = Time.time + 0.2f;
        statusLabel.gameObject.SetActive(showReadout);
        if (!showReadout || statusLabel.text == s) return;
        statusLabel.text = s;
        TextCentering.CenterOn(statusLabel, statusHome);
    }

    private void BuildFigurines()
    {
        AvatarCatalog c = AvatarCatalog.Instance;
        int n = c != null ? c.CharacterCount : 0;
        figurines = new Transform[n];
        figurineHome = new Vector3[n];
        figurineScale = new float[n];
        armed = new bool[n];

        for (int i = 0; i < n; i++)
        {
            GameObject prefab = c.GetCharacter(i);
            if (prefab == null) continue;

            int row = i / PerRow, col = i % PerRow;          // row 0 = back (raised), row 1 = front
            int inRow = Mathf.Min(PerRow, n - row * PerRow);
            float x = (col - (inRow - 1) * 0.5f) * Spacing;
            // The players look along -Z of the table; their left is +X, so the first one is on their left.
            Vector3 local = new Vector3(-x, row == 0 ? 0.12f : 0.03f, row == 0 ? -0.13f : 0.07f);

            GameObject fig = Instantiate(prefab, root);
            fig.name = "Figurine " + (i + 1);
            // Only the look: no scripts, colliders or shadows on the small copies.
            foreach (MonoBehaviour mb in fig.GetComponentsInChildren<MonoBehaviour>(true)) mb.enabled = false;
            foreach (Collider cl in fig.GetComponentsInChildren<Collider>(true)) Destroy(cl);
            foreach (Renderer r in fig.GetComponentsInChildren<Renderer>(true))
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            fig.transform.localRotation = Quaternion.identity;   // faces +Z = toward the players
            fig.transform.localScale = Vector3.one;
            fig.transform.localPosition = Vector3.zero;
            float h = Height(fig);
            figurineScale[i] = h > 0.01f ? figurineHeight / h : 0.15f;
            fig.transform.localScale = Vector3.one * figurineScale[i];
            fig.transform.localPosition = local;

            figurines[i] = fig.transform;
            figurineHome[i] = local;
            armed[i] = true;
        }

        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        g.name = "Chosen ring";
        Destroy(g.GetComponent<Collider>());
        ring = g.transform;
        ring.SetParent(root, false);
        ring.localScale = new Vector3(0.15f, 0.004f, 0.15f);
        Paint(g.GetComponent<Renderer>(), new Color(1f, 0.82f, 0.2f));
        ring.gameObject.SetActive(false);
    }

    private static float Height(GameObject go)
    {
        Renderer[] rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return 0f;
        Bounds b = rs[0].bounds;
        foreach (Renderer r in rs) b.Encapsulate(r.bounds);
        return b.size.y;
    }

    private void BuildReadySigns()
    {
        // Removed (2026-12-09): the READY signs sent players to whichever game was loaded, not the one they
        // wanted. Players now go to a game only through the game podiums. No signs = nothing to touch or point at.
        readySigns = new Transform[0];
        readyArmed = new bool[0];
        if (readySigns.Length == 0) return;
        Color post = new Color(0.36f, 0.22f, 0.1f), board = new Color(0.3f, 0.62f, 0.32f);
        float x = PerRow * Spacing * 0.5f + 0.24f;

        for (int s = 0; s < 2; s++)
        {
            float side = s == 0 ? 1f : -1f; // +X = the players' left
            Vector3 p = new Vector3(side * x, 0f, 0.12f);
            LocalBox("Ready post", p + new Vector3(0f, 0.09f, -0.02f), new Vector3(0.03f, 0.18f, 0.03f), post);
            Transform b = LocalBox("Ready sign", p + new Vector3(0f, 0.2f, 0f), new Vector3(0.26f, 0.13f, 0.025f), board);
            Label("Ready text", p + new Vector3(0f, 0.2f, 0.02f), 0.32f, "READY\n<size=60%>go to the pond</size>", 0.25f);
            readySigns[s] = b;
        }
    }

    private Transform LocalBox(string boxName, Vector3 local, Vector3 size, Color color)
    {
        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        g.name = boxName;
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(root, false);
        g.transform.localPosition = local;
        g.transform.localScale = size;
        Paint(g.GetComponent<Renderer>(), color);
        return g.transform;
    }

    private static void Paint(Renderer r, Color color)
    {
        Material baseMat = PondChestGame.LitBase();
        if (baseMat != null) r.material = new Material(baseMat); // not pink in builds
        r.material.color = color;
    }

    private TextMeshPro Label(string labelName, Vector3 local, float fontSize, string text, float width = 1.0f)
    {
        TextMeshPro t = new GameObject(labelName).AddComponent<TextMeshPro>();
        t.transform.SetParent(root, false);
        t.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // readable from the players' side (+Z)
        t.horizontalAlignment = HorizontalAlignmentOptions.Center;
        t.verticalAlignment = VerticalAlignmentOptions.Middle;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.fontSize = fontSize;
        t.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        t.rectTransform.sizeDelta = new Vector2(width, 0.12f);
        t.color = Color.white;
        t.outlineWidth = 0f; // clean lettering on a board (no heavy outline)
        t.outlineColor = new Color(0.15f, 0.1f, 0.05f);
        t.text = text;
        TextCentering.CenterOn(t, local); // letters centred exactly on 'local'
        return t;
    }

    // ---------------- Every frame ----------------

    private void LateUpdate()
    {
        if (root == null || figurines == null) return;
        AnimateModes(); // uses which podium was pointed at in the last frame
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        int chosen = me != null ? me.CurrentCharacter : -1;

        for (int i = 0; i < figurines.Length; i++)
        {
            if (figurines[i] == null) continue;
            figurines[i].localRotation = i == chosen ? Quaternion.Euler(0f, Time.time * 60f, 0f) : Quaternion.identity;
        }
        bool show = chosen >= 0 && chosen < figurines.Length && figurines[chosen] != null;
        ring.gameObject.SetActive(show);
        if (show) ring.localPosition = figurineHome[chosen] + new Vector3(0f, 0.004f, 0f);

        if (me == null || me.LeftHandTarget == null || me.RightHandTarget == null)
        {
            SetStatus(me == null ? "Not started: press H (host) or Join first" : "Waiting for your hands...");
            return;
        }
        if (!loggedReady)
        {
            loggedReady = true;
            Debug.Log($"CharacterStation: found your player ({(me.IsSideA ? "A" : "B")}); {figurines.Length} figurines ready. " +
                      "Put your hand on one and squeeze the grip.");
        }
        Vector3 l = me.LeftHandTarget.position, r = me.RightHandTarget.position;

        // 1) LASER: the rig's own white ray on a figurine / READY sign / game model + TRIGGER (or grip).
        int rayFigure = UpdateRayPicking();

        // 2) Also by hand: hand on it + squeeze the grip (a backup; touching alone does nothing).
        PickTarget hl = NearestTarget(l), hr = NearestTarget(r);
        PickTarget hand = hl.kind < 0 ? hr : hr.kind < 0 ? hl : (hl.ratio <= hr.ratio ? hl : hr);
        for (int h = 0; h < 2; h++)
        {
            bool grip = GripPressed(h == 0);
            if (grip && !gripWas[h])
            {
                PickTarget t = h == 0 ? hl : hr;
                if (t.kind >= 0) ActOn(me, t, h == 0);
            }
            gripWas[h] = grip;
        }

        bool lobbyOpen = NetworkTugOfWar.Instance == null || NetworkTugOfWar.Instance.State == NetworkTugOfWar.MatchState.Waiting;
        SetStatus(!lobbyOpen ? "Round running: choose before the round"
            : $"laser on: {rayTarget}  |  hand on: {Describe(hand)}  |  " +
              $"you are character {(chosen >= 0 ? (chosen + 1).ToString() : "?")}");

        // Clear feedback: the targeted figurine lifts, grows and shows its name tag.
        int target = rayFigure >= 0 ? rayFigure : (hand.kind == 0 ? hand.index : -1);
        for (int i = 0; i < figurines.Length; i++)
        {
            if (figurines[i] == null) continue;
            bool on = i == target;
            figurines[i].localScale = Vector3.one * figurineScale[i] * (on ? 1.25f : 1f);
            figurines[i].localPosition = figurineHome[i] + (on ? new Vector3(0f, 0.03f, 0.02f) : Vector3.zero);
        }
        bool showTag = target >= 0 && figurines[target] != null;
        hoverTag.gameObject.SetActive(showTag);
        if (showTag)
        {
            hoverTag.localPosition = figurineHome[target] + new Vector3(0f, figurineHeight * 1.25f + 0.08f, 0.04f);
            if (hoverTagFor != target)
            {
                hoverTagFor = target;
                hoverTagText.text = "Character " + (target + 1);
                TextCentering.CenterOn(hoverTagText, new Vector3(0f, 0f, 0.008f));
            }
        }
        if (hand.kind == 2) hoveredMode = hand.index;
    }

    // ---------------- Grab to pick ----------------

    /// <summary>What a hand is on: kind -1 = nothing, 0 = figurine, 1 = READY sign, 2 = game model.</summary>
    private struct PickTarget
    {
        public int kind, index;
        public float ratio; // distance / reach (smaller = closer)
    }

    private readonly bool[] gripWas = new bool[2];
    private const float ReadyReach = 0.15f, ModeReach = 0.32f;

    private PickTarget NearestTarget(Vector3 hand)
    {
        PickTarget best = new PickTarget { kind = -1, index = -1, ratio = 1f };
        for (int i = 0; i < figurines.Length; i++)
        {
            if (figurines[i] == null) continue;
            Vector3 feet = figurines[i].position, head = feet + root.up * figurineHeight;
            float ratio = DistanceToSegment(hand, feet, head) / touchDistance;
            if (ratio < best.ratio) best = new PickTarget { kind = 0, index = i, ratio = ratio };
        }
        for (int s = 0; s < readySigns.Length; s++)
        {
            float ratio = Vector3.Distance(hand, readySigns[s].position) / ReadyReach;
            if (ratio < best.ratio) best = new PickTarget { kind = 1, index = s, ratio = ratio };
        }
        if (modeAim != null)
            for (int m = 0; m < modeAim.Length; m++)
            {
                float ratio = Vector3.Distance(hand, modeAim[m].position) / ModeReach;
                if (ratio < best.ratio) best = new PickTarget { kind = 2, index = m, ratio = ratio };
            }
        return best;
    }

    private static string Describe(PickTarget t) =>
        t.kind == 0 ? "figurine " + (t.index + 1)
        : t.kind == 1 ? "READY"
        : t.kind == 2 ? GameModes.All[t.index].title
        : "nothing";

    private void ActOn(NetworkAvatarPlayer me, PickTarget t, bool leftHand)
    {
        Buzz(leftHand);
        if (t.kind == 0)
        {
            me.SetCharacter(t.index);
            Debug.Log($"CharacterStation: picked figurine {t.index + 1} - character is now {me.CurrentCharacter + 1}.");
        }
        else if (t.kind == 1) me.GoToMySpot();
        else if (t.kind == 2) SelectMode(me, t.index);
    }

    /// <summary>Grip (middle finger) on this hand, read through the XR input devices and the Input System.</summary>
    private static bool GripPressed(bool left)
    {
        UnityEngine.XR.InputDevice device = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(
            left ? UnityEngine.XR.XRNode.LeftHand : UnityEngine.XR.XRNode.RightHand);
        if (device.isValid &&
            ((device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton, out bool gb) && gb) ||
             (device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float gv) && gv > 0.6f)))
            return true;

        var c = left ? UnityEngine.InputSystem.XR.XRController.leftHand : UnityEngine.InputSystem.XR.XRController.rightHand;
        if (c == null) return false;
        var pressed = c.TryGetChildControl<UnityEngine.InputSystem.Controls.ButtonControl>("gripPressed");
        if (pressed != null && pressed.isPressed) return true;
        var axis = c.TryGetChildControl<UnityEngine.InputSystem.Controls.AxisControl>("grip");
        return axis != null && axis.ReadValue() > 0.6f;
    }

    // ---------------- Pointing with a laser + trigger ----------------

    private static readonly UnityEngine.XR.InputFeatureUsage<Vector3> PointerPosition =
        new UnityEngine.XR.InputFeatureUsage<Vector3>("PointerPosition");
    private static readonly UnityEngine.XR.InputFeatureUsage<Quaternion> PointerRotation =
        new UnityEngine.XR.InputFeatureUsage<Quaternion>("PointerRotation");

    private LineRenderer[] lasers;
    private bool loggedReady, loggedLaser, lasersOn;
    private readonly bool[] triggerWas = new bool[2];
    private Unity.XR.CoreUtils.XROrigin origin;

    /// <summary>Lasers from both controllers while near the table. Returns the figurine being pointed at, or -1.</summary>
    private int UpdatePointing(NetworkAvatarPlayer me)
    {
        if (lasers == null)
        {
            lasers = new LineRenderer[2];
            for (int h = 0; h < 2; h++)
            {
                LineRenderer lr = new GameObject(h == 0 ? "Laser left" : "Laser right").AddComponent<LineRenderer>();
                lr.material = new Material(Shader.Find("Sprites/Default"));
                lr.widthMultiplier = 0.006f;
                lr.positionCount = 2;
                lr.numCapVertices = 2;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.enabled = false;
                lasers[h] = lr;
            }
        }
        if (origin == null) origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();

        int pointedFigure = -1;
        lasersOn = false;
        for (int h = 0; h < 2; h++)
        {
            UnityEngine.XR.XRNode node = h == 0 ? UnityEngine.XR.XRNode.LeftHand : UnityEngine.XR.XRNode.RightHand;
            UnityEngine.XR.InputDevice device = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(node);
            bool inLobby = NetworkTugOfWar.Instance == null || NetworkTugOfWar.Instance.State == NetworkTugOfWar.MatchState.Waiting;

            if (!inLobby || !PointerPose(device, out Vector3 o, out Vector3 dir) || (o - root.position).sqrMagnitude > 9f)
            {
                lasers[h].enabled = false;
                triggerWas[h] = false;
                continue;
            }

            // The figurine or sign closest to the laser (within a few degrees).
            int fig = -1, sign = -1;
            float best = 6f;
            Vector3 end = o + dir * 1.2f;
            for (int i = 0; i < figurines.Length; i++)
            {
                if (figurines[i] == null) continue;
                Vector3 c = figurines[i].position + root.up * (figurineHeight * 0.5f);
                float a = Vector3.Angle(dir, c - o);
                if (a < best) { best = a; fig = i; sign = -1; end = c; }
            }
            for (int s = 0; s < readySigns.Length; s++)
            {
                float a = Vector3.Angle(dir, readySigns[s].position - o);
                if (a < best) { best = a; sign = s; fig = -1; end = readySigns[s].position; }
            }

            // Game-mode podiums behind the table (bigger targets, a bit more tolerance).
            int modeIdx = -1;
            if (fig < 0 && sign < 0 && modeAim != null)
            {
                float bm = 8f;
                for (int m = 0; m < modeAim.Length; m++)
                {
                    float a = Vector3.Angle(dir, modeAim[m].position - o);
                    if (a < bm) { bm = a; modeIdx = m; end = modeAim[m].position; }
                }
            }
            if (modeIdx >= 0) hoveredMode = modeIdx;

            bool onTarget = fig >= 0 || sign >= 0 || modeIdx >= 0;
            if (!loggedLaser)
            {
                loggedLaser = true;
                Debug.Log($"CharacterStation: laser on ({node}) - controller at {o}, table at {root.position}.");
            }
            LineRenderer lr = lasers[h];
            lr.enabled = true;
            lasersOn = true;
            lr.SetPosition(0, o);
            lr.SetPosition(1, end);
            Color col = onTarget ? new Color(1f, 0.82f, 0.2f, 0.9f) : new Color(1f, 1f, 1f, 0.35f);
            lr.startColor = col;
            lr.endColor = col;
            if (fig >= 0) pointedFigure = fig;

            bool trigger = device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool t) && t;
            if (trigger && !triggerWas[h] && onTarget)
            {
                Buzz(h == 0);
                if (fig >= 0)
                {
                    me.SetCharacter(fig);
                    Debug.Log($"CharacterStation: pointed at figurine {fig + 1} - character is now {me.CurrentCharacter + 1}.");
                }
                else if (modeIdx >= 0)
                {
                    SelectMode(me, modeIdx);
                }
                else
                {
                    me.GoToMySpot();
                }
            }
            triggerWas[h] = trigger;
        }
        return pointedFigure;
    }

    // ---------------- Picking with the rig's own XR rays ----------------
    // The XR rig already has pointing rays (XR Interaction Toolkit). Each figurine, READY sign and game
    // pedestal gets an invisible box with an XRSimpleInteractable, so pointing the normal ray at it and
    // pressing the GRIP (select) or the TRIGGER picks it.

    private enum PickKind { Figure, Ready, Mode }

    private class Pick
    {
        public PickKind kind;
        public int index;
        public int hovers;
        public float lastHover;
    }

    private readonly System.Collections.Generic.List<Pick> picks = new System.Collections.Generic.List<Pick>();
    private Pick lastActed;
    private float lastActTime;

    private void BuildPickZones()
    {
        for (int i = 0; i < figurines.Length; i++)
            if (figurines[i] != null)
                AddPick(PickKind.Figure, i, figurineHome[i] + new Vector3(0f, figurineHeight * 0.5f, 0f),
                        new Vector3(Spacing * 0.95f, figurineHeight + 0.04f, 0.16f));
        for (int s = 0; s < readySigns.Length; s++)
            AddPick(PickKind.Ready, s, readySigns[s].localPosition, new Vector3(0.28f, 0.16f, 0.06f));
        if (modeAim != null)
            for (int m = 0; m < modeAim.Length; m++)
                // The pedestals sit in their own turned parents: place the box by world position.
                AddPick(PickKind.Mode, m, root.InverseTransformPoint(modeAim[m].position) + new Vector3(0f, 0.25f, 0f),
                        new Vector3(0.7f, 1.0f, 0.7f));
    }

    private void AddPick(PickKind kind, int index, Vector3 local, Vector3 size)
    {
        GameObject go = new GameObject($"Pick {kind} {index + 1}");
        go.transform.SetParent(root, false);
        go.transform.localPosition = local;
        go.AddComponent<BoxCollider>().size = size; // solid (the XR rays ignore trigger colliders)

        Pick p = new Pick { kind = kind, index = index };
        var xi = go.AddComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRSimpleInteractable>();
        xi.hoverEntered.AddListener(_ => { p.hovers++; p.lastHover = Time.time; });
        xi.hoverExited.AddListener(_ => { p.hovers = Mathf.Max(0, p.hovers - 1); });
        xi.selectEntered.AddListener(_ => Act(p, "select button"));
        xi.activated.AddListener(_ => Act(p, "activate button"));
        picks.Add(p);
    }

    private void Act(Pick p, string how)
    {
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        if (me == null) return;
        if (p == lastActed && Time.time - lastActTime < 0.4f) return; // grip and trigger together: once
        lastActed = p; lastActTime = Time.time;
        Buzz(false); Buzz(true);
        switch (p.kind)
        {
            case PickKind.Figure:
                me.SetCharacter(p.index);
                Debug.Log($"CharacterStation: picked figurine {p.index + 1} ({how}) - character is now {me.CurrentCharacter + 1}.");
                break;
            case PickKind.Ready:
                Debug.Log($"CharacterStation: READY ({how}).");
                me.GoToMySpot();
                break;
            case PickKind.Mode:
                SelectMode(me, p.index);
                break;
        }
    }

    /// <summary>Trigger while the ray is on a pick = pick it. Returns the figurine under the ray, or -1.</summary>
    private int UpdateRayPicking()
    {
        Pick hovered = null;
        foreach (Pick p in picks)
            if (p.hovers > 0 && (hovered == null || p.lastHover > hovered.lastHover)) hovered = p;

        for (int h = 0; h < 2; h++)
        {
            bool trigger = TriggerPressed(h == 0);
            if (trigger && !triggerWas[h])
            {
                Debug.Log($"CharacterStation: trigger pulled ({(h == 0 ? "left" : "right")}) - ray on {(hovered == null ? "nothing" : hovered.kind + " " + (hovered.index + 1))}.");
                if (hovered != null) Act(hovered, "trigger");
            }
            triggerWas[h] = trigger;
        }

        rayTarget = hovered == null ? "none"
            : hovered.kind == PickKind.Figure ? "figurine " + (hovered.index + 1)
            : hovered.kind == PickKind.Ready ? "READY" : GameModes.All[hovered.index].title;
        if (hovered != null && hovered.kind == PickKind.Mode) hoveredMode = hovered.index;
        return hovered != null && hovered.kind == PickKind.Figure ? hovered.index : -1;
    }

    private string rayTarget = "none";

    /// <summary>Trigger (index finger) on this hand, read both through the XR input devices and the Input System.</summary>
    private static bool TriggerPressed(bool left)
    {
        UnityEngine.XR.InputDevice device = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(
            left ? UnityEngine.XR.XRNode.LeftHand : UnityEngine.XR.XRNode.RightHand);
        if (device.isValid &&
            ((device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool tb) && tb) ||
             (device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float tv) && tv > 0.6f)))
            return true;

        var c = left ? UnityEngine.InputSystem.XR.XRController.leftHand : UnityEngine.InputSystem.XR.XRController.rightHand;
        if (c == null) return false;
        var pressed = c.TryGetChildControl<UnityEngine.InputSystem.Controls.ButtonControl>("triggerPressed");
        if (pressed != null && pressed.isPressed) return true;
        var axis = c.TryGetChildControl<UnityEngine.InputSystem.Controls.AxisControl>("trigger");
        return axis != null && axis.ReadValue() > 0.6f;
    }

    // ---------------- Game-mode podiums ----------------

    private Transform[] modeAim, modeModel, modeSign;
    private TextMeshPro[] modeTagline;
    private GameObject[] modeCurrent;
    private Vector3[] modeTaglineHome;
    private int hoveredMode = -1;
    private const float PodiumHeight = 1.25f;   // the models show above the figurines on the table

    /// <summary>
    /// Three stone pedestals behind the table, one per game mode, each with a tiny 3D model of its game
    /// on top and a coloured sign above. Point at one and pull the trigger to play it (both players go).
    /// </summary>
    private void BuildModePodiums()
    {
        int n = GameModes.All.Length;
        modeAim = new Transform[n]; modeModel = new Transform[n]; modeSign = new Transform[n];
        modeTagline = new TextMeshPro[n]; modeCurrent = new GameObject[n]; modeTaglineHome = new Vector3[n];
        Color stone = new Color(0.62f, 0.6f, 0.56f), gold = new Color(1f, 0.82f, 0.2f);
        float ground = -tableHeight; // root sits on the table top
        string current = GameModes.CurrentScene;

        // Where the players stand (table-local): in front of the table. The pedestals stand in a short
        // row on the players' RIGHT side of the table (-X), each turned toward the players, so one or
        // two steps bring a hand onto the little game model.
        Vector3 players = new Vector3(0f, ground, distanceFromStart + TableDepth * 0.5f);
        Transform middle = null;

        for (int m = 0; m < n; m++)
        {
            GameModes.Mode mode = GameModes.All[m];
            Vector3 basePos = new Vector3((1 - m) * 1.0f, ground, -1.3f); // behind the table, toward the open grass
            Vector3 face = players - basePos; face.y = 0f;

            Transform podium = new GameObject("Game pedestal " + mode.title).transform;
            podium.SetParent(root, false);
            podium.localPosition = basePos;
            podium.localRotation = Quaternion.LookRotation(face.normalized, Vector3.up); // +Z toward the players
            if (m == n / 2) middle = podium;

            Cylinder("Pedestal", new Vector3(0f, PodiumHeight * 0.5f, 0f), new Vector3(0.42f, PodiumHeight * 0.5f, 0.42f), stone, podium);
            Cylinder("Pedestal top", new Vector3(0f, PodiumHeight, 0f), new Vector3(0.5f, 0.02f, 0.5f), stone * 0.9f, podium);

            GameObject cur = Cylinder("Playing now ring", new Vector3(0f, 0.012f, 0f), new Vector3(0.75f, 0.012f, 0.75f), gold, podium).gameObject;
            cur.SetActive(mode.scene == current);
            modeCurrent[m] = cur;

            // The little model of the game, turning while a hand is on it.
            Transform model = new GameObject("Mode model " + mode.title).transform;
            model.SetParent(podium, false);
            model.localPosition = new Vector3(0f, PodiumHeight + 0.02f, 0f);
            BuildDiorama(model, m);
            modeModel[m] = model;

            Transform aim = new GameObject("Mode grab point").transform;
            aim.SetParent(podium, false);
            aim.localPosition = new Vector3(0f, PodiumHeight + 0.12f, 0f);
            modeAim[m] = aim;

            // Coloured sign above the model, on two thin posts.
            Transform sign = new GameObject("Mode sign " + mode.title).transform;
            sign.SetParent(podium, false);
            sign.localPosition = new Vector3(0f, PodiumHeight + 0.55f, -0.2f);
            modeSign[m] = sign;
            foreach (float sx in new[] { -0.25f, 0.25f })
                SignBox(sign, "Sign post", new Vector3(sx, -0.25f, -0.02f), new Vector3(0.025f, 0.5f, 0.025f), new Color(0.36f, 0.22f, 0.1f));
            SignBox(sign, "Sign board", Vector3.zero, new Vector3(0.62f, 0.24f, 0.03f), mode.color);
            SignBox(sign, "Sign trim", new Vector3(0f, 0.13f, 0f), new Vector3(0.66f, 0.025f, 0.04f), gold);
            SignLabel(sign, "Mode title", new Vector3(0f, 0.035f, 0.022f), 0.5f, mode.title, 0.6f);
            Vector3 tagHome = new Vector3(0f, -0.07f, 0.022f);
            modeTagline[m] = SignLabel(sign, "Mode tagline", tagHome, 0.22f,
                mode.scene == current ? "PLAYING NOW" : mode.tagline, 0.6f);
            modeTaglineHome[m] = tagHome;
        }

        if (middle != null)
            SignLabel(middle, "Modes title", new Vector3(0f, PodiumHeight + 0.95f, -0.2f), 0.6f,
                      "Choose a game  (hand on a model + grip)", 1.6f);
    }

    /// <summary>A tiny model of each game on a pond: who stands where, how many chests, which ropes.</summary>
    private void BuildDiorama(Transform model, int modeIndex)
    {
        Color grass = new Color(0.35f, 0.55f, 0.25f), water = new Color(0.35f, 0.62f, 0.85f), chest = new Color(0.45f, 0.27f, 0.12f);
        Cylinder("Grass", new Vector3(0f, 0.01f, 0f), new Vector3(0.56f, 0.01f, 0.56f), grass, model);
        Cylinder("Pond", new Vector3(0f, 0.022f, 0f), new Vector3(0.36f, 0.006f, 0.36f), water, model);

        string scene = GameModes.All[modeIndex].scene;
        Vector3 figA, figB; Vector3[] chests;
        if (scene == "OpposingChest")
        {
            figA = new Vector3(0.22f, 0.02f, 0f); figB = new Vector3(-0.22f, 0.02f, 0f);
            chests = new[] { new Vector3(0f, 0.04f, 0f) };
        }
        else if (scene == "CoopChest")
        {
            figA = new Vector3(0.07f, 0.02f, 0.22f); figB = new Vector3(-0.07f, 0.02f, 0.22f);
            chests = new[] { new Vector3(0f, 0.04f, -0.06f) };
        }
        else
        {
            figA = new Vector3(0.09f, 0.02f, 0.22f); figB = new Vector3(-0.09f, 0.02f, 0.22f);
            chests = new[] { new Vector3(0.09f, 0.04f, -0.06f), new Vector3(-0.09f, 0.04f, -0.06f) };
        }

        foreach (Vector3 c in chests)
        {
            SignBox(model, "Mini chest", c, new Vector3(0.07f, 0.045f, 0.055f), chest);
            SignBox(model, "Mini lid", c + new Vector3(0f, 0.027f, 0f), new Vector3(0.072f, 0.012f, 0.057f), chest * 1.2f);
        }

        Transform a = MiniFigure(model, 0, figA, chests[0]);
        Transform b = MiniFigure(model, 1, figB, chests[chests.Length - 1]);
        // Ropes from the chest(s) to the little players' hands.
        MiniRope(model, chests[0] + new Vector3(0f, 0.03f, 0f), figA + new Vector3(0f, 0.07f, 0f));
        MiniRope(model, chests[chests.Length - 1] + new Vector3(0f, 0.03f, 0f), figB + new Vector3(0f, 0.07f, 0f));
    }

    private Transform MiniFigure(Transform parent, int character, Vector3 local, Vector3 lookAt)
    {
        AvatarCatalog c = AvatarCatalog.Instance;
        GameObject prefab = c != null ? c.GetCharacter(Mathf.Min(character, c.CharacterCount - 1)) : null;
        if (prefab == null) return null;
        GameObject fig = Instantiate(prefab, parent);
        fig.name = "Mini player";
        foreach (MonoBehaviour mb in fig.GetComponentsInChildren<MonoBehaviour>(true)) mb.enabled = false;
        foreach (Collider cl in fig.GetComponentsInChildren<Collider>(true)) Destroy(cl);
        foreach (Renderer r in fig.GetComponentsInChildren<Renderer>(true))
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        fig.transform.localPosition = Vector3.zero;
        fig.transform.localRotation = Quaternion.identity;
        fig.transform.localScale = Vector3.one;
        float h = Height(fig);
        fig.transform.localScale = Vector3.one * (h > 0.01f ? 0.14f / h : 0.08f);
        fig.transform.localPosition = local;
        Vector3 toChest = lookAt - local; toChest.y = 0f;
        // Face away from the chest, as if pulling the rope backwards.
        if (toChest.sqrMagnitude > 0.0001f) fig.transform.localRotation = Quaternion.LookRotation(-toChest.normalized, Vector3.up);
        return fig.transform;
    }

    private void MiniRope(Transform parent, Vector3 from, Vector3 to)
    {
        LineRenderer lr = new GameObject("Mini rope").AddComponent<LineRenderer>();
        lr.transform.SetParent(parent, false);
        lr.useWorldSpace = false;
        lr.positionCount = 2;
        lr.SetPosition(0, from);
        lr.SetPosition(1, to);
        lr.widthMultiplier = 0.006f;
        lr.material = new Material(Shader.Find("Sprites/Default"));
        lr.startColor = lr.endColor = new Color(0.55f, 0.4f, 0.22f);
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    private Transform Cylinder(string cylName, Vector3 local, Vector3 scale, Color color, Transform parent)
    {
        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        g.name = cylName;
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(parent, false);
        g.transform.localPosition = local;
        g.transform.localScale = scale;
        Paint(g.GetComponent<Renderer>(), color);
        return g.transform;
    }

    private Transform SignBox(Transform parent, string boxName, Vector3 local, Vector3 size, Color color)
    {
        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        g.name = boxName;
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(parent, false);
        g.transform.localPosition = local;
        g.transform.localScale = size;
        Paint(g.GetComponent<Renderer>(), color);
        return g.transform;
    }

    private TextMeshPro SignLabel(Transform parent, string labelName, Vector3 local, float fontSize, string text, float width)
    {
        TextMeshPro t = new GameObject(labelName).AddComponent<TextMeshPro>();
        t.transform.SetParent(parent, false);
        t.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // readable from the players' side (+Z)
        t.horizontalAlignment = HorizontalAlignmentOptions.Center;
        t.verticalAlignment = VerticalAlignmentOptions.Middle;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.fontSize = fontSize;
        t.fontStyle = FontStyles.Bold;
        t.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        t.rectTransform.sizeDelta = new Vector2(width, 0.12f);
        t.color = Color.white;
        t.outlineWidth = 0f; // clean lettering on a board (no heavy outline)
        t.outlineColor = new Color(0.1f, 0.07f, 0.03f);
        t.text = text;
        TextCentering.CenterOn(t, local);
        return t;
    }

    private void SelectMode(NetworkAvatarPlayer me, int m)
    {
        GameModes.Mode mode = GameModes.All[m];
        if (mode.scene == GameModes.CurrentScene)
        {
            me.GoToMySpot(); // already this game: just go to the circle
            return;
        }
        if (!GameModes.CanSwitchNow) return;
        modeTagline[m].text = "Loading...";
        TextCentering.CenterOn(modeTagline[m], modeTaglineHome[m]);
        Debug.Log($"CharacterStation: player chose game '{mode.title}'.");
        me.RequestMode(mode.scene);
    }

    /// <summary>Pointed podium: its model turns and its sign grows.</summary>
    private void AnimateModes()
    {
        if (modeModel == null) return;
        for (int m = 0; m < modeModel.Length; m++)
        {
            bool hover = m == hoveredMode;
            if (hover) modeModel[m].Rotate(0f, 45f * Time.deltaTime, 0f, Space.Self);
            modeSign[m].localScale = Vector3.one * (hover ? 1.12f : 1f);
        }
        hoveredMode = -1; // set again by the pointing next frame
    }

    /// <summary>Where a controller points, in world space (aim pose if available, else the grip pose).</summary>
    private bool PointerPose(UnityEngine.XR.InputDevice device, out Vector3 worldPos, out Vector3 worldDir)
    {
        worldPos = Vector3.zero; worldDir = Vector3.forward;
        if (!device.isValid || origin == null) return false;

        if (!device.TryGetFeatureValue(PointerPosition, out Vector3 p) || !device.TryGetFeatureValue(PointerRotation, out Quaternion q))
        {
            if (!device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out p) ||
                !device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out q))
                return false;
        }

        // Device poses are in tracking space: under the rig's camera-offset object.
        Transform space = origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : origin.transform;
        worldPos = space.TransformPoint(p);
        worldDir = (space.rotation * q) * Vector3.forward;
        return true;
    }

    private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
        return Vector3.Distance(p, a + ab * t);
    }

    private static void Buzz(bool left)
    {
        UnityEngine.XR.InputDevice d = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(
            left ? UnityEngine.XR.XRNode.LeftHand : UnityEngine.XR.XRNode.RightHand);
        if (d.isValid) d.SendHapticImpulse(0, 0.5f, 0.06f);
    }
}
