using UnityEngine;

public class Grid3D : MonoBehaviour
{
    [SerializeField] private DataReceiver receiver;

    public int columns = 5;
    public int rows = 5;
    public float cellSize = 0.5f;
    public float lineWidth = 0.02f;
    public Material lineMaterial;

    [Tooltip("Whether the grid lines are drawn. Toggled live from the replay controls.")]
    [SerializeField] private bool visible = true;

    [Tooltip("Extra rotation about Y, applied on top of whatever set this " +
             "object's rotation - a reset when live, or the recording " +
             "during playback. Lets the grid be turned while reviewing footage " +
             "without fighting playback for control of the transform.")]
    public float rotationOffsetDegrees;

    // Applied in LateUpdate so it lands after ScenePlayback (which rewrites
    // rotation every frame from the recording) and after GpsPositioner's reset.
    // _appliedRotation is remembered so the offset composes with the source's
    // rotation instead of compounding on itself each frame - when nothing else
    // is writing, the rotation we left behind is recognised and reused as the
    // base rather than treated as new input.
    private Quaternion _sourceRotation;
    private Quaternion _appliedRotation;
    private bool _hasApplied;

    // Switches the lines rather than this object, so the grid's rotation keeps
    // updating and being recorded while it's hidden.
    public bool Visible
    {
        get => visible;
        set
        {
            visible = value;
            foreach (var lr in GetComponentsInChildren<LineRenderer>())
                lr.enabled = visible;
        }
    }

    // Drops the manual angle and takes the transform's current rotation as the
    // new base, even if it happens to match what was last applied.
    public void ClearRotationOffset()
    {
        rotationOffsetDegrees = 0f;
        _hasApplied = false;
    }

    private void LateUpdate()
    {
        if (!_hasApplied || transform.rotation != _appliedRotation)
            _sourceRotation = transform.rotation;

        _appliedRotation = Quaternion.Euler(0f, rotationOffsetDegrees, 0f) * _sourceRotation;
        transform.rotation = _appliedRotation;
        _hasApplied = true;
    }

    void Awake()
    {
        if (receiver == null)
            receiver = FindObjectOfType<DataReceiver>();
    }

    void OnEnable()
    {
        if (receiver != null)
            receiver.OnGridSizeChanged += HandleGridSizeChanged;
    }

    void OnDisable()
    {
        if (receiver != null)
            receiver.OnGridSizeChanged -= HandleGridSizeChanged;
    }

    void Start()
    {
        Generate();
    }

    private void HandleGridSizeChanged(int cells) => SetCellCount(cells);

    // Rebuilds the grid at a new cell count - from the mobile UI's slider
    // live, or from ReplayEditorWindow/ReplayUI while reviewing a recording
    // (grid size is never part of what's recorded/played back - see
    // SceneRecorder's ShouldSkip - so this is safe to call at any time,
    // including mid-scrub, independent of replay). LineRenderer point counts
    // aren't resizable in place, so this just clears the old lines and
    // redraws from scratch.
    public void SetCellCount(int cells)
    {
        columns = rows = Mathf.Max(1, cells);
        Generate();
    }

    // Unlike cell count, width doesn't need the grid rebuilding - LineRenderer
    // widths are settable in place, so this just retunes the existing lines.
    public void SetLineWidth(float width)
    {
        lineWidth = Mathf.Max(0.001f, width);
        foreach (var lr in GetComponentsInChildren<LineRenderer>())
            lr.startWidth = lr.endWidth = lineWidth;
    }

    private void Generate()
    {
        ClearLines();

        float width = columns * cellSize;
        float height = rows * cellSize;
        // Local space, centered on this object - the parent transform's
        // position/rotation is applied automatically every frame (see
        // DrawLine's useWorldSpace = false), so the grid follows this
        // object's rotation live with no need to redraw the lines.
        Vector3 origin = new Vector3(-width / 2f, 0, -height / 2f);

        for (int x = 0; x <= columns; x++)
        {
            Vector3 start = origin + new Vector3(x * cellSize, 0, 0);
            Vector3 end = start + new Vector3(0, 0, height);
            DrawLine(start, end);
        }

        for (int z = 0; z <= rows; z++)
        {
            Vector3 start = origin + new Vector3(0, 0, z * cellSize);
            Vector3 end = start + new Vector3(width, 0, 0);
            DrawLine(start, end);
        }
    }

    private void ClearLines()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);
    }

    void DrawLine(Vector3 start, Vector3 end)
    {
        GameObject lineObj = new GameObject("GridLine");
        lineObj.transform.SetParent(transform, false); // false = reset local transform to identity
        LineRenderer lr = lineObj.AddComponent<LineRenderer>();
        lr.enabled = visible; // lines rebuilt while hidden stay hidden
        lr.material = lineMaterial;
        lr.startColor = lr.endColor = Color.black;
        lr.startWidth = lr.endWidth = lineWidth;
        lr.positionCount = 2;
        lr.useWorldSpace = false;
        lr.SetPosition(0, start);
        lr.SetPosition(1, end);
    }
}