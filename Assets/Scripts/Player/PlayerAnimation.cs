using UnityEngine;

namespace PassingOverIt.Player
{
    /// <summary>
    /// Drives the PandaChibi Animator parameters from PlayerController state.
    /// The owner uses input/physics state directly; remote copies estimate speed and
    /// vertical motion from their synced position, since they have no input or simulation.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(PlayerController))]
    public class PlayerAnimation : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private PlayerController controller;
        [SerializeField] private Animator animator;

        [Header("Settings")]
        [Tooltip("How fast the Speed parameter ramps up/down. Increase for snappier transitions.")]
        [SerializeField] private float speedSmoothRate = 10f;

        private const float RemoteFallThreshold = 0.1f;
        private const string JumpStartState = "Jump_Start";

        private static readonly int SpeedHash          = Animator.StringToHash("Speed");
        private static readonly int IsGroundedHash     = Animator.StringToHash("IsGrounded");
        private static readonly int IsJumpingHash      = Animator.StringToHash("IsJumping");
        private static readonly int IsFallingHash      = Animator.StringToHash("IsFalling");
        private static readonly int IsDivingHash       = Animator.StringToHash("IsDiving");
        private static readonly int IsDashingHash      = Animator.StringToHash("IsDashing");
        private static readonly int KnockedBackHash    = Animator.StringToHash("KnockedBack");

        private static readonly int DashTriggerHash    = Animator.StringToHash("Dash");
        private static readonly int DiveTriggerHash    = Animator.StringToHash("Dive");
        private static readonly int ExplodeTriggerHash = Animator.StringToHash("Explode");
        private static readonly int LandTriggerHash    = Animator.StringToHash("Land");

        private static readonly int DiveGetUpSpeedHash      = Animator.StringToHash("DiveGetUpSpeed");
        private static readonly int ExplosionGetUpSpeedHash = Animator.StringToHash("ExplosionGetUpSpeed");

        // Last values written, to skip redundant Animator writes.
        private float _lastSpeed = -1f;
        private bool _lastGrounded, _lastJumping, _lastFalling, _lastDiving, _lastDashing, _lastKnockedBack;

        private float _smoothedSpeed;

        // Position-derived velocity for remote players.
        private Vector3 _lastPosition;
        private Vector3 _estimatedVelocity;

        private void Awake()
        {
            if (controller == null)
                Debug.LogError($"[PlayerAnimation] Missing 'controller' reference on '{name}'. Assign it in the Inspector.", this);

            if (animator == null)
                Debug.LogError($"[PlayerAnimation] Missing 'animator' reference on '{name}'. Assign it in the Inspector.", this);

            if (controller == null || animator == null)
            {
                enabled = false;
                return;
            }

            // CharacterController.Move() must be the only thing moving the player.
            animator.applyRootMotion = false;

            ApplyAnimSpeeds();
        }

        /// <summary>Applies configured animation speed multipliers to Animator parameters.</summary>
        public void ApplyAnimSpeeds()
        {
            if (animator == null || controller == null) return;

            animator.SetFloat(DiveGetUpSpeedHash, controller.DiveGetUpAnimSpeed);
            animator.SetFloat(ExplosionGetUpSpeedHash, controller.ExplosionGetUpAnimSpeed);
        }

        private void OnEnable() => _lastPosition = transform.position;

        /// <summary>Starts the jump animation. Called locally on jump and via RPC on observers.</summary>
        public void PlayJumpAnimation()
        {
            if (animator == null) return;

            animator.ResetTrigger(LandTriggerHash);
            animator.Play(JumpStartState, 0, 0f);
            SetBool(IsFallingHash, false, ref _lastFalling);
            SetBool(IsGroundedHash, false, ref _lastGrounded);
        }

        /// <summary>Triggers the land animation on high-velocity impact.</summary>
        public void PlayLandAnimation()
        {
            if (animator == null) return;

            animator.SetTrigger(LandTriggerHash);
        }

        /// <summary>Triggers the dash animation. Resets dive trigger to ensure mutual exclusion.</summary>
        public void PlayDashAnimation()
        {
            if (animator == null) return;

            animator.ResetTrigger(DiveTriggerHash);
            animator.ResetTrigger(LandTriggerHash);
            animator.SetTrigger(DashTriggerHash);
        }

        /// <summary>Triggers the dive animation. Resets dash trigger to ensure mutual exclusion.</summary>
        public void PlayDiveAnimation()
        {
            if (animator == null) return;

            ApplyAnimSpeeds();
            animator.ResetTrigger(DashTriggerHash);
            animator.ResetTrigger(LandTriggerHash);
            animator.SetTrigger(DiveTriggerHash);
        }

        /// <summary>Triggers the explosion knock-back animation and updates KnockedBack state.</summary>
        public void PlayExplosionAnimation(bool isKnockedBack)
        {
            if (animator == null) return;

            ApplyAnimSpeeds();
            SetBool(KnockedBackHash, isKnockedBack, ref _lastKnockedBack);
            if (isKnockedBack)
            {
                animator.ResetTrigger(DashTriggerHash);
                animator.ResetTrigger(DiveTriggerHash);
                animator.ResetTrigger(LandTriggerHash);
                animator.SetTrigger(ExplodeTriggerHash);
            }
        }

        private void Update()
        {
            if (animator == null) return;

            bool isDriver = controller.IsLocalDriver;
            if (!isDriver)
                EstimateVelocity();

            UpdateSpeed(isDriver);

            SetBool(IsGroundedHash,  controller.IsGrounded,            ref _lastGrounded);
            SetBool(IsJumpingHash,   controller.IsJumping,             ref _lastJumping);
            SetBool(IsFallingHash,   IsFalling(isDriver),               ref _lastFalling);
            SetBool(IsDivingHash,    controller.IsDiving,              ref _lastDiving);
            SetBool(IsDashingHash,   controller.IsDashing,             ref _lastDashing);
            SetBool(KnockedBackHash, controller.IsKnockedBack,         ref _lastKnockedBack);
        }

        private void EstimateVelocity()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            _estimatedVelocity = (transform.position - _lastPosition) / dt;
            _lastPosition = transform.position;
        }

        private void UpdateSpeed(bool isDriver)
        {
            // Input magnitude for the owner (landing drift won't pollute Speed);
            // synced horizontal movement for remote players.
            float target = isDriver
                ? controller.MoveInputMagnitude
                : new Vector2(_estimatedVelocity.x, _estimatedVelocity.z).magnitude / controller.MoveSpeed;

            _smoothedSpeed = Mathf.MoveTowards(_smoothedSpeed, Mathf.Clamp01(target), speedSmoothRate * Time.deltaTime);

            if (Mathf.Approximately(_smoothedSpeed, _lastSpeed)) return;

            animator.SetFloat(SpeedHash, _smoothedSpeed);
            _lastSpeed = _smoothedSpeed;
        }

        private bool IsFalling(bool isDriver)
        {
            if (isDriver)
                return controller.IsFalling;

            return !controller.IsGrounded
                && !controller.IsDiving
                && _estimatedVelocity.y < -RemoteFallThreshold;
        }

        private void SetBool(int hash, bool value, ref bool lastValue)
        {
            if (value == lastValue) return;

            animator.SetBool(hash, value);
            lastValue = value;
        }
    }
}