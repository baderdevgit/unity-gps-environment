using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

// Matches the JSON line shape sent by PiScript/gps.py's ServerRelay.
[Serializable]
public struct GpsData
{
    public double lat;
    public double lon;
    public double alt;
    public int fixQuality;
    public string fixStatus;
    // Compass degrees (0=North, 90=East), from the Pi's IMU, re-anchored to
    // GPS course whenever the rover has moved far enough for that to be
    // reliable. 0 if no IMU is attached on the Pi.
    public double heading;
    public double timestamp;
    // Increments once per fix on the Pi - lines up against gps.py's "[SEQ]
    // Pi sending fix #N" and the server's "[SEQ] Server received fix #N" to
    // isolate exactly which hop a given fix's delay happens on.
    public int seq;
}

// Control messages from the server (e.g. the mobile web UI's reset button)
// carry a "type" field that GpsData lines never have.
[Serializable]
internal struct MessageEnvelope
{
    public string type;
}

// Sent by gps.py's runImuLoop() at ~10Hz, independent of the ~1Hz GPS fix
// rate, so heading can update much faster than position does.
[Serializable]
internal struct ImuData
{
    public double heading;
    // Gravity-compensated linear acceleration, rotated on the Pi into world
    // ENU frame (same quaternion used for heading) - east/north components
    // only, used by GpsPositioner to estimate movement between 1Hz fixes.
    public double accelEast;
    public double accelNorth;
    public double timestamp;
}

// Sent by the mobile web UI's grid size slider ({"type":"grid-size","cells":N}).
[Serializable]
internal struct GridSizeData
{
    public string type;
    public int cells;
}

// Sent by the mobile web UI's maze controls. Extend is 0/1 rather than a bool
// to match how the server writes it. Seed is only set on "generate-maze".
[Serializable]
internal struct MazeRequestData
{
    public string type;
    public int seed;
    public int extend;
}

// Attach to any GameObject. Connects to the C# server running on the same PC
// and receives whatever data the server relayed from the Raspberry Pi.
public class DataReceiver : MonoBehaviour
{
    [SerializeField] private int serverPort = 5001;

    private UdpClient _client;
    private Thread _readThread;
    private volatile bool _running;
    private readonly ConcurrentQueue<string> _incoming = new ConcurrentQueue<string>();

    // Fired on the main thread with each raw line of data received.
    public event Action<string> OnDataReceived;

    // Fired on the main thread when a line successfully parses as a GpsFix.
    public event Action<GpsData> OnGpsFixReceived;

    // Fired on the main thread when a {"type":"reset"} control message arrives
    // (sent by the mobile web UI's Reset button).
    public event Action OnResetRequested;

    // Fired on the main thread when a {"type":"place"} control message arrives
    // (sent by the mobile web UI's Place Marker button).
    public event Action OnPlaceMarkerRequested;

    // Fired on the main thread when a {"type":"clear"} control message arrives
    // (sent by the mobile web UI's Clear Markers button).
    public event Action OnClearMarkersRequested;

    /// <summary>Raised when the web UI's "Spawn Wall" button is pressed.</summary>
    public event Action OnSpawnWallRequested;

    /// <summary>Raised when the web UI's "Clear Walls" button is pressed.</summary>
    public event Action OnClearWallsRequested;

    /// <summary>Raised when the web UI's "Generate Maze" button is pressed, with the seed and whether to extend at exits.</summary>
    public event Action<int, bool> OnGenerateMazeRequested;

    /// <summary>Raised when the web UI's "Clear Maze" button is pressed.</summary>
    public event Action OnClearMazeRequested;

    /// <summary>Raised when the web UI's "Extend at exit" checkbox changes.</summary>
    public event Action<bool> OnMazeExtendChanged;

    // Fired on the main thread when a {"type":"imu"} heading-only message
    // arrives (~10Hz from gps.py's runImuLoop, faster than GPS fixes).
    public event Action<double> OnImuHeadingReceived;

    // Fired alongside OnImuHeadingReceived, from the same {"type":"imu"}
    // message - world-frame (east, north) acceleration, used to estimate
    // movement between 1Hz GPS fixes.
    public event Action<double, double> OnImuAccelerationReceived;

    // Fired on the main thread when a {"type":"start-recording"} control
    // message arrives (sent by the mobile web UI's Start Recording button).
    public event Action OnStartRecordingRequested;

    // Fired on the main thread when a {"type":"stop-recording"} control
    // message arrives (sent by the mobile web UI's Stop Recording button).
    public event Action OnStopRecordingRequested;

    // Fired on the main thread when a {"type":"grid-size"} control message
    // arrives (sent by the mobile web UI's grid size slider).
    public event Action<int> OnGridSizeChanged;

    private void Start()
    {
        _running = true;
        _readThread = new Thread(ReadLoop) { IsBackground = true };
        _readThread.Start();
    }

    private void ReadLoop()
    {
        try
        {
            _client = new UdpClient(serverPort);
        }
        catch (Exception e)
        {
            Debug.LogError($"Failed to bind UDP port {serverPort}: {e.Message}");
            return;
        }

        var anyEndpoint = new IPEndPoint(IPAddress.Any, 0);
        while (_running)
        {
            try
            {
                byte[] data = _client.Receive(ref anyEndpoint);
                _incoming.Enqueue(Encoding.UTF8.GetString(data));
            }
            catch (Exception e)
            {
                // UdpClient has no "connection" to lose - this only fires on
                // a real socket error, or Close() being called from
                // OnDestroy while Receive() is blocked waiting for data.
                if (_running)
                    Debug.LogWarning($"UDP receive error: {e.Message}");
            }
        }
    }

