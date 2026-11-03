using UnityEngine;
using UnityEngine.InputSystem;

// Attach to the GameObject you want to move. Requires a
// DataReceiver somewhere in the scene.
//
// Converts incoming lat/lon into a local X/Z offset (in meters) from a
// reference point, using a flat-earth approximation - accurate enough for
// distances up to a few km, which covers typical drone/rover ranges.
public class GpsPositioner : MonoBehaviour
{
    [SerializeField] private DataReceiver receiver;

    [Tooltip("If true, the first fix received becomes the origin (0,0,0). " +
             "If false, originLat/originLon below are used instead.")]
    [SerializeField] private bool useFirstFixAsOrigin = true;
    [SerializeField] private double originLat;
    [SerializeField] private double originLon;

    [Tooltip("Use fix.alt for height instead of keeping the object's current Y.")]
    [SerializeField] private bool useAltitude = false;

    [Tooltip("Rotate to face the Pi's IMU-derived heading. Rotation only - " +
             "position still comes purely from GPS fixes, no dead-reckoning.")]
    [SerializeField] private bool useHeadingRotation = true;

    [Tooltip("How quickly the GameObject turns to face the new heading.")]
    [SerializeField] private float rotateSpeed = 10f;

    [Tooltip("Optional. On reset, this Transform's rotation is set to whichever " +
             "way the player was actually facing (real-world heading) at that " +
             "moment - e.g. a floor/grid object - so the scene's 'forward' " +
             "lines up with the player's real facing direction instead of " +
             "always being locked to true compass North.")]
    [SerializeField] private Transform gridTransform;

    [Tooltip("Drive this object with the arrow keys while no GPS fixes are " +
             "arriving, for testing with the helmet offline. Shift to speed up.")]
    [SerializeField] private bool keyboardWhenOffline = true;

    [Tooltip("Seconds without a fix before GPS counts as offline.")]
    [SerializeField] private float offlineAfterSeconds = 1f;

    [Tooltip("Metres per second.")]
    [SerializeField] private float keyboardSpeed = 3f;

    [SerializeField] private float keyboardBoostMultiplier = 2f;

    [Tooltip("Degrees per second for the left and right arrow keys.")]
    [SerializeField] private float keyboardTurnSpeed = 120f;

    private const double MetersPerDegreeLat = 111320.0;

    private bool _originSet;
    private double _originAlt;
    private float _headingDeg;             // compass heading, 0 = true North, straight off the IMU
    private float _worldRotationOffsetDeg; // heading captured at reset; reframes BOTH position and facing

    private void Awake()
    {
        if (receiver == null)
            receiver = FindObjectOfType<DataReceiver>();

        if (!useFirstFixAsOrigin)
            _originSet = true; // origin already supplied via inspector fields
    }

    private void OnEnable()
    {
        if (receiver != null)
        {
            receiver.OnGpsFixReceived += HandleFix;
            receiver.OnResetRequested += HandleReset;
            receiver.OnImuHeadingReceived += HandleImuHeading;
        }
    }

    private void OnDisable()
    {
        if (receiver != null)
        {
            receiver.OnGpsFixReceived -= HandleFix;
            receiver.OnResetRequested -= HandleReset;
            receiver.OnImuHeadingReceived -= HandleImuHeading;
        }
    }

    // Updates heading at ~10Hz (independent of the ~1Hz GPS fix rate) so
    // rotation tracks the IMU closely; HandleFix below still periodically
    // overwrites this with the GPS-corrected value to prevent gyro drift.
    private void HandleImuHeading(double heading)
    {
        if (useHeadingRotation)
            _headingDeg = (float)heading;
    }

