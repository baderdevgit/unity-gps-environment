using System.Collections.Generic;
using UnityEngine;

// Debug-only tool: attach to any GameObject in a scene with a DataReceiver,
// and it instantiates a fresh prefab at every incoming GPS fix - no
// buffering, no interpolation, no reset-framing, just the raw fix applied
// immediately. Useful for isolating whether GpsPositioner's buffering/
// interpolation logic is where a "stops moving" bug lives: if markers here
// keep appearing smoothly and in the right place while the main character
// (driven by GpsPositioner) still freezes, the bug is in GpsPositioner, not
// in DataReceiver or the raw fix data itself.
public class GpsFixMarkerSpawner : MonoBehaviour
{
    [SerializeField] private DataReceiver receiver;
    [SerializeField] private GameObject markerPrefab;

    [Tooltip("If true, the first fix received becomes the origin (0,0,0). " +
             "If false, originLat/originLon below are used instead.")]
    [SerializeField] private bool useFirstFixAsOrigin = true;
    [SerializeField] private double originLat;
    [SerializeField] private double originLon;

    [Tooltip("Use fix.alt for height instead of a fixed Y.")]
    [SerializeField] private bool useAltitude = false;
    [SerializeField] private float fixedY = 0f;

    [Tooltip("Oldest markers are destroyed past this count, so a long debug " +
             "session doesn't leak GameObjects forever. 0 = unlimited.")]
    [SerializeField] private int maxMarkers = 500;

    private const double MetersPerDegreeLat = 111320.0;

    private bool _originSet;
    private double _originAlt;
    private readonly Queue<GameObject> _markers = new Queue<GameObject>();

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
            receiver.OnGpsFixReceived += HandleFix;
    }

    private void OnDisable()
    {
        if (receiver != null)
            receiver.OnGpsFixReceived -= HandleFix;
    }

    private void HandleFix(GpsData fix)
    {
        if (!_originSet)
        {
            originLat = fix.lat;
            originLon = fix.lon;
            _originAlt = fix.alt;
            _originSet = true;
        }

        double metersPerDegreeLon = MetersPerDegreeLat * Mathf.Cos((float)(originLat * Mathf.Deg2Rad));
        float x = (float)((fix.lon - originLon) * metersPerDegreeLon);
        float z = (float)((fix.lat - originLat) * MetersPerDegreeLat);
        float y = useAltitude ? (float)(fix.alt - _originAlt) : fixedY;

        if (markerPrefab == null)
        {
            Debug.LogWarning($"GpsFixMarkerSpawner: no markerPrefab assigned - fix #{fix.seq} at ({x:F2}, {z:F2}) not spawned.");
            return;
        }

        var marker = Instantiate(markerPrefab, new Vector3(x, y, z), Quaternion.identity);
        marker.name = $"Fix_{fix.seq}";
        Debug.Log($"GpsFixMarkerSpawner: spawned marker for fix #{fix.seq} at ({x:F2}, {y:F2}, {z:F2}).");

        _markers.Enqueue(marker);
        if (maxMarkers > 0)
        {
            while (_markers.Count > maxMarkers)
                Destroy(_markers.Dequeue());
        }
    }
}
