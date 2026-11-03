using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ReplaySystem
{
    [Serializable]
    public struct PrefabEntry
    {
        public string key;
        public GameObject prefab;
    }

    /// <summary>
    /// Plays back a .jsonl session recorded by SceneRecorder. Objects that
    /// existed for the whole recording are found directly in the currently
    /// loaded scene (matched via SceneRecorder.GetPath) and just moved -
    /// nothing is instantiated for them. Objects that were dynamically
    /// spawned/destroyed during the original recording (tagged with
    /// ReplayPrefabSource) are instantiated/destroyed again here as scrubbing
    /// crosses their recorded spawn/despawn moments, in either direction.
    /// Recorded mazes and walls (ReplayGeometry) are rebuilt the same way, and
    /// the live ones are hidden meanwhile so a replay shows only what was there
    /// at that moment.
    /// </summary>
    public class ScenePlayback : MonoBehaviour
    {
        public float playbackSpeed = 1f;
        public bool isPlaying;
        [Range(0f, 1f)] public float normalizedTime;

        [Tooltip("Prefab lookup for objects that were spawned/destroyed during " +
                 "the original recording (tagged with ReplayPrefabSource). Objects " +
                 "that existed for the whole recording don't need an entry here - " +
                 "they're found directly in the current scene instead.")]
        public List<PrefabEntry> prefabs = new List<PrefabEntry>();

        // True for as long as ScenePlayback has control of at least one object.
        // Gameplay scripts (e.g. collision handlers) should check this and skip
        // their normal logic while it's true, since movement here is replay,
        // not a real simulation - e.g.:
        //   void OnCollisionEnter(Collision c) {
        //       if (ScenePlayback.IsPlayingBack) return;
        //       ...
        //   }
        public static bool IsPlayingBack { get; private set; }

        // True while the loaded recording has its own mazes/walls, and the live
        // ones are hidden in their favour. A recording with none leaves the scene
        // alone, so a maze can still be built around older recordings.
        public static bool HasRecordedGeometry { get; private set; }

        private class TrackedEntity
        {
            public string prefabKey;
            public bool everSpawned; // has an explicit Spawn event - i.e. wasn't there from the start
            public double? despawnTime;
            public List<ScenePoseFrame> updates = new List<ScenePoseFrame>();
            public Transform existingTransform; // set if found already in the scene (pre-existing object)
            public GameObject spawnedInstance;  // set once instantiated for a dynamic object
        }

        private class GeometryTrack
        {
            public string kind;
            public double spawnTime;
            public double? despawnTime;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 scale;
            public GameObject instance;
        }

        private readonly Dictionary<string, TrackedEntity> _entities = new Dictionary<string, TrackedEntity>();
        private readonly Dictionary<string, GeometryTrack> _geometry = new Dictionary<string, GeometryTrack>();
        private readonly List<GameObject> _hiddenLive = new List<GameObject>();
        private double _baseTime;
        private double _duration;
        private double _currentTime;

        public double CurrentTime => _currentTime;
        public double Duration => _duration;

        public bool Load(string filePath)
        {
            if (!File.Exists(filePath))
            {
                Debug.LogError($"[ScenePlayback] File not found: {filePath}");
                return false;
            }

            var lines = File.ReadLines(filePath)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            if (lines.Count == 0)
            {
                Debug.LogWarning("[ScenePlayback] No frames loaded.");
                return false;
            }

            ReleaseAll();
            _entities.Clear();
            _geometry.Clear();
            double minT = double.MaxValue, maxT = double.MinValue;

            foreach (var line in lines)
            {
                var f = JsonUtility.FromJson<ScenePoseFrame>(line);

                if (f.timestamp < minT) minT = f.timestamp;
                if (f.timestamp > maxT) maxT = f.timestamp;

                if (f.eventType == SceneFrameEventType.GeometrySpawn)
                {
                    var g = JsonUtility.FromJson<SceneGeometryFrame>(line);
                    _geometry[g.path] = new GeometryTrack
                    {
                        kind = g.prefabKey,
                        spawnTime = g.timestamp,
                        position = g.position,
                        rotation = g.rotation,
                        scale = g.scale
                    };
                    continue;
                }
                if (f.eventType == SceneFrameEventType.GeometryDespawn)
                {
                    if (_geometry.TryGetValue(f.path, out var track))
                        track.despawnTime = f.timestamp;
                    continue;
                }

                if (!_entities.TryGetValue(f.path, out var entity))
                {
                    entity = new TrackedEntity();
                    _entities[f.path] = entity;
                }

                switch (f.eventType)
                {
                    case SceneFrameEventType.Spawn:
                        entity.everSpawned = true;
                        entity.prefabKey = f.prefabKey;
                        entity.updates.Add(f);
                        break;
                    case SceneFrameEventType.Despawn:
                        entity.despawnTime = f.timestamp;
                        break;
                    default:
                        entity.updates.Add(f);
                        break;
                }
            }

            var currentPaths = BuildCurrentPathMap();
            var looseCurrent = BuildLooseMap(currentPaths.Keys, currentPaths);
            var looseRecorded = CountLooseKeys(_entities);
            int missing = 0, looseMatched = 0;
            foreach (var kvp in _entities)
            {
                kvp.Value.updates.Sort((a, b) => a.timestamp.CompareTo(b.timestamp));
                if (kvp.Value.everSpawned)
                    continue; // dynamic - instantiated on demand in ApplyAt, not found now

                bool found = currentPaths.TryGetValue(kvp.Key, out var t);
                if (!found && TryLooseMatch(kvp.Key, looseCurrent, looseRecorded, out t))
                {
                    found = true;
                    looseMatched++;
                }

                if (found)
                {
                    kvp.Value.existingTransform = t;
                    var positioner = t.GetComponent<GpsPositioner>();
                    if (positioner != null) positioner.enabled = false;
                }
                else
                {
                    missing++;
                }
            }
            if (missing > 0)
                Debug.LogWarning($"[ScenePlayback] {missing} recorded object(s) present for the whole original " +
                                  "recording were not found in the current scene - they'll be skipped.");
            if (looseMatched > 0)
                Debug.Log($"[ScenePlayback] {looseMatched} object(s) matched by name after the scene hierarchy " +
                          "was reordered since this recording was made.");

            IsPlayingBack = true;
            if (_geometry.Count > 0)
                HideLiveGeometry();

            _baseTime = minT;
            _duration = maxT - minT;
            _currentTime = 0;
            ApplyAt(0);
            return true;
        }

        private Dictionary<string, Transform> BuildCurrentPathMap()
        {
            var map = new Dictionary<string, Transform>();
            var scene = SceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
                CollectRecursive(root.transform, map);
            return map;
        }

        private void CollectRecursive(Transform t, Dictionary<string, Transform> map)
        {
            map[SceneRecorder.GetPath(t)] = t;
            for (int i = 0; i < t.childCount; i++)
                CollectRecursive(t.GetChild(i), map);
        }

        // Fallback for recordings made before the hierarchy was rearranged.
        // Paths carry each object's sibling index ("Marker#5"), so moving or
        // removing one root object shifts the index of everything after it and
        // the exact path stops matching. Stripping the indices and matching on
        // names alone recovers those objects - but only where the name-path is
        // unique on BOTH sides, so it can never bind a track to the wrong
        // object or drive one object from two tracks.
        private static readonly System.Text.RegularExpressions.Regex SiblingIndex =
            new System.Text.RegularExpressions.Regex(@"#\d+(?=/|$)");

        private static string StripIndices(string path) => SiblingIndex.Replace(path, "");

        // Loose path -> transform, or null where two current objects collide.
        private static Dictionary<string, Transform> BuildLooseMap(
            IEnumerable<string> paths, Dictionary<string, Transform> exact)
        {
            var loose = new Dictionary<string, Transform>();
            foreach (var path in paths)
            {
                string key = StripIndices(path);
                loose[key] = loose.ContainsKey(key) ? null : exact[path];
            }
            return loose;
        }

        private static Dictionary<string, int> CountLooseKeys(Dictionary<string, TrackedEntity> entities)
        {
            var counts = new Dictionary<string, int>();
            foreach (var kvp in entities)
            {
                if (kvp.Value.everSpawned) continue;
                string key = StripIndices(kvp.Key);
                counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            return counts;
        }

        private static bool TryLooseMatch(string recordedPath, Dictionary<string, Transform> looseCurrent,
                                          Dictionary<string, int> looseRecorded, out Transform match)
        {
            string key = StripIndices(recordedPath);
            match = null;
            return looseRecorded.TryGetValue(key, out int recordedCount) && recordedCount == 1
                && looseCurrent.TryGetValue(key, out match) && match != null;
        }

        private void HideLiveGeometry()
        {
            HasRecordedGeometry = true;
            foreach (var live in ReplayGeometry.All)
            {
                if (!live.gameObject.activeSelf) continue;
                live.gameObject.SetActive(false);
                _hiddenLive.Add(live.gameObject);
            }
        }

        public void Play() => isPlaying = true;
        public void Pause() => isPlaying = false;

        public void Seek(double timeSeconds)
        {
            _currentTime = Math.Clamp(timeSeconds, 0, _duration);
            ApplyAt(_currentTime);
            normalizedTime = _duration > 0 ? (float)(_currentTime / _duration) : 0f;
        }

        public void SeekNormalized(float t) => Seek(t * _duration);

        // Hands control back to live scripts (e.g. re-enables GpsPositioner)
        // and forgets the currently loaded recording, without needing to load
        // a different file or restart Play mode to get unstuck.
        public void ReleaseControl()
        {
            ReleaseAll();
            _entities.Clear();
            _geometry.Clear();
            isPlaying = false;
            _currentTime = 0;
            _duration = 0;
            normalizedTime = 0;
        }

        private void Update()
        {
            if (!isPlaying || _entities.Count == 0) return;

            _currentTime += Time.deltaTime * playbackSpeed;
            if (_currentTime >= _duration)
            {
                _currentTime = _duration;
                isPlaying = false;
            }
            else if (_currentTime <= 0)
            {
                _currentTime = 0;
                isPlaying = false;
            }

            ApplyAt(_currentTime);
            normalizedTime = _duration > 0 ? (float)(_currentTime / _duration) : 0f;
        }

        private void ApplyAt(double t)
        {
            double absoluteT = _baseTime + t;

            foreach (var entity in _entities.Values)
            {
                Transform target;

                if (!entity.everSpawned)
                {
                    target = entity.existingTransform;
                    if (target == null || entity.updates.Count == 0) continue;
                }
                else
                {
                    double spawnTime = entity.updates.Count > 0 ? entity.updates[0].timestamp : double.MaxValue;
                    bool shouldExist = absoluteT >= spawnTime &&
                                        (!entity.despawnTime.HasValue || absoluteT < entity.despawnTime.Value);

                    if (shouldExist && entity.spawnedInstance == null)
                        entity.spawnedInstance = SpawnFor(entity);
                    else if (!shouldExist && entity.spawnedInstance != null)
                    {
                        Destroy(entity.spawnedInstance);
                        entity.spawnedInstance = null;
                    }

                    if (!shouldExist || entity.spawnedInstance == null || entity.updates.Count == 0) continue;
                    target = entity.spawnedInstance.transform;
                }

                ApplyInterpolatedPose(entity.updates, absoluteT, target);
            }

            foreach (var track in _geometry.Values)
            {
                bool shouldExist = absoluteT >= track.spawnTime &&
                                   (!track.despawnTime.HasValue || absoluteT < track.despawnTime.Value);

                if (shouldExist && track.instance == null)
                {
                    track.instance = BuildGeometry(track);
                }
                else if (!shouldExist && track.instance != null)
                {
                    Destroy(track.instance);
                    track.instance = null;
                }
            }
        }

        // Materials and any wall prefab come from the live scripts, so they're
        // whatever is set up now rather than at recording time. Deliberately not
        // tagged ReplayGeometry - these are the replay, not something to hide.
        private GameObject BuildGeometry(GeometryTrack track)
        {
            GameObject go;
            var spawner = track.kind == ReplayGeometry.Wall ? FindObjectOfType<WallSpawner>() : null;

            if (spawner != null && spawner.Prefab != null)
            {
                go = Instantiate(spawner.Prefab);
            }
            else
            {
                go = GameObject.CreatePrimitive(PrimitiveType.Cube);

                if (track.kind == ReplayGeometry.MazeExit)
                {
                    MazeGenerator.StyleExitPad(go);
                }
                else
                {
                    var maze = track.kind == ReplayGeometry.MazeWall ? FindObjectOfType<MazeGenerator>() : null;
                    Material material = maze != null ? maze.wallMaterial
                                      : spawner != null ? spawner.WallMaterial : null;
                    if (material != null)
                        go.GetComponent<MeshRenderer>().sharedMaterial = material;
                }
            }

            go.name = "(replay) " + track.kind;
            go.transform.SetPositionAndRotation(track.position, track.rotation);
            go.transform.localScale = track.scale;
            return go;
        }

        private void ApplyInterpolatedPose(List<ScenePoseFrame> frames, double absoluteT, Transform target)
        {
            int i = frames.FindLastIndex(f => f.timestamp <= absoluteT);
            if (i < 0) i = 0;
            int j = Math.Min(i + 1, frames.Count - 1);

            var a = frames[i];
            var b = frames[j];

            float lerp = 0f;
            if (b.timestamp > a.timestamp)
                lerp = Mathf.InverseLerp((float)a.timestamp, (float)b.timestamp, (float)absoluteT);

            target.position = Vector3.Lerp(a.position, b.position, lerp);
            target.rotation = Quaternion.Slerp(a.rotation, b.rotation, lerp);
        }

        private GameObject SpawnFor(TrackedEntity entity)
        {
            var entry = prefabs.FirstOrDefault(p => p.key == entity.prefabKey);
            if (entry.prefab == null)
            {
                Debug.LogWarning($"[ScenePlayback] No prefab registered for key '{entity.prefabKey}' - " +
                                  "can't recreate this object during playback.");
                return null;
            }
            var go = Instantiate(entry.prefab);
            go.name = "(replay) " + entry.prefab.name;
            return go;
        }

        private void ReleaseAll()
        {
            IsPlayingBack = false;
            foreach (var entity in _entities.Values)
            {
                if (entity.existingTransform != null)
                {
                    var positioner = entity.existingTransform.GetComponent<GpsPositioner>();
                    if (positioner != null) positioner.enabled = true;
                }
                if (entity.spawnedInstance != null)
                    Destroy(entity.spawnedInstance);
                entity.spawnedInstance = null;
            }

            foreach (var track in _geometry.Values)
            {
                if (track.instance != null)
                    Destroy(track.instance);
                track.instance = null;
            }

            HasRecordedGeometry = false;
            foreach (var live in _hiddenLive)
            {
                if (live != null)
                    live.SetActive(true);
            }
            _hiddenLive.Clear();
        }

        private void OnDestroy() => ReleaseAll();
    }
}
