using TMPro;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Networked tug-of-war match. Put it on the TugOfWarManager object
/// (next to TugOfWarController) together with a NetworkObject component.
///
/// The HOST is the single authority: it reads both players' pull inputs,
/// runs the rope physics, decides the winner and shares the result.
/// Clients only send their own pull input and display what the host decides,
/// so the two PCs can never disagree about the outcome.
///
/// Flow: Waiting for players -> Countdown -> Playing -> Over -> (Play Again) -> Countdown ...
/// </summary>
[RequireComponent(typeof(TugOfWarController))]
public class NetworkTugOfWar : NetworkBehaviour
{
    public enum MatchState : byte { Waiting, Countdown, Playing, Over }

    [Header("Match flow")]
    public float countdownSeconds = 3f;
    [Tooltip("Let the host play alone (Player B input = 0, or D key in keyboard testing). For testing only.")]
    public bool allowSoloTest = false;
    [Tooltip("The countdown only starts when every player is holding the rope (grip pressed). " +
             "Letting go during the countdown cancels it.")]
    public bool requireBothHoldingToStart = true;

    [Header("Round length (the SAME in every study condition)")]
    [Tooltip("Seconds per round, counted from 'PULL!'. Tug-of-war: when time runs out, whoever is behind loses " +
             "(nearly even = draw). Cooperative: the team runs out of time. Race: whoever got further wins. 0 = no limit.")]
    public float roundTimeLimit = 30f;
    [Tooltip("Tug-of-war time-out: a lead smaller than this (metres) counts as a draw.")]
    public float drawMargin = 0.05f;
    [Tooltip("Show a wooden garden sign with the time left (same in every condition).")]
    public bool showRoundClock = true;
    [Tooltip("Optional: drag an empty object here to put the sign exactly there (its blue arrow = the side players read). " +
             "Empty = placed automatically: tug-of-war in the pond halfway between the players, chest games on the far bank.")]
    public Transform clockAnchor;
    [Tooltip("Extra nudge for the automatic position (metres, world space).")]
    public Vector3 clockOffset = Vector3.zero;
    [Tooltip("Height of the middle of the sign board above the players' ground (metres).")]
    public float clockHeight = 2.0f;
    [Tooltip("Size of the clock text (about 0.1 m per unit). 4.5 fits \"TIME LEFT / 0:30\" on the 1.6 m board.")]
    public float clockFontSize = 4.5f;

    private TextMeshPro[] clockFaces;

    [Tooltip("Seconds after a match ends before both players are put back on their spots.")]
    public float resultSeconds = 3.5f;
    [Tooltip("Show the old Play Again button. Off = the next match starts when both grab the rope again.")]
    public bool usePlayAgainButton = false;

    [Tooltip("Show text messages in the garden: waiting hints, hints while playing and results " +
             "(YOU WIN / SPLASH / TIME'S UP / CHEST LANDED...). OFF for the study: only the 3-2-1-PULL " +
             "countdown and the round clock are shown; the outcome is seen in the world (fall, chest).")]
    public bool showStatusTexts = false;

    /// <summary>Raised on every PC when a match ends. Argument: loser (1 = side A, 2 = side B).</summary>
    public static event System.Action<int> MatchEnded;

    /// <summary>Raised on every PC when a tug-of-war round ends in a draw (time up, dead even).</summary>
    public static event System.Action RoundDrawn;
    /// <summary>Raised on every PC when players are put back on their spots for the next match.</summary>
    public static event System.Action MatchReset;

    private bool overHandled;
    private float overStartTime;

    [Header("Display smoothing (clients)")]
    [Tooltip("How quickly clients catch up with the host's rope position. Higher = snappier.")]
    public float progressSmoothing = 15f;

    [Header("Shared rope")]
    [Tooltip("In a network session, draw the rope between the two players' hands.")]
    public bool ropeFollowsHands = true;
    [Tooltip("How far the middle of the hand-held rope sags.")]
    public float ropeSag = 0.2f;
    public float ropeRadius = 0.025f;

    private CurvedRopeVisual handRope;
    private Renderer[] oldRopeRenderers;

    private readonly NetworkVariable<MatchState> state = new NetworkVariable<MatchState>(MatchState.Waiting);
    private readonly NetworkVariable<float> progress = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<byte> loser = new NetworkVariable<byte>(0);
    private readonly NetworkVariable<double> countdownEndTime = new NetworkVariable<double>(0);
    private readonly NetworkVariable<double> roundEndTime = new NetworkVariable<double>(0);

