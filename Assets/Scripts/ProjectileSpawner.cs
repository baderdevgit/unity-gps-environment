using UnityEngine;
using UnityEngine.InputSystem;

// Press F to throw a prefab at the player from a random direction, 10 units out.
//
// Attach this to any one object in the scene (an empty is fine). It adds
// StraightProjectile to each spawned instance, so the prefab itself needs
// nothing but a Collider.
public class ProjectileSpawner : MonoBehaviour
{
    [Tooltip("Prefab to throw. Needs a Collider; a Rigidbody is added if absent.")]
    [SerializeField] private GameObject projectilePrefab;

    [Tooltip("Who to throw at. Left empty, the GpsPositioner object is used.")]
    [SerializeField] private Transform player;

    [Tooltip("How far from the player it appears.")]
    [SerializeField] private float spawnDistance = 10f;

    [Tooltip("Spawn height above the player. At 0 the flight path is level, so " +
             "a miss flies on forever - raise this and a miss descends past the " +
             "player and cleans itself up at y = 0.")]
    [SerializeField] private float spawnHeightOffset = 0f;

    [Tooltip("Flight speed in units per second.")]
    [SerializeField] private float speed = 8f;

    [Tooltip("Optional particle effect played where the projectile dies. Left " +
             "empty, a small built-in burst is generated at runtime instead.")]
    [SerializeField] private GameObject hitEffectPrefab;

    private void Awake()
    {
        if (player == null)
        {
            var positioner = FindObjectOfType<GpsPositioner>();
            if (positioner != null)
                player = positioner.transform;
        }
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard.fKey.wasPressedThisFrame)
            Spawn();
    }

    private void Spawn()
    {
        if (projectilePrefab == null)
        {
            Debug.LogWarning($"{name}: no projectile prefab assigned.", this);
            return;
        }

        if (player == null)
        {
            Debug.LogWarning($"{name}: no player set and no GpsPositioner in the scene.", this);
            return;
        }

        // Random bearing around the player, level ring - the vertical part of
        // the trajectory comes from spawnHeightOffset, not from the angle.
        float angle = Random.Range(0f, Mathf.PI * 2f);
        Vector3 offset = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * spawnDistance;
        Vector3 spawnPosition = player.position + offset + Vector3.up * spawnHeightOffset;

        GameObject instance = Instantiate(projectilePrefab, spawnPosition, Quaternion.identity);

        if (instance.GetComponent<Rigidbody>() == null)
            instance.AddComponent<Rigidbody>();

        var projectile = instance.GetComponent<StraightProjectile>();
        if (projectile == null)
            projectile = instance.AddComponent<StraightProjectile>();

        // Aimed at where the player is right now; the direction is frozen from
        // here on, so moving out of the way is what makes it miss.
        projectile.Launch(player.position, player, speed, hitEffectPrefab);
    }
}
