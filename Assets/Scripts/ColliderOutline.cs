using System.Collections.Generic;
using UnityEngine;

// Draws collider wireframes with LineRenderers so they show up in the Game
// view and in builds - Unity's own green collider outlines are gizmos, which
// only ever render in the editor and never appear in recorded footage.
//
// Attach to a single object to outline its collider(s), or tick scanWholeScene
// to outline everything. Lines are built in each collider's LOCAL space and
// parented to it, so they track the object as it moves, rotates and scales
// without needing to be rebuilt - the same trick Grid3D uses.
public class ColliderOutline : MonoBehaviour
{
    [Tooltip("Outline every collider in the scene rather than just this object's.")]
    [SerializeField] private bool scanWholeScene = false;

    [Tooltip("Also outline colliders on this object's children.")]
    [SerializeField] private bool includeChildren = true;

    [Tooltip("Whether the outlines are currently drawn. Toggled live from the " +
             "replay controls; the lines stay built either way so flipping it " +
             "back is instant.")]
    [SerializeField] private bool visible = true;

    [SerializeField] private Color lineColor = Color.green;

    [Tooltip("Colour an outline turns while that collider is overlapping another.")]
    [SerializeField] private Color collisionColor = Color.red;

    [Tooltip("Seconds between overlap checks. 0 checks every frame; a small " +
             "value is plenty and costs one physics query per collider per check.")]
    [SerializeField] private float collisionCheckInterval = 0.05f;

    [Tooltip("Minimum time an outline stays red once hit. Without this a hit " +
             "from something that destroys itself on impact would flash for a " +
             "single frame, or be missed entirely between polls.")]
    [SerializeField] private float collisionHoldSeconds = 0.15f;

    [SerializeField] private float lineWidth = 0.02f;

    [Tooltip("Left empty, an unlit material is created automatically.")]
    [SerializeField] private Material lineMaterial;

    [Tooltip("Segments per circle on spheres and capsules. Higher is smoother.")]
    [SerializeField] private int circleSegments = 24;

    private const string ChildName = "ColliderOutline";
    private readonly List<GameObject> _lines = new List<GameObject>();

    // Lines grouped by the collider they belong to, so one collider's outline
    // can be recoloured without touching the others.
    private readonly Dictionary<Collider, List<LineRenderer>> _byCollider =
        new Dictionary<Collider, List<LineRenderer>>();
    private readonly HashSet<Collider> _colliding = new HashSet<Collider>();

    // Hits reported by a script (see ReportHit) keep a collider red until this
    // time, independently of whether a poll still finds the overlap.
    private readonly Dictionary<Collider, float> _holdUntil = new Dictionary<Collider, float>();
    private Collider _currentTarget;

    // Every live outline, so a collision can be reported without the reporting
    // script having to work out which object happens to hold this component -
    // with scanWholeScene on, that isn't the object that was hit.
    private static readonly List<ColliderOutline> _instances = new List<ColliderOutline>();

    // Two materials swapped per collider, rather than per-line vertex colours:
    // whether vertex colours show up at all depends on the shader, and an
    // assigned lineMaterial could silently ignore them.
    private Material _baseMaterial;
    private Material _collisionMaterial;

    // Reused so the per-frame overlap checks don't allocate.
    private readonly Collider[] _overlapBuffer = new Collider[16];
    private float _nextCollisionCheck;

    public bool Visible
    {
        get => visible;
        set
        {
            visible = value;
            ApplyVisibility();
        }
    }

    private void Start() => Rebuild();

    private void OnEnable() => _instances.Add(this);

    private void OnDisable() => _instances.Remove(this);

    // Report a hit the moment it happens, from OnCollisionEnter/OnTriggerEnter.
    // Polling alone can't catch a projectile that destroys itself on contact:
    // the overlap is gone before the next check, and physics pushes the pair
    // apart so even the frame of impact may show no interpenetration.
    public static void ReportHit(Collider hitCollider)
    {
        foreach (var outline in _instances)
            outline.FlagHit(hitCollider);
    }

    /// <summary>True while any outlined collider is touching something.</summary>
    public static bool AnyColliding
    {
        get
        {
            foreach (var outline in _instances)
            {
                if (outline._colliding.Count > 0)
                    return true;
            }
            return false;
        }
    }

    private void FlagHit(Collider hitCollider)
    {
        if (hitCollider == null || !_byCollider.TryGetValue(hitCollider, out var group))
            return;

        _holdUntil[hitCollider] = Time.time + Mathf.Max(0f, collisionHoldSeconds);

        // Coloured here and now rather than waiting for the next poll, so the
        // red is on screen for the frame the impact actually happened on.
        if (_colliding.Add(hitCollider))
            Recolor(group, true);
    }

    private void ApplyVisibility()
    {
        foreach (var line in _lines)
        {
            if (line != null)
                line.SetActive(visible);
        }
    }

