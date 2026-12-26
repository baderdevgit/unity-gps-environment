using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ReplaySystem;
using UnityEditor;
using UnityEngine;

// Editor-only replay controls (Window > Replay Controls) - lives in a
// "toolbar" style dockable window instead of ReplayUI's in-game OnGUI
// overlay, so it never shows up when recording the Game view for footage.
public class ReplayEditorWindow : EditorWindow
{
    private SceneRecorder _recorder;
    private ScenePlayback _playback;
    private Grid3D _grid;
    private FreeFlyCamera _flyCamera;
    private ColliderOutline _colliderOutline;
    private DataReceiver _receiver;
    private MazeGenerator _maze;
    private string _loadedFile;
    private string _statusMessage = "";

    // NonSerialized because Unity otherwise carries a window's private fields
    // across script reloads: the flag would survive but the list wouldn't.
    [NonSerialized] private List<Recording> _recordings = new List<Recording>();
    [NonSerialized] private bool _scannedForFiles;
    private Vector2 _fileListScroll;
    private Vector2 _windowScroll;

    private static readonly Color RecordColor = new Color(0.95f, 0.35f, 0.32f);
    private static readonly Color ActiveColor = new Color(0.45f, 0.72f, 1f);

    [NonSerialized] private GUIStyle _cardStyle;
    [NonSerialized] private GUIStyle _rowStyle;
    [NonSerialized] private GUIStyle _rowDetailStyle;
    [NonSerialized] private GUIStyle _timeRightStyle;

    private struct Recording
    {
        public string path;
        public string label;
        public string size;
    }

    [MenuItem("Window/Replay Controls")]
    public static void ShowWindow()
    {
        GetWindow<ReplayEditorWindow>("Replay Controls").minSize = new Vector2(300, 240);
    }

    private void OnEnable()
    {
        EditorApplication.update += OnEditorUpdate;
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
    }

    // The Game window doesn't drive repaints for this window, so force one
    // while playing - otherwise the time/slider only update when this
    // window happens to get mouse input.
    private void OnEditorUpdate()
    {
        if (Application.isPlaying)
            Repaint();
    }

    private void OnGUI()
    {
        if (_recorder == null) _recorder = FindObjectOfType<SceneRecorder>();
        if (_playback == null) _playback = FindObjectOfType<ScenePlayback>();
        if (_grid == null) _grid = FindObjectOfType<Grid3D>();
        if (_flyCamera == null) _flyCamera = FindObjectOfType<FreeFlyCamera>();
        if (_colliderOutline == null) _colliderOutline = FindObjectOfType<ColliderOutline>();

        if (_receiver == null) _receiver = FindObjectOfType<DataReceiver>();
        if (_maze == null) _maze = FindObjectOfType<MazeGenerator>();

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play Mode to use replay controls.", MessageType.Info);
            return;
        }

        if (!_scannedForFiles)
            RefreshFileList();

        BuildStyles();
        EditorGUIUtility.labelWidth = 100;

        _windowScroll = EditorGUILayout.BeginScrollView(_windowScroll);
        DrawRecordingControls();
        DrawPlaybackControls();
        DrawFileList();
        DrawPlayerControls();
        DrawDisplayControls();
        DrawCameraMoveControls();