    /// <summary>Loser value for a tug-of-war that timed out exactly even.</summary>
    private const byte Draw = 3;

    /// <summary>Seconds left in the current round (0 if there is no limit).</summary>
    public float RoundTimeRemaining =>
        IsSpawned && roundTimeLimit > 0f
            ? Mathf.Max(0f, (float)(roundEndTime.Value - NetworkManager.ServerTime.Time)) : 0f;

    private TugOfWarController controller;
    private float displayedProgress;

    /// <summary>The pond chest game (cooperative or race), if this scene uses one instead of the tug-of-war.</summary>
    private PondChestGame pondGame;
    public bool HasPondGame => pondGame != null;

    public MatchState State => state.Value;

    /// <summary>Seconds left in the countdown (negative once it has ended).</summary>
    public float CountdownRemaining =>
        IsSpawned ? (float)(countdownEndTime.Value - NetworkManager.ServerTime.Time) : 0f;

    /// <summary>Progress currently shown on this PC (smoothed on clients).</summary>
    public float DisplayedProgress => displayedProgress;

    public static NetworkTugOfWar Instance { get; private set; }

    private void Awake()
    {
        controller = GetComponent<TugOfWarController>();
        pondGame = GetComponent<PondChestGame>();
        opposingChest = GetComponent<OpposingChestVisual>();
    }

    /// <summary>Opposing chest version of the tug-of-war (same logic, a chest with two ropes in the middle).</summary>
    private OpposingChestVisual opposingChest;

    public override void OnNetworkSpawn()
    {
        Instance = this;
        controller.externalControl = true;
        controller.SetMenuVisible(false);
        controller.SetPlayAgainVisible(false);

        state.OnValueChanged += OnStateChanged;
        loser.OnValueChanged += OnLoserChanged;

        if (IsServer)
        {
            controller.ResetForNewMatch();
            state.Value = MatchState.Waiting;
            progress.Value = 0f;
        }

        displayedProgress = progress.Value;
        controller.SetMatchProgress(displayedProgress);
        OnStateChanged(state.Value, state.Value);

        if (ropeFollowsHands && !HasPondGame && opposingChest == null) // chest games draw their own two ropes
            CreateHandRope();

        if (showRoundClock && roundTimeLimit > 0f)
            CreateClock();
    }

    // ---------------- Round clock ----------------

    private Transform clockRoot;
    private static readonly Color ClockText = new Color(1f, 0.93f, 0.75f);      // cream, like carved/painted wood
    private static readonly Color ClockUrgent = new Color(1f, 0.45f, 0.25f);    // last 10 seconds

