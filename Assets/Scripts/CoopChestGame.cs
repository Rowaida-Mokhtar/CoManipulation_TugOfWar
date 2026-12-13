using Unity.Netcode;
using UnityEngine;

/// <summary>
/// COOPERATIVE condition: both players pull ONE treasure chest out of the pond together.
/// Each player holds their own rope (both hands, as in the tug-of-war); both ropes are tied
/// to the same chest. Put it on the TugOfWarManager in the cooperative scene.
///
/// Rules (all on the host):
/// - The chest moves forward fastest when BOTH pull. One player alone barely moves it.
/// - Pulling harder than your partner drags the chest toward your side (steering).
/// - A gentle water current pushes it sideways, so the pair has to keep correcting.
/// - It only lands when it fits between the two dock posts; otherwise it bumps the bank.
/// - Team result: landed (with time) or time's up (shared 30 s round limit).
/// </summary>
public class CoopChestGame : PondChestGame
{
    [Header("Chest movement (forward)")]
    [Tooltip("How quickly the chest speeds up per unit of pull.")]
    public float acceleration = 0.5f;
    [Tooltip("Water drag on the chest.")]
    public float waterDrag = 1.5f;
    [Tooltip("Extra drag while nobody is pulling, so it stops instead of gliding.")]
    public float releaseBraking = 3f;
    [Tooltip("Top speed of the chest (metres per second).")]
    public float maxSpeed = 0.7f;
    [Tooltip("How much a single player's extra pull still moves it forward (0 = only pulling together counts).")]
    [Range(0f, 1f)] public float soloPullShare = 0.3f;

    [Header("Steering (sideways)")]
    [Tooltip("Sideways speed per unit of pull difference between the two players.")]
    public float steerSpeed = 0.25f;
    [Tooltip("Strength of the sideways water current (metres per second). 0 = calm water.")]
    public float currentStrength = 0.18f;
    [Tooltip("Seconds for the current to swing from one side to the other and back.")]
    public float currentPeriod = 9f;
    [Tooltip("How quickly the sideways movement follows the pulls/current.")]
    public float lateralResponse = 2f;

    [Header("Dock (the finish)")]
    [Tooltip("Gap between the two dock posts (metres). The chest must fit through it.")]
    public float dockGapWidth = 1.8f;
    // The round time limit is NOT set here: it is NetworkTugOfWar's "Round Time Limit",
    // shared by every condition so they can never differ.

    /// <summary>Raised on every PC when a round ends. true = landed, false = time's up.</summary>
    public static event System.Action<bool> Finished;

    public enum Result : byte { None, Landed, TimeUp }

    // ---- Shared state (host writes) ----
    // x = metres travelled toward the dock, y = sideways offset (+ = toward side B), z = yaw (degrees)
    private readonly NetworkVariable<Vector3> chest = new NetworkVariable<Vector3>(Vector3.zero);

    public override void GetLogValues(out float chestA, out float chestB, out float lateral)
    {
        Vector3 c = chest.Value; // one shared chest
        chestA = c.x; chestB = float.NaN; lateral = c.y;
    }
    private readonly NetworkVariable<float> elapsed = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<float> bestTime = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<Result> result = new NetworkVariable<Result>(Result.None);
    private readonly NetworkVariable<bool> blocked = new NetworkVariable<bool>(false);

    // Host-only physics
    private float speed, lateralSpeed, yaw, lastPullTime;

    // Display
    private Vector3 shown;
    private Transform chestRoot;
    private CurvedRopeVisual ropeA, ropeB;
    private Transform endA, endB;
    private bool finishedRaised;

    public override void OnNetworkSpawn()
    {
        result.OnValueChanged += OnResultChanged;
        if (IsServer) ServerReset();
        shown = chest.Value;
    }

    public override void OnNetworkDespawn()
    {
        result.OnValueChanged -= OnResultChanged;
    }

    // ---------------- Scene ----------------

    protected override void BuildScene()
    {
        chestRoot = BuildChest("Treasure Chest");
        Transform ringA = AddRing(chestRoot, "Rope ring A", -chestSize.x * 0.35f);
        Transform ringB = AddRing(chestRoot, "Rope ring B", chestSize.x * 0.35f);
        ropeA = MakeRope("Chest rope A", ringA, controller.playerA, endA);
        ropeB = MakeRope("Chest rope B", ringB, controller.playerB, endB);

        Transform dock = new GameObject("Dock").transform;
        float half = dockGapWidth * 0.5f + 0.08f;
        DockPost(dock, -half);
        DockPost(dock, half);
        Planks(dock, 0f, dockGapWidth);

        ApplyVisual(Vector3.zero);
    }

