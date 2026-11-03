using System.Collections.Generic;
using UnityEngine;

namespace ReplaySystem
{
    /// <summary>
    /// Marks a static object built at runtime (a maze wall, a spawned wall) so
    /// SceneRecorder records it once - where it appeared, how big, and when it
    /// went - rather than as a position track repeated every tick. ScenePlayback
    /// rebuilds it from that, so unlike ReplayPrefabSource it needs no prefab.
    /// </summary>
    public class ReplayGeometry : MonoBehaviour
    {
        public const string MazeWall = "maze-wall";
        public const string MazeExit = "maze-exit";
        public const string Wall = "wall";

        public string kind;

        // Awake/OnDestroy rather than OnEnable/OnDisable, so anything ScenePlayback
        // hides during a replay stays listed and can be shown again afterwards.
        public static readonly List<ReplayGeometry> All = new List<ReplayGeometry>();

        private void Awake() => All.Add(this);
        private void OnDestroy() => All.Remove(this);
    }
}
