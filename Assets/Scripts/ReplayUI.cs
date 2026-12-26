using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ReplaySystem
{
    /// <summary>
    /// Minimal on-screen controls for SceneRecorder/ScenePlayback, using
    /// Unity's built-in IMGUI (OnGUI) - no Canvas, font, or prefab setup
    /// needed, just attach to any GameObject.
    ///
    /// Recordings are listed straight from disk (Application.persistentDataPath),
    /// not from in-memory state, so a session recorded earlier - even in a
    /// previous Play session, or before the Editor was last closed - can still
    /// be found and played back here.
    /// </summary>
    public class ReplayUI : MonoBehaviour
    {
        [SerializeField] private SceneRecorder recorder;
        [SerializeField] private ScenePlayback playback;
        [SerializeField] private Grid3D grid;
        [SerializeField] private FreeFlyCamera flyCamera;
        [SerializeField] private ColliderOutline colliderOutline;

        private static readonly string[] EaseNames = { "Linear", "EaseIn", "EaseOut", "EaseInOut" };

        private string _loadedFile;
        private string _statusMessage = "";
        private List<string> _availableFiles = new List<string>();
        private Vector2 _fileListScroll;

        private void Awake()
        {
            if (recorder == null) recorder = FindObjectOfType<SceneRecorder>();
            if (playback == null) playback = FindObjectOfType<ScenePlayback>();
            if (grid == null) grid = FindObjectOfType<Grid3D>();
            if (flyCamera == null) flyCamera = FindObjectOfType<FreeFlyCamera>();
            if (colliderOutline == null) colliderOutline = FindObjectOfType<ColliderOutline>();
            RefreshFileList();
        }

        private void RefreshFileList()
        {
            string subFolder = recorder != null ? recorder.subFolder : "Sessions";
            string folder = Path.Combine(Application.persistentDataPath, subFolder);

            _availableFiles = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.jsonl").OrderByDescending(File.GetLastWriteTime).ToList()
                : new List<string>();
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 320, 560), GUI.skin.box);
            GUILayout.Label("Replay Controls");

            GUILayout.Space(6);
            DrawRecordingControls();

            GUILayout.Space(10);
            DrawPlaybackControls();

            GUILayout.Space(10);
            DrawGridControls();

            GUILayout.Space(10);
            DrawFileList();

            GUILayout.Space(10);
            DrawCameraMoveControls();

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(6);
                GUILayout.Label(_statusMessage);
            }

            GUILayout.EndArea();
        }

        private void DrawRecordingControls()
        {
            if (recorder == null)
            {
                GUILayout.Label("No SceneRecorder found in scene.");
                return;
            }

            GUILayout.Label(recorder.IsRecording ? "Recording..." : "Not recording.");

            if (!recorder.IsRecording)
            {
                if (GUILayout.Button("Start Recording"))
                {
                    recorder.StartRecording();
                    _statusMessage = $"Recording to {recorder.CurrentFilePath}";
                }
            }
            else
            {
                if (GUILayout.Button("Stop Recording"))
                {
                    recorder.StopRecording();
                    _statusMessage = $"Stopped. Saved to {recorder.CurrentFilePath}";
                    RefreshFileList();
                }
            }
        }

        private void DrawPlaybackControls()
        {
            if (playback == null)
            {
                GUILayout.Label("No ScenePlayback found in scene.");
                return;
            }

            GUILayout.Label($"Loaded: {(string.IsNullOrEmpty(_loadedFile) ? "none" : Path.GetFileName(_loadedFile))}");

            GUI.enabled = !string.IsNullOrEmpty(_loadedFile);
            if (GUILayout.Button(playback.isPlaying ? "Pause" : "Play"))
            {
                if (playback.isPlaying) playback.Pause();
                else playback.Play();
            }

            if (GUILayout.Button("Release Control (back to live)"))
            {
                playback.ReleaseControl();
                _loadedFile = null;
                _statusMessage = "Released - live scripts back in control.";
            }

            GUILayout.Label($"Time: {playback.CurrentTime:0.0}s / {playback.Duration:0.0}s");
            float newT = GUILayout.HorizontalSlider(playback.normalizedTime, 0f, 1f);
            if (!Mathf.Approximately(newT, playback.normalizedTime))
                playback.SeekNormalized(newT);

            GUILayout.Label($"Speed: {playback.playbackSpeed:0.00}x");
            playback.playbackSpeed = GUILayout.HorizontalSlider(playback.playbackSpeed, 0.1f, 4f);
            GUI.enabled = true;
        }

        private void DrawGridControls()
        {
            if (grid == null)
            {
                GUILayout.Label("No Grid3D found in scene.");
                return;
            }

            bool showGrid = GUILayout.Toggle(grid.Visible, " Show Grid");
            if (showGrid != grid.Visible)
                grid.Visible = showGrid;

            // Independent of playback - grid size is never recorded/replayed
            // (only the grid's own position/rotation is), so this is safe to
            // change at any time, including mid-scrub.
            GUILayout.Label($"Grid Cells: {grid.columns}");
            int newCells = Mathf.RoundToInt(GUILayout.HorizontalSlider(grid.columns, 1, 60));
            if (newCells != grid.columns)
                grid.SetCellCount(newCells);

            // Unlike cell count, the grid's rotation IS recorded and replayed,
            // so this is an offset on top rather than a direct set - otherwise
            // playback would overwrite it every frame.
            GUILayout.Label($"Line Width: {grid.lineWidth:0.000}");
            float newWidth = GUILayout.HorizontalSlider(grid.lineWidth, 0.005f, 0.2f);
            if (!Mathf.Approximately(newWidth, grid.lineWidth))
                grid.SetLineWidth(newWidth);

            GUILayout.Label($"Grid Angle: {grid.rotationOffsetDegrees:0}°");
            grid.rotationOffsetDegrees = GUILayout.HorizontalSlider(grid.rotationOffsetDegrees, -180f, 180f);
            if (GUILayout.Button("Reset Angle"))
                grid.rotationOffsetDegrees = 0f;

            DrawHitboxToggle();
        }

        private void DrawHitboxToggle()
        {
            if (colliderOutline == null)
            {
                GUILayout.Label("No ColliderOutline in scene.");
                return;
            }

            bool show = GUILayout.Toggle(colliderOutline.Visible, " Show Hitboxes");
            if (show != colliderOutline.Visible)
                colliderOutline.Visible = show;
        }

        private void DrawFileList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Recordings ({_availableFiles.Count}):");
            if (GUILayout.Button("Refresh", GUILayout.Width(70)))
                RefreshFileList();
            GUILayout.EndHorizontal();

            if (_availableFiles.Count == 0)
            {
                GUILayout.Label("None found yet.");
                return;
            }

            _fileListScroll = GUILayout.BeginScrollView(_fileListScroll, GUILayout.Height(120));
            foreach (var file in _availableFiles)
            {
                if (GUILayout.Button(Path.GetFileName(file)))
                {
                    _loadedFile = file;
                    bool ok = playback != null && playback.Load(file);
                    _statusMessage = ok ? $"Loaded {Path.GetFileName(file)}" : "Failed to load - see Console.";
                }
            }
            GUILayout.EndScrollView();
        }

        private void DrawCameraMoveControls()
        {
            GUILayout.Label("Camera Move");

            if (flyCamera == null)
            {
                GUILayout.Label("No FreeFlyCamera found in scene.");
                return;
            }

            // Fully independent of ScenePlayback's timeline - this just
            // tweens the (already decoupled) fly camera between two
            // captured poses.
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Set Point A"))
                flyCamera.SetPointA();
            if (GUILayout.Button("Set Point B"))
                flyCamera.SetPointB();
            GUILayout.EndHorizontal();
            GUILayout.Label($"A: {(flyCamera.HasPointA ? "set" : "not set")}    B: {(flyCamera.HasPointB ? "set" : "not set")}");

            GUILayout.Label($"Duration: {flyCamera.moveDuration:0.0}s");
            flyCamera.moveDuration = GUILayout.HorizontalSlider(flyCamera.moveDuration, 0.1f, 30f);

            GUILayout.Label($"Easing: {EaseNames[(int)flyCamera.moveEase]}");
            int easeIndex = GUILayout.SelectionGrid((int)flyCamera.moveEase, EaseNames, 4);
            flyCamera.moveEase = (CameraEase)easeIndex;

            GUI.enabled = flyCamera.HasPointA && flyCamera.HasPointB;
            if (GUILayout.Button(flyCamera.IsMoving ? "Playing..." : "Play Camera Move"))
                flyCamera.PlayMove();
            GUI.enabled = true;

            if (flyCamera.IsMoving && GUILayout.Button("Stop"))
                flyCamera.StopMove();
        }
    }
}
