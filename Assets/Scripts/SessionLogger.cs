using System;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Study data logger. Runs on the HOST only (the host sees both players) and survives switching
/// between the condition scenes. Started by NetworkBootstrap when hosting begins.
///
/// Writes two CSV files per session into Documents\TugOfWarStudyLogs:
///   PAIR_date_time_frames.csv  - 20 rows per second while a round is on (countdown, playing, result):
///       both players' pull strength, grip (gripA/B = both hands on the rope; gripL/R = each hand),
///       head pose and hand positions, the rope progress
///       (opposing) and the chest positions (chest games).
///   PAIR_date_time_rounds.csv  - one row per round: condition, round number, start, duration, result.
///
/// Numbers use a dot as decimal separator; positions are in metres (world space), time in seconds.
/// </summary>
public class SessionLogger : MonoBehaviour
{
    public const float Rate = 20f; // rows per second

    public static SessionLogger Instance { get; private set; }
    public static bool Active => Instance != null && Instance.frames != null;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TugOfWarStudyLogs");
    public static string FileStem => Instance != null ? Instance.stem : "";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private string pair, stem;
    private StreamWriter frames, rounds;
    private float sessionStart, nextSample, nextFlush;

    private string condition = "";
    private int round;                        // round number within the current condition
    private NetworkTugOfWar.MatchState lastState = NetworkTugOfWar.MatchState.Waiting;
    private bool roundOpen;
    private float roundStart;
    private string roundResult = "";

    /// <summary>Start logging for this pair (called when the host starts). Safe to call again.</summary>
    public static void Begin(string pairId)
    {
        if (Instance != null) Instance.Close();
        GameObject go = new GameObject("Session Logger");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<SessionLogger>();
        Instance.Open(string.IsNullOrWhiteSpace(pairId) ? "test" : pairId.Trim());
    }

