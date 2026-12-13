using Unity.Netcode;
using UnityEngine;

/// <summary>
/// NO CO-MANIPULATION condition: each player pulls THEIR OWN chest out of the pond, side by side,
/// in separate lanes. Same place, same rope, same pulling, same chest and the same 30 s round as
/// the other conditions; the only difference is that nothing is shared. First chest on the dock wins.
/// Put it on the TugOfWarManager in the race scene.
///
/// - Each chest moves only with its own player's pull (nobody can help or hinder the other).
/// - Each chest is "half the weight" of the shared cooperative chest, so one player pulling
///   moves their chest as fast as two players pulling together move the shared one.
/// - Time's up: whoever pulled their chest further wins (nearly even = draw).
/// - The rope vibration is your OWN rope only (there is no partner to feel).
/// </summary>
public class RaceChestGame : PondChestGame
{
    [Header("Chest movement (same feel as the cooperative chest)")]
    public float acceleration = 0.5f;
    public float waterDrag = 1.5f;
    public float releaseBraking = 3f;
    public float maxSpeed = 0.7f;
    [Tooltip("Pull multiplier for a single player's chest. 2 = same speed as two players pulling the shared chest together.")]
    public float pullMultiplier = 2f;

    [Header("Result")]
    [Tooltip("Time's up: a lead smaller than this (metres) counts as a draw.")]
    public float drawMargin = 0.05f;
    [Tooltip("A line of floats on the water between the two lanes.")]
    public bool laneDivider = true;

    /// <summary>Raised on every PC when a race ends. Winner: 1 = Player A, 2 = Player B, 0 = draw.</summary>
    public static event System.Action<int> Finished;

    public enum Result : byte { None, AWins, BWins, Draw }

    // ---- Shared state (host writes) ----
    private readonly NetworkVariable<Vector2> travelled = new NetworkVariable<Vector2>(Vector2.zero); // x = A, y = B

    public override void GetLogValues(out float chestA, out float chestB, out float lateral)
    {
        chestA = travelled.Value.x; chestB = travelled.Value.y; lateral = float.NaN;
    }
    private readonly NetworkVariable<float> elapsed = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<Result> result = new NetworkVariable<Result>(Result.None);
    private readonly NetworkVariable<bool> byTime = new NetworkVariable<bool>(false);

    private float speedA, speedB, lastPullA, lastPullB; // host only

    private Vector2 shown;
    private Transform chestA, chestB;
    private CurvedRopeVisual ropeA, ropeB;
    private Transform endA, endB;
    private bool finishedRaised;

    /// <summary>Each lane is centred in front of its player.</summary>
    private float LaneOf(bool sideA) => sideA ? -sideOffset : sideOffset;

    public override void OnNetworkSpawn()
    {
        result.OnValueChanged += OnResultChanged;
        if (IsServer) ServerReset();
        shown = travelled.Value;
    }

    public override void OnNetworkDespawn()
    {
        result.OnValueChanged -= OnResultChanged;
    }

    // ---------------- Scene ----------------

    protected override void BuildScene()
    {
        chestA = BuildChest("Treasure Chest A");
        chestB = BuildChest("Treasure Chest B");
        ropeA = MakeRope("Chest rope A", AddRing(chestA, "Rope ring A", 0f), controller.playerA, endA);
        ropeB = MakeRope("Chest rope B", AddRing(chestB, "Rope ring B", 0f), controller.playerB, endB);

        // A small dock for each lane: posts on both sides, planks between.
        Transform dock = new GameObject("Docks").transform;
        float laneWidth = Mathf.Min(1.4f, sideOffset * 2f - 0.3f);
        foreach (bool sideA in new[] { true, false })
        {
            float lane = LaneOf(sideA);
            DockPost(dock, lane - laneWidth * 0.5f);
            DockPost(dock, lane + laneWidth * 0.5f);
            Planks(dock, lane, laneWidth);
        }

        if (laneDivider)
            BuildLaneDivider();

        ApplyVisual(Vector2.zero);
    }

