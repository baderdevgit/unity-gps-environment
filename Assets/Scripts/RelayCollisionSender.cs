using System.Net.Sockets;
using System.Text;
using UnityEngine;

// Tells the server whether the character is colliding with anything, which it
// passes on to the ESP32's relays. Adds itself on entering Play mode.
//
// Repeated on a timer as well as sent on each change. The server treats silence
// as "off", so if Unity stops or crashes the relays can't be left on.
public class RelayCollisionSender : MonoBehaviour
{
    private const int ServerPort = 5004;
    private const float RepeatSeconds = 0.1f;

    private UdpClient _client;
    private bool _lastState;
    private float _nextSend;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureInScene()
    {
        if (FindObjectOfType<DataReceiver>() != null && FindObjectOfType<RelayCollisionSender>() == null)
            new GameObject("RelayCollisionSender").AddComponent<RelayCollisionSender>();
    }

    private void OnEnable()
    {
        _client = new UdpClient();
        _client.Connect("127.0.0.1", ServerPort);
    }

    private void OnDisable()
    {
        Send(false);
        _client.Close();
        _client = null;
    }

    private void Update()
    {
        // A replayed character walking through replayed walls is playback, not
        // something happening to the person wearing the relays.
        bool colliding = !ReplaySystem.ScenePlayback.IsPlayingBack && ColliderOutline.AnyColliding;

        if (colliding == _lastState && Time.unscaledTime < _nextSend)
            return;

        Send(colliding);
    }

    private void Send(bool colliding)
    {
        _lastState = colliding;
        _nextSend = Time.unscaledTime + RepeatSeconds;

        byte[] message = Encoding.ASCII.GetBytes(colliding ? "1" : "0");
        try
        {
            _client.Send(message, message.Length);
        }
        catch (SocketException)
        {
            // Sending to a closed local port can surface here while the server
            // is down. Nothing to do: the next send tries again.
        }
    }
}