    private void CreateClock()
    {
        float ground = controller.playerA.position.y;
        Vector3 basePos;
        Vector3 readSide;   // direction from the sign toward the players
        bool twoSided;

        if (clockAnchor != null)
        {
            basePos = clockAnchor.position;
            readSide = clockAnchor.forward;
            twoSided = !HasPondGame;
        }
        else if (HasPondGame)
        {
            // Chest games: on the far bank, straight ahead of the middle between the players.
            basePos = pondGame.ClockPoint;
            readSide = -pondGame.Forward;
            twoSided = false;
        }
        else
        {
            // Tug-of-war: standing in the pond exactly halfway between the two players,
            // with a face toward each of them.
            basePos = (controller.playerA.position + controller.playerB.position) * 0.5f;
            readSide = -controller.PullAxis;
            twoSided = true;
            if (opposingChest != null) // usually 0: the chest passes under the raised sign, between its posts
                basePos += opposingChest.Side * opposingChest.clockSideOffset;
        }
        basePos += clockOffset;
        readSide.y = 0f;
        readSide = readSide.sqrMagnitude > 0.0001f ? readSide.normalized : Vector3.back;
        if (clockAnchor == null) basePos.y = ground;

        clockRoot = new GameObject("Round Clock Sign").transform;
        clockRoot.SetPositionAndRotation(basePos, Quaternion.LookRotation(readSide, Vector3.up));

        // Wooden sign: two posts, a board of three planks, a darker frame and a little roof.
        Color post = new Color(0.33f, 0.2f, 0.1f), frame = new Color(0.27f, 0.16f, 0.08f);
        Color[] planks = { new Color(0.52f, 0.34f, 0.18f), new Color(0.47f, 0.3f, 0.16f), new Color(0.55f, 0.37f, 0.2f) };
        const float w = 1.6f, h = 0.9f, thick = 0.08f;
        float centre = clockAnchor != null ? 0f : clockHeight;
        // Posts reach well below the surface, so a sign standing in the pond clearly stands IN the water.
        float bottom = clockAnchor != null ? -clockHeight : -2.0f;

        foreach (float side in new[] { -1f, 1f })
            PondChestGame.Box(clockRoot, "Post", new Vector3(side * (w * 0.5f - 0.05f), (bottom + centre + h * 0.5f) * 0.5f, 0f),
                              new Vector3(0.1f, centre + h * 0.5f - bottom, 0.1f), post);
        for (int i = 0; i < 3; i++)
            PondChestGame.Box(clockRoot, "Plank", new Vector3(0f, centre - h * 0.5f + h * (i + 0.5f) / 3f, 0f),
                              new Vector3(w, h / 3f - 0.01f, thick), planks[i]);
        PondChestGame.Box(clockRoot, "Frame top", new Vector3(0f, centre + h * 0.5f + 0.03f, 0f), new Vector3(w + 0.1f, 0.07f, thick + 0.04f), frame);
        PondChestGame.Box(clockRoot, "Frame bottom", new Vector3(0f, centre - h * 0.5f - 0.03f, 0f), new Vector3(w + 0.1f, 0.07f, thick + 0.04f), frame);
        PondChestGame.Box(clockRoot, "Roof", new Vector3(0f, centre + h * 0.5f + 0.1f, 0f), new Vector3(w + 0.3f, 0.05f, 0.35f), post);

        // Text face(s). A face is read from the side its "back" (+z) points away from.
        clockFaces = new TextMeshPro[twoSided ? 2 : 1];
        clockFaceHome = new Vector3[clockFaces.Length];
        for (int i = 0; i < clockFaces.Length; i++)
        {
            float s = i == 0 ? 1f : -1f; // +1 = the readSide face
            Transform face = new GameObject(i == 0 ? "Clock face" : "Clock face (back)").transform;
            face.SetParent(clockRoot, false);
            // Just in front of the planks AND the posts, so nothing covers the text.
            clockFaceHome[i] = new Vector3(0f, centre, s * (thick * 0.5f + 0.035f));
            face.localPosition = clockFaceHome[i];
            face.localRotation = Quaternion.LookRotation(Vector3.forward * -s, Vector3.up);

            TextMeshPro t = face.gameObject.AddComponent<TextMeshPro>();
            t.horizontalAlignment = HorizontalAlignmentOptions.Center;
            t.verticalAlignment = VerticalAlignmentOptions.Middle;
            t.fontStyle = FontStyles.Bold;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
            // The text area is the board between the posts, centred on it. A fixed size that fits the
            // board ("0:30" about 1 m wide); auto-sizing pushed the text to the board's left edge.
            t.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            t.rectTransform.sizeDelta = new Vector2(w - 0.35f, h - 0.12f);
            t.enableAutoSizing = false;
            t.fontSize = clockFontSize;
            t.lineSpacing = -20f;
            t.outlineWidth = 0.2f;
            t.outlineColor = new Color32(45, 25, 10, 255);
            clockFaces[i] = t;
        }
        UpdateClock();
    }

    private void UpdateClock()
    {
        if (clockFaces == null) return;

        // The sign always stands in the garden; it counts down only while a round is played.
        bool playing = state.Value == MatchState.Playing;
        int secs = Mathf.CeilToInt(playing ? RoundTimeRemaining : roundTimeLimit);
        string text = $"<size=40%>TIME LEFT</size>\n{secs / 60}:{secs % 60:00}";
        Color color = playing && secs <= 10 ? ClockUrgent : ClockText;

        for (int i = 0; i < clockFaces.Length; i++)
        {
            TextMeshPro t = clockFaces[i];
            if (t.text != text)
            {
                t.text = text;
                TextCentering.CenterOn(t, clockFaceHome[i]); // keep the letters in the middle of the board
            }
            t.color = color;
        }
    }

    private Vector3[] clockFaceHome;

    // ---------------- Shared rope between the players' hands ----------------

