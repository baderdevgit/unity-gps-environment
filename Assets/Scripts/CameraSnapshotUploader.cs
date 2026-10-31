using System.Collections;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

// Captures a Camera's view and uploads it as JPEG to the server's /snapshot
// endpoint, which re-serves it to the mobile control page as an MJPEG stream.
// Token must match Server/Program.cs's authToken.
//
// The GPU->CPU readback is asynchronous: Texture2D.ReadPixels stalls the main
// thread until the GPU catches up, which is survivable once every three
// seconds but becomes a per-frame hitch at preview frame rates.
public class CameraSnapshotUploader : MonoBehaviour
{
    [SerializeField] private Camera sourceCamera;
    [SerializeField] private string serverHost = "127.0.0.1";
    [SerializeField] private int serverPort = 5003;
    [SerializeField] private string authToken = "changeme-please-set-a-real-token";
    [SerializeField] private int captureWidth = 480;
    [SerializeField] private int captureHeight = 270;

    [Tooltip("Frames per second to attempt. The real rate is whatever the " +
             "capture, encode and upload can keep up with - frames are never " +
             "queued, so this is a ceiling rather than a guarantee.")]
    [SerializeField] private float targetFps = 15f;

    [SerializeField] [Range(1, 100)] private int jpegQuality = 70;

    [Tooltip("Flip the image vertically. Async readback hands back raw GPU " +
             "memory, whose row order depends on the graphics API, so if the " +
             "preview comes out upside down, tick this.")]
    [SerializeField] private bool flipVertically = false;

    private RenderTexture _renderTexture;
    private Texture2D _readTexture;
    private byte[] _flipBuffer;
    private float _timer;
    private bool _readbackPending;
    private bool _uploadInFlight;

    private void Start()
    {
        // Without this, Unity throttles rendering/coroutines whenever the
        // window loses focus, which stalls snapshot capture entirely.
        Application.runInBackground = true;

        if (sourceCamera == null)
            sourceCamera = Camera.main;

        _renderTexture = new RenderTexture(captureWidth, captureHeight, 16);
        _readTexture = new Texture2D(captureWidth, captureHeight, TextureFormat.RGB24, false);
    }

    private void OnDestroy()
    {
        if (_renderTexture != null) _renderTexture.Release();
    }

    // Disabling this component kills any in-flight Upload coroutine outright,
    // so the line that clears _uploadInFlight never runs. Cleared here instead
    // - otherwise re-enabling leaves the guard in Update permanently closed and
    // the preview never updates again.
    private void OnDisable()
    {
        _uploadInFlight = false;
        _readbackPending = false;
    }

    private void Update()
    {
        if (sourceCamera == null || _renderTexture == null)
            return;

        _timer += Time.unscaledDeltaTime;
        if (_timer < 1f / Mathf.Max(0.1f, targetFps))
            return;

        // Skipped rather than queued when the previous frame is still in
        // flight: backing up on a slow link would add unbounded latency, and a
        // stale preview frame is worth nothing once a newer one exists.
        if (_readbackPending || _uploadInFlight)
            return;

        _timer = 0f;
        Capture();
    }

    private void Capture()
    {
        var previousTarget = sourceCamera.targetTexture;
        sourceCamera.targetTexture = _renderTexture;
        sourceCamera.Render();
        sourceCamera.targetTexture = previousTarget;

        _readbackPending = true;
        AsyncGPUReadback.Request(_renderTexture, 0, TextureFormat.RGB24, OnReadback);
    }

    private void OnReadback(AsyncGPUReadbackRequest request)
    {
        _readbackPending = false;

        // The readback completes a frame or two after it was requested, and the
        // GPU doesn't know this component exists - so stopping Play mode (or
        // destroying the object) inside that window still fires this callback,
        // against a component and texture Unity has already torn down.
        if (this == null || !isActiveAndEnabled || _readTexture == null)
            return;

        if (request.hasError)
        {
            Debug.LogWarning("Snapshot GPU readback failed.");
            return;
        }

        // Only the encode is timed now - the readback cost has moved off the
        // main thread, so this is what's actually left in the frame budget.
        var sw = Stopwatch.StartNew();

        var data = request.GetData<byte>();
        if (flipVertically)
        {
            FlipRows(data);
            _readTexture.LoadRawTextureData(_flipBuffer);
        }
        else
        {
            _readTexture.LoadRawTextureData(data);
        }
        _readTexture.Apply();

        byte[] jpg = _readTexture.EncodeToJPG(jpegQuality);
        sw.Stop();
        if (sw.ElapsedMilliseconds > 20)
            Debug.LogWarning($"[PERF] Snapshot encode took {sw.ElapsedMilliseconds}ms.");

        _uploadInFlight = true;
        StartCoroutine(Upload(jpg));
    }

    private void FlipRows(Unity.Collections.NativeArray<byte> source)
    {
        int stride = captureWidth * 3;
        int total = stride * captureHeight;
        if (_flipBuffer == null || _flipBuffer.Length != total)
            _flipBuffer = new byte[total];

        for (int row = 0; row < captureHeight; row++)
        {
            int from = row * stride;
            int to = (captureHeight - 1 - row) * stride;
            Unity.Collections.NativeArray<byte>.Copy(source, from, _flipBuffer, to, stride);
        }
    }

    private IEnumerator Upload(byte[] jpg)
    {
        string url = $"http://{serverHost}:{serverPort}/snapshot?token={UnityWebRequest.EscapeURL(authToken)}";
        using var req = new UnityWebRequest(url, "POST");
        req.uploadHandler = new UploadHandlerRaw(jpg);
        req.uploadHandler.contentType = "image/jpeg";
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
            Debug.LogWarning($"Snapshot upload failed: {req.error}");

        _uploadInFlight = false;
    }
}
