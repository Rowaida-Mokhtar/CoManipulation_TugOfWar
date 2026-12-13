using Unity.Netcode;
using UnityEngine;

/// <summary>
/// BASELINE condition, "Team rescue": interdependence WITHOUT a shared object.
///
/// Each player pulls THEIR OWN chest in their own lane (the partner's pulling never moves your
/// chest), but the two players share ONE goal and ONE result: the team succeeds only if BOTH chests
/// are on the dock before the 30 s round ends. No winner, no loser, no ranking.
///
/// Compared with the cooperative chest, the goal (positive interdependence) and the team result are
/// the same; the only difference is that the object is not shared. So cooperative vs. team rescue
/// isolates the effect of co-manipulation.
///
/// Same place, rope, pulling, chest, chest physics and round as the other conditions.
/// Put it on the TugOfWarManager of the TeamRescue scene (menu: Tug Of War > Create Team Rescue Scene).
/// </summary>
public class TeamRescueGame : PondChestGame
{
    [Header("Chest movement (same feel as the other chest games)")]
    public float acceleration = 0.5f;
    public float waterDrag = 1.5f;
    public float releaseBraking = 3f;
    public float maxSpeed = 0.7f;
    [Tooltip("Pull multiplier for a single player's chest. 2 = same speed as two players pulling the shared chest together.")]
    public float pullMultiplier = 2f;

    [Tooltip("A line of floats on the water between the two lanes, so each player clearly has their own chest.")]
    public bool laneDivider = true;

    /// <summary>Raised on every PC when a round ends: true = both chests rescued (team success).</summary>
    public static event System.Action<bool> Finished;

    public enum Result : byte { None, Success, TimeUp }

    // ---- Shared state (host writes) ----
    private readonly NetworkVariable<Vector2> travelled = new NetworkVariable<Vector2>(Vector2.zero); // x = A, y = B

    public override void GetLogValues(out float chestA, out float chestB, out float lateral)
    {
        chestA = travelled.Value.x; chestB = travelled.Value.y; lateral = float.NaN;
    }
    private readonly NetworkVariable<float> elapsed = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<Result> result = new NetworkVariable<Result>(Result.None);

    private float speedA, speedB, lastPullA, lastPullB; // host only

    private Vector2 shown;
    private Transform chestA, chestB;
    private CurvedRopeVisual ropeA, ropeB;
    private Transform endA, endB;
    private bool finishedRaised;

    private float LaneOf(bool sideA) => sideA ? -sideOffset : sideOffset;

    /// <summary>How many chests are on the dock (0, 1 or 2).</summary>
    public int Landed
    {
        get
        {
            Vector2 d = travelled.Value;
            return (d.x >= length - 0.001f ? 1 : 0) + (d.y >= length - 0.001f ? 1 : 0);
        }
    }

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

        // One shared dock spanning both lanes: one place the team brings both chests to.
        Transform dock = new GameObject("Shared dock").transform;
        float laneWidth = Mathf.Min(1.4f, sideOffset * 2f - 0.3f);
        float outer = sideOffset + laneWidth * 0.5f;
        DockPost(dock, -outer);
        DockPost(dock, outer);
        Planks(dock, 0f, outer * 2f);

        if (laneDivider) BuildLaneDivider();
        ApplyVisual(Vector2.zero);
    }

    private void BuildLaneDivider()
    {
        Transform line = new GameObject("Lane divider").transform;
        Color white = new Color(0.95f, 0.95f, 0.95f), blue = new Color(0.25f, 0.5f, 0.75f);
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
            fr.material.color = i % 2 == 0 ? blue : white;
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

        // A landed chest stays on the dock; the other player keeps pulling theirs.
        if (d.x < length) d.x = Mathf.Min(length, d.x + StepChest(ref speedA, ref lastPullA, inputA, dt));
        if (d.y < length) d.y = Mathf.Min(length, d.y + StepChest(ref speedB, ref lastPullB, inputB, dt));
        travelled.Value = d;

        if (d.x >= length && d.y >= length)
        {
            result.Value = Result.Success;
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

    public override string GrabText => "Grab your rope - rescue both chests together!";
    public override string WaitingForOtherText => "Waiting for your partner to grab their rope...";

    public override string PlayingText(int secondsLeft) =>
        Landed == 1 ? "1 of 2 chests on the dock" : ""; // the time is on the round clock

    public override string ResultText()
    {
        switch (result.Value)
        {
            case Result.Success:
                return $"TEAM SUCCESS!\nBoth chests rescued\n{elapsed.Value:0.0} s";
            case Result.TimeUp:
                return Landed == 1
                    ? "TIME'S UP!\n1 of 2 chests rescued\nTry again together"
                    : "TIME'S UP!\nNo chest rescued\nTry again together";
            default:
                return "";
        }
    }

    private void OnResultChanged(Result previous, Result current)
    {
        if (current == Result.None) { finishedRaised = false; return; }
        if (finishedRaised) return;
        finishedRaised = true;
        Finished?.Invoke(current == Result.Success);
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