    // Handles a control message as though the server had sent it, on the next
    // Update. Lets the Replay Controls window share the web UI's exact code path,
    // and work with the server off.
    public void SendLocal(string json) => _incoming.Enqueue(json);

    private float _lastQueueLogTime;

    private void Update()
    {
        // Independent of anything network-related: if Unity's own frame time
        // spikes (GC pause, disk I/O from SceneRecorder/snapshot capture,
        // asset loading, etc.), the marker won't visibly move for that long
        // even though every message arrived on schedule. This is the one
        // thing none of the other [PERF] checks would catch. Skip frame 0,
        // where deltaTime is meaningless.
        if (Time.frameCount > 1 && Time.unscaledDeltaTime > 0.15f)
            Debug.LogWarning($"[PERF] Frame hitch: {Time.unscaledDeltaTime * 1000f:F0}ms since last frame.");

        // If this backs up, Unity's main thread (rendering, SceneRecorder's
        // per-tick scene walk, etc.) can't keep up with incoming messages -
        // a growing queue would show up here well before it's visible as
        // "lag" on screen. Throttled to avoid log spam.
        if (_incoming.Count > 10 && Time.time - _lastQueueLogTime > 2f)
        {
            Debug.LogWarning($"[PERF] DataReceiver backlog: {_incoming.Count} unprocessed messages queued.");
            _lastQueueLogTime = Time.time;
        }

        while (_incoming.TryDequeue(out var line))
        {
            OnDataReceived?.Invoke(line);

            try
            {
                var envelope = JsonUtility.FromJson<MessageEnvelope>(line);
                if (envelope.type == "reset")
                {
                    Debug.Log("DataReceiver: reset message received from server.");
                    OnResetRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "place")
                {
                    Debug.Log("DataReceiver: place marker message received from server.");
                    OnPlaceMarkerRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "clear")
                {
                    Debug.Log("DataReceiver: clear markers message received from server.");
                    OnClearMarkersRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "spawn-wall")
                {
                    Debug.Log("DataReceiver: spawn wall message received from server.");
                    OnSpawnWallRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "clear-walls")
                {
                    Debug.Log("DataReceiver: clear walls message received from server.");
                    OnClearWallsRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "generate-maze")
                {
                    var maze = JsonUtility.FromJson<MazeRequestData>(line);
                    Debug.Log($"DataReceiver: generate maze message received from server (seed {maze.seed}).");
                    OnGenerateMazeRequested?.Invoke(maze.seed, maze.extend != 0);
                    continue;
                }
                if (envelope.type == "clear-maze")
                {
                    Debug.Log("DataReceiver: clear maze message received from server.");
                    OnClearMazeRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "maze-extend")
                {
                    var maze = JsonUtility.FromJson<MazeRequestData>(line);
                    Debug.Log($"DataReceiver: maze extend message received from server ({maze.extend}).");
                    OnMazeExtendChanged?.Invoke(maze.extend != 0);
                    continue;
                }
                if (envelope.type == "imu")
                {
                    var imu = JsonUtility.FromJson<ImuData>(line);
                    LogIfStale(imu.timestamp, "imu");
                    OnImuHeadingReceived?.Invoke(imu.heading);
                    OnImuAccelerationReceived?.Invoke(imu.accelEast, imu.accelNorth);
                    continue;
                }
                if (envelope.type == "start-recording")
                {
                    Debug.Log("DataReceiver: start recording message received from server.");
                    OnStartRecordingRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "stop-recording")
                {
                    Debug.Log("DataReceiver: stop recording message received from server.");
                    OnStopRecordingRequested?.Invoke();
                    continue;
                }
                if (envelope.type == "grid-size")
                {
                    var gridSize = JsonUtility.FromJson<GridSizeData>(line);
                    Debug.Log($"DataReceiver: grid-size message received from server ({gridSize.cells}).");
                    OnGridSizeChanged?.Invoke(gridSize.cells);
                    continue;
                }

                var fix = JsonUtility.FromJson<GpsData>(line);
                Debug.Log($"[SEQ] Unity processed fix #{fix.seq} at {DateTime.UtcNow:HH:mm:ss.fff}");
                LogIfStale(fix.timestamp, "gps");
                OnGpsFixReceived?.Invoke(fix);
            }
            catch (ArgumentException)
            {
                // Not JSON at all; subscribers to OnDataReceived still got
                // the raw text above.
            }
        }
    }

    // Every GPS/IMU message carries the Pi's own send-time (Unix seconds),
    // so this gives the full Pi -> relay -> Unity latency for free, without
    // needing clocks to be synced beyond roughly matching wall time. Large
    // values point at the network/relay hop; if that hop's logs (server
    // console [PERF] lines, gps.py's "[PERF] Relay send took...") are clean
    // while this still climbs, the bottleneck is Unity's own main thread
    // instead (see the queue-backlog warning above).
    private void LogIfStale(double sourceUnixTime, string kind)
    {
        double nowUnixTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double latency = nowUnixTime - sourceUnixTime;
        if (latency > 0.5)
            Debug.LogWarning($"[PERF] {kind} message was {latency:0.00}s old by the time Unity processed it.");
    }

    private void OnDestroy()
    {
        _running = false;
        _client?.Close();
        _readThread?.Join(500);
    }
}
