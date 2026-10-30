using UnityEngine;

// Keeps LineRenderers a constant thickness on screen instead of in the world.
//
// LineRenderer width is in world units, so lines shrink with distance and
// eventually fall below a pixel, where they shimmer and break up. This rescales
// each line's width every frame from its distance to the camera, so a line 50m
// away is drawn just as thick as one underfoot.
//
// Start and end widths are computed separately from their own endpoints, so a
// long line running away from the camera stays even along its length rather
// than being sized by its midpoint.
//
// Attach to the object whose child LineRenderers should be kept constant -
// e.g. the Grid3D object, or whatever holds ColliderOutline.
public class ConstantScreenWidthLines : MonoBehaviour
{
    [Tooltip("How thick the lines should appear on screen, in pixels, " +
             "regardless of how far away they are.")]
    [SerializeField] private float targetPixels = 3f;

    [Tooltip("Camera to measure against. Defaults to Camera.main - set this if " +
             "you record through the fly camera instead.")]
    [SerializeField] private Camera targetCamera;

    [Tooltip("Floor and ceiling on the resulting world-space width, so lines " +
             "never vanish up close or become slabs at extreme distance.")]
    [SerializeField] private float minWidth = 0.002f;
    [SerializeField] private float maxWidth = 1f;

    private LineRenderer[] _lines = new LineRenderer[0];
    private int _knownChildCount = -1;

    // Grid3D rebuilds its lines on a cell-count change and ColliderOutline on
    // Rebuild(), so the cached list is refreshed whenever the child count moves
    // rather than re-fetching every frame.
    public void Refresh()
    {
        _lines = GetComponentsInChildren<LineRenderer>(includeInactive: true);
        _knownChildCount = transform.childCount;
    }

    private void OnEnable() => Refresh();

    private void LateUpdate()
    {
        if (transform.childCount != _knownChildCount)
            Refresh();

        var cam = targetCamera != null ? targetCamera : Camera.main;
        if (cam == null || _lines.Length == 0)
            return;

        Vector3 eye = cam.transform.position;

        foreach (var line in _lines)
        {
            if (line == null || line.positionCount == 0)
                continue;

            Vector3 first = line.GetPosition(0);
            Vector3 last = line.GetPosition(line.positionCount - 1);
            if (!line.useWorldSpace)
            {
                first = line.transform.TransformPoint(first);
                last = line.transform.TransformPoint(last);
            }

            line.startWidth = WidthAt(cam, Vector3.Distance(eye, first));
            line.endWidth = WidthAt(cam, Vector3.Distance(eye, last));
        }
    }

    // World size that covers targetPixels on screen at the given distance.
    private float WidthAt(Camera cam, float distance)
    {
        float worldPerPixel;
        if (cam.orthographic)
            worldPerPixel = cam.orthographicSize * 2f / Mathf.Max(1, cam.pixelHeight);
        else
            worldPerPixel = 2f * distance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)
                            / Mathf.Max(1, cam.pixelHeight);

        return Mathf.Clamp(targetPixels * worldPerPixel, minWidth, maxWidth);
    }
}