    private void CreateHandRope()
    {
        Material ropeMaterial = null;
        if (controller.rope != null)
        {
            oldRopeRenderers = controller.rope.GetComponentsInChildren<Renderer>();
            if (oldRopeRenderers.Length > 0)
                ropeMaterial = oldRopeRenderers[0].sharedMaterial;
        }

        GameObject go = new GameObject("Shared Rope (hands)");
        handRope = go.AddComponent<CurvedRopeVisual>();
        handRope.playerA = controller.playerA;   // fallback until an avatar joins
        handRope.playerB = controller.playerB;
        handRope.sagDepth = ropeSag;
        handRope.radius = ropeRadius;

        MeshRenderer mr = go.GetComponent<MeshRenderer>();
        if (ropeMaterial != null)
            mr.sharedMaterial = ropeMaterial;

        // Hide the old straight rope while the hand-held one is used.
        if (oldRopeRenderers != null)
            foreach (Renderer r in oldRopeRenderers)
                r.enabled = false;
    }

    /// <summary>Called by NetworkAvatarPlayer: attach one end of the rope to a player's hands.</summary>
    public void SetRopeEnd(bool sideA, Transform end)
    {
        if (HasPondGame)
        {
            pondGame.SetRopeEnd(sideA, end);
            return;
        }
        if (opposingChest != null)
        {
            opposingChest.SetRopeEnd(sideA, end);
            return;
        }
        if (handRope == null)
            return;

        if (sideA) handRope.handA = end;
        else handRope.handB = end;
    }

    public override void OnNetworkDespawn()
    {
        state.OnValueChanged -= OnStateChanged;
        loser.OnValueChanged -= OnLoserChanged;
        controller.externalControl = false;

        if (handRope != null)
            Destroy(handRope.gameObject);
        if (clockRoot != null)
            Destroy(clockRoot.gameObject);
        if (oldRopeRenderers != null)
            foreach (Renderer r in oldRopeRenderers)
                if (r != null) r.enabled = true;
        controller.ShowStatus("");
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        if (!IsSpawned)
            return;

        if (IsServer)
            ServerUpdate();

        UpdateDisplay();
    }

    // ---------------- Host (authority) ----------------

    private void ServerUpdate()
    {
        int playerCount = NetworkManager.ConnectedClientsIds.Count;
        bool enoughPlayers = playerCount >= 2 || (allowSoloTest && playerCount >= 1);

        switch (state.Value)
        {
            case MatchState.Waiting:
                if (enoughPlayers && EveryoneHolding())
                    StartCountdown();
                break;

            case MatchState.Countdown:
                if (!enoughPlayers || !EveryoneHolding())
                    state.Value = MatchState.Waiting;
                else if (NetworkManager.ServerTime.Time >= countdownEndTime.Value)
                {
                    roundEndTime.Value = NetworkManager.ServerTime.Time + roundTimeLimit;
                    state.Value = MatchState.Playing;
                }
                break;

            case MatchState.Playing:
                if (!enoughPlayers)
                {
                    state.Value = MatchState.Waiting;
                    break;
                }

                float inputA = NetworkAvatarPlayer.GetPullInput(sideA: true);
                float inputB = NetworkAvatarPlayer.GetPullInput(sideA: false);
                bool timeUp = roundTimeLimit > 0f && NetworkManager.ServerTime.Time >= roundEndTime.Value;

                if (HasPondGame)
                {
                    // Pond games (cooperative chest / race): the chest game runs the round.
                    bool over = pondGame.ServerStep(inputA, inputB, Time.deltaTime);
                    if (!over && timeUp)
                    {
                        pondGame.ServerTimeUp();
                        over = true;
                    }
                    if (over)
                    {
                        state.Value = MatchState.Over;
                        overStartTime = Time.time;
                    }
                    break;
                }

                progress.Value = controller.SimulateStep(inputA, inputB, Time.deltaTime);

                int lost = controller.CheckLoser();

                // Time's up: whoever is behind loses (falls in like a normal loss); nearly even = draw.
                if (lost == 0 && timeUp)
                {
                    float p = progress.Value; // positive = Player A ahead
                    lost = Mathf.Abs(p) < drawMargin ? Draw : (p > 0f ? 2 : 1);
                }

                if (lost != 0)
                {
                    loser.Value = (byte)lost;
                    state.Value = MatchState.Over;
                    overStartTime = Time.time;
                }
                break;

            case MatchState.Over:
                if (!usePlayAgainButton && Time.time - overStartTime >= resultSeconds)
                    RestartOnServer();
                break;
        }
    }

