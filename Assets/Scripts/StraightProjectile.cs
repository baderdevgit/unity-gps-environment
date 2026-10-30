using UnityEngine;

// Flies in a fixed straight line and dies on contact with the player or on
// dropping below y = 0. Added automatically by ProjectileSpawner - you don't
// need to put this on the prefab yourself.
//
// The direction is captured once, at Launch, and re-asserted every physics
// step, so the flight path is a true straight line: the projectile aims at
// where the player was when it spawned and keeps going regardless of where the
// player moves afterwards (and regardless of anything it glances off).
[RequireComponent(typeof(Rigidbody))]
public class StraightProjectile : MonoBehaviour
{
    private Rigidbody _rb;
    private Transform _player;
    private Vector3 _direction;
    private float _speed;
    private bool _launched;
    private bool _dead;
    private GameObject _hitEffect;

    // Shared by every generated burst so one material is created, not one per
    // impact. URP first, since that's this project's pipeline.
    private static Material _burstMaterial;

    // A real (non-kinematic) Rigidbody with gravity off: kinematic bodies don't
    // raise OnCollisionEnter against static colliders, and collision is what was
    // asked for here. Continuous dynamic sweeping stops it tunnelling through a
    // thin mesh at speed.
    public void Launch(Vector3 aimPoint, Transform player, float speed, GameObject hitEffect = null)
    {
        _hitEffect = hitEffect;
        _rb = GetComponent<Rigidbody>();
        _rb.useGravity = false;
        _rb.isKinematic = false;
        _rb.interpolation = RigidbodyInterpolation.Interpolate;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        _player = player;
        _speed = speed;

        Vector3 toAim = aimPoint - transform.position;
        _direction = toAim.sqrMagnitude > 0.0001f ? toAim.normalized : transform.forward;
        _rb.linearVelocity = _direction * _speed;
        _launched = true;

        if (GetComponent<Collider>() == null)
            Debug.LogWarning($"{name}: no Collider on the projectile - it will never register a hit.", this);
    }

    private void FixedUpdate()
    {
        if (!_launched || _dead)
            return;

        // Re-asserted rather than set once, so a graze off scenery can't bend
        // the path - the angle stays exactly what it was at spawn.
        _rb.linearVelocity = _direction * _speed;

        if (transform.position.y < 0f)
            Die();
    }

    private void OnCollisionEnter(Collision collision) => CheckHit(collision.collider);

    // Also handled as a trigger, in case the player's collider is marked
    // Is Trigger - same outcome either way.
    private void OnTriggerEnter(Collider other) => CheckHit(other);

    private void CheckHit(Collider other)
    {
        if (_dead || _player == null || other == null)
            return;

        // IsChildOf covers a MeshCollider sitting on a child mesh of the player
        // rather than on the player root itself.
        if (other.transform != _player && !other.transform.IsChildOf(_player))
            return;

        // Told, not polled: this object is gone before ColliderOutline's next
        // overlap check, so it would otherwise miss the hit entirely.
        ColliderOutline.ReportHit(other);
        Die();
    }

    // Both death paths - hitting the player and dropping through y = 0 - come
    // through here, so the effect can't be missed or fired twice.
    private void Die()
    {
        if (_dead)
            return;
        _dead = true;

        PlayHitEffect(transform.position);
        Destroy(gameObject);
    }

    private void PlayHitEffect(Vector3 position)
    {
        // Unparented: this object is about to be destroyed, and a child effect
        // would go with it before a single particle was drawn.
        if (_hitEffect != null)
        {
            GameObject instance = Instantiate(_hitEffect, position, Quaternion.identity);
            Destroy(instance, EffectDuration(instance));
            return;
        }

        SpawnDefaultBurst(position);
    }

    // How long a supplied effect needs before it can be cleaned up. Falls back
    // to 2s for a prefab with no ParticleSystem on it.
    private static float EffectDuration(GameObject instance)
    {
        var ps = instance.GetComponent<ParticleSystem>();
        if (ps == null)
            return 2f;

        var main = ps.main;
        return main.duration + main.startLifetime.constantMax;
    }

    // A small outward puff, built in code so the feature works with nothing
    // assigned. Assign a prefab on ProjectileSpawner to replace it wholesale.
    private static void SpawnDefaultBurst(Vector3 position)
    {
        var obj = new GameObject("ProjectileHitBurst");
        obj.transform.position = position;

        var ps = obj.AddComponent<ParticleSystem>();
        ps.Stop();      // configure first, then play - AddComponent starts it

        var main = ps.main;
        main.duration = 0.3f;
        main.loop = false;
        main.playOnAwake = false;
        main.startLifetime = 0.35f;
        main.startSpeed = 4f;
        main.startSize = 0.1f;
        main.gravityModifier = 0.5f;
        main.maxParticles = 32;
        main.startColor = new Color(1f, 0.55f, 0.15f);
        // Tidies itself up once the last particle has gone, so no coroutine
        // or timed Destroy is needed here.
        main.stopAction = ParticleSystemStopAction.Destroy;

        var emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 24) });

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.08f;

        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(
            1f, AnimationCurve.EaseInOut(0f, 1f, 1f, 0f));

        obj.GetComponent<ParticleSystemRenderer>().material = BurstMaterial();
        ps.Play();
    }

    private static Material BurstMaterial()
    {
        if (_burstMaterial != null)
            return _burstMaterial;

        var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                     ?? Shader.Find("Sprites/Default")
                     ?? Shader.Find("Unlit/Color");
        _burstMaterial = new Material(shader);
        return _burstMaterial;
    }
}
