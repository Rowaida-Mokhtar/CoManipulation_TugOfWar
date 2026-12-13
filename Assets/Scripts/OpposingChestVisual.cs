using UnityEngine;

/// <summary>
/// OPPOSING condition, chest version: the tug-of-war is played over a treasure chest floating in
/// the pond between the two players. One rope comes out of the chest's front (to Player A), one out
/// of its back (to Player B). Each player pulls the chest toward their own side; the chest moves
/// with the tug, and the player who is dragged into the pond loses, exactly as in the rope-only
/// tug-of-war.
///
/// This component only changes what is SEEN. All game logic (pulling, physics, falling into the
/// pond, round clock, haptics, reactions, practice bot) is the existing, tested tug-of-war logic
/// in TugOfWarController / NetworkTugOfWar. Put it on the TugOfWarManager of the OpposingChest scene
/// (menu: Tug Of War > Set Up Opposing Chest Scene).
///
/// It uses the same chest and rope look as the cooperative and race chest games (no docks).
/// </summary>
public class OpposingChestVisual : MonoBehaviour
{
    public Vector3 chestSize = new Vector3(0.68f, 0.42f, 0.45f);
    public float ropeSag = 0.06f; // small sag: the rope stays above the dock planks
    public float ropeRadius = 0.025f;
    [Tooltip("Sideways shift of the round clock (metres). 0 = in the middle of the pond: the sign stands high on two posts 1.5 m apart, so the chest and ropes pass underneath it.")]
    public float clockSideOffset = 0f;

    /// <summary>The chest visual in this scene (null in other scenes).</summary>
    public static OpposingChestVisual Instance { get; private set; }

    /// <summary>Sideways direction (flat): used to move the clock out of the chest's way.</summary>
    public Vector3 Side => controller != null ? Vector3.Cross(controller.PullAxis, Vector3.up).normalized : Vector3.right;

    private TugOfWarController controller;
    private Transform chest, ringA, ringB;
    private CurvedRopeVisual ropeA, ropeB;
    private Transform endA, endB;
    private float waterY;
    private bool built;

    private void Awake()
    {
        controller = GetComponent<TugOfWarController>();
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Start()
    {
        if (controller == null || controller.playerA == null || controller.playerB == null)
        {
            Debug.LogWarning("OpposingChestVisual: needs the TugOfWarController with Player A and B.");
            return;
        }

        waterY = controller.pondLossZone != null
            ? controller.pondLossZone.bounds.max.y - chestSize.y * 0.35f
            : controller.playerA.position.y - 0.2f;

        Material ropeMat = HideTugOfWarProps();
        BuildChest();
        ropeA = MakeRope("Chest rope A (front)", ringA, controller.playerA, endA, ropeMat);
        ropeB = MakeRope("Chest rope B (back)", ringB, controller.playerB, endB, ropeMat);
        built = true;
        LateUpdate();
    }

    /// <summary>Called by NetworkTugOfWar: attach a player's rope to their hands (null = resting).</summary>
    public void SetRopeEnd(bool sideA, Transform end)
    {
        if (sideA) endA = end; else endB = end; // kept in case the ropes are not built yet
        CurvedRopeVisual r = sideA ? ropeA : ropeB;
        if (r != null) r.handB = end;
    }

    private void LateUpdate()
    {
        if (!built) return;

        // The chest is always halfway between the two players, who move together with the tug.
        Vector3 mid = (controller.playerA.position + controller.playerB.position) * 0.5f;
        mid.y = waterY + Mathf.Sin(Time.time * 1.6f) * 0.025f;

        // Front (+z, ring A) toward Player A, back (ring B) toward Player B.
        Vector3 toA = -controller.PullAxis;
        Quaternion rot = toA.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(toA, Vector3.up) : Quaternion.identity;
        chest.SetPositionAndRotation(mid, rot * Quaternion.Euler(Mathf.Sin(Time.time * 1.1f) * 1.5f, 0f, 0f));
    }

    // ---------------- Building ----------------

    private Material HideTugOfWarProps()
    {
        Material mat = null;
        if (controller.rope != null)
        {
            Renderer[] old = controller.rope.GetComponentsInChildren<Renderer>();
            if (old.Length > 0) mat = old[0].sharedMaterial;
            foreach (Renderer r in old) r.enabled = false; // the straight middle rope is replaced by the chest ropes
        }
        if (controller.balanceMarker != null) controller.balanceMarker.gameObject.SetActive(false);
        // The old "PLAYER A/B LOSES!" ground markers (hidden in the chest games too).
        if (controller.losingLineA != null) controller.losingLineA.gameObject.SetActive(false);
        if (controller.losingLineB != null) controller.losingLineB.gameObject.SetActive(false);
        return mat;
    }

    private void BuildChest()
    {
        chest = new GameObject("Treasure Chest (opposing)").transform;
        Color wood = new Color(0.45f, 0.27f, 0.12f), lid = new Color(0.55f, 0.34f, 0.15f), gold = new Color(0.95f, 0.75f, 0.2f);
        Vector3 sz = chestSize;
        PondChestGame.Box(chest, "Body", new Vector3(0f, sz.y * 0.4f, 0f), new Vector3(sz.x, sz.y * 0.8f, sz.z), wood);
        PondChestGame.Box(chest, "Lid", new Vector3(0f, sz.y * 0.9f, 0f), new Vector3(sz.x * 1.02f, sz.y * 0.22f, sz.z * 1.02f), lid);
        PondChestGame.Box(chest, "Band L", new Vector3(-sz.x * 0.3f, sz.y * 0.5f, 0f), new Vector3(0.06f, sz.y * 1.04f, sz.z * 1.04f), gold);
        PondChestGame.Box(chest, "Band R", new Vector3(sz.x * 0.3f, sz.y * 0.5f, 0f), new Vector3(0.06f, sz.y * 1.04f, sz.z * 1.04f), gold);
        PondChestGame.Box(chest, "Lock front", new Vector3(0f, sz.y * 0.72f, sz.z * 0.52f), new Vector3(0.12f, 0.14f, 0.04f), gold);
        PondChestGame.Box(chest, "Lock back", new Vector3(0f, sz.y * 0.72f, -sz.z * 0.52f), new Vector3(0.12f, 0.14f, 0.04f), gold);

        ringA = new GameObject("Rope ring A (front)").transform;
        ringA.SetParent(chest, false);
        ringA.localPosition = new Vector3(0f, sz.y * 0.55f, sz.z * 0.5f);
        ringB = new GameObject("Rope ring B (back)").transform;
        ringB.SetParent(chest, false);
        ringB.localPosition = new Vector3(0f, sz.y * 0.55f, -sz.z * 0.5f);
    }

    private CurvedRopeVisual MakeRope(string ropeName, Transform ring, Transform playerAnchor, Transform hands, Material mat)
    {
        GameObject go = new GameObject(ropeName);
        go.AddComponent<MeshFilter>();
        MeshRenderer mr = go.AddComponent<MeshRenderer>();
        if (mat != null) mr.sharedMaterial = mat;
        CurvedRopeVisual r = go.AddComponent<CurvedRopeVisual>();
        r.handA = ring;            // chest end
        r.playerB = playerAnchor;  // the player's spot until they (or the bot) hold the rope
        r.handB = hands;
        r.sagDepth = ropeSag;
        r.radius = ropeRadius;
        return r;
    }
}
