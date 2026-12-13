using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Shared base for the two pond-chest conditions, so they look and feel the same and differ
/// ONLY in whether the object is shared:
/// - CoopChestGame: one chest, two ropes (cooperative co-manipulation)
/// - RaceChestGame: two chests, one rope each (no co-manipulation)
///
/// Both players stand side by side on the shore (Player A left, Player B right) facing the pond.
/// The layout (where the chest starts, where the dock is) is worked out from the pond and the
/// players' spots, so no manual placing is needed.
///
/// NetworkTugOfWar runs the shared match flow (both grab to start, countdown, 30 s round, reset)
/// and hands the "playing" part to this component when one is on the TugOfWarManager.
/// </summary>
public abstract class PondChestGame : NetworkBehaviour
{
    [Header("Layout (worked out from the pond and the players' spots)")]
    [Tooltip("Distance (metres) a chest has to travel. 0 = from the far side of the pond.")]
    public float pathLength = 0f;
    public Vector3 chestSize = new Vector3(0.68f, 0.42f, 0.45f);

    [Header("Gliding between strokes (same in both pond games)")]
    [Tooltip("Seconds without pulling before the chest brakes. Covers the moment you bring your hands " +
             "forward for the next pull, so the chest glides between strokes instead of stopping each time.")]
    public float brakeDelay = 0.5f;

    [Header("Ropes")]
    public float ropeSag = 0.06f; // small sag: the rope stays above the dock planks
    public float ropeRadius = 0.025f;

    /// <summary>The pond game in this scene (null in the tug-of-war scene).</summary>
    public static PondChestGame Instance { get; private set; }

    /// <summary>Direction the players face (from the shore toward the pond), flat.</summary>
    public Vector3 Forward => forward;

    /// <summary>Where the clock sign stands: on the far bank, straight ahead of the middle between the players.</summary>
    public Vector3 ClockPoint => startPoint + forward * 1.6f;

    protected TugOfWarController controller;
    protected bool layoutReady;
    protected Vector3 forward, right;       // right = from Player A toward Player B
    protected Vector3 dockPoint, startPoint; // centre line, at water level
    protected float length, bankLimit, waterY;
    protected float sideOffset;             // half the distance between the two players

    private Material ropeMaterial;

    protected virtual void Awake()
    {
        controller = GetComponent<TugOfWarController>();
        Instance = this;
        BuildLayout();
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
    }

    private void Start()
    {
        if (!layoutReady) return;
        HideTugOfWarProps();
        BuildScene();
    }

    // ---------------- What each game provides ----------------

    /// <summary>Create the chest(s), dock and ropes.</summary>
    protected abstract void BuildScene();
    /// <summary>Host: put everything back for a new round.</summary>
    public abstract void ServerReset();
    /// <summary>Host: one step. Returns true when the round is over.</summary>
    public abstract bool ServerStep(float inputA, float inputB, float dt);
    /// <summary>Host: the shared round time ran out.</summary>
    public abstract void ServerTimeUp();
    /// <summary>Attach the shore end of a player's rope (null = lying on the grass).</summary>
    public abstract void SetRopeEnd(bool sideA, Transform end);

    /// <summary>
    /// For the study log: chest A and chest B metres travelled (a single shared chest uses A), and the
    /// shared chest's sideways offset. NaN where it does not apply.
    /// </summary>
    public virtual void GetLogValues(out float chestA, out float chestB, out float lateral)
    {
        chestA = chestB = lateral = float.NaN;
    }

    public abstract string PlayingText(int secondsLeft);
    public abstract string ResultText();
    public abstract string GrabText { get; }
    public abstract string WaitingForOtherText { get; }

    // ---------------- Layout ----------------