    private void BuildLaneDivider()
    {
        Transform line = new GameObject("Lane divider").transform;
        Color red = new Color(0.9f, 0.2f, 0.15f), white = new Color(0.95f, 0.95f, 0.95f);
        int count = Mathf.Max(2, Mathf.RoundToInt(length / 0.6f));
        for (int i = 0; i <= count; i++)
        {
            Vector3 p = PondPoint(length * i / count, 0f, bob: false);
            GameObject f = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            f.name = "Float";
            Destroy(f.GetComponent<Collider>());
            f.transform.SetParent(line, false);
            f.transform.position = p + Vector3.up * 0.05f;
            f.transform.localScale = Vector3.one * 0.14f;
            Renderer fr = f.GetComponent<Renderer>();
            if (LitBase() != null) fr.material = new Material(LitBase()); // not pink in builds
            fr.material.color = i % 2 == 0 ? red : white;
        }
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
        speedA = speedB = lastPullA = lastPullB = 0f;
        travelled.Value = Vector2.zero;
        elapsed.Value = 0f;
        result.Value = Result.None;
        byTime.Value = false;
        finishedRaised = false;
    }

    private float StepChest(ref float speed, ref float lastPull, float input, float dt)
    {
        float now = elapsed.Value;
        speed += input * pullMultiplier * acceleration * dt;
        if (input > 0f) lastPull = now;
        bool resting = now - lastPull > brakeDelay; // not pulling for a while (not just a return stroke)
        speed *= Mathf.Exp(-(waterDrag + (resting ? releaseBraking : 0f)) * dt);
        speed = Mathf.Clamp(speed, 0f, maxSpeed);
        return speed * dt;
    }

    public override bool ServerStep(float inputA, float inputB, float dt)
    {
        if (!layoutReady || result.Value != Result.None) return true;

        elapsed.Value += dt;
        Vector2 d = travelled.Value;
        d.x += StepChest(ref speedA, ref lastPullA, inputA, dt);
        d.y += StepChest(ref speedB, ref lastPullB, inputB, dt);

        bool aHome = d.x >= length, bHome = d.y >= length;
        if (aHome || bHome)
        {
            // Both in the same frame: whoever went further past the line.
            Result r = aHome && bHome ? (Mathf.Approximately(d.x, d.y) ? Result.Draw : d.x > d.y ? Result.AWins : Result.BWins)
                                      : aHome ? Result.AWins : Result.BWins;
            d = new Vector2(Mathf.Min(d.x, length), Mathf.Min(d.y, length));
            travelled.Value = d;
            result.Value = r;
            return true;
        }

        travelled.Value = d;
        return false;
    }

    public override void ServerTimeUp()
    {
        if (result.Value != Result.None) return;
        Vector2 d = travelled.Value;
        byTime.Value = true;
        result.Value = Mathf.Abs(d.x - d.y) < drawMargin ? Result.Draw : d.x > d.y ? Result.AWins : Result.BWins;
    }

    // ---------------- Text for the shared sign ----------------

    public override string GrabText => "Grab your rope - race your chest out!";
    public override string WaitingForOtherText => "Waiting for the other player to grab their rope...";

    public override string PlayingText(int secondsLeft) => ""; // the time is on the round clock

    public override string ResultText()
    {
        if (result.Value == Result.None) return "";
        if (result.Value == Result.Draw) return byTime.Value ? "TIME'S UP!\nIt's a draw" : "It's a draw!";

        bool aWon = result.Value == Result.AWins;
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        if (me == null)
            return aWon ? "Player A wins!" : "Player B wins!";

        bool iWon = aWon == me.IsSideA;
        if (byTime.Value)
            return iWon ? "TIME'S UP!\nYou pulled further - YOU WIN!" : "TIME'S UP!\nThe other chest got further";
        return iWon ? $"YOU WIN!\nYour chest landed first\n{elapsed.Value:0.0} s" : "Their chest landed first!";
    }

    private void OnResultChanged(Result previous, Result current)
    {
        if (current == Result.None) { finishedRaised = false; return; }
        if (finishedRaised) return;
        finishedRaised = true;
        Finished?.Invoke(current == Result.AWins ? 1 : current == Result.BWins ? 2 : 0);
    }

    // ---------------- Display (every PC) ----------------

    private void LateUpdate()
    {
        if (!layoutReady || chestA == null) return;

        Vector2 target = IsSpawned ? travelled.Value : Vector2.zero;
        if (IsServer || (target - shown).sqrMagnitude > 1f)
            shown = target; // host is exact; snap on a reset
        else
            shown = Vector2.Lerp(shown, target, 1f - Mathf.Exp(-15f * Time.deltaTime));

        ApplyVisual(shown);
    }

    private void ApplyVisual(Vector2 d)
    {
        chestA.SetPositionAndRotation(PondPoint(d.x, LaneOf(true), bob: d.x < length - 0.05f), ChestRotation(0f));
        chestB.SetPositionAndRotation(PondPoint(d.y, LaneOf(false), bob: d.y < length - 0.05f), ChestRotation(0f));
    }
}
