using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace ReplaySystem
{
    public enum SceneFrameEventType { Update, Spawn, Despawn, GeometrySpawn, GeometryDespawn }

    [Serializable]
    public struct ScenePoseFrame
    {
        public double timestamp;
        public string path;   // full hierarchy path, e.g. "Marker/Cube"
        public SceneFrameEventType eventType;
        public string prefabKey;   // only meaningful on Spawn - see ReplayPrefabSource.cs
        public Vector3 position;
        public Quaternion rotation;
    }

    // A line of its own rather than a scale field on ScenePoseFrame: every pose
    // line in a recording would otherwise carry an unused scale. Shares its
    // leading fields with ScenePoseFrame, which is how ScenePlayback tells them
    // apart. prefabKey holds the ReplayGeometry kind.
    [Serializable]
    public struct SceneGeometryFrame
    {
        public double timestamp;
        public string path;
        public SceneFrameEventType eventType;
        public string prefabKey;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
    }

    /// <summary>
    /// Automatically records every GameObject's position/rotation in the active
    /// scene, at a fixed sample rate, with no per-object setup required. Meant
    /// for capturing full playback footage (e.g. for reviewing/filming from a
    /// free camera afterward) rather than a specific tracked entity.
    /// </summary>
    public class SceneRecorder : MonoBehaviour
    {
        [Tooltip("Folder relative to persistentDataPath, or leave blank for root.")]
        public string subFolder = "Sessions";

        [Tooltip("Samples per second for every object. 30 matches typical video " +
                 "output and keeps file size reasonable versus recording every frame.")]
        public float recordFps = 30f;

        [Tooltip("Optional. If set (or found in the scene), Start/Stop Recording " +
                 "can also be triggered from the mobile web UI.")]
        [SerializeField] private DataReceiver receiver;

        private StreamWriter _writer;
        private double _sessionStartTime;
        private float _recordTimer;
        private HashSet<string> _previousPaths = new HashSet<string>();
        private readonly Dictionary<ReplayGeometry, string> _recordedGeometry = new Dictionary<ReplayGeometry, string>();
        private int _nextGeometryId;
        public bool IsRecording { get; private set; }
        public string CurrentFilePath { get; private set; }

        private void Awake()
        {
            if (receiver == null)
                receiver = FindObjectOfType<DataReceiver>();
        }

        private void OnEnable()
        {
            if (receiver != null)
            {
                receiver.OnStartRecordingRequested += HandleStartRecordingRequested;
                receiver.OnStopRecordingRequested += HandleStopRecordingRequested;
            }
        }

        private void OnDisable()
        {
            if (receiver != null)
            {
                receiver.OnStartRecordingRequested -= HandleStartRecordingRequested;
                receiver.OnStopRecordingRequested -= HandleStopRecordingRequested;
            }
        }

        private void HandleStartRecordingRequested() => StartRecording();
        private void HandleStopRecordingRequested() => StopRecording();

        public void StartRecording(string sessionName = null)
        {
            if (IsRecording) StopRecording();

            var folder = Path.Combine(Application.persistentDataPath, subFolder);
            Directory.CreateDirectory(folder);

            var fileName = string.IsNullOrEmpty(sessionName)
                ? $"scene_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jsonl"
                : $"{sessionName}.jsonl";

            CurrentFilePath = Path.Combine(folder, fileName);
            _writer = new StreamWriter(CurrentFilePath, append: false, Encoding.UTF8) { AutoFlush = false };
            _sessionStartTime = Time.realtimeSinceStartupAsDouble;
            _recordTimer = 0f;
            _previousPaths.Clear();
            _recordedGeometry.Clear();
            _nextGeometryId = 0;
            IsRecording = true;

            Debug.Log($"[SceneRecorder] Recording to {CurrentFilePath}");
        }

        public void StopRecording()
        {
            if (!IsRecording) return;
            _writer.Flush();
            _writer.Close();
            _writer = null;
            IsRecording = false;
            Debug.Log($"[SceneRecorder] Stopped. Saved to {CurrentFilePath}");
        }

        private void Update()
        {
            if (!IsRecording) return;

            _recordTimer += Time.deltaTime;
            float interval = 1f / Mathf.Max(1f, recordFps);
            if (_recordTimer < interval) return;
            _recordTimer = 0f;

            double timestamp = Time.realtimeSinceStartupAsDouble - _sessionStartTime;
            var sw = Stopwatch.StartNew();
            var transforms = new List<Transform>();
            CollectAll(transforms);
            sw.Stop();
            // This walk is O(every Transform in the scene), redone every
            // tick - if it's climbing over the course of a long session
            // (more markers/pins spawned in), that's a genuine, growing
            // per-frame cost distinct from any network-side lag.
            if (sw.ElapsedMilliseconds > 8)
                Debug.LogWarning($"[PERF] SceneRecorder scene walk took {sw.ElapsedMilliseconds}ms over {transforms.Count} transforms.");

            var currentPaths = new HashSet<string>();
            foreach (var t in transforms)
            {
                string path = GetPath(t);
                currentPaths.Add(path);

                // New this tick (and not just the very first tick of the whole
                // recording) - emit an explicit Spawn event so ScenePlayback can
                // recreate it later instead of expecting to find it already there.
                if (!_previousPaths.Contains(path) && _previousPaths.Count > 0)
                {
                    var source = t.GetComponent<ReplayPrefabSource>();
                    WriteFrame(new ScenePoseFrame
                    {
                        timestamp = timestamp,
                        path = path,
                        eventType = SceneFrameEventType.Spawn,
                        prefabKey = source != null ? source.prefabKey : null,
                        position = t.position,
                        rotation = t.rotation
                    });
                }

                WriteFrame(new ScenePoseFrame
                {
                    timestamp = timestamp,
                    path = path,
                    eventType = SceneFrameEventType.Update,
                    position = t.position,
                    rotation = t.rotation
                });
            }

            foreach (var oldPath in _previousPaths)
            {
                if (!currentPaths.Contains(oldPath))
                {
                    WriteFrame(new ScenePoseFrame
                    {
                        timestamp = timestamp,
                        path = oldPath,
                        eventType = SceneFrameEventType.Despawn
                    });
                }
            }

            _previousPaths = currentPaths;

            RecordGeometry(timestamp);

            if (Time.frameCount % 30 == 0) _writer.Flush();
        }

        // Written once on appearing and once on going, not per tick. Anything
        // already standing when recording starts counts as appearing on the first
        // tick, so a maze built beforehand is captured too. Inactive counts as
        // gone, so the exit pad follows the extend checkbox.
        private void RecordGeometry(double timestamp)
        {
            foreach (var geometry in ReplayGeometry.All)
            {
                if (!geometry.gameObject.activeInHierarchy || _recordedGeometry.ContainsKey(geometry))
                    continue;

                string id = "geometry/" + _nextGeometryId++;
                _recordedGeometry[geometry] = id;

                var t = geometry.transform;
                _writer.WriteLine(JsonUtility.ToJson(new SceneGeometryFrame
                {
                    timestamp = timestamp,
                    path = id,
                    eventType = SceneFrameEventType.GeometrySpawn,
                    prefabKey = geometry.kind,
                    position = t.position,
                    rotation = t.rotation,
                    scale = t.lossyScale
                }));
            }

            List<ReplayGeometry> gone = null;
            foreach (var kvp in _recordedGeometry)
            {
                if (kvp.Key != null && kvp.Key.gameObject.activeInHierarchy)
                    continue;

                WriteFrame(new ScenePoseFrame
                {
                    timestamp = timestamp,
                    path = kvp.Value,
                    eventType = SceneFrameEventType.GeometryDespawn
                });
                (gone ??= new List<ReplayGeometry>()).Add(kvp.Key);
            }

            if (gone != null)
                foreach (var geometry in gone)
                    _recordedGeometry.Remove(geometry);
        }

        private void WriteFrame(ScenePoseFrame frame)
        {
            _writer.WriteLine(JsonUtility.ToJson(frame));
        }

        private void CollectAll(List<Transform> result)
        {
            var scene = SceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
                CollectRecursive(root.transform, result);
        }

        private void CollectRecursive(Transform t, List<Transform> result)
        {
            if (ShouldSkip(t)) return;
            result.Add(t);
            for (int i = 0; i < t.childCount; i++)
                CollectRecursive(t.GetChild(i), result);
        }

        // Excludes the free-fly viewing camera (it's controlled live during
        // playback, not something to play back itself), the recorder/playback/
        // UI objects themselves, and anything with an Animator - a rigged
        // character's skeleton can be 50+ bone Transforms, and recording/
        // replaying them directly would fight the Animator for control of the
        // same bones every frame. The model still moves correctly as a child
        // of whatever's actually tracked (e.g. "Marker"), just via normal
        // parent-child inheritance instead of its own explicit track.
        //
        // Grid3D's generated "GridLine" children are excluded for the same
        // reason: they're static relative to the grid, so they already move/
        // rotate correctly as children of the tracked Grid3D transform - no
        // need to record dozens of line Transforms individually every frame.
        //
        // MazeGenerator's walls are excluded on the same grounds, and it
        // matters more there: a maze is tens of static wall objects, each of
        // which would otherwise cost a line of JSON every single tick. They and
        // spawned walls carry ReplayGeometry instead - see RecordGeometry.
        private bool ShouldSkip(Transform t)
        {
            return t.GetComponent<FreeFlyCamera>() != null
                || t.GetComponent<SceneRecorder>() != null
                || t.GetComponent<ScenePlayback>() != null
                || t.GetComponent<ReplayUI>() != null
                || t.GetComponent<Animator>() != null
                || t.GetComponent<ReplayGeometry>() != null
                || (t.parent != null && t.parent.GetComponent<Grid3D>() != null)
                || (t.parent != null && t.parent.GetComponent<MazeGenerator>() != null);
        }

        // Sibling index is included so that multiple instances sharing the same
        // name (e.g. several "Cylinder(Clone)" from repeated Instantiate calls)
        // still get distinct, stable paths instead of colliding under one key.
        // ScenePlayback uses this exact same scheme to find objects again -
        // don't change one without the other.
        public static string GetPath(Transform t)
        {
            string segment = t.name + "#" + t.GetSiblingIndex();
            if (t.parent == null) return segment;
            return GetPath(t.parent) + "/" + segment;
        }

        private void OnApplicationQuit() => StopRecording();
    }
}