    private void BuildLayout()
    {
        if (controller == null || controller.playerA == null || controller.playerB == null) return;

        Vector3 a = controller.playerA.position, b = controller.playerB.position;
        Vector3 mid = (a + b) * 0.5f;

        right = b - a; right.y = 0f;
        sideOffset = right.magnitude * 0.5f;
        if (sideOffset > 2f)
            Debug.LogWarning($"{GetType().Name}: Player A and Player B are {sideOffset * 2f:0.0} m apart, not side by side. " +
                             "Run 'Tug Of War > Set Up ... Chest Scene' in this scene and save.");
        right = right.sqrMagnitude > 0.0001f ? right.normalized : Vector3.right;

        // Forward = toward the pond (whichever side of the A-B line it is on).
        forward = Vector3.Cross(right, Vector3.up).normalized;
        Bounds pond = controller.pondLossZone != null
            ? controller.pondLossZone.bounds
            : new Bounds(mid + forward * 6f, new Vector3(5f, 1f, 7f));
        Vector3 toPond = pond.center - mid; toPond.y = 0f;
        if (Vector3.Dot(toPond, forward) < 0f) forward = -forward;

        // Where the straight line from the players enters and leaves the water.
        Vector3 flatMid = new Vector3(mid.x, pond.center.y, mid.z);
        float near = pond.IntersectRay(new Ray(flatMid, forward), out float dn) ? dn : 2f;
        float far = pond.IntersectRay(new Ray(flatMid + forward * 100f, -forward), out float df) ? 100f - df : near + 6f;

        waterY = pond.max.y - chestSize.y * 0.35f;
        dockPoint = flatMid + forward * (near + 0.35f);
        float available = Mathf.Max(1f, far - near - 1.2f);
        length = pathLength > 0f ? Mathf.Min(pathLength, available) : available;
        startPoint = dockPoint + forward * length;

        // Sideways room in the water (half the pond width along "right"), minus the chest.
        float halfWidth = pond.extents.x * Mathf.Abs(right.x) + pond.extents.z * Mathf.Abs(right.z);
        bankLimit = Mathf.Max(0.3f, halfWidth - chestSize.x * 0.6f);

        dockPoint.y = startPoint.y = waterY;
        layoutReady = true;
    }

    /// <summary>World position of a chest that has travelled 'travelled' metres, 'lateral' metres toward side B.</summary>
    protected Vector3 PondPoint(float travelled, float lateral, bool bob)
    {
        Vector3 p = startPoint - forward * travelled + right * lateral;
        p.y = waterY + (bob ? Mathf.Sin(Time.time * 1.6f + lateral) * 0.025f : 0f);
        return p;
    }

    /// <summary>A chest's rotation: front toward the players, turned by 'yaw' degrees.</summary>
    protected Quaternion ChestRotation(float yaw) =>
        Quaternion.LookRotation(-forward, Vector3.up) * Quaternion.Euler(0f, yaw, 0f);

    // ---------------- Building blocks ----------------

    private void HideTugOfWarProps()
    {
        if (controller.rope != null)
        {
            Renderer[] old = controller.rope.GetComponentsInChildren<Renderer>();
            if (old.Length > 0) ropeMaterial = old[0].sharedMaterial;
            foreach (Renderer r in old) r.enabled = false; // the tug-of-war rope is not used here
        }
        if (controller.balanceMarker != null) controller.balanceMarker.gameObject.SetActive(false);
        if (controller.losingLineA != null) controller.losingLineA.gameObject.SetActive(false);
        if (controller.losingLineB != null) controller.losingLineB.gameObject.SetActive(false);
    }

    /// <summary>A simple wooden treasure chest; its front (+z) is where the rope rings go.</summary>
    protected Transform BuildChest(string chestName)
    {
        Transform root = new GameObject(chestName).transform;
        root.rotation = ChestRotation(0f);
        Color wood = new Color(0.45f, 0.27f, 0.12f), lid = new Color(0.55f, 0.34f, 0.15f), gold = new Color(0.95f, 0.75f, 0.2f);
        Vector3 sz = chestSize;
        Box(root, "Body", new Vector3(0f, sz.y * 0.4f, 0f), new Vector3(sz.x, sz.y * 0.8f, sz.z), wood);
        Box(root, "Lid", new Vector3(0f, sz.y * 0.9f, 0f), new Vector3(sz.x * 1.02f, sz.y * 0.22f, sz.z * 1.02f), lid);
        Box(root, "Band L", new Vector3(-sz.x * 0.3f, sz.y * 0.5f, 0f), new Vector3(0.06f, sz.y * 1.04f, sz.z * 1.04f), gold);
        Box(root, "Band R", new Vector3(sz.x * 0.3f, sz.y * 0.5f, 0f), new Vector3(0.06f, sz.y * 1.04f, sz.z * 1.04f), gold);
        Box(root, "Lock", new Vector3(0f, sz.y * 0.72f, sz.z * 0.52f), new Vector3(0.12f, 0.14f, 0.04f), gold);
        return root;
    }

