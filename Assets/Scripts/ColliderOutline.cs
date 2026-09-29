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
    [SerializeField] private float lineWidth = 0.02f;

    [Tooltip("Left empty, an unlit material is created automatically.")]
    [SerializeField] private Material lineMaterial;

    [Tooltip("Segments per circle on spheres and capsules. Higher is smoother.")]
    [SerializeField] private int circleSegments = 24;

    private const string ChildName = "ColliderOutline";
    private readonly List<GameObject> _lines = new List<GameObject>();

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

        var colliders = scanWholeScene
            ? FindObjectsOfType<Collider>()
            : (includeChildren ? GetComponentsInChildren<Collider>() : GetComponents<Collider>());

        foreach (var collider in colliders)
            Outline(collider);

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
        lr.material = lineMaterial;
        lr.startColor = lr.endColor = lineColor;
        lr.startWidth = lr.endWidth = lineWidth;
        lr.useWorldSpace = false;   // local space, so it follows the collider
        lr.loop = loop;
        lr.positionCount = points.Length;
        lr.SetPositions(points);

        _lines.Add(obj);
    }
}