    // Call after changing a collider's size/shape at runtime, or after
    // spawning objects when scanWholeScene is on.
    public void Rebuild()
    {
        Clear();

        if (lineMaterial == null)
        {
            // Unlit so the outlines read clearly regardless of scene lighting.
            var shader = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
            lineMaterial = new Material(shader) { color = lineColor };
        }

        _baseMaterial = new Material(lineMaterial) { color = lineColor };
        _collisionMaterial = new Material(lineMaterial) { color = collisionColor };

        var colliders = scanWholeScene
            ? FindObjectsOfType<Collider>()
            : (includeChildren ? GetComponentsInChildren<Collider>() : GetComponents<Collider>());

        foreach (var collider in colliders)
        {
            if (collider == null) continue;
            _currentTarget = collider;
            _byCollider[collider] = new List<LineRenderer>();
            Outline(collider);
        }
        _currentTarget = null;

        ApplyVisibility();
    }

    public void Clear()
    {
        foreach (var line in _lines)
        {
            if (line == null) continue;
            if (Application.isPlaying) Destroy(line);
            else DestroyImmediate(line);
        }
        _lines.Clear();
        _byCollider.Clear();
        _colliding.Clear();
        _holdUntil.Clear();
    }

    private void Outline(Collider collider)
    {
        switch (collider)
        {
            case BoxCollider box:
                OutlineBox(collider.transform, box.center, box.size);
                break;
            case SphereCollider sphere:
                OutlineSphere(collider.transform, sphere.center, sphere.radius);
                break;
            case CapsuleCollider capsule:
                OutlineCapsule(collider.transform, capsule);
                break;
            default:
                // MeshCollider and anything else: its local bounding box is a
                // reasonable stand-in, and far cheaper than a full mesh wireframe.
                var bounds = collider.bounds;
                var t = collider.transform;
                OutlineBox(t, t.InverseTransformPoint(bounds.center),
                           t.InverseTransformVector(bounds.size));
                break;
        }
    }

    private void OutlineBox(Transform parent, Vector3 center, Vector3 size)
    {
        Vector3 h = size * 0.5f;
        var c = new Vector3[8];
        for (int i = 0; i < 8; i++)
        {
            c[i] = center + new Vector3(
                (i & 1) == 0 ? -h.x : h.x,
                (i & 2) == 0 ? -h.y : h.y,
                (i & 4) == 0 ? -h.z : h.z);
        }
        // Each edge joins corners differing in exactly one axis bit.
        for (int a = 0; a < 8; a++)
        {
            for (int b = a + 1; b < 8; b++)
            {
                int diff = a ^ b;
                if (diff == 1 || diff == 2 || diff == 4)
                    DrawLine(parent, new[] { c[a], c[b] });
            }
        }
    }

    private void OutlineSphere(Transform parent, Vector3 center, float radius)
    {
        DrawLine(parent, Circle(center, radius, Vector3.right, Vector3.forward), loop: true);
        DrawLine(parent, Circle(center, radius, Vector3.right, Vector3.up), loop: true);
        DrawLine(parent, Circle(center, radius, Vector3.forward, Vector3.up), loop: true);
    }

    private void OutlineCapsule(Transform parent, CapsuleCollider capsule)
    {
        // direction: 0 = X, 1 = Y, 2 = Z
        Vector3 axis = capsule.direction == 0 ? Vector3.right
                     : capsule.direction == 1 ? Vector3.up
                     : Vector3.forward;
        Vector3 side1 = capsule.direction == 1 ? Vector3.right : Vector3.up;
        Vector3 side2 = capsule.direction == 2 ? Vector3.right : Vector3.forward;

        float capOffset = Mathf.Max(0f, capsule.height * 0.5f - capsule.radius);
        Vector3 top = capsule.center + axis * capOffset;
        Vector3 bottom = capsule.center - axis * capOffset;

        DrawLine(parent, Circle(top, capsule.radius, side1, side2), loop: true);
        DrawLine(parent, Circle(bottom, capsule.radius, side1, side2), loop: true);
        // Half-circles would need arc trimming; full rings through the caps
        // read fine and keep this simple.
        DrawLine(parent, Circle(capsule.center, capsule.radius, axis, side1), loop: true);
        DrawLine(parent, Circle(capsule.center, capsule.radius, axis, side2), loop: true);

        foreach (var offset in new[] { side1, -side1, side2, -side2 })
            DrawLine(parent, new[] { top + offset * capsule.radius, bottom + offset * capsule.radius });
    }

    private Vector3[] Circle(Vector3 center, float radius, Vector3 axisA, Vector3 axisB)
    {
        int segments = Mathf.Max(6, circleSegments);
        var points = new Vector3[segments];
        for (int i = 0; i < segments; i++)
        {
            float angle = i / (float)segments * Mathf.PI * 2f;
            points[i] = center + (axisA * Mathf.Cos(angle) + axisB * Mathf.Sin(angle)) * radius;
        }
        return points;
    }

