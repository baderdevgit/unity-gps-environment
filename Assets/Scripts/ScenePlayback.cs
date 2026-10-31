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

        private class TrackedEntity
        {
            public string prefabKey;
            public bool everSpawned; // has an explicit Spawn event - i.e. wasn't there from the start
            public double? despawnTime;
            public List<ScenePoseFrame> updates = new List<ScenePoseFrame>();
            public Transform existingTransform; // set if found already in the scene (pre-existing object)
            public GameObject spawnedInstance;  // set once instantiated for a dynamic object
        }

        private readonly Dictionary<string, TrackedEntity> _entities = new Dictionary<string, TrackedEntity>();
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

            var frames = File.ReadLines(filePath)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l => JsonUtility.FromJson<ScenePoseFrame>(l))
                .ToList();

            if (frames.Count == 0)
            {
                Debug.LogWarning("[ScenePlayback] No frames loaded.");
                return false;
            }

            ReleaseAll();
            _entities.Clear();
            double minT = double.MaxValue, maxT = double.MinValue;

            foreach (var f in frames)
            {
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

                if (f.timestamp < minT) minT = f.timestamp;
                if (f.timestamp > maxT) maxT = f.timestamp;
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
        }

        private void OnDestroy() => ReleaseAll();
    }
}