    private void Open(string pairId)
    {
        pair = Sanitize(pairId);
        stem = $"{pair}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
        try
        {
            Directory.CreateDirectory(Folder);
            frames = new StreamWriter(Path.Combine(Folder, stem + "_frames.csv"), false, new UTF8Encoding(false));
            rounds = new StreamWriter(Path.Combine(Folder, stem + "_rounds.csv"), false, new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            Debug.LogError("SessionLogger: could not create the log files in " + Folder + " - " + e.Message);
            frames = rounds = null;
            return;
        }

        frames.WriteLine(string.Join(",",
            "pair", "condition", "round", "state", "t_session", "t_round", "time_left",
            "pullA", "pullB", "gripA", "gripB", "gripLA", "gripRA", "gripLB", "gripRB", "botB",
            "progress", "chestA", "chestB", "chest_lateral",
            Pose("headA", true), Pos("handLA"), Pos("handRA"),
            Pose("headB", true), Pos("handLB"), Pos("handRB")));
        rounds.WriteLine("pair,condition,round,t_start,duration,result,progress_end,chestA_end,chestB_end,chest_lateral_end");

        sessionStart = Time.unscaledTime;
        NetworkTugOfWar.MatchEnded += OnTugEnded;
        CoopChestGame.Finished += OnCoopFinished;
        TeamRescueGame.Finished += OnTeamFinished;
        RaceChestGame.Finished += OnRaceFinished;
        Debug.Log($"SessionLogger: logging pair '{pair}' to {Path.Combine(Folder, stem)}_*.csv");
    }

    private void OnDestroy() => Close();
    private void OnApplicationQuit() => Close();

    private void Close()
    {
        NetworkTugOfWar.MatchEnded -= OnTugEnded;
        CoopChestGame.Finished -= OnCoopFinished;
        TeamRescueGame.Finished -= OnTeamFinished;
        RaceChestGame.Finished -= OnRaceFinished;
        if (frames == null) return;
        FinishRound(); // an unfinished round still gets its row
        frames.Flush(); frames.Dispose(); frames = null;
        rounds.Flush(); rounds.Dispose(); rounds = null;
        Debug.Log("SessionLogger: log files closed.");
        if (Instance == this) Instance = null;
    }

    // ---------------- Results (raised on the host by the games) ----------------

    /// <summary>For results that have no game event (e.g. a tug-of-war draw).</summary>
    public static void NoteResult(string result)
    {
        if (Instance != null) Instance.roundResult = result;
    }

    private void OnTugEnded(int loserSide) => roundResult = loserSide == 1 ? "A_fell_B_won" : loserSide == 2 ? "B_fell_A_won" : "draw";
    private void OnCoopFinished(bool landed) => roundResult = landed ? "team_success" : "team_fail";
    private void OnTeamFinished(bool success) => roundResult = success ? "team_success" : "team_fail";
    private void OnRaceFinished(int winner) => roundResult = winner == 1 ? "A_won" : winner == 2 ? "B_won" : "draw";

    // ---------------- Every frame ----------------

    private void Update()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (frames == null) return;
        if (nm == null || !nm.IsListening || !nm.IsServer) { Close(); Destroy(gameObject); return; }

        string scene = SceneManager.GetActiveScene().name;
        if (scene != condition)
        {
            FinishRound();
            condition = scene;
            round = 0;
            lastState = NetworkTugOfWar.MatchState.Waiting;
        }

        NetworkTugOfWar match = NetworkTugOfWar.Instance;
        if (match == null || !match.IsSpawned) return;
        NetworkTugOfWar.MatchState state = match.State;

        // Round boundaries: a round starts at "PULL!" (Playing) and ends when the next round begins.
        if (state == NetworkTugOfWar.MatchState.Playing && lastState != NetworkTugOfWar.MatchState.Playing)
        {
            FinishRound();
            round++;
            roundOpen = true;
            roundStart = Time.unscaledTime;
            roundResult = "";
        }
        if (roundOpen && state == NetworkTugOfWar.MatchState.Waiting && lastState != NetworkTugOfWar.MatchState.Waiting)
            FinishRound();
        if (state == NetworkTugOfWar.MatchState.Over && lastState == NetworkTugOfWar.MatchState.Playing)
        {
            roundEnd = Time.unscaledTime;
            SnapshotEnd(match); // keep the end values even if the session is closed during the result screen
        }
        lastState = state;

        // Frames: only while something happens (countdown, round, result).
        if (state != NetworkTugOfWar.MatchState.Waiting && Time.unscaledTime >= nextSample)
        {
            nextSample = Time.unscaledTime + 1f / Rate;
            WriteFrame(match, state);
        }

        if (Time.unscaledTime >= nextFlush)
        {
            nextFlush = Time.unscaledTime + 1f;
            frames.Flush();
            rounds.Flush();
        }
    }

    private float roundEnd = -1f;
    private bool endSnapshot;
    private float endProgress, endA, endB, endLat;

    /// <summary>Records the rope progress / chest positions at the moment the round ends.</summary>
    private void SnapshotEnd(NetworkTugOfWar match)
    {
        endA = endB = endLat = float.NaN;
        if (PondChestGame.Instance != null) PondChestGame.Instance.GetLogValues(out endA, out endB, out endLat);
        endProgress = PondChestGame.Instance == null && match != null ? match.DisplayedProgress : float.NaN;
        endSnapshot = true;
    }

    private void FinishRound()
    {
        if (!roundOpen || rounds == null) return;
        roundOpen = false;
        float end = roundEnd > roundStart ? roundEnd : Time.unscaledTime;
        if (!endSnapshot) SnapshotEnd(NetworkTugOfWar.Instance); // round cut short: values as they are now
        rounds.WriteLine(string.Join(",", pair, condition, round.ToString(Inv),
            F(roundStart - sessionStart), F(end - roundStart),
            string.IsNullOrEmpty(roundResult) ? "time_up_or_unfinished" : roundResult,
            F(endProgress), F(endA), F(endB), F(endLat)));
        roundEnd = -1f;
        endSnapshot = false;
    }

