using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Walking around the garden between rounds (the thumbstick walking itself comes from the XR rig and is
/// switched on/off by GardenLobby):
///  - Follow the ground: walk up INTO the gazebo / onto raised floors and back down.
///    The garden model has no colliders, so low, walkable parts (floors, steps, boards, paths) get an invisible
///    collider on their own layer. The XR rig's body ignores that layer (nothing blocks you); it is only used
///    to find the floor height under your head.
///  - Your avatar is told how high you stand, so its feet are on the gazebo floor too (both PCs).
///  - Sit on the bench (inside the gazebo, the only bench in the garden): stand next to it and really sit down
///    on a chair. When your head drops 20 cm below your standing height for half a second, your avatar sits on
///    the bench (you slide onto the seat sideways; your view is never pushed down). Stand up or walk away and
///    it stands again. Both players see it. Testing: hold N next to the bench.
/// There is no teleporting (removed 2026-12-09).
/// Only while the game is waiting (never during a countdown or round). Added automatically to every scene.
/// </summary>
public class GardenWalking : MonoBehaviour
{
    public const int WalkLayer = 31;
    private const float MaxStepUp = 0.8f;    // highest step you can walk up (the gazebo floor is 0.7 m above the lawn)
    private const float NormalStep = 0.45f;  // steps higher than this only onto a large floor (not a rail or fence)
    private const float ClimbSpeed = 2.5f;   // metres per second up / down
    private const float SmallBump = 0.15f;   // height changes smaller than this are ignored (stones, tiles)

    // Sitting down for real
    private const float BenchReach = 0.9f;   // how close (to the bench's edge) your head must be to sit
    private const float SitDrop = 0.2f;      // head this much lower than standing = sitting (tested: standing 1.41 m)
    private const float StandDrop = 0.1f;    // head back within this of standing height = standing up
    private const float SitHoldTime = 0.5f;  // must stay low this long (a quick bend down is not sitting)
    private const float LeaveSeat = 0.6f;    // head this far from the seat = walked away

    private static GardenWalking instance;

    private readonly System.Collections.Generic.List<Renderer> benches = new System.Collections.Generic.List<Renderer>();
    private bool sitting;
    private Vector3 seatPoint;   // middle of the seat top under you
    private float seatYaw;       // direction you face on the bench
    private float standingEye;   // your eye height above the floor when standing (learnt while walking)
    private float lowTime;       // how long your head has been low next to the bench
    private bool toldNearBench, toldWhyNotSitting;
    private const float SeatedEyes = 0.75f; // eyes above the seat when seated (button or real chair)
    private bool sitButtonWasDown, sitByButton; // X button / N key: press to sit, press again to stand
    private Vector3 tableCenter; // the gazebo table: you sit facing it
    private bool hasTable;
    private Renderer swingSeat;  // the swing's seat board: you sit facing away from where you stood, not the table

    private XROrigin origin;
    private bool bodyFixed;   // the rig's body ignores the walking surfaces
    private bool climbing;    // in the middle of a real step up / down
    private readonly RaycastHit[] hits = new RaycastHit[16];

    // ---------------- Set-up (every scene) ----------------

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Hook()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    // Fast Enter Play Mode does not raise sceneLoaded for the scene that is already open.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AfterFirstScene() => SetUpScene();

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => SetUpScene();

    private static void SetUpScene()
    {
        if (instance == null)
        {
            GameObject go = new GameObject("Garden Walking");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<GardenWalking>();
        }
        instance.PrepareGarden();
    }

    private void PrepareGarden()
    {
        origin = null;
        climbing = false;
        sitting = false;
        lowTime = 0f;
        benches.Clear();
        hasTable = false;
        swingSeat = null;

        Transform garden = FindGarden();
        if (garden == null)
        {
            Debug.Log("GardenWalking: no garden model in this scene.");
            return;
        }

        int added = 0;
        foreach (MeshFilter mf in garden.GetComponentsInChildren<MeshFilter>(true))
        {
            Renderer r = mf.GetComponent<Renderer>();
            if (mf.sharedMesh == null || r == null) continue;

            // Benches, plants and lamps are never a floor (you would be lifted onto them when walking past).
            string n = mf.name.ToLowerInvariant();
            // The three benches around the gazebo table: one is called "Bench" in the garden model, the other two
            // are called "Cube.001" and "Cube.002" (same seat board, same height). Not a floor to walk onto.
            bool isBench = (n.StartsWith("bench") && !n.Contains("leg")) || IsNamed(n, "cube.001") || IsNamed(n, "cube.002");
            if (isBench) { benches.Add(r); continue; }
            // The swing by the fence (hanging from a tree): its seat board is called "Cube.316". It does not swing.
            if (IsNamed(n, "cube.316")) { benches.Add(r); swingSeat = r; continue; }
            if (n.StartsWith("tabletop")) { tableCenter = r.bounds.center; hasTable = true; }
            if (n.StartsWith("bench") || n.StartsWith("bush") || n.StartsWith("tree") || n.StartsWith("leaves") ||
                n.StartsWith("icosphere") || n.StartsWith("lamp") || n.StartsWith("glass") || n.StartsWith("flower") ||
                n.StartsWith("plant"))
                continue;

            // Walkable: low and not tiny (floors, steps, boards, paths, ground). Tall things (trees, walls,
            // lamps, roofs) are skipped: their tops are far above any step you could walk onto.
            Bounds b = r.bounds;
            if (b.size.y > 1.5f || (b.size.x < 0.25f && b.size.z < 0.25f)) continue;
            if (mf.GetComponent<Collider>() != null) continue;

            MeshCollider mc = mf.gameObject.AddComponent<MeshCollider>();
            mc.sharedMesh = mf.sharedMesh;
            mf.gameObject.layer = WalkLayer;
            added++;
        }
        Debug.Log($"GardenWalking: {added} walkable surfaces, {benches.Count} bench(es).");
    }

    /// <summary>"cube.001" matches "cube.001" and "cube.001_0", but not "cube.0010".</summary>
    private static bool IsNamed(string n, string name) =>
        n == name || (n.StartsWith(name) && !char.IsDigit(n[name.Length]));

    private static Transform FindGarden()
    {
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
            if (root.name.ToLowerInvariant().Contains("garden") && root.GetComponentInChildren<MeshFilter>(true) != null)
                return root.transform;
        return null;
    }

    // ---------------- Every frame ----------------

    private void LateUpdate()
    {
        if (origin == null)
        {
            origin = FindAnyObjectByType<XROrigin>();
            if (origin == null) return;
            bodyFixed = false;
        }
        if (!bodyFixed)
        {
            // The rig's body must not bump into the new surfaces (they are only for the floor height): the
            // excludeLayers setting alone did not stop it (the 0.7 m gazebo floor blocked you like a wall), so
            // also switch off collisions between the body's layer and the walking layer.
            CharacterController cc = origin.GetComponentInChildren<CharacterController>(true);
            if (cc != null)
            {
                cc.excludeLayers |= 1 << WalkLayer;
                Physics.IgnoreLayerCollision(cc.gameObject.layer, WalkLayer, true);
                bodyFixed = true;
            }
            // The rig's gravity pulled you down through the gazebo floor (the body ignores it) while this script
            // lifted you up: you never reached the floor and you and your avatar bobbed up and down. This script
            // sets your height, so no gravity.
            foreach (var g in origin.GetComponentsInChildren<UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity.GravityProvider>(true))
                g.useGravity = false;
        }

        NetworkTugOfWar match = NetworkTugOfWar.Instance;
        bool waiting = match == null || !match.IsSpawned || match.State == NetworkTugOfWar.MatchState.Waiting;
        Camera cam = origin.Camera;
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        if (cam == null) return;

        if (!waiting)
        {
            // A round: everyone is on their spot, the avatar is exactly as in the games.
            sitting = false;
            sitByButton = false;
            lowTime = 0f;
            if (me != null) me.SetWalkState(0f, false, Vector3.zero, 0f);
            return;
        }

        UpdateSitting(cam);
        if (!sitting)
            FollowGround(cam, me);

        // Tell everyone (your avatar on both PCs) how high you stand and whether you sit.
        if (me != null)
        {
            float lift = origin.Origin.transform.position.y - FloorOfMySide(me);
            if (Mathf.Abs(lift) < 0.02f) lift = 0f; // on your circle: exactly as in the games
            me.SetWalkState(lift, sitting, seatPoint, seatYaw);
        }
    }

    // ---------------- Sitting ----------------

    private void UpdateSitting(Camera cam)
    {
        Transform rig = origin.Origin.transform;
        Vector3 head = cam.transform.position;
        float eye = head.y - rig.position.y; // the rig stands on the floor under you
        // X button (left controller) or N key: press = sit next to a bench, press again = stand up.
        bool buttonDown = IsXButtonDown() || Input.GetKey(KeyCode.N);
        bool pressed = buttonDown && !sitButtonWasDown;
        sitButtonWasDown = buttonDown;

        if (pressed && sitting)
        {
            sitting = false;
            sitByButton = false;
            lowTime = 0f;
            Debug.Log("GardenWalking: stood up (X button).");
            return;
        }

        // Every press says how far the nearest bench is (sitting needs it within BenchReach).
        if (pressed)
        {
            string nearest = "none"; float best = float.MaxValue;
            foreach (Renderer r in benches)
            {
                if (r == null) continue;
                Bounds bb = r.bounds;
                float dx = Mathf.Max(0f, Mathf.Abs(head.x - bb.center.x) - bb.extents.x);
                float dz = Mathf.Max(0f, Mathf.Abs(head.z - bb.center.z) - bb.extents.z);
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d < best) { best = d; nearest = $"{r.name} at {d:0.00} m (bench centre {bb.center.x:0.0}, {bb.center.z:0.0})"; }
            }
            Debug.Log($"GardenWalking: X / N pressed. Head ({head.x:0.0}, {head.z:0.0}), sitting {sitting}, {benches.Count} benches, " +
                      $"nearest {nearest}; must be within {BenchReach} m.");
        }

        if (sitting)
        {
            // Seated with the button: stay seated until the button is pressed again (or you walk away).
            bool stoodUp = !sitByButton && eye > standingEye - StandDrop;
            bool walkedAway = new Vector2(head.x - seatPoint.x, head.z - seatPoint.z).magnitude > LeaveSeat;
            if (stoodUp || walkedAway)
            {
                sitting = false;
                sitByButton = false;
                lowTime = 0f;
                Debug.Log($"GardenWalking: stood up ({(stoodUp ? "head back up" : "walked away")}).");
            }
            return;
        }

        // Learn how tall you are standing (slowly forgets, e.g. when the headset goes to the next person).
        standingEye = Mathf.Max(eye, standingEye - 0.01f * Time.deltaTime, 1.2f);

        Renderer bench = NearestBench(head);
        bool low = eye < standingEye - SitDrop && eye > 0.5f;
        lowTime = bench != null && low ? lowTime + Time.deltaTime : 0f;

        // Testing: what is measured, once each time you come next to the bench / your head goes low.
        if (bench != null && !toldNearBench)
            Debug.Log($"GardenWalking: next to the bench. Eyes {eye:0.00} m above the floor, standing {standingEye:0.00} m. " +
                      $"To sit, eyes must go below {standingEye - SitDrop:0.00} m for {SitHoldTime} s.");
        toldNearBench = bench != null;
        if (low && bench == null && !toldWhyNotSitting)
            Debug.Log($"GardenWalking: head is low (eyes {eye:0.00} m) but not next to the bench (it is inside the gazebo).");
        toldWhyNotSitting = low;

        if (bench != null && (lowTime >= SitHoldTime || pressed))
        {
            SitOn(bench, head, rig);
            sitByButton = pressed;
            // Put your view at the seated avatar's eyes. With the button you are still standing in real life
            // (your view was above the headless body: your own head is hidden); on a real chair, which is lower
            // than the bench, your view was inside the body. When you stand up, walking puts you back on the floor.
            float drop = cam.transform.position.y - (seatPoint.y + SeatedEyes);
            rig.position -= new Vector3(0f, drop, 0f);
        }
    }

    private static bool IsXButtonDown()
    {
        UnityEngine.XR.InputDevice left = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
        return left.isValid && left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool on) && on;
    }

    private Renderer NearestBench(Vector3 head)
    {
        Renderer best = null;
        float bestDist = BenchReach;
        foreach (Renderer r in benches)
        {
            if (r == null) continue;
            Bounds b = r.bounds;
            // Distance from the head to the bench's outline, seen from above.
            float dx = Mathf.Max(0f, Mathf.Abs(head.x - b.center.x) - b.extents.x);
            float dz = Mathf.Max(0f, Mathf.Abs(head.z - b.center.z) - b.extents.z);
            float d = Mathf.Sqrt(dx * dx + dz * dz);
            if (d < bestDist) { bestDist = d; best = r; }
        }
        return best;
    }

    /// <summary>The seat board's long side, flat on the ground (the board can be turned at any angle).</summary>
    private static Vector3 SeatLongSide(Renderer seat)
    {
        MeshFilter mf = seat.GetComponent<MeshFilter>();
        Transform t = seat.transform;
        Vector3 size = mf != null && mf.sharedMesh != null ? Vector3.Scale(mf.sharedMesh.bounds.size, t.lossyScale) : Vector3.one;
        Vector3 x = t.right * Mathf.Abs(size.x), y = t.up * Mathf.Abs(size.y), z = t.forward * Mathf.Abs(size.z);
        x.y = 0f; y.y = 0f; z.y = 0f; // keep the two flat directions; the longest one is the board's length
        Vector3 longest = x;
        if (y.sqrMagnitude > longest.sqrMagnitude) longest = y;
        if (z.sqrMagnitude > longest.sqrMagnitude) longest = z;
        return longest.sqrMagnitude > 0.000001f ? longest.normalized : Vector3.right;
    }

    private void SitOn(Renderer bench, Vector3 head, Transform rig)
    {
        Bounds b = bench.bounds;
        // The benches stand around the gazebo table at angles: sit in the middle of the seat, facing the table.
        Vector3 seat = b.center;
        seat.y = b.max.y; // the bench object is just the seat board (its legs are separate): its top is the seat
        Vector3 across = hasTable ? tableCenter - seat : seat - head;
        if (bench == swingSeat)
        {
            // Swing: face across the board (not along it), toward the side you stood on, like sitting down.
            Vector3 along = SeatLongSide(bench);
            across = head - seat;
            across.y = 0f;
            across -= along * Vector3.Dot(across, along);
            if (across.sqrMagnitude < 0.0001f) across = Vector3.Cross(Vector3.up, along);
        }
        across.y = 0f;
        across = across.sqrMagnitude > 0.0001f ? across.normalized : Vector3.forward;
        seatPoint = seat;
        seatYaw = Quaternion.LookRotation(across).eulerAngles.y;

        // Slide sideways so your head is above the seat (a little forward, like a seated person). Your height
        // and the way you look are not changed.
        Vector3 target = seat + across * 0.08f;
        rig.position += new Vector3(target.x - head.x, 0f, target.z - head.z);

        sitting = true;
        Debug.Log("GardenWalking: sat down on " + bench.name);
    }

    /// <summary>The floor the game normally puts this player on (their circle by the pond).</summary>
    private static float FloorOfMySide(NetworkAvatarPlayer me)
    {
        VRAvatarIK ik = me.AvatarBody;
        if (ik != null) return ik.floorHeight;
        return GardenLobby.Instance != null ? GardenLobby.Instance.SpotFor(me.IsSideA).y : 0f;
    }

    private void FollowGround(Camera cam, NetworkAvatarPlayer me)
    {
        Transform rig = origin.Origin.transform;
        Vector3 head = cam.transform.position;

        // In your circle by the pond you must stand on the circle's floor, so the rope is at the same height
        // as when the game places you there. If walking (e.g. over the dock planks) left you higher, go back
        // down; never raise you there.
        if (me != null && GardenLobby.Instance != null && GardenLobby.Instance.Active &&
            GardenLobby.IsOnSpot(me.IsSideA, head))
        {
            float spotY = GardenLobby.Instance.SpotFor(me.IsSideA).y;
            if (rig.position.y > spotY + 0.03f)
            {
                Vector3 q = rig.position;
                q.y = Mathf.MoveTowards(q.y, spotY, ClimbSpeed * Time.deltaTime);
                rig.position = q;
            }
            climbing = false;
            return;
        }

        // Never lower than the start height (the gate spawns): no sinking into the pond or under the lawn.
        float baseY = rig.position.y - 10f;
        if (GardenLobby.Instance != null)
        {
            Transform spawn = GardenLobby.Instance.SpawnFor(me == null || me.IsSideA);
            if (spawn != null) baseY = spawn.position.y;
        }

        // The floor under you: the highest surface below your head that you could stand on. A rail, fence or
        // board top that is too high a step is skipped and the floor BELOW it is used (before, such a rail
        // inside the gazebo dropped you to the lawn and straight back up again, which looked like jumping).
        Vector3 from = new Vector3(head.x, rig.position.y + MaxStepUp, head.z);
        int count = Physics.RaycastNonAlloc(from, Vector3.down, hits, MaxStepUp + 4f, 1 << WalkLayer,
                                            QueryTriggerInteraction.Ignore);
        bool onFloor = false;
        float floorY = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = hits[i];
            if (h.normal.y < 0.6f || h.point.y <= floorY) continue;         // a side face, or lower than one found
            if (h.point.y - rig.position.y > NormalStep)
            {
                Vector3 s = h.collider.bounds.size;
                if (s.x < 1.5f || s.z < 1.5f) continue;                     // a big step only onto a large floor
            }
            floorY = h.point.y;
            onFloor = true;
        }

        float targetY;
        if (onFloor) targetY = Mathf.Max(baseY, floorY);            // step up / down onto what is under you
        else if (rig.position.y > baseY + 0.01f) targetY = baseY;   // stepped off something raised: back down
        else { climbing = false; return; }                          // on the lawn: nothing to do

        // Small bumps (stepping stones, tiles, boards a few cm high, with gaps between them) are not steps:
        // following them bobbed you (and your avatar) up and down. Only real height changes move you.
        float diff = Mathf.Abs(targetY - rig.position.y);
        if (diff < SmallBump && !climbing) return;
        climbing = diff > 0.005f; // once moving, finish the step smoothly

        Vector3 p = rig.position;
        p.y = Mathf.MoveTowards(p.y, targetY, ClimbSpeed * Time.deltaTime);
        rig.position = p;
    }
}