        if (!string.IsNullOrEmpty(_statusMessage))
            EditorGUILayout.HelpBox(_statusMessage, MessageType.None);
        EditorGUILayout.EndScrollView();
    }

    private void BuildStyles()
    {
        if (_cardStyle != null)
            return;

        _cardStyle = new GUIStyle(EditorStyles.helpBox)
        {
            padding = new RectOffset(10, 10, 8, 10),
            margin = new RectOffset(6, 6, 6, 2)
        };
        _rowStyle = new GUIStyle(GUI.skin.button)
        {
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(8, 8, 3, 3)
        };
        _rowDetailStyle = new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleRight,
            padding = new RectOffset(0, 8, 0, 0)
        };
        _timeRightStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
    }

    // A titled card. The foldout state is kept between sessions, so sections
    // that aren't needed can be left collapsed. Always pair with EndCard.
    private bool BeginCard(string title)
    {
        EditorGUILayout.BeginVertical(_cardStyle);

        string key = "ReplayControls.Open." + title;
        bool wasOpen = EditorPrefs.GetBool(key, true);
        bool open = EditorGUILayout.Foldout(wasOpen, title, true, EditorStyles.foldoutHeader);
        if (open != wasOpen)
        {
            EditorPrefs.SetBool(key, open);
            // The section's contents just appeared or vanished, which this
            // layout pass didn't account for. Start over on the next one.
            GUIUtility.ExitGUI();
        }

        if (open)
            EditorGUILayout.Space(4);
        return open;
    }

    private static void EndCard() => EditorGUILayout.EndVertical();

    private static bool ColoredButton(string text, Color color, float height)
    {
        Color previous = GUI.backgroundColor;
        GUI.backgroundColor = color;
        bool clicked = GUILayout.Button(text, GUILayout.Height(height));
        GUI.backgroundColor = previous;
        return clicked;
    }

    private void DrawRecordingControls()
    {
        if (BeginCard("Recording"))
        {
            if (_recorder == null)
            {
                EditorGUILayout.LabelField("No SceneRecorder found in scene.");
            }
            else if (!_recorder.IsRecording)
            {
                if (GUILayout.Button("\u25CF  Start Recording", GUILayout.Height(28)))
                {
                    _recorder.StartRecording();
                    _statusMessage = $"Recording to {Path.GetFileName(_recorder.CurrentFilePath)}";
                    GUIUtility.ExitGUI();
                }
            }
            else if (ColoredButton("\u25A0  Stop Recording", RecordColor, 28))
            {
                _recorder.StopRecording();
                _statusMessage = $"Saved {Path.GetFileName(_recorder.CurrentFilePath)}";
                RefreshFileList();
                GUIUtility.ExitGUI();
            }
        }
        EndCard();
    }

    private void DrawPlaybackControls()
    {
        if (BeginCard("Playback"))
        {
            if (_playback == null)
                EditorGUILayout.LabelField("No ScenePlayback found in scene.");
            else
                DrawPlaybackBody();
        }
        EndCard();
    }

    private void DrawPlaybackBody()
    {
        bool loaded = !string.IsNullOrEmpty(_loadedFile);
        EditorGUILayout.LabelField(loaded ? DescribeFile(_loadedFile) : "Pick a recording below to play it.",
                                   loaded ? EditorStyles.boldLabel : EditorStyles.miniLabel);

        using (new EditorGUI.DisabledScope(!loaded))
        {
            float newT = GUILayout.HorizontalSlider(_playback.normalizedTime, 0f, 1f, GUILayout.Height(16));
            if (!Mathf.Approximately(newT, _playback.normalizedTime))
                _playback.SeekNormalized(newT);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label($"{_playback.CurrentTime:0.0}s", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{_playback.Duration:0.0}s", _timeRightStyle);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            var playIcon = EditorGUIUtility.IconContent(_playback.isPlaying ? "PauseButton" : "PlayButton");
            var playLabel = new GUIContent(_playback.isPlaying ? " Pause" : " Play", playIcon.image);
            if (GUILayout.Button(playLabel, GUILayout.Height(26)))
            {
                if (_playback.isPlaying) _playback.Pause();
                else _playback.Play();
            }
            if (GUILayout.Button(new GUIContent("Back to Live", "Unload the recording and give the live scripts control again."),
                                 GUILayout.Height(26), GUILayout.Width(110)))
            {
                _playback.ReleaseControl();
                _loadedFile = null;
                _statusMessage = "Back to live.";
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);
            _playback.playbackSpeed = SliderWithReset("Speed", _playback.playbackSpeed, 0.1f, 4f, 1f);
        }
    }

    private static float SliderWithReset(string label, float value, float min, float max, float resetTo)
    {
        EditorGUILayout.BeginHorizontal();
        value = EditorGUILayout.Slider(label, value, min, max);
        if (GUILayout.Button("Reset", EditorStyles.miniButton, GUILayout.Width(48)))
        {
            value = resetTo;
            GUI.FocusControl(null); // a focused number field would keep showing the old value
        }
        EditorGUILayout.EndHorizontal();
        return value;
    }

    // The same actions as the companion web page, sent as the same messages.
    private void DrawPlayerControls()
    {
        if (BeginCard("Player & World"))
        {
            if (_receiver == null)
            {
                EditorGUILayout.LabelField("No DataReceiver found in scene.");
            }
            else
            {
                if (ScenePlayback.IsPlayingBack)
                    EditorGUILayout.LabelField("Greyed out options need Back to Live.", EditorStyles.miniLabel);
                DrawPlayerBody();
            }
        }
        EndCard();
    }

    private void DrawPlayerBody()
    {
        // A loaded recording is what's moving the player.
        using (new EditorGUI.DisabledScope(ScenePlayback.IsPlayingBack))
        {
            if (GUILayout.Button("Zero-Out Player Position", GUILayout.Height(24)))
                Send("reset", "Player zeroed.");
        }

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Place Marker"))
            Send("place", "Marker placed.");
        if (GUILayout.Button("Clear Markers"))
            Send("clear", "Markers cleared.");
        EditorGUILayout.EndHorizontal();

        // Only when the recording brings its own walls, which these would draw
        // over. Building a maze around an older one that has none is fine.
        using (new EditorGUI.DisabledScope(ScenePlayback.HasRecordedGeometry))
            DrawGeometryControls();
    }

    private void DrawGeometryControls()
    {
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Spawn Wall"))
            Send("spawn-wall", "Wall spawned.");
        if (GUILayout.Button("Clear Walls"))
            Send("clear-walls", "Walls cleared.");
        EditorGUILayout.EndHorizontal();

        if (_maze == null)
            return;

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Generate Maze"))
        {
            int seed = UnityEngine.Random.Range(1, 1000000);
            _receiver.SendLocal($"{{\"type\":\"generate-maze\",\"seed\":{seed},\"extend\":{(_maze.extendOnExit ? 1 : 0)}}}");
            _statusMessage = $"Maze generated (seed {seed}).";
            GUIUtility.ExitGUI();
        }
        if (GUILayout.Button("Clear Maze"))
            Send("clear-maze", "Maze cleared.");
        EditorGUILayout.EndHorizontal();

        _maze.extendOnExit = EditorGUILayout.Toggle("Extend at Exit", _maze.extendOnExit);
        EditorGUILayout.LabelField("Maze Seed", _maze.SectionCount > 0 ? _maze.seed.ToString() : "-");
    }

    private void Send(string type, string status)
    {
        _receiver.SendLocal($"{{\"type\":\"{type}\"}}");
        _statusMessage = status;
        GUIUtility.ExitGUI();
    }

    private void DrawDisplayControls()
    {
        if (BeginCard("Display"))
        {
            if (_colliderOutline == null)
            {
                EditorGUILayout.LabelField("Show Hitboxes", "No ColliderOutline in scene");
            }
            else
            {
                bool showHitboxes = EditorGUILayout.Toggle("Show Hitboxes", _colliderOutline.Visible);
                if (showHitboxes != _colliderOutline.Visible)
                    _colliderOutline.Visible = showHitboxes;
            }

            if (_grid == null)
                EditorGUILayout.LabelField("Show Grid", "No Grid3D in scene");
            else
                DrawGridBody();
        }
        EndCard();
    }

    private void DrawGridBody()
    {
        bool showGrid = EditorGUILayout.Toggle("Show Grid", _grid.Visible);
        if (showGrid != _grid.Visible)
            _grid.Visible = showGrid;

        using (new EditorGUI.DisabledScope(!_grid.Visible))
        {
            // Independent of playback - grid size (unlike rotation) is never
            // recorded/replayed, so this is safe to change at any time,
            // including mid-scrub, without fighting the replay system.
            int newCells = EditorGUILayout.IntSlider("Grid Cells", _grid.columns, 1, 60);
            if (newCells != _grid.columns)
                _grid.SetCellCount(newCells);

            float newWidth = EditorGUILayout.Slider("Line Width", _grid.lineWidth, 0.005f, 0.2f);
            if (!Mathf.Approximately(newWidth, _grid.lineWidth))
                _grid.SetLineWidth(newWidth);

            // Unlike cell count, the grid's rotation IS recorded and replayed, so
            // this is an offset applied on top rather than a direct set - otherwise
            // playback would overwrite it every frame.
            _grid.rotationOffsetDegrees = SliderWithReset("Grid Angle", _grid.rotationOffsetDegrees, -180f, 180f, 0f);
        }
    }

    private void DrawFileList()
    {
        if (BeginCard("Recordings"))
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label($"{_recordings.Count} saved", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Refresh", EditorStyles.miniButton, GUILayout.Width(60)))
            {
                RefreshFileList();
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();

            if (_recordings.Count > 0)
                DrawFileRows();
        }
        EndCard();
    }

    private void DrawFileRows()
    {
        _fileListScroll = EditorGUILayout.BeginScrollView(
            _fileListScroll, GUILayout.Height(Mathf.Min(_recordings.Count, 6) * 24 + 6));
        foreach (var recording in _recordings)
        {
            Color previous = GUI.backgroundColor;
            if (recording.path == _loadedFile)
                GUI.backgroundColor = ActiveColor;
            bool clicked = GUILayout.Button(new GUIContent(recording.label, Path.GetFileName(recording.path)),
                                            _rowStyle, GUILayout.Height(22));
            GUI.backgroundColor = previous;
            GUI.Label(GUILayoutUtility.GetLastRect(), recording.size, _rowDetailStyle);

            if (clicked)
            {
                bool ok = _playback != null && _playback.Load(recording.path);
                if (ok)
                    _loadedFile = recording.path;
                _statusMessage = ok ? $"Loaded {recording.label}" : "Failed to load - see Console.";
                GUIUtility.ExitGUI();
            }
        }
        EditorGUILayout.EndScrollView();
    }

    private void DrawCameraMoveControls()
    {
        if (BeginCard("Camera Move"))
        {
            if (_flyCamera == null)
                EditorGUILayout.LabelField("No FreeFlyCamera found in scene.");
            else
                DrawCameraMoveBody();
        }
        EndCard();
    }

    // Fully independent of ScenePlayback's timeline - this just tweens
    // the (already decoupled) fly camera between two captured poses.
    private void DrawCameraMoveBody()
    {
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button(_flyCamera.HasPointA ? "\u2713 Point A" : "Set Point A"))
            _flyCamera.SetPointA();
        if (GUILayout.Button(_flyCamera.HasPointB ? "\u2713 Point B" : "Set Point B"))
            _flyCamera.SetPointB();
        EditorGUILayout.EndHorizontal();

        _flyCamera.moveDuration = EditorGUILayout.Slider("Duration (s)", _flyCamera.moveDuration, 0.1f, 30f);
        _flyCamera.moveEase = (CameraEase)EditorGUILayout.EnumPopup("Easing", _flyCamera.moveEase);

        if (_flyCamera.IsMoving)
        {
            if (ColoredButton("Stop Camera Move", RecordColor, 24))
                _flyCamera.StopMove();
            return;
        }

        using (new EditorGUI.DisabledScope(!_flyCamera.HasPointA || !_flyCamera.HasPointB))
        {
            if (GUILayout.Button("Play Camera Move", GUILayout.Height(24)))
                _flyCamera.PlayMove();
        }
    }

    private void RefreshFileList()
    {
        _scannedForFiles = true;
        string subFolder = _recorder != null ? _recorder.subFolder : "Sessions";
        string folder = Path.Combine(Application.persistentDataPath, subFolder);

        _recordings = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.jsonl")
                .OrderByDescending(File.GetLastWriteTime)
                .Select(file => new Recording
                {
                    path = file,
                    label = DescribeFile(file),
                    size = EditorUtility.FormatBytes(new FileInfo(file).Length)
                })
                .ToList()
            : new List<Recording>();
    }

    // "scene_20260929_222504.jsonl" as a readable date. SceneRecorder names
    // files in UTC, so this converts to local time. Anything named
    // differently (a renamed recording, say) keeps its own name.
    private static string DescribeFile(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return DateTime.TryParseExact(name, "'scene_'yyyyMMdd'_'HHmmss", CultureInfo.InvariantCulture,
                                      DateTimeStyles.AssumeUniversal, out DateTime when)
            ? when.ToString("MMM d, yyyy  h:mm:ss tt", CultureInfo.InvariantCulture)
            : name;
    }
}