    private void WriteFrame(NetworkTugOfWar match, NetworkTugOfWar.MatchState state)
    {
        NetworkAvatarPlayer pa = NetworkAvatarPlayer.GetPlayer(true), pb = NetworkAvatarPlayer.GetPlayer(false);
        bool bot = pb == null && SoloOpponentBot.Instance != null;
        float pullA = NetworkAvatarPlayer.GetPullInput(true);
        float pullB = pb != null ? NetworkAvatarPlayer.GetPullInput(false) : SoloOpponentBot.PullFor(false);

        float a = float.NaN, b = float.NaN, lat = float.NaN;
        if (PondChestGame.Instance != null) PondChestGame.Instance.GetLogValues(out a, out b, out lat);
        float progress = PondChestGame.Instance == null ? match.DisplayedProgress : float.NaN;

        var sb = new StringBuilder(512);
        sb.Append(pair).Append(',').Append(condition).Append(',').Append(round.ToString(Inv)).Append(',')
          .Append(state).Append(',')
          .Append(F(Time.unscaledTime - sessionStart)).Append(',')
          .Append(F(roundOpen ? Time.unscaledTime - roundStart : float.NaN)).Append(',')
          .Append(F(match.RoundTimeRemaining)).Append(',')
          .Append(F(pullA)).Append(',').Append(F(pullB)).Append(',')
          .Append(pa != null && pa.HoldingRope ? 1 : 0).Append(',')
          .Append(pb != null && pb.HoldingRope ? 1 : 0).Append(',')
          .Append(pa != null && pa.GripLeft ? 1 : 0).Append(',')
          .Append(pa != null && pa.GripRight ? 1 : 0).Append(',')
          .Append(pb != null && pb.GripLeft ? 1 : 0).Append(',')
          .Append(pb != null && pb.GripRight ? 1 : 0).Append(',')
          .Append(bot ? 1 : 0).Append(',')
          .Append(F(progress)).Append(',').Append(F(a)).Append(',').Append(F(b)).Append(',').Append(F(lat)).Append(',');
        AppendPlayer(sb, pa); sb.Append(',');
        AppendPlayer(sb, pb);
        frames.WriteLine(sb.ToString());
    }

    private static void AppendPlayer(StringBuilder sb, NetworkAvatarPlayer p)
    {
        Transform head = p != null ? p.HeadTarget : null, l = p != null ? p.LeftHandTarget : null, r = p != null ? p.RightHandTarget : null;
        AppendV(sb, head != null ? head.position : V3Nan); sb.Append(',');
        Quaternion q = head != null ? head.rotation : new Quaternion(float.NaN, float.NaN, float.NaN, float.NaN);
        sb.Append(F(q.x)).Append(',').Append(F(q.y)).Append(',').Append(F(q.z)).Append(',').Append(F(q.w)).Append(',');
        AppendV(sb, l != null ? l.position : V3Nan); sb.Append(',');
        AppendV(sb, r != null ? r.position : V3Nan);
    }

    private static readonly Vector3 V3Nan = new Vector3(float.NaN, float.NaN, float.NaN);

    private static void AppendV(StringBuilder sb, Vector3 v) =>
        sb.Append(F(v.x)).Append(',').Append(F(v.y)).Append(',').Append(F(v.z));

    private static string F(float v) => float.IsNaN(v) ? "" : v.ToString("0.####", Inv);

    private static string Pos(string name) => $"{name}_x,{name}_y,{name}_z";
    private static string Pose(string name, bool withRotation) =>
        Pos(name) + (withRotation ? $",{name}_qx,{name}_qy,{name}_qz,{name}_qw" : "");

    private static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(',', '_').Replace(' ', '_');
    }
}