    private void DrawLine(Transform parent, Vector3[] points, bool loop = false)
    {
        var obj = new GameObject(ChildName);
        obj.transform.SetParent(parent, false);

        var lr = obj.AddComponent<LineRenderer>();
        lr.sharedMaterial = _baseMaterial;
        lr.startColor = lr.endColor = lineColor;
        lr.startWidth = lr.endWidth = lineWidth;
        lr.useWorldSpace = false;   // local space, so it follows the collider
        lr.loop = loop;
        lr.positionCount = points.Length;
        lr.SetPositions(points);

        _lines.Add(obj);
        if (_currentTarget != null && _byCollider.TryGetValue(_currentTarget, out var group))
            group.Add(lr);
    }

    // Keeps running with the outlines hidden: what's colliding now matters beyond
    // the drawing, since RelayCollisionSender switches real hardware from it.
    private void Update()
    {
        if (_byCollider.Count == 0)
            return;

        if (Time.time < _nextCollisionCheck)
            return;
        _nextCollisionCheck = Time.time + Mathf.Max(0f, collisionCheckInterval);

        foreach (var pair in _byCollider)
        {
            var collider = pair.Key;
            if (collider == null) continue;

            // A reported hit holds the colour for its full duration even once
            // the overlap is gone - otherwise the object that caused it, having
            // destroyed itself on impact, would clear the red on the next poll.
            bool held = _holdUntil.TryGetValue(collider, out float until) && Time.time < until;
            bool hit = held || (collider.enabled
                                && collider.gameObject.activeInHierarchy
                                && IsOverlapping(collider));

            bool wasHit = _colliding.Contains(collider);
            if (hit == wasHit)
                continue;

            if (hit) _colliding.Add(collider);
            else _colliding.Remove(collider);

            Recolor(pair.Value, hit);
        }
    }

    private void Recolor(List<LineRenderer> group, bool hit)
    {
        var material = hit ? _collisionMaterial : _baseMaterial;
        var color = hit ? collisionColor : lineColor;
        foreach (var lr in group)
        {
            if (lr == null) continue;
            lr.sharedMaterial = material;
            lr.startColor = lr.endColor = color;
        }
    }

    // Asking physics directly rather than relying on OnCollisionEnter, which
    // would need a Rigidbody and a script on every outlined object - this works
    // for static geometry and triggers too.
    private bool IsOverlapping(Collider collider)
    {
        var t = collider.transform;
        Vector3 scale = t.lossyScale;
        int count;

        switch (collider)
        {
            case BoxCollider box:
                Vector3 half = Vector3.Scale(box.size * 0.5f, scale);
                count = Physics.OverlapBoxNonAlloc(t.TransformPoint(box.center), half, _overlapBuffer, t.rotation);
                break;
            case SphereCollider sphere:
                float r = sphere.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                count = Physics.OverlapSphereNonAlloc(t.TransformPoint(sphere.center), r, _overlapBuffer);
                break;
            case CapsuleCollider capsule:
                GetCapsuleEnds(capsule, out Vector3 p0, out Vector3 p1, out float radius);
                count = Physics.OverlapCapsuleNonAlloc(p0, p1, radius, _overlapBuffer);
                break;
            default:
                var bounds = collider.bounds;
                count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents, _overlapBuffer, Quaternion.identity);
                break;
        }

        for (int i = 0; i < count; i++)
        {
            var other = _overlapBuffer[i];
            if (other == null || other == collider)
                continue;
            // Colliders making up the same physical object aren't a collision.
            if (other.transform == collider.transform)
                continue;
            if (other.attachedRigidbody != null && other.attachedRigidbody == collider.attachedRigidbody)
                continue;
            return true;
        }
        return false;
    }

    private void GetCapsuleEnds(CapsuleCollider capsule, out Vector3 p0, out Vector3 p1, out float radius)
    {
        var t = capsule.transform;
        Vector3 scale = t.lossyScale;
        Vector3 axis = capsule.direction == 0 ? Vector3.right
                     : capsule.direction == 1 ? Vector3.up
                     : Vector3.forward;

        // Radius scales with the two axes across the capsule, height along it.
        float radiusScale = capsule.direction == 0 ? Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))
                          : capsule.direction == 1 ? Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z))
                          : Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
        float heightScale = capsule.direction == 0 ? Mathf.Abs(scale.x)
                          : capsule.direction == 1 ? Mathf.Abs(scale.y)
                          : Mathf.Abs(scale.z);

        radius = capsule.radius * radiusScale;
        float offset = Mathf.Max(0f, capsule.height * 0.5f * heightScale - radius);
        Vector3 center = t.TransformPoint(capsule.center);
        Vector3 worldAxis = t.TransformDirection(axis).normalized;
        p0 = center + worldAxis * offset;
        p1 = center - worldAxis * offset;
    }
}