    public override void SetRopeEnd(bool sideA, Transform end)
    {
        if (sideA) endA = end; else endB = end; // kept in case the ropes are not built yet
        CurvedRopeVisual r = sideA ? ropeA : ropeB;
        if (r != null) r.handB = end;
    }

    // ---------------- Host ----------------

    public override void ServerReset()
    {
        speed = lateralSpeed = yaw = lastPullTime = 0f;
        chest.Value = Vector3.zero;
        elapsed.Value = 0f;
        result.Value = Result.None;
        blocked.Value = false;
        finishedRaised = false;
    }

    public override bool ServerStep(float inputA, float inputB, float dt)
    {
        if (!layoutReady || result.Value != Result.None) return true;

        Vector3 s = chest.Value;
        float t = elapsed.Value + dt;
        elapsed.Value = t;

        // Forward: pulling together counts fully, one player's extra only partly.
        float together = 2f * Mathf.Min(inputA, inputB);
        float extra = Mathf.Abs(inputA - inputB);
        speed += (together + soloPullShare * extra) * acceleration * dt;
        if (inputA > 0f || inputB > 0f) lastPullTime = t;
        bool resting = t - lastPullTime > brakeDelay; // nobody has pulled for a while (not just a return stroke)
        float drag = waterDrag + (resting ? releaseBraking : 0f);
        speed *= Mathf.Exp(-drag * dt);
        speed = Mathf.Clamp(speed, 0f, maxSpeed);

        // Sideways: the stronger puller drags it toward their side (+ = toward B), plus the current.
        float current = currentStrength * Mathf.Sin(2f * Mathf.PI * t / Mathf.Max(currentPeriod, 0.5f));
        float targetLateral = (inputB - inputA) * steerSpeed + current;
        lateralSpeed = Mathf.Lerp(lateralSpeed, targetLateral, 1f - Mathf.Exp(-lateralResponse * dt));

        s.x += speed * dt;
        s.y = Mathf.Clamp(s.y + lateralSpeed * dt, -bankLimit, bankLimit);

        // The chest turns toward the side being pulled harder.
        float targetYaw = Mathf.Clamp((inputB - inputA) * 12f + lateralSpeed * 30f, -25f, 25f);
        yaw = Mathf.Lerp(yaw, targetYaw, 1f - Mathf.Exp(-3f * dt));
        s.z = yaw;

        // The dock: only lands when it fits between the posts.
        float tolerance = Mathf.Max(0.05f, (dockGapWidth - chestSize.x) * 0.5f);
        bool aligned = Mathf.Abs(s.y) <= tolerance;
        bool atDock = s.x >= length;
        blocked.Value = atDock && !aligned;
        if (atDock && !aligned)
        {
            s.x = length - 0.02f; // bumps the bank next to the dock
            speed = 0f;
        }
        chest.Value = s;

        if (atDock && aligned)
        {
            s.x = length;
            chest.Value = s;
            if (bestTime.Value <= 0f || t < bestTime.Value) bestTime.Value = t;
            result.Value = Result.Landed;
            return true;
        }
        return false;
    }

    public override void ServerTimeUp()
    {
        if (result.Value == Result.None)
            result.Value = Result.TimeUp;
    }

    // ---------------- Text for the shared sign ----------------

    public override string GrabText => "Grab your rope - pull the chest out together!";
    public override string WaitingForOtherText => "Waiting for your partner to grab their rope...";

    public override string PlayingText(int secondsLeft) =>
        blocked.Value ? "Steer it between the posts!" : ""; // the time is on the round clock

    public override string ResultText()
    {
        string best = bestTime.Value > 0f ? $"\nBest: {bestTime.Value:0.0} s" : "";
        switch (result.Value)
        {
            case Result.Landed: return $"CHEST LANDED!\n{elapsed.Value:0.0} s{best}";
            case Result.TimeUp: return "Time's up!\nTry again together" + best;
            default: return "";
        }
    }

    private void OnResultChanged(Result previous, Result current)
    {
        if (current == Result.None) { finishedRaised = false; return; }
        if (finishedRaised) return;
        finishedRaised = true;
        Finished?.Invoke(current == Result.Landed);
    }

    // ---------------- Display (every PC) ----------------

    private void LateUpdate()
    {
        if (!layoutReady || chestRoot == null) return;

        Vector3 target = IsSpawned ? chest.Value : Vector3.zero;
        if (IsServer || (target - shown).sqrMagnitude > 1f)
            shown = target; // host is exact; snap on a reset
        else
            shown = Vector3.Lerp(shown, target, 1f - Mathf.Exp(-15f * Time.deltaTime));

        ApplyVisual(shown);
    }

    private void ApplyVisual(Vector3 s)
    {
        chestRoot.SetPositionAndRotation(PondPoint(s.x, s.y, bob: s.x < length - 0.05f), ChestRotation(s.z));
    }
}
