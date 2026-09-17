using UnityEngine;
using UnityEngine.InputSystem;

// Test-scene only: drives this object purely from the Pi's IMU - heading for
// rotation, double-integrated acceleration for movement. No GPS involved at
// all, so this IS open-ended dead reckoning and WILL drift; the point is to
// see how fast, and whether the acceleration data is usable before wiring it
// into anything real.
//
// Needs a DataReceiver in the scene. Attach to a cube.
public class ImuTestCube : MonoBehaviour
{
    [SerializeField] private DataReceiver receiver;

    [Header("What to drive")]
    [SerializeField] private bool useRotation = true;
    [SerializeField] private bool useMovement = true;

    [Tooltip("How quickly the cube turns to face the incoming heading.")]
    [SerializeField] private float rotateSpeed = 10f;

    [Header("Movement tuning")]
    [Tooltip("Acceleration below this (m/s^2) is treated as zero. The sensor " +
             "reads a nonzero bias even sitting still - without a deadzone " +
             "that bias integrates and the cube flies off on its own.")]
    [SerializeField] private float accelDeadzone = 0.15f;

    [Tooltip("Velocity retained per second (1 = none, 0.9 = bleed off 10%/s). " +
             "Damps residual bias that slips past the deadzone. Set to 1 to " +
             "see the raw unfiltered integration.")]
    [SerializeField] private float velocityDamping = 0.85f;

    [Tooltip("Zero-velocity update: if acceleration stays under the deadzone " +
             "this long, assume actually stopped and kill the velocity. This " +
             "is the single biggest thing keeping IMU-only movement watchable.")]
    [SerializeField] private bool useZeroVelocityUpdate = true;
    [SerializeField] private float stillTimeBeforeZeroing = 0.4f;

    [Tooltip("Scales integrated movement, for when the units look right but " +
             "the magnitude doesn't. Leave at 1 unless comparing to a known " +
             "real-world distance.")]
    [SerializeField] private float movementScale = 1f;

    [Header("Debug")]
    [SerializeField] private bool showOverlay = true;

    private float _headingDeg;
    private Vector2 _accel;      // world-frame east/north, m/s^2, post-deadzone
    private Vector2 _rawAccel;   // straight off the wire, for the overlay
    private Vector2 _velocity;   // east/north, m/s
    private Vector3 _startPosition;
    private float _lastSampleTime = -1f;
    private float _stillFor;
    private int _sampleCount;

    private void Awake()
    {
        if (receiver == null)
            receiver = FindObjectOfType<DataReceiver>();

        _startPosition = transform.position;
    }

    private void OnEnable()
    {
        if (receiver != null)
        {
            receiver.OnImuHeadingReceived += HandleHeading;
            receiver.OnImuAccelerationReceived += HandleAcceleration;
        }
    }

    private void OnDisable()
    {
        if (receiver != null)
        {
            receiver.OnImuHeadingReceived -= HandleHeading;
            receiver.OnImuAccelerationReceived -= HandleAcceleration;
        }
    }

    private void HandleHeading(double heading)
    {
        _headingDeg = (float)heading;
    }

    // accelEast/accelNorth arrive already rotated into world ENU on the Pi,
    // so east maps straight to +x and north to +z - no further rotation here.
    private void HandleAcceleration(double east, double north)
    {
        _sampleCount++;
        _rawAccel = new Vector2((float)east, (float)north);

        if (!useMovement)
            return;

        // First sample has no meaningful dt - just set the baseline.
        if (_lastSampleTime < 0f)
        {
            _lastSampleTime = Time.time;
            return;
        }

        float dt = Time.time - _lastSampleTime;
        _lastSampleTime = Time.time;

        // A hitch or IMU dropout would otherwise turn one sample into a huge
        // velocity jump.
        if (dt <= 0f || dt > 0.5f)
            return;

        _accel = _rawAccel.magnitude < accelDeadzone ? Vector2.zero : _rawAccel;

        if (_accel == Vector2.zero)
        {
            _stillFor += dt;
            if (useZeroVelocityUpdate && _stillFor >= stillTimeBeforeZeroing)
                _velocity = Vector2.zero;
        }
        else
        {
            _stillFor = 0f;
        }

        _velocity += _accel * dt;
        _velocity *= Mathf.Pow(velocityDamping, dt);

        Vector2 step = _velocity * dt * movementScale;
        transform.position += new Vector3(step.x, 0f, step.y);
    }

    private void ResetCube()
    {
        transform.position = _startPosition;
        _velocity = Vector2.zero;
        _accel = Vector2.zero;
        _stillFor = 0f;
        _lastSampleTime = -1f;
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            ResetCube();

        if (useRotation)
        {
            Quaternion target = Quaternion.Euler(0, _headingDeg, 0);
            transform.rotation = Quaternion.Slerp(transform.rotation, target, rotateSpeed * Time.deltaTime);
        }
    }

    private void OnGUI()
    {
        if (!showOverlay)
            return;

        Vector3 drift = transform.position - _startPosition;

        GUILayout.BeginArea(new Rect(10, 10, 340, 240), GUI.skin.box);
        GUILayout.Label("IMU test cube (no GPS)");
        GUILayout.Space(4);
        GUILayout.Label($"Samples received: {_sampleCount}");
        GUILayout.Label($"Heading: {_headingDeg:0.0}deg");
        GUILayout.Label($"Accel raw:  E {_rawAccel.x:0.00}  N {_rawAccel.y:0.00}  (|a| {_rawAccel.magnitude:0.00})");
        GUILayout.Label($"Accel used: E {_accel.x:0.00}  N {_accel.y:0.00}");
        GUILayout.Label($"Velocity:   E {_velocity.x:0.00}  N {_velocity.y:0.00}  ({_velocity.magnitude:0.00} m/s)");
        GUILayout.Label($"Drift from start: {drift.magnitude:0.00} m");
        GUILayout.Label($"Still for: {_stillFor:0.0}s");
        GUILayout.Space(4);
        if (GUILayout.Button("Reset position (R)"))
            ResetCube();
        GUILayout.EndArea();
    }
}
