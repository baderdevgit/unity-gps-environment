using UnityEngine;
using UnityEngine.InputSystem;

namespace ReplaySystem
{
    public enum CameraEase { Linear, EaseIn, EaseOut, EaseInOut }

    /// <summary>
    /// Spectator-style fly camera, fully decoupled from any tracked/replayed
    /// object. Hold the right mouse button to look around; WASD/QE to move;
    /// Shift to boost; scroll to adjust move speed. Requires the Input System package.
    ///
    /// Also supports a scripted two-point camera move (SetPointA/SetPointB/
    /// PlayMove) - entirely separate from ScenePlayback's timeline, since
    /// this camera was already fully decoupled from it. Manual input during
    /// a move cancels it immediately rather than fighting the tween.
    /// </summary>
    public class FreeFlyCamera : MonoBehaviour
    {
        public float moveSpeed = 8f;
        public float boostMultiplier = 3f;
        public float lookSensitivity = 0.15f;
        public float minMoveSpeed = 0.5f;
        public float maxMoveSpeed = 100f;

        [Header("Scripted Camera Move")]
        public float moveDuration = 2f;
        public CameraEase moveEase = CameraEase.EaseInOut;

        private float _yaw;
        private float _pitch;

        private bool _hasPointA, _hasPointB;
        private Vector3 _pointAPos, _pointBPos;
        private float _pointAYaw, _pointAPitch, _pointBYaw, _pointBPitch;
        private float _moveT;

        public bool HasPointA => _hasPointA;
        public bool HasPointB => _hasPointB;
        public bool IsMoving { get; private set; }

        private void Start()
        {
            var e = transform.eulerAngles;
            _yaw = e.y;
            _pitch = e.x;
        }

        public void SetPointA()
        {
            _pointAPos = transform.position;
            _pointAYaw = _yaw;
            _pointAPitch = _pitch;
            _hasPointA = true;
        }

        public void SetPointB()
        {
            _pointBPos = transform.position;
            _pointBYaw = _yaw;
            _pointBPitch = _pitch;
            _hasPointB = true;
        }

        public void PlayMove()
        {
            if (!_hasPointA || !_hasPointB) return;
            transform.position = _pointAPos;
            _yaw = _pointAYaw;
            _pitch = _pointAPitch;
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _moveT = 0f;
            IsMoving = true;
        }

        public void StopMove() => IsMoving = false;

        private static float ApplyEase(float t, CameraEase ease)
        {
            switch (ease)
            {
                case CameraEase.EaseIn: return t * t;
                case CameraEase.EaseOut: return 1f - (1f - t) * (1f - t);
                case CameraEase.EaseInOut: return t * t * (3f - 2f * t); // smoothstep
                default: return t; // Linear
            }
        }

        private void Update()
        {
            var mouse = Mouse.current;
            var keyboard = Keyboard.current;
            if (mouse == null || keyboard == null) return;

            if (IsMoving)
            {
                bool manualInput = mouse.rightButton.isPressed || Mathf.Abs(mouse.scroll.ReadValue().y) > 0.01f ||
                    keyboard.wKey.isPressed || keyboard.sKey.isPressed || keyboard.aKey.isPressed ||
                    keyboard.dKey.isPressed || keyboard.eKey.isPressed || keyboard.qKey.isPressed;

                if (manualInput)
                {
                    // Touching the controls hands control back immediately
                    // rather than fighting the scripted move.
                    IsMoving = false;
                }
                else
                {
                    _moveT += Time.deltaTime / Mathf.Max(0.01f, moveDuration);
                    float t = ApplyEase(Mathf.Clamp01(_moveT), moveEase);
                    transform.position = Vector3.Lerp(_pointAPos, _pointBPos, t);
                    _yaw = Mathf.LerpAngle(_pointAYaw, _pointBYaw, t);
                    _pitch = Mathf.Lerp(_pointAPitch, _pointBPitch, t);
                    transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

                    if (_moveT >= 1f)
                        IsMoving = false;
                    return;
                }
            }

            if (mouse.rightButton.isPressed)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Vector2 delta = mouse.delta.ReadValue();
                _yaw += delta.x * lookSensitivity;
                _pitch -= delta.y * lookSensitivity;
                _pitch = Mathf.Clamp(_pitch, -89f, 89f);
                transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            }
            else
            {
                Cursor.lockState = CursorLockMode.None;
            }

            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f)
                moveSpeed = Mathf.Clamp(moveSpeed + scroll * 0.02f, minMoveSpeed, maxMoveSpeed);

            Vector3 dir = Vector3.zero;
            if (keyboard.wKey.isPressed) dir += transform.forward;
            if (keyboard.sKey.isPressed) dir -= transform.forward;
            if (keyboard.dKey.isPressed) dir += transform.right;
            if (keyboard.aKey.isPressed) dir -= transform.right;
            if (keyboard.eKey.isPressed) dir += Vector3.up;
            if (keyboard.qKey.isPressed) dir -= Vector3.up;

            float speed = moveSpeed * (keyboard.leftShiftKey.isPressed ? boostMultiplier : 1f);
            transform.position += dir.normalized * speed * Time.deltaTime;
        }
    }
}
