using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// Simple Host / Join panel shown on the PC monitor (not inside the headset).
/// Put it on the NetworkManager object.
///  - Host PC: click "Host (Player A)". It listens on all network cards.
///  - Other PC: type the host PC's IP address, click "Join (Player B)".
/// Keyboard shortcuts: H = host, J = join, Esc = disconnect.
/// </summary>
public class NetworkBootstrap : MonoBehaviour
{
    [Tooltip("Address the client connects to. 127.0.0.1 = same computer.")]
    public string hostAddress = "127.0.0.1";
    public ushort port = 7777;
    public bool showPanel = true;

    private string status = "Not connected";

    [Tooltip("Code of the participant pair (e.g. P01). Used in the study log file name and rows.")]
    public string pairId = "test";

    private void Update()
    {
        if (NetworkManager.Singleton == null)
            return;

        bool connected = NetworkManager.Singleton.IsListening;

        if (!connected && Input.GetKeyDown(KeyCode.H)) StartHost();
        if (!connected && Input.GetKeyDown(KeyCode.J)) StartClient();
        if (connected && Input.GetKeyDown(KeyCode.Escape)) Disconnect();

        // Experimenter: F1 / F2 / F3 = switch both players to game 1 / 2 / 3 (host only, between rounds).
        // (Keys 1/2/3 are already used for the hand calibration.)
        if (connected && NetworkManager.Singleton.IsServer)
            for (int i = 0; i < GameModes.All.Length && i < 3; i++)
                if (Input.GetKeyDown(KeyCode.F1 + i))
                    GameModes.LoadOnServer(GameModes.All[i].scene);

        // Client feedback: say clearly when the connection worked or never happened.
        if (connectStartTime >= 0f)
        {
            if (NetworkManager.Singleton.IsConnectedClient)
            {
                status = $"Connected to {hostAddress}!";
                connectStartTime = -1f;
            }
            else if (!NetworkManager.Singleton.IsListening || Time.unscaledTime - connectStartTime > 10f)
            {
                NetworkManager.Singleton.Shutdown();
                status = $"Could not reach {hostAddress}:{port}.\nCheck: same Wi-Fi, correct IP, host firewall.";
                connectStartTime = -1f;
                Debug.LogWarning(status);
            }
        }
    }

    public void StartHost()
    {
        UnityTransport transport = GetTransport();
        if (transport == null) return;

        // Listen on every network interface so the other PC can reach us.
        transport.SetConnectionData("127.0.0.1", port, "0.0.0.0");
        bool started = NetworkManager.Singleton.StartHost();
        if (started) SessionLogger.Begin(pairId); // study log on the host (it sees both players)
        status = started
            ? $"Hosting on port {port}.\nPlayer B types one of these IPs:\n{LocalAddresses()}"
            : "Failed to start host (port in use?)";
        Debug.Log(status);
    }

    public void StartClient()
    {
        UnityTransport transport = GetTransport();
        if (transport == null) return;

        // Keep only digits and dots: pressing the J shortcut while typing adds a stray "j".
        hostAddress = System.Text.RegularExpressions.Regex.Replace(hostAddress, @"[^0-9.]", "");
        transport.SetConnectionData(hostAddress, port);
        bool ok = NetworkManager.Singleton.StartClient();
        status = ok ? $"Connecting to {hostAddress}:{port}..." : "Failed to start client";
        connectStartTime = ok ? Time.unscaledTime : -1f;
        Debug.Log(status);
    }

    public void Disconnect()
    {
        NetworkManager.Singleton.Shutdown();
        status = "Disconnected";
    }

    /// <summary>This PC's IPv4 addresses on active network cards (Wi-Fi / Ethernet).</summary>
    private static string LocalAddresses()
    {
        var list = new System.Text.StringBuilder();
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                continue;
            foreach (var ip in nic.GetIPProperties().UnicastAddresses)
                if (ip.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    !ip.Address.ToString().StartsWith("169.254.")) // unconnected adapters
                    list.AppendLine($"  {ip.Address}   ({nic.Name})");
        }
        return list.Length > 0 ? list.ToString() : "  (no network found)";
    }

    private float connectStartTime = -1f;

    private UnityTransport GetTransport()
    {
        if (NetworkManager.Singleton == null)
        {
            status = "No NetworkManager in scene";
            return null;
        }

        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        if (transport == null)
            status = "NetworkManager has no UnityTransport";
        return transport;
    }

    private void OnGUI()
    {
        if (!showPanel || NetworkManager.Singleton == null)
            return;

        NetworkManager nm = NetworkManager.Singleton;

        GUILayout.BeginArea(new Rect(10, 10, 380, 300), GUI.skin.box);

        if (!nm.IsListening)
        {
            // Study: the pair's code goes into the log file name and every logged row (host only).
            GUILayout.BeginHorizontal();
            GUILayout.Label("Pair ID:", GUILayout.Width(60));
            pairId = GUILayout.TextField(pairId, 12);
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Host (Player A)  [H]", GUILayout.Height(36)))
                StartHost();

            GUILayout.Space(6);
            GUILayout.Label("Host IP address:");
            hostAddress = GUILayout.TextField(hostAddress);

            if (GUILayout.Button("Join (Player B)  [J]", GUILayout.Height(36)))
                StartClient();
        }
        else
        {
            string role = nm.IsHost ? "HOST (Player A)" : "CLIENT (Player B)";
            GUILayout.Label($"Running as {role}");
            if (nm.IsServer)
                GUILayout.Label($"Connected players: {nm.ConnectedClientsIds.Count}");
            else
                GUILayout.Label(nm.IsConnectedClient ? "Connected to host" : "Connecting...");

            if (GUILayout.Button("Disconnect  [Esc]", GUILayout.Height(30)))
                Disconnect();

            if (nm.IsServer)
            {
                GUILayout.Label(SessionLogger.Active
                    ? $"Logging: {SessionLogger.FileStem}  (Documents\\TugOfWarStudyLogs)"
                    : "Logging: OFF (could not create the log files)");
                GUILayout.Label($"Game: {GameModes.CurrentScene}   (switch between rounds)");
                GUILayout.BeginHorizontal();
                for (int i = 0; i < GameModes.All.Length && i < 3; i++)
                    if (GUILayout.Button($"{GameModes.All[i].title} [F{i + 1}]", GUILayout.Height(26)))
                        GameModes.LoadOnServer(GameModes.All[i].scene);
                GUILayout.EndHorizontal();
            }
        }

        GUILayout.Label(status);
        GUILayout.EndArea();
    }
}
