using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Window > Maze Generator. Works in edit mode and while playing, so a maze
// can be dropped in around a replay that's already loaded.
public class MazeEditorWindow : EditorWindow
{
    private MazeGenerator _maze;

    [MenuItem("Window/Maze Generator")]
    public static void ShowWindow()
    {
        GetWindow<MazeEditorWindow>("Maze Generator");
    }

    // Keeps the seed and section count current while the web page and the
    // player are changing them, without needing the mouse over this window.
    private void OnInspectorUpdate() => Repaint();

    private void OnGUI()
    {
        if (_maze == null)
            _maze = FindObjectOfType<MazeGenerator>();

        if (_maze == null)
        {
            EditorGUILayout.HelpBox("No MazeGenerator in the scene.", MessageType.Info);
            if (GUILayout.Button("Create Maze Object"))
                CreateMazeObject();
            return;
        }

        _maze = (MazeGenerator)EditorGUILayout.ObjectField("Target", _maze, typeof(MazeGenerator), true);
        if (_maze == null)
            return;

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Layout", EditorStyles.boldLabel);

        EditorGUI.BeginChangeCheck();

        _maze.width = EditorGUILayout.IntSlider("Width (cells)", _maze.width, 1, 60);
        _maze.height = EditorGUILayout.IntSlider("Height (cells)", _maze.height, 1, 60);
        _maze.cellSize = EditorGUILayout.Slider("Cell Size", _maze.cellSize, 0.5f, 10f);
        _maze.wallHeight = EditorGUILayout.Slider("Wall Height", _maze.wallHeight, 0.2f, 10f);
        _maze.wallThickness = EditorGUILayout.Slider("Wall Thickness", _maze.wallThickness, 0.02f, 1f);

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Options", EditorStyles.boldLabel);

        _maze.algorithm = (MazeAlgorithm)EditorGUILayout.EnumPopup("Algorithm", _maze.algorithm);
        EditorGUILayout.LabelField(MazeGenerator.Describe(_maze.algorithm), EditorStyles.wordWrappedMiniLabel);

        EditorGUILayout.BeginHorizontal();
        _maze.seed = EditorGUILayout.IntField("Seed", _maze.seed);
        if (GUILayout.Button("Random", GUILayout.Width(70)))
        {
            _maze.seed = Random.Range(int.MinValue, int.MaxValue);
            Regenerate();
        }
        EditorGUILayout.EndHorizontal();

        _maze.startAtCharacter = EditorGUILayout.Toggle("Start At Character", _maze.startAtCharacter);
        if (_maze.startAtCharacter)
        {
            EditorGUI.indentLevel++;
            _maze.character = (Transform)EditorGUILayout.ObjectField(
                "Character", _maze.character, typeof(Transform), true);
            _maze.snapToGridLines = EditorGUILayout.Toggle("Snap To Grid Lines", _maze.snapToGridLines);
            EditorGUI.indentLevel--;
        }
        else
        {
            _maze.centerOnOrigin = EditorGUILayout.Toggle("Centre On Origin", _maze.centerOnOrigin);
        }
        _maze.openExit = EditorGUILayout.Toggle("Open Exit", _maze.openExit);
        _maze.extendOnExit = EditorGUILayout.Toggle("Extend At Exit", _maze.extendOnExit);
        _maze.generateOnStart = EditorGUILayout.Toggle("Generate On Start", _maze.generateOnStart);
        _maze.wallMaterial = (Material)EditorGUILayout.ObjectField(
            "Wall Material", _maze.wallMaterial, typeof(Material), false);

        if (EditorGUI.EndChangeCheck() && !Application.isPlaying)
            EditorUtility.SetDirty(_maze);

        EditorGUILayout.Space(10);

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Generate", GUILayout.Height(28)))
            Regenerate();
        if (GUILayout.Button("Clear", GUILayout.Height(28)))
        {
            _maze.Clear();
            MarkDirty();
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Walls", _maze.WallCount > 0
            ? $"{_maze.WallCount} merged wall objects"
            : "none built yet");
        if (_maze.SectionCount > 1)
            EditorGUILayout.LabelField("Sections", _maze.SectionCount.ToString());
        if (_maze.WallCount > 0 && (_maze.openExit || _maze.extendOnExit))
            EditorGUILayout.LabelField("Exit", $"cell {_maze.ExitCell.x},{_maze.ExitCell.y} - " +
                                               $"{_maze.ExitDistance} cells' walk from the start");

        float span = _maze.cellSize;
        EditorGUILayout.LabelField("Footprint",
            $"{_maze.width * span:0.#} x {_maze.height * span:0.#} units");

        DrawGridHint();
    }

    // The maze and the reference grid are separate objects with separate cell
    // sizes, and a maze whose corridors don't line up with the grid looks wrong
    // on film - so offer the match rather than leaving it to be eyeballed.
    private void DrawGridHint()
    {
        var grid = FindObjectOfType<Grid3D>();
        if (grid == null)
            return;

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField($"Grid3D cell size is {grid.cellSize:0.##}.", EditorStyles.miniLabel);

        if (Mathf.Approximately(grid.cellSize, _maze.cellSize))
            return;

        if (GUILayout.Button($"Snap cell size to grid ({grid.cellSize:0.##})"))
        {
            _maze.cellSize = grid.cellSize;
            Regenerate();
        }

        // Whole multiples line up with every Nth grid line, which still reads
        // as aligned; anything else cuts across them.
        float ratio = _maze.cellSize / Mathf.Max(0.0001f, grid.cellSize);
        if (!Mathf.Approximately(ratio, Mathf.Round(ratio)))
        {
            EditorGUILayout.HelpBox(
                $"Maze cells are {ratio:0.##}x the grid cell - corridors won't line up with grid lines.",
                MessageType.None);
        }
    }

    private void Regenerate()
    {
        _maze.Generate();
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (Application.isPlaying)
            return;

        EditorUtility.SetDirty(_maze);
        EditorSceneManager.MarkSceneDirty(_maze.gameObject.scene);
    }

    // Created last so it lands at the end of the scene's root list. That's
    // deliberate: SceneRecorder.GetPath includes each object's sibling index,
    // so inserting a root ahead of the existing ones would shift their paths
    // and stop older recordings matching up with the scene.
    private void CreateMazeObject()
    {
        var go = new GameObject("Maze");
        _maze = go.AddComponent<MazeGenerator>();
        Undo.RegisterCreatedObjectUndo(go, "Create Maze");
        Selection.activeGameObject = go;
        _maze.Generate();
        MarkDirty();
    }
}