    private void StartCountdown()
    {
        overHandled = false;
        controller.ResetForNewMatch();
        if (HasPondGame) pondGame.ServerReset();
        progress.Value = 0f;
        loser.Value = 0;
        countdownEndTime.Value = NetworkManager.ServerTime.Time + countdownSeconds;
        state.Value = MatchState.Countdown;
    }

    /// <summary>Called by the Play Again button on any PC.</summary>
    public void RequestRestart()
    {
        if (!IsSpawned)
            return;

        if (IsServer)
            RestartOnServer();
        else
            RequestRestartServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestRestartServerRpc()
    {
        RestartOnServer();
    }

    private bool EveryoneHolding() =>
        !requireBothHoldingToStart || NetworkAvatarPlayer.AllHoldingRope();

    private void RestartOnServer()
    {
        if (state.Value != MatchState.Over)
            return;
        loser.Value = 0;

        // Back to the start positions; the countdown begins once everyone grabs the rope.
        controller.ResetForNewMatch();
        if (HasPondGame) pondGame.ServerReset();
        progress.Value = 0f;
        state.Value = MatchState.Waiting;
    }

    // ---------------- Everyone (display) ----------------

    private void UpdateDisplay()
    {
        float target = progress.Value;

        if (IsServer)
        {
            displayedProgress = target; // host already applied it in SimulateStep
        }
        else
        {
            // Snap on big jumps (new match), otherwise glide smoothly between network updates.
            if (Mathf.Abs(target - displayedProgress) > 0.5f)
                displayedProgress = target;
            else
                displayedProgress = Mathf.Lerp(displayedProgress, target,
                    1f - Mathf.Exp(-progressSmoothing * Time.deltaTime));

            controller.SetMatchProgress(displayedProgress);
        }

        if (state.Value == MatchState.Waiting)
            controller.ShowStatus(showStatusTexts ? WaitingMessage() : "");

        FaceTextToLocalPlayer();

        if (state.Value == MatchState.Countdown)
        {
            double remaining = countdownEndTime.Value - NetworkManager.ServerTime.Time;
            controller.ShowStatus(remaining > 0 ? Mathf.CeilToInt((float)remaining).ToString() : "PULL!");
        }

        // Pond games: result text from the chest game (kept up to date every frame,
        // so it is right whatever order the network values arrive in).
        // The time left is on the round clock; the sign only shows hints while playing.
        if (state.Value == MatchState.Playing && HasPondGame)
            controller.ShowStatus(showStatusTexts ? pondGame.PlayingText(Mathf.CeilToInt(RoundTimeRemaining)) : "");
        UpdateClock();
        if (HasPondGame && state.Value == MatchState.Over)
            controller.ShowStatus(showStatusTexts ? pondGame.ResultText() : "");
    }

    private void OnLoserChanged(byte previous, byte current) => TryHandleOver();

    // The state and the loser can arrive in either order on a client, so act once both are known.
    private void TryHandleOver()
    {
        // Pond games have no loser falling in; the chest game shows the result.
        if (overHandled || state.Value != MatchState.Over || loser.Value == 0 || HasPondGame)
            return;
        overHandled = true;

        if (!IsServer)
            controller.SetMatchProgress(progress.Value);

        // Timed out dead even: nobody falls in.
        if (loser.Value == Draw)
        {
            controller.ShowStatus(showStatusTexts ? "TIME'S UP!\nIt's a draw" : "");
            controller.SetPlayAgainVisible(usePlayAgainButton);
            SessionLogger.NoteResult("draw"); // study log only (MatchEnded = someone fell)
            RoundDrawn?.Invoke();             // draw sound
            return;
        }
        controller.ShowLoss(loser.Value);
        // Each PC shows its own result ("You win" / "You lose"), not "Player A wins".
        // ShowLoss also writes "X WINS!": always overwrite it (with nothing when texts are off).
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        if (showStatusTexts && me != null)
        {
            bool iLost = (loser.Value == 1) == me.IsSideA;
            controller.ShowStatus(iLost ? "SPLASH!\nYou fell into the pond" : "YOU WIN!");
        }
        else
            controller.ShowStatus("");
        controller.SetPlayAgainVisible(usePlayAgainButton);
        MatchEnded?.Invoke(loser.Value);

        // Solo test: the empty side is shown by the scene's stand-in character. Sink it too.
        bool loserIsA = loser.Value == 1;
        if (!NetworkAvatarPlayer.HasPlayerOnSide(loserIsA) &&
            !(SoloOpponentBot.Instance != null && !loserIsA)) // the practice opponent falls by itself
            StartCoroutine(SinkStandIn(loserIsA));
    }

    private Transform sunkStandIn;
    private Vector3 sunkLocalPos;
    private Quaternion sunkLocalRot;

    private System.Collections.IEnumerator SinkStandIn(bool sideA)
    {
        Transform anchor = sideA ? controller.playerA : controller.playerB;
        Animator character = anchor != null ? anchor.GetComponentInChildren<Animator>() : null;
        if (character == null || character.gameObject == anchor.gameObject)
            yield break;

        Transform c = character.transform;
        sunkStandIn = c;
        sunkLocalPos = c.localPosition;
        sunkLocalRot = c.localRotation;

        // Same stumble-hop and sink as the avatars, toward the pond.
        Vector3 toPond = sideA ? controller.PullAxis : -controller.PullAxis;
        Vector3 start = c.position;
        Quaternion facing = Quaternion.LookRotation(toPond, Vector3.up);

        for (float t = 0f; t < 1f; t += Time.deltaTime / 1.8f)
        {
            if (sunkStandIn != c) yield break;
            VRAvatarIK.FallPose(t, start, facing, 1.0f, 1.8f, out Vector3 pos, out Quaternion rot);
            c.SetPositionAndRotation(pos, rot);
            yield return null;
        }
        c.gameObject.SetActive(false);
    }

    private void RestoreStandIn()
    {
        if (sunkStandIn == null) return;
        sunkStandIn.localPosition = sunkLocalPos;
        sunkStandIn.localRotation = sunkLocalRot;
        // Only show it again if no real player has taken that side meanwhile.
        bool sideA = controller.playerA != null && sunkStandIn.IsChildOf(controller.playerA);
        if (!NetworkAvatarPlayer.HasPlayerOnSide(sideA))
            sunkStandIn.gameObject.SetActive(true);
        sunkStandIn = null;
    }

    // The text is one sign in the world; turn it toward the player on THIS PC,
    // so each player reads it the right way round (it was mirrored for one of them).
    private Transform textSign;
    private void FaceTextToLocalPlayer()
    {
        if (controller.losingMessage == null || Camera.main == null) return;
        if (textSign == null)
        {
            Canvas c = controller.losingMessage.canvas;
            textSign = c != null && c.renderMode == RenderMode.WorldSpace
                ? c.rootCanvas.transform : controller.losingMessage.transform;
        }
        Vector3 away = textSign.position - Camera.main.transform.position;
        away.y = 0f;
        if (away.sqrMagnitude > 0.0001f)
            textSign.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
    }

    private string WaitingMessage()
    {
        // Only the host knows how many players are connected; a client is connected by definition.
        bool connected = !IsServer || allowSoloTest || NetworkManager.ConnectedClientsIds.Count >= 2;

        if (!connected)
            return "Waiting for the other player to join...";
        NetworkAvatarPlayer me = NetworkAvatarPlayer.Local;
        if (me != null && me.HeadTarget != null && !GardenLobby.IsOnSpot(me.IsSideA, me.HeadTarget.position))
            return "Walk to your glowing circle by the pond";
        if (!requireBothHoldingToStart)
            return "Get ready...";
        if (!NetworkAvatarPlayer.LocalHoldingRope())
            return ""; // no "Grab the rope" text: standing in the circle with the rope is self-explanatory
        return HasPondGame ? pondGame.WaitingForOtherText
                      : "Waiting for the other player to grab the rope...";
    }

    private void OnStateChanged(MatchState previous, MatchState current)
    {
        switch (current)
        {
            case MatchState.Waiting:
                controller.SetPlayAgainVisible(false);
                if (previous == MatchState.Over)
                {
                    if (!IsServer)
                        controller.ResetForNewMatch();
                    RestoreStandIn();
                    MatchReset?.Invoke();
                }
                overHandled = false;
                displayedProgress = progress.Value;
                break;

            case MatchState.Countdown:
                controller.SetPlayAgainVisible(false);
                if (!IsServer)
                    controller.ResetForNewMatch();
                displayedProgress = 0f;
                break;

            case MatchState.Playing:
                controller.ShowStatus("");
                break;

            case MatchState.Over:
                TryHandleOver();
                break;
        }
    }
}
