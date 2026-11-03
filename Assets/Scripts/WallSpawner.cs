using System.Collections.Generic;
using UnityEngine;

// Attach anywhere in the scene. Drops a wall across the path in front of
// Target whenever the mobile web UI's "Spawn Wall" button is pressed, and
// removes every spawned wall on "Clear Walls".
//
// "In front of" means the direction Target is facing, which is driven by the
// IMU heading via GpsPositioner - so the wall lands where you're looking, not
// where you last walked.
public class WallSpawner : MonoBehaviour
{
    [SerializeField] private DataReceiver receiver;

    [Tooltip("Who the wall appears in front of. Left empty, the GpsPositioner " +
             "object is used.")]
    [SerializeField] private Transform target;

    [Tooltip("Optional. Left empty, a plain cube is created at the size below.")]
    [SerializeField] private GameObject prefab;

    [Tooltip("Metres in front of the target.")]
    [SerializeField] private float distance = 3f;

    [Tooltip("World Y of the wall's centre, fixed rather than taken from the " +
             "target - so it doesn't ride up and down with GPS altitude. At 1 " +
             "with the default 2m height, the wall stands on a floor at y = 0.")]
    [SerializeField] private float spawnY = 1f;

    [Tooltip("Width, height and thickness of a generated wall. Ignored when a " +
             "prefab is assigned - that keeps its own scale.")]
    [SerializeField] private Vector3 wallSize = new Vector3(3f, 2f, 0.2f);

    [Tooltip("Left empty, generated walls keep the default cube material.")]
    [SerializeField] private Material wallMaterial;

    public GameObject Prefab => prefab;
    public Material WallMaterial => wallMaterial;

    private readonly List<GameObject> _walls = new List<GameObject>();

    // Keeps the web page's Spawn Wall button working in a scene that was never
    // given (or never saved with) a WallSpawner. Added at runtime, and last in
    // the root list, so older recordings' sibling-indexed paths still match.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureInScene()
    {
        if (FindObjectOfType<DataReceiver>() != null && FindObjectOfType<WallSpawner>() == null)
            new GameObject("WallSpawner").AddComponent<WallSpawner>();
    }

    private void Awake()
    {
        if (receiver == null)
            receiver = FindObjectOfType<DataReceiver>();

        if (target == null)
        {
            var positioner = FindObjectOfType<GpsPositioner>();
            if (positioner != null)
                target = positioner.transform;
        }
    }

    private void OnEnable()
    {
        if (receiver != null)
        {
            receiver.OnSpawnWallRequested += HandleSpawn;
            receiver.OnClearWallsRequested += HandleClear;
        }
    }

    private void OnDisable()
    {
        if (receiver != null)
        {
            receiver.OnSpawnWallRequested -= HandleSpawn;
            receiver.OnClearWallsRequested -= HandleClear;
        }
    }

    private void HandleSpawn()
    {
        if (target == null)
        {
            Debug.LogWarning("WallSpawner: no Target set and no GpsPositioner in the scene.", this);
            return;
        }

        // Flattened so the wall is always upright and at the target's own
        // height, whatever the target's pitch happens to be.
        Vector3 forward = target.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.forward;
        forward.Normalize();

        Vector3 position = target.position + forward * distance;
        position.y = spawnY;
        // Facing back at the target, so the wall spans across the path rather
        // than running away from it edge-on.
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);

        GameObject wall;
        if (prefab != null)
        {
            wall = Instantiate(prefab, position, rotation);
        }
        else
        {
            wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "SpawnedWall";
            wall.transform.localScale = wallSize;
            wall.transform.SetPositionAndRotation(position, rotation);

            if (wallMaterial != null)
                wall.GetComponent<MeshRenderer>().sharedMaterial = wallMaterial;
        }

        wall.AddComponent<ReplaySystem.ReplayGeometry>().kind = ReplaySystem.ReplayGeometry.Wall;
        _walls.Add(wall);
    }

    private void HandleClear()
    {
        foreach (var wall in _walls)
        {
            if (wall != null)
                Destroy(wall);
        }
        _walls.Clear();
    }
}