    // Re-anchors the origin to wherever the next fix comes in, and snaps
    // immediately back to (0,0,0) rather than gliding there.
    //
    // Also captures whatever direction the player was actually facing
    // (real-world compass heading) at this exact moment as the new "forward".
    // Both position (HandleFix) and facing (Update) are rotated into that
    // frame - they MUST use the same one. Reframing position while leaving
    // facing absolute put them in frames differing by the reset heading, so
    // the avatar faced the right way only when you happened to zero while
    // pointing north, and was exactly backwards if you zeroed facing south.
    // gridTransform (if assigned) rotates the opposite way, so the ground
    // stays put in the real world while the player's frame turns.
    private void HandleReset()
    {
        Debug.Log("GpsPositioner: reset received, re-anchoring origin and rotation.");
        _originSet = false;
        _worldRotationOffsetDeg = _headingDeg;

        transform.position = new Vector3(0, transform.position.y, 0);
        if (gridTransform != null)
            gridTransform.rotation = Quaternion.Euler(0, _worldRotationOffsetDeg, 0);
    }

    private float _lastFixProcessedAt = -1f;

    private void HandleFix(GpsData fix)
    {
        // Gap between fixes as GpsPositioner itself processes them, on
        // Unity's own clock - if this is clean while position still looked
        // stuck on screen, the bug is downstream of here (rendering), not in
        // message delivery, which every other [PERF] check so far has
        // already covered.
        if (_lastFixProcessedAt > 0f && Time.time - _lastFixProcessedAt > 2f)
            Debug.LogWarning($"[PERF] GpsPositioner: {Time.time - _lastFixProcessedAt:F1}s since previous fix was processed.");
        _lastFixProcessedAt = Time.time;

        if (!_originSet)
        {
            originLat = fix.lat;
            originLon = fix.lon;
            _originAlt = fix.alt;
            _originSet = true;
        }

        double metersPerDegreeLon = MetersPerDegreeLat * Mathf.Cos((float)(originLat * Mathf.Deg2Rad));

        float xAbs = (float)((fix.lon - originLon) * metersPerDegreeLon);
        float zAbs = (float)((fix.lat - originLat) * MetersPerDegreeLat);
        float y = useAltitude ? (float)(fix.alt - _originAlt) : transform.position.y;

        // Rotate the absolute (compass-aligned) offset into the current
        // reset frame, so position stays consistent with whatever direction
        // was set as "forward" at the last reset.
        Vector3 rotated = Quaternion.Euler(0, -_worldRotationOffsetDeg, 0) * new Vector3(xAbs, y, zAbs);

        // Set directly the instant a fix arrives - lowest possible latency.
        transform.position = rotated;

        if (useHeadingRotation)
            _headingDeg = (float)fix.heading;
    }

    // Only while fixes have stopped, since HandleFix would overwrite the position
    // on the next one anyway. Reaching this through _headingDeg rather than
    // setting the rotation means the turn runs through the same smoothing and
    // reset frame as the IMU, so "in front of the player" keeps working.
    private void DriveWithKeyboard()
    {
        var keyboard = Keyboard.current;
        bool offline = _lastFixProcessedAt < 0f || Time.time - _lastFixProcessedAt > offlineAfterSeconds;

        if (!keyboardWhenOffline || keyboard == null || !offline)
            return;

        float turn = (keyboard.rightArrowKey.isPressed ? 1f : 0f) - (keyboard.leftArrowKey.isPressed ? 1f : 0f);
        float advance = (keyboard.upArrowKey.isPressed ? 1f : 0f) - (keyboard.downArrowKey.isPressed ? 1f : 0f);

        _headingDeg += turn * keyboardTurnSpeed * Time.deltaTime;

        // Along the heading rather than transform.forward, which lags behind it
        // while the turn smooths in, so the path would curve after letting go.
        Vector3 facing = Quaternion.Euler(0, _headingDeg - _worldRotationOffsetDeg, 0) * Vector3.forward;
        float speed = keyboardSpeed * (keyboard.leftShiftKey.isPressed ? keyboardBoostMultiplier : 1f);
        transform.position += facing * advance * speed * Time.deltaTime;
    }

    private void Update()
    {
        DriveWithKeyboard();

        if (useHeadingRotation)
        {
            // Same reset frame HandleFix puts position in - see HandleReset.
            Quaternion targetRotation = Quaternion.Euler(0, _headingDeg - _worldRotationOffsetDeg, 0);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotateSpeed * Time.deltaTime);
        }
    }
}