    /// <summary>A rope ring on the chest's front, 'towardB' metres toward Player B's side.</summary>
    protected Transform AddRing(Transform chest, string ringName, float towardB)
    {
        Transform ring = new GameObject(ringName).transform;
        ring.SetParent(chest, false);
        // The chest's local +x may point toward A or toward B; pick the sign that means "toward B".
        float sign = Vector3.Dot(chest.rotation * Vector3.right, right) >= 0f ? 1f : -1f;
        ring.localPosition = new Vector3(towardB * sign, chestSize.y * 0.55f, chestSize.z * 0.5f);
        return ring;
    }

    /// <summary>A rope from a chest ring to a player's hands (the player's spot until they hold it).</summary>
    protected CurvedRopeVisual MakeRope(string ropeName, Transform ring, Transform playerAnchor, Transform hands)
    {
        GameObject go = new GameObject(ropeName);
        go.AddComponent<MeshFilter>();
        MeshRenderer mr = go.AddComponent<MeshRenderer>();
        if (ropeMaterial != null) mr.sharedMaterial = ropeMaterial;
        CurvedRopeVisual r = go.AddComponent<CurvedRopeVisual>();
        r.handA = ring;            // chest end
        r.playerB = playerAnchor;  // shore end until a player (or the bot) takes it
        r.handB = hands;
        r.sagDepth = ropeSag;
        r.radius = ropeRadius;
        return r;
    }

    /// <summary>A dock post standing in the water at the shore edge, 'lateral' metres toward side B.</summary>
    protected void DockPost(Transform parent, float lateral)
    {
        Color post = new Color(0.36f, 0.22f, 0.1f), cap = new Color(1f, 0.85f, 0.25f);
        Quaternion rot = Quaternion.LookRotation(forward, Vector3.up);
        Vector3 p = dockPoint + right * lateral;
        float bottom = waterY - 0.4f, top = controller.playerA.position.y + 1.1f;
        Box(parent, "Dock post", new Vector3(p.x, (bottom + top) * 0.5f, p.z), new Vector3(0.14f, top - bottom, 0.14f), post, rot);
        Box(parent, "Post cap", new Vector3(p.x, top + 0.06f, p.z), new Vector3(0.2f, 0.12f, 0.2f), cap, rot);
    }

    /// <summary>Landing planks at the shore edge where a chest ends up.</summary>
    protected void Planks(Transform parent, float lateral, float width)
    {
        Color plank = new Color(0.6f, 0.43f, 0.25f);
        Vector3 deck = dockPoint - forward * 0.15f + right * lateral;
        // Plank tops sit just BELOW the chest bottom (chest bottom = waterY), so a landed chest rests on them.
        Box(parent, "Landing planks", new Vector3(deck.x, waterY - 0.036f, deck.z),
            new Vector3(width, 0.06f, 0.8f), plank, Quaternion.LookRotation(forward, Vector3.up));
    }

    public static void Box(Transform parent, string boxName, Vector3 pos, Vector3 size, Color color, Quaternion? worldRot = null)
    {
        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        g.name = boxName;
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(parent, false);
        if (worldRot.HasValue) g.transform.SetPositionAndRotation(pos, worldRot.Value);
        else g.transform.localPosition = pos;
        g.transform.localScale = size;
        Renderer r = g.GetComponent<Renderer>();
        Material baseMat = LitBase();
        if (baseMat != null) r.material = new Material(baseMat);
        r.material.color = color;
    }

    private static Material litBase;

    /// <summary>
    /// A plain URP Lit material for shapes made in code. In builds a primitive's built-in default
    /// material shows PINK under URP, and the pipeline's defaultMaterial only exists in the Editor,
    /// so use the URP Lit shader (it is in every build because the rope/player materials use it).
    /// </summary>
    public static Material LitBase()
    {
        if (litBase != null) return litBase;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) lit = Shader.Find("Universal Render Pipeline/Simple Lit");
        if (lit != null)
            litBase = new Material(lit);
        else if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
            litBase = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.defaultMaterial;
        if (litBase == null)
            Debug.LogWarning("PondChestGame: no URP Lit shader found; shapes made in code may look pink in builds.");
        return litBase;
    }
}
