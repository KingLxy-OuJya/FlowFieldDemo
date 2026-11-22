using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Movement driver for the Noire (诺瓦露) character. There is no walk: any input plays the
/// game run animation (Noire_GameRun_004). Uses the Input System package because this
/// project has the legacy input manager disabled.
///
/// WASD / arrow keys to move. The Animator receives one parameter:
///   Speed : horizontal speed normalised to moveSpeed (0 = Idle, 1 = full run)
/// Motion is driven by the CharacterController; the run clip itself is in-place.
/// Disable or remove this component if you drive the Animator from your own game code.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterController))]
public class NoireMoveDemo : MonoBehaviour
{
    [Header("Animation")]
    public Animator animator;

    [Tooltip("Ground speed matched to the 0.7 s run cycle (measured stride 0.76 m => ~2.2 m/s).")]
    public float moveSpeed = 2.2f;

    [Header("Motion")]
    public float acceleration = 22f;
    public float turnSpeed = 14f;

    [Header("Facing")]
    [Tooltip("Extra yaw applied when turning, in case the model does not face +Z.")]
    public float modelYawOffset = 0f;

    [Tooltip("Used to make movement camera relative. Falls back to world axes.")]
    public Transform cameraTransform;

    private CharacterController _controller;
    private Vector3 _horizontalVelocity;
    private static readonly int SpeedId = Animator.StringToHash("Speed");

    private void Awake()
    {
        _controller = GetComponent<CharacterController>();
        if (animator == null)
            animator = GetComponentInChildren<Animator>();
        if (cameraTransform == null && Camera.main != null)
            cameraTransform = Camera.main.transform;
    }

    private void Update()
    {
        Vector2 input = Vector2.zero;
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) input.y += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) input.y -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) input.x += 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) input.x -= 1f;
        }

        if (input.sqrMagnitude > 1f)
            input.Normalize();

        Vector3 direction = CameraRelative(input);
        Vector3 targetVelocity = direction * moveSpeed;

        _horizontalVelocity = Vector3.MoveTowards(
            _horizontalVelocity, targetVelocity, acceleration * Time.deltaTime);

        // SimpleMove applies gravity and returns collision flags.
        _controller.SimpleMove(_horizontalVelocity);

        if (direction.sqrMagnitude > 0.0001f && turnSpeed > 0f)
        {
            Quaternion target = Quaternion.LookRotation(direction, Vector3.up) *
                                Quaternion.Euler(0f, modelYawOffset, 0f);
            transform.rotation = Quaternion.Slerp(
                transform.rotation, target, turnSpeed * Time.deltaTime);
        }

        if (animator != null)
        {
            float speed01 = _horizontalVelocity.magnitude / Mathf.Max(moveSpeed, 0.0001f);
            animator.SetFloat(SpeedId, speed01);
        }
    }

    private Vector3 CameraRelative(Vector2 input)
    {
        Vector3 forward = Vector3.forward;
        Vector3 right = Vector3.right;

        if (cameraTransform != null)
        {
            // A straight top-down camera has no usable ground-plane forward, so fall back
            // to the camera's up vector, which still maps to "screen up" on the ground.
            forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f)
                forward = Vector3.ProjectOnPlane(cameraTransform.up, Vector3.up);
            right = Vector3.ProjectOnPlane(cameraTransform.right, Vector3.up);
            if (right.sqrMagnitude < 0.01f)
                right = Vector3.Cross(Vector3.up, forward);
            right.y = 0f;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            if (right.sqrMagnitude < 0.0001f) right = Vector3.right;
            forward.Normalize();
            right.Normalize();
        }

        return right * input.x + forward * input.y;
    }
}
