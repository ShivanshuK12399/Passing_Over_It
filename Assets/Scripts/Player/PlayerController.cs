using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using PassingOverIt.Arena;
using PassingOverIt.Bomb;

namespace PassingOverIt.Player
{
    /// <summary>
    /// Fish-Net player controller: locomotion, jump, dash, dive and Cinemachine camera setup.
    /// The owner simulates from input; remote copies get transforms from NetworkTransform
    /// and one-shot actions (jump/dash/dive) via RPCs.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public class PlayerController : NetworkBehaviour
    {
        [Header("Movement")]
        [SerializeField] private float moveSpeed = 5f;
        [SerializeField] private float turnSpeed = 15f;
        [SerializeField] private float jumpHeight = 20f;   // Used as the initial jump velocity.
        [SerializeField] private float jumpGravity = -80f;
        [SerializeField] private float fallGravity = -100f;
        [SerializeField] private float groundedGravity = -10f;

        [Header("Run Start Inertia")]
        [Tooltip("Duration in seconds to ease from rest to full move speed when starting to run on the ground (0 disables).")]
        [SerializeField, Min(0f)] private float runStartDuration = 0.2f;
        [Tooltip("Speed multiplier curve (0 to 1) evaluated over Run Start Duration. Ease-in gives a subtle inertia pause before accelerating.")]
        [SerializeField] private AnimationCurve runStartCurve = new AnimationCurve(
            new Keyframe(0f, 0f, 0f, 0f),
            new Keyframe(1f, 1f, 2f, 0f)
        );

        [Header("Landing Deceleration")]
        [Tooltip("Speed multiplier applied immediately upon landing from a jump/fall (e.g. 0.75 = 75% speed).")]
        [SerializeField, Range(0.1f, 1f)] private float landingSpeedMultiplier = 0.75f;
        [Tooltip("Duration in seconds to smoothly recover back to 100% running speed.")]
        [SerializeField, Min(0.05f)] private float landingRecoveryDuration = 0.45f;
        [Tooltip("If true, dashing is disabled while recovering from landing deceleration.")]
        [SerializeField] private bool disableDashDuringLanding = true;
        [Tooltip("Minimum downward vertical velocity magnitude (m/s) required to trigger landing deceleration and impact animation.")]
        [SerializeField] private float minVerticalSpeedForLanding = 22f;

        [Header("Debugging Tools")]
        [Tooltip("If true, prints the landing velocity magnitude to the Console upon landing.")]
        [SerializeField] private bool printLandingVelocity = false;

        [Header("Dash")]
        [SerializeField] private float dashSpeed = 20f;
        [SerializeField] private float dashDuration = 0.3f;
        [SerializeField] private float dashCooldown = 1.5f;

        [Header("Dive")]
        [SerializeField] private float diveDistance = 12f; // Target horizontal dive speed.
        [Tooltip("Upward vertical velocity applied when starting a dive (0 keeps existing vertical velocity).")]
        [SerializeField, Min(0f)] private float diveUpwardForce = 8f;
        [SerializeField] private float diveGravity = -20f;
        [SerializeField] private float diveSlideDuration = 1.0f; // Belly slide duration slowing down to stop.
        [SerializeField, Min(0.1f)] private float diveGetUpAnimSpeed = 1f; // Speed multiplier for Dive_GetUp animation.

        [Header("Character Controller")]
        [SerializeField] private float normalControllerHeight = 2f;
        [SerializeField] private float diveControllerHeight = 1f;
        [SerializeField] private LayerMask groundLayerMask = ~0;
        [SerializeField] private LayerMask playerLayerMask = ~0;

        [Header("Explosion Knockback")]
        [SerializeField] private float knockbackVerticalForce = 15f;
        [SerializeField] private float knockbackHorizontalSpeed = 8.5f;
        [SerializeField] private float knockbackGravity = -25f;
        [SerializeField] private float slideInitialSpeed = 4f;
        [SerializeField] private float slideDuration = 1.0f;
        [SerializeField, Min(0.1f)] private float explosionGetUpAnimSpeed = 1f; // Speed multiplier for Explosion_GetUp animation.

        [Header("Camera")]
        public CinemachineCamera freeLookCam;
        [SerializeField] private float normalDamping = 1f;
        [SerializeField] private float dashDamping = 0f;

        [Header("Camera Dead Zone")]
        [Tooltip("World-space offset from player root (feet) to the camera's center anchor (chest/neck height).")]
        [SerializeField] private Vector3 cameraTargetOffset = new Vector3(0f, 1f, 0f);
        [SerializeField] private bool useDeadZone = true;
        [Tooltip("Half-extents of the dead zone (X: horizontal, Y: vertical, Z: depth).")]
        [SerializeField] private Vector3 deadZoneSize = new Vector3(2f, 1.5f, 2f);
        [Tooltip("Snap the camera target to the player anchor while dashing.")]
        [SerializeField] private bool snapDeadZoneOnDash = true;
        [Tooltip("Speed at which vertical dead-zone offset smoothly recenters when grounded.")]
        [SerializeField, Min(0.1f)] private float groundedVerticalRecenterSpeed = 6f;
        [SerializeField] private bool showDeadZoneGizmos = true;

        [Header("References")]
        public CharacterController characterController;
        public Transform cam;
        [SerializeField] private PlayerAnimation playerAnimation;

        private const float MoveInputThreshold = 0.1f;
        private const float DiveRotationRate = 8f;
        private const float RecoverRotationRate = 20f;
        private const float RecoverAngleTolerance = 0.5f;
        private const float BaseDiveGetUpClipDuration = 2.8f;       // 80 frames @ 30 fps (Dive_GetUp)
        private const float BaseExplosionGetUpClipDuration = 1.8f;        // 54 frames @ 30 fps (Explosion_GetUp)

        // Input & camera
        private InputSystemActions _inputActions;
        private CinemachineOrbitalFollow _orbitalFollow;
        private CinemachineInputAxisController _axisController;
        private Transform _cameraTargetProxy;
        private Vector3 _normalControllerCenter;
        private bool _isInitialized;

        // Locomotion
        private Vector2 _moveInput;
        private Vector3 _moveDir;
        private bool _isGrounded;
        private bool _wasMoving;
        private float _runStartTimer;

        // Vertical movement
        private float _verticalSpeed;
        private bool _isJumpPressed, _isJumping;

        // Landing deceleration
        private float _landingTimer;
        private bool _wasGrounded = true;

        // Bounce block push
        private Vector3 _bounceVelocity;
        private float _bounceTimer;
        private float _bounceDuration;
        private float _lastBounceTime = -999f;

        // Dash
        private bool _isDashing, _canDash = true;
        private float _dashTimer, _dashCooldownTimer;
        private Vector3 _dashDir;

        // Dive
        public enum DivePhase
        {
            None,
            Airborne,
            Sliding,
            GettingUp
        }

        private DivePhase _divePhase = DivePhase.None;
        private bool _isDiving, _canDive = true, _isRecoveringRotation;
        private float _currentDiveSpeed, _currentDiveSlideSpeed, _diveTimer;
        private Vector3 _diveDir;

        // Explosion Knockback
        private enum KnockbackPhase
        {
            None,
            Airborne,
            Sliding,
            GettingUp
        }

        private KnockbackPhase _knockbackPhase = KnockbackPhase.None;
        private Vector3 _knockbackDir;
        private float _currentKnockbackVerticalSpeed;
        private float _currentSlideSpeed;
        private float _knockbackTimer;
        private float _airborneTime;

        // Bomb & Stats
        public readonly SyncVar<int> Kills = new SyncVar<int>();
        public readonly SyncVar<int> Deaths = new SyncVar<int>();
        public readonly SyncVar<bool> IsEliminated = new SyncVar<bool>();

        private readonly Collider[] _passOverlapResults = new Collider[16];

        #region Static Player Registry

        public static readonly System.Collections.Generic.List<PlayerController> AllPlayers = new System.Collections.Generic.List<PlayerController>(16);
        public static readonly System.Collections.Generic.Dictionary<int, PlayerController> PlayersByObjectId = new System.Collections.Generic.Dictionary<int, PlayerController>(16);
        public static PlayerController LocalInstance { get; private set; }

        private void RegisterPlayer()
        {
            if (!AllPlayers.Contains(this))
                AllPlayers.Add(this);

            if (ObjectId >= 0)
                PlayersByObjectId[ObjectId] = this;

            if (IsLocalDriver)
                LocalInstance = this;
        }

        private void UnregisterPlayer()
        {
            AllPlayers.Remove(this);

            if (ObjectId >= 0)
                PlayersByObjectId.Remove(ObjectId);

            if (LocalInstance == this)
                LocalInstance = null;
        }

        #endregion

        #region Public API

        /// <summary>True for the owning client driving local input and simulation.</summary>
        public bool IsLocalDriver => IsOwner;

        public bool IsGrounded => _isGrounded;
        public bool IsJumping => _isJumping;
        public bool IsFalling => !_isGrounded && _verticalSpeed < 0f && !_isDiving;
        public bool IsDiving => _isDiving;
        public bool IsDashing => _isDashing;
        public bool IsKnockedBack => _knockbackPhase != KnockbackPhase.None && _knockbackPhase != KnockbackPhase.GettingUp;
        public float MoveSpeed => moveSpeed;
        public float DiveGetUpAnimSpeed => diveGetUpAnimSpeed;
        public float ExplosionGetUpAnimSpeed => explosionGetUpAnimSpeed;
        public int Score => Kills.Value - Deaths.Value;

        public bool HasBomb => BombManager.Instance != null && BombManager.Instance.CurrentHolderObjectId.Value == ObjectId;

        /// <summary>Local move input magnitude (0-1). Returns 0 while recovering from dive or knockback.</summary>
        public float MoveInputMagnitude
        {
            get
            {
                if (_knockbackPhase != KnockbackPhase.None || _divePhase != DivePhase.None)
                    return 0f;

                float mag = _moveInput.magnitude;
                if (_landingTimer > 0f && mag > 0f)
                {
                    float t = 1f - Mathf.Clamp01(_landingTimer / Mathf.Max(0.01f, landingRecoveryDuration));
                    mag *= Mathf.Lerp(landingSpeedMultiplier, 1f, t);
                }
                return mag;
            }
        }

        #endregion

        #region Lifecycle

        private void Awake()
        {
            if (playerAnimation == null)
                Debug.LogError($"[PlayerController] Missing 'playerAnimation' reference on '{name}'. Assign it in the Inspector.", this);

            if (characterController == null)
                Debug.LogError($"[PlayerController] Missing 'characterController' reference on '{name}'. Assign it in the Inspector.", this);
            else
                _normalControllerCenter = characterController.center;
        }

        private void OnEnable()
        {
            RegisterPlayer();
        }

        private void OnDisable()
        {
            UnregisterPlayer();
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            RegisterPlayer();

            if (IsOwner)
                InitializeLocalPlayer();
        }

        public override void OnStopClient()
        {
            base.OnStopClient();
            if (IsOwner)
                CursorManager.UnlockCursor();
            UnregisterPlayer();
        }

        private void InitializeLocalPlayer()
        {
            if (_isInitialized) return;
            _isInitialized = true;

            _inputActions = new InputSystemActions();
            _inputActions.Player.Enable();
            _inputActions.Player.Jump.started += OnJumpInput;
            _inputActions.Player.Dash.started += OnDashInput;

            SetupCamera();

            GameManager.OnControlModeChanged += HandleControlModeChanged;
            CursorManager.OnCursorLockStateChanged += HandleCursorLockChanged;
            if (GameManager.Instance != null)
                HandleControlModeChanged(GameManager.Instance.UseTouchControls);

            if (CursorManager.ShouldLockCursor())
                CursorManager.LockCursor();
            else
                CursorManager.UnlockCursor();

            UpdateAxisControllerState();
        }

        private void SetupCamera()
        {
            if (cam == null && Camera.main != null)
                cam = Camera.main.transform;

            if (freeLookCam == null)
                freeLookCam = FindFirstObjectByType<CinemachineCamera>();

            if (freeLookCam == null) return;

            _orbitalFollow = freeLookCam.GetComponent<CinemachineOrbitalFollow>();
            _axisController = freeLookCam.GetComponent<CinemachineInputAxisController>();
            UpdateAxisControllerState();

            _cameraTargetProxy = new GameObject($"CameraFollowTarget_{OwnerId}").transform;
            _cameraTargetProxy.position = GetCameraAnchorPosition();
            freeLookCam.Target.TrackingTarget = _cameraTargetProxy;
            SetCameraDamping(normalDamping);
        }

        private void OnDestroy()
        {
            UnregisterPlayer();

            if (!_isInitialized) return;

            GameManager.OnControlModeChanged -= HandleControlModeChanged;
            CursorManager.OnCursorLockStateChanged -= HandleCursorLockChanged;

            _inputActions.Player.Disable();
            _inputActions.Dispose();

            if (IsOwner)
                CursorManager.UnlockCursor();

            if (_cameraTargetProxy != null)
                Destroy(_cameraTargetProxy.gameObject);
        }

        #endregion

        #region Update Loop

        private void Update()
        {
            _isGrounded = CheckIsGrounded();

            bool justLanded = !_wasGrounded && _isGrounded;
            if (justLanded)
            {
                Vector3 horiz = new Vector3(characterController.velocity.x, 0f, characterController.velocity.z);
                float vertical = _verticalSpeed;
                float verticalMag = Mathf.Abs(vertical);
                float horizontal = horiz.magnitude;
                float total = Mathf.Sqrt(horizontal * horizontal + vertical * vertical);
                bool isHardLanding = verticalMag > minVerticalSpeedForLanding;
                bool shouldDecelerate = _divePhase == DivePhase.None && !_isDiving && _knockbackPhase == KnockbackPhase.None && isHardLanding;

                if (isHardLanding && _divePhase == DivePhase.None && !_isDiving && _knockbackPhase == KnockbackPhase.None)
                {
                    playerAnimation?.PlayLandAnimation();
                    ServerLandRpc();
                }

                if (IsLocalDriver && printLandingVelocity)
                {
                    if (isHardLanding)
                        Debug.Log($"Velocity magnitude : {total:F1} (Vertical: {vertical:F1}, Horizontal: {horizontal:F1}) - Deceleration Triggered");
                    else
                        Debug.Log($"Velocity magnitude : {total:F1} (Vertical: {vertical:F1}, Horizontal: {horizontal:F1})");
                }

                if (shouldDecelerate)
                {
                    _landingTimer = landingRecoveryDuration;
                }
            }
            _wasGrounded = _isGrounded;

            if (_knockbackPhase != KnockbackPhase.None)
            {
                HandleKnockback();
                return;
            }

            if (IsEliminated.Value)
                return;

            if (_divePhase != DivePhase.None)
            {
                HandleDive();
                return;
            }

            if (_isDashing)
            {
                HandleDash();
                if (IsLocalDriver)
                    TryHandleMousePassInput();
                return;
            }

            if (IsLocalDriver)
            {
                HandleMovement();
                HandleDashCooldown();
                TryHandleMousePassInput();
            }

            if (_isRecoveringRotation)
                RecoverRotation();
        }

        private void LateUpdate() => UpdateCameraTarget();

        private bool CheckIsGrounded()
        {
            if (characterController.isGrounded)
                return true;

            Vector3 origin = transform.position + Vector3.up * 0.15f;
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 0.35f, groundLayerMask, QueryTriggerInteraction.Ignore))
                return false;

            // Ignore our own colliders.
            return !hit.collider.transform.IsChildOf(transform);
        }

        #endregion

        #region Input

        private void UpdateAxisControllerState()
        {
            if (_axisController == null) return;
            bool isTouch = GameManager.Instance != null && GameManager.Instance.UseTouchControls;
            bool cursorAllowsLook = !CursorManager.IsEnabled || CursorManager.IsCursorLocked;
            _axisController.enabled = !isTouch && cursorAllowsLook;
        }

        private void HandleControlModeChanged(bool isTouchEnabled)
        {
            UpdateAxisControllerState();
        }

        private void HandleCursorLockChanged(bool isLocked)
        {
            UpdateAxisControllerState();
        }

        private void OnJumpInput(InputAction.CallbackContext context)
        {
            if (!_isDiving && !_isDashing && _divePhase == DivePhase.None && _knockbackPhase == KnockbackPhase.None)
                _isJumpPressed = true;
        }

        private bool CanDashAsCurrentRole => HasBomb || (GameManager.Instance != null && GameManager.Instance.UnlockAllButtonsForTesting);
        private bool CanDiveAsCurrentRole => !HasBomb || (GameManager.Instance != null && GameManager.Instance.UnlockAllButtonsForTesting);

        private void TryHandleMousePassInput()
        {
            bool canPass = !CursorManager.IsEnabled || CursorManager.IsCursorLocked;
            if (canPass && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
            {
                TryPassBomb();
            }
        }

        private void OnDashInput(InputAction.CallbackContext context)
        {
            if (!CanDashAsCurrentRole || !_isGrounded || !_canDash || _isDashing || _isDiving || _divePhase != DivePhase.None || _knockbackPhase != KnockbackPhase.None) return;
            if (disableDashDuringLanding && _landingTimer > 0f) return;

            Vector3 dir = GetActionDirection();
            StartDash(dir);
            ServerDashRpc(dir);
        }

        /// <summary>Current move direction, or the facing direction when standing still.</summary>
        private Vector3 GetActionDirection()
        {
            return _moveDir.sqrMagnitude > MoveInputThreshold * MoveInputThreshold
                ? _moveDir.normalized
                : transform.forward;
        }

        #endregion

        #region Locomotion

        private void HandleMovement()
        {
            _moveInput = _inputActions.Player.Move.ReadValue<Vector2>();
            bool isMoving = _moveInput.magnitude >= MoveInputThreshold;

            if (isMoving)
            {
                if (!_wasMoving)
                {
                    _runStartTimer = _isGrounded ? 0f : runStartDuration;
                    _wasMoving = true;
                }

                float targetAngle = CalculateTargetYaw(_moveInput);

                if (!_isRecoveringRotation)
                {
                    Quaternion targetRot = Quaternion.Euler(0f, targetAngle, 0f);
                    transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, turnSpeed * Time.deltaTime);
                }

                _moveDir = Quaternion.Euler(0f, targetAngle, 0f) * Vector3.forward;
            }
            else
            {
                _moveDir = Vector3.zero;
                ResetRunStart();
            }

            float speedMultiplier = 1f;
            if (isMoving && _isGrounded && _runStartTimer < runStartDuration)
            {
                _runStartTimer = Mathf.Min(_runStartTimer + Time.deltaTime, runStartDuration);
                float startProgress = Mathf.Clamp01(_runStartTimer / runStartDuration);
                speedMultiplier *= runStartCurve.Evaluate(startProgress);
            }

            if (_landingTimer > 0f)
            {
                _landingTimer -= Time.deltaTime;
                float t = 1f - Mathf.Clamp01(_landingTimer / Mathf.Max(0.01f, landingRecoveryDuration));
                speedMultiplier *= Mathf.Lerp(landingSpeedMultiplier, 1f, t);
            }

            Vector3 velocity = _moveDir * (moveSpeed * speedMultiplier) + Vector3.up * UpdateVerticalSpeed();

            if (_bounceTimer > 0f)
            {
                _bounceTimer -= Time.deltaTime;
                float bounceFactor = _bounceDuration > 0.001f ? Mathf.Clamp01(_bounceTimer / _bounceDuration) : 0f;
                velocity += _bounceVelocity * bounceFactor;
            }

            characterController.Move(velocity * Time.deltaTime);
        }

        private float CalculateTargetYaw(Vector2 input)
        {
            float camY = cam != null ? cam.eulerAngles.y : 0f;
            return Mathf.Atan2(input.x, input.y) * Mathf.Rad2Deg + camY;
        }

        private bool TryGetMoveInputYaw(out float targetYaw)
        {
            targetYaw = 0f;
            if (!IsLocalDriver || _inputActions == null)
                return false;

            _moveInput = _inputActions.Player.Move.ReadValue<Vector2>();
            if (_moveInput.magnitude < MoveInputThreshold)
                return false;

            targetYaw = CalculateTargetYaw(_moveInput);
            return true;
        }

        private void ResetRunStart()
        {
            _wasMoving = false;
            _runStartTimer = 0f;
        }

        private void SkipRunStart()
        {
            _wasMoving = true;
            _runStartTimer = runStartDuration;
        }

        /// <summary>Applies gravity, and resolves buffered jump input into a jump (grounded) or dive (airborne).</summary>
        private float UpdateVerticalSpeed()
        {
            if (_isGrounded)
            {
                if (_verticalSpeed < 0f)
                    _verticalSpeed = groundedGravity;

                _isJumping = false;
                if (_divePhase == DivePhase.None)
                    _canDive = true;

                if (_isJumpPressed)
                    StartJump();
            }
            else
            {
                float gravity = _verticalSpeed > 0f ? jumpGravity : fallGravity;
                _verticalSpeed += gravity * Time.deltaTime;

                if (_isJumping && _verticalSpeed < jumpHeight)
                    _isJumping = false;

                // A second jump press while airborne triggers a dive (runners only, unless testing unlock is enabled).
                if (_isJumpPressed && _canDive && _divePhase == DivePhase.None && CanDiveAsCurrentRole)
                    StartDive();
            }

            _isJumpPressed = false;
            return _verticalSpeed;
        }

        private void RecoverRotation()
        {
            Quaternion upright = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            transform.rotation = Quaternion.Slerp(transform.rotation, upright, RecoverRotationRate * Time.deltaTime);

            if (Quaternion.Angle(transform.rotation, upright) < RecoverAngleTolerance)
                _isRecoveringRotation = false;
        }

        #endregion

        #region Jump

        private void StartJump()
        {
            _verticalSpeed = jumpHeight;
            _isJumping = true;
            _canDash = false;
            _landingTimer = 0f;
            _runStartTimer = runStartDuration;

            playerAnimation?.PlayJumpAnimation();
            ServerJumpRpc();
        }

        [ServerRpc]
        private void ServerJumpRpc() => ObserversJumpRpc();

        [ObserversRpc(ExcludeOwner = true)]
        private void ObserversJumpRpc() => playerAnimation?.PlayJumpAnimation();

        [ServerRpc]
        private void ServerLandRpc() => ObserversLandRpc();

        [ObserversRpc(ExcludeOwner = true)]
        private void ObserversLandRpc() => playerAnimation?.PlayLandAnimation();

        #endregion

        #region Dash

        private void StartDash(Vector3 dir)
        {
            _isDashing = true;
            _canDash = false;
            _dashTimer = dashDuration;
            _dashDir = dir;
            _landingTimer = 0f;

            SetCameraDamping(dashDamping);
            playerAnimation?.PlayDashAnimation();
        }

        private void HandleDash()
        {
            characterController.Move(_dashDir * dashSpeed * Time.deltaTime);

            _dashTimer -= Time.deltaTime;
            if (_dashTimer > 0f) return;

            _isDashing = false;
            _dashCooldownTimer = dashCooldown;
            SkipRunStart();
            SetCameraDamping(normalDamping);
        }

        private void HandleDashCooldown()
        {
            if (_canDash) return;

            _dashCooldownTimer -= Time.deltaTime;
            if (_dashCooldownTimer <= 0f && _isGrounded)
                _canDash = true;
        }

        [ServerRpc]
        private void ServerDashRpc(Vector3 dir)
        {
            if (!CanDashAsCurrentRole) return;
            ObserversDashRpc(dir);
        }

        [ObserversRpc(ExcludeOwner = true)]
        private void ObserversDashRpc(Vector3 dir) => StartDash(dir);

        #endregion

        #region Dive

        private void StartDive()
        {
            Vector3 dir = GetActionDirection();
            BeginDive(dir);
            ServerDiveRpc(dir);
        }

        private void BeginDive(Vector3 dir)
        {
            _divePhase = DivePhase.Airborne;
            _isDiving = true;
            _canDive = false;
            _isJumpPressed = false;
            _isDashing = false;

            SetControllerHeight(diveControllerHeight);

            _diveDir = dir;
            _currentDiveSpeed = diveDistance;
            if (diveUpwardForce > 0f)
                _verticalSpeed = diveUpwardForce;
            _landingTimer = 0f;

            playerAnimation?.PlayDiveAnimation();
        }

        private void HandleDive()
        {
            switch (_divePhase)
            {
                case DivePhase.Airborne:
                    _verticalSpeed += diveGravity * Time.deltaTime;

                    Vector3 airVelocity = _diveDir * _currentDiveSpeed + Vector3.up * _verticalSpeed;
                    characterController.Move(airVelocity * Time.deltaTime);

                    Quaternion pitched = Quaternion.LookRotation(_diveDir + Vector3.down * 0.5f);
                    transform.rotation = Quaternion.Lerp(transform.rotation, pitched, DiveRotationRate * Time.deltaTime);

                    if (CheckIsGrounded())
                    {
                        _divePhase = DivePhase.Sliding;
                        _currentDiveSlideSpeed = _currentDiveSpeed;
                        _diveTimer = diveSlideDuration;
                        _verticalSpeed = groundedGravity;
                    }
                    break;

                case DivePhase.Sliding:
                    _diveTimer -= Time.deltaTime;
                    float slideProgress = Mathf.Clamp01(1f - (_diveTimer / diveSlideDuration));
                    _currentDiveSlideSpeed = Mathf.Lerp(diveDistance, 0f, slideProgress);

                    Vector3 slideVelocity = (_diveDir * _currentDiveSlideSpeed) + (Vector3.up * groundedGravity);
                    characterController.Move(slideVelocity * Time.deltaTime);

                    Vector3 currentEuler = transform.eulerAngles;
                    float pitchX = Mathf.LerpAngle(currentEuler.x, 0f, DiveRotationRate * Time.deltaTime);
                    float rollZ = Mathf.LerpAngle(currentEuler.z, 0f, DiveRotationRate * Time.deltaTime);
                    float yawY = TryGetMoveInputYaw(out float slideTargetYaw)
                        ? Mathf.LerpAngle(currentEuler.y, slideTargetYaw, turnSpeed * Time.deltaTime)
                        : currentEuler.y;
                    transform.rotation = Quaternion.Euler(pitchX, yawY, rollZ);

                    if (_diveTimer <= 0f)
                    {
                        _isDiving = false;
                        _divePhase = DivePhase.GettingUp;
                        _diveTimer = BaseDiveGetUpClipDuration / Mathf.Max(0.1f, diveGetUpAnimSpeed);
                    }
                    break;

                case DivePhase.GettingUp:
                    _diveTimer -= Time.deltaTime;

                    characterController.Move(Vector3.up * (groundedGravity * Time.deltaTime));

                    if (_diveTimer <= 0f)
                    {
                        EndDive();
                    }
                    break;
            }
        }

        private void EndDive()
        {
            _divePhase = DivePhase.None;
            _isDiving = false;
            _canDive = true;
            _verticalSpeed = 0f;
            _isRecoveringRotation = true;
            SetControllerHeight(normalControllerHeight);
            ResetRunStart();
        }

        private void SetControllerHeight(float height)
        {
            if (characterController == null) return;

            float bottomY = _normalControllerCenter.y - normalControllerHeight * 0.5f;
            characterController.height = height;
            Vector3 center = _normalControllerCenter;
            center.y = bottomY + height * 0.5f;
            characterController.center = center;
        }

        [ServerRpc]
        private void ServerDiveRpc(Vector3 dir)
        {
            if (!CanDiveAsCurrentRole) return;
            ObserversDiveRpc(dir);
        }

        [ObserversRpc(ExcludeOwner = true)]
        private void ObserversDiveRpc(Vector3 dir) => BeginDive(dir);

        #endregion

        #region Camera

        private void SetCameraDamping(float value)
        {
            if (_orbitalFollow != null)
                _orbitalFollow.TrackerSettings.PositionDamping = Vector3.one * value;
        }

        private Vector3 GetCameraAnchorPosition() => transform.position + cameraTargetOffset;

        private void SnapCameraTargetToAnchor()
        {
            if (_cameraTargetProxy != null)
                _cameraTargetProxy.position = GetCameraAnchorPosition();
        }

        /// <summary>Keeps the camera target within the dead zone around the player anchor (local owner only).</summary>
        private void UpdateCameraTarget()
        {
            if (_cameraTargetProxy == null) return;

            Vector3 anchorPos = GetCameraAnchorPosition();

            if (!useDeadZone || (_isDashing && snapDeadZoneOnDash))
            {
                _cameraTargetProxy.position = anchorPos;
                return;
            }

            Vector3 offset = _cameraTargetProxy.position - anchorPos;
            offset.x = Mathf.Clamp(offset.x, -deadZoneSize.x, deadZoneSize.x);
            offset.y = Mathf.Clamp(offset.y, -deadZoneSize.y, deadZoneSize.y);
            offset.z = Mathf.Clamp(offset.z, -deadZoneSize.z, deadZoneSize.z);

            if (_isGrounded && !_isJumping && offset.y != 0f)
            {
                float t = 1f - Mathf.Exp(-groundedVerticalRecenterSpeed * Time.deltaTime);
                offset.y = Mathf.Lerp(offset.y, 0f, t);
                if (Mathf.Abs(offset.y) < 0.001f)
                    offset.y = 0f;
            }

            _cameraTargetProxy.position = anchorPos + offset;
        }

        private void OnDrawGizmosSelected()
        {
            if (!showDeadZoneGizmos || !useDeadZone) return;

            Vector3 center = Application.isPlaying && _cameraTargetProxy != null
                ? _cameraTargetProxy.position
                : GetCameraAnchorPosition();

            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.9f);
            Gizmos.DrawWireCube(center, deadZoneSize * 2f);
        }

        #endregion

        #region Bounce Blocks

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (!IsLocalDriver || IsEliminated.Value || _knockbackPhase != KnockbackPhase.None)
                return;

            if (!BounceBlock.TryGetFromCollider(hit.collider, out BounceBlock block))
                return;

            if (Time.time - _lastBounceTime < block.BounceCooldown)
                return;

            _lastBounceTime = Time.time;
            _landingTimer = 0f;

            // Cancel dash so side push-back feels instant instead of fighting dash movement.
            if (_isDashing)
            {
                _isDashing = false;
                SetCameraDamping(normalDamping);
            }

            Vector3 normal = hit.normal;
            if (normal.y > 0.65f)
            {
                // Top trampoline bounce
                if (_divePhase != DivePhase.None)
                    EndDive();

                _verticalSpeed = block.TopBounceVelocity;
                _isJumping = false;
            }
            else
            {
                // Side bumper push-back + small hop
                Vector3 pushDir = new Vector3(normal.x, 0f, normal.z);
                if (pushDir.sqrMagnitude < 0.001f)
                    pushDir = transform.position - block.transform.position;
                pushDir.y = 0f;
                pushDir = pushDir.sqrMagnitude > 0.001f ? pushDir.normalized : -transform.forward;

                _bounceVelocity = pushDir * block.SideBounceSpeed;
                _bounceDuration = block.SideBounceDuration;
                _bounceTimer = block.SideBounceDuration;
                _verticalSpeed = Mathf.Max(_verticalSpeed, block.SideBounceHop);
            }

            block.PlayBounceAnimation(normal);
            ServerBounceBlockRpc(block.transform.position, normal);
        }

        [ServerRpc]
        private void ServerBounceBlockRpc(Vector3 blockPosition, Vector3 hitNormal)
            => ObserversBounceBlockRpc(blockPosition, hitNormal);

        [ObserversRpc(ExcludeOwner = true)]
        private void ObserversBounceBlockRpc(Vector3 blockPosition, Vector3 hitNormal)
        {
            BounceBlock block = BounceBlock.FindNearest(blockPosition);
            if (block != null)
                block.PlayBounceAnimation(hitNormal);
        }

        #endregion

        #region Bomb & Stats Methods

        /// <summary>
        /// Called locally via Left Mouse Click or UI Pass Button to attempt passing the bomb.
        /// Scans for closest valid player in front within range and requests server validation.
        /// </summary>
        public void TryPassBomb()
        {
            if (!IsLocalDriver || IsEliminated.Value)
            {
                return;
            }

            if (BombManager.Instance == null)
            {
                Debug.LogWarning("[PlayerController] TryPassBomb failed: BombManager.Instance is null! Ensure [BombManager] exists in scene.");
                return;
            }

            if (!HasBomb)
            {
                return;
            }

            float searchRadius = BombManager.Instance.MaxPassDistance;
            float maxAngle = BombManager.Instance.MaxPassFOVAngle * 0.5f;

            PlayerController bestTarget = null;
            float closestDist = float.MaxValue;

            // 1. Try non-alloc physics query across configured player layers
            int count = Physics.OverlapSphereNonAlloc(transform.position, searchRadius, _passOverlapResults, playerLayerMask, QueryTriggerInteraction.Collide);

            for (int i = 0; i < count; i++)
            {
                Collider col = _passOverlapResults[i];
                if (col == null || col.transform.IsChildOf(transform)) continue;

                PlayerController targetPlayer = col.GetComponentInParent<PlayerController>();
                if (targetPlayer == null || targetPlayer.IsEliminated.Value || targetPlayer == this) continue;

                Vector3 toTarget = targetPlayer.transform.position - transform.position;
                toTarget.y = 0f; // Horizontal 2D distance
                float dist = toTarget.magnitude;
                if (dist > searchRadius) continue;

                Vector3 dir = dist > 0.001f ? toTarget / dist : transform.forward;
                float angle = Vector3.Angle(transform.forward, dir);

                if (angle <= maxAngle && dist < closestDist)
                {
                    closestDist = dist;
                    bestTarget = targetPlayer;
                }
            }

            // 2. Fallback: Search registered players directly if physics colliders missed
            if (bestTarget == null)
            {
                for (int i = 0; i < AllPlayers.Count; i++)
                {
                    PlayerController p = AllPlayers[i];
                    if (p == null || p == this || p.IsEliminated.Value) continue;

                    Vector3 toTarget = p.transform.position - transform.position;
                    toTarget.y = 0f;
                    float dist = toTarget.magnitude;
                    if (dist > searchRadius) continue;

                    Vector3 dir = dist > 0.001f ? toTarget / dist : transform.forward;
                    float angle = Vector3.Angle(transform.forward, dir);

                    if (angle <= maxAngle && dist < closestDist)
                    {
                        closestDist = dist;
                        bestTarget = p;
                    }
                }
            }

            if (bestTarget != null)
            {
                BombManager.Instance.ServerRequestPassBombRpc(ObjectId, bestTarget.ObjectId);
            }
        }

        [Server]
        public void AddKill()
        {
            Kills.Value++;
        }

        [Server]
        public void AddDeath()
        {
            Deaths.Value++;
        }

        [Server]
        public void ServerSetEliminated(bool eliminated)
        {
            IsEliminated.Value = eliminated;
            ObserversSetEliminatedRpc(eliminated);
        }

        [ObserversRpc]
        private void ObserversSetEliminatedRpc(bool eliminated)
        {
            if (eliminated)
            {
                TriggerKnockback();
            }
        }

        public void TriggerKnockback()
        {
            _knockbackPhase = KnockbackPhase.Airborne;
            _knockbackDir = -transform.forward;
            _currentKnockbackVerticalSpeed = knockbackVerticalForce;
            _airborneTime = 0f;
            _moveInput = Vector2.zero;
            _moveDir = Vector3.zero;
            _isJumpPressed = false;
            _isDashing = false;
            _isDiving = false;
            _canDive = false;
            _canDash = false;
            _divePhase = DivePhase.None;
            _landingTimer = 0f;

            if (characterController != null)
            {
                characterController.enabled = true;
                SetControllerHeight(normalControllerHeight);
            }

            playerAnimation?.PlayExplosionAnimation(true);
        }

        private void HandleKnockback()
        {
            switch (_knockbackPhase)
            {
                case KnockbackPhase.Airborne:
                    _airborneTime += Time.deltaTime;
                    _currentKnockbackVerticalSpeed += knockbackGravity * Time.deltaTime;

                    if (IsLocalDriver)
                    {
                        Vector3 velocity = (_knockbackDir * knockbackHorizontalSpeed) + (Vector3.up * _currentKnockbackVerticalSpeed);
                        characterController.Move(velocity * Time.deltaTime);
                    }

                    // Check for ground impact after a brief initial liftoff window (0.15s)
                    if (_airborneTime > 0.15f && _currentKnockbackVerticalSpeed < 0f && CheckIsGrounded())
                    {
                        _knockbackPhase = KnockbackPhase.Sliding;
                        _currentSlideSpeed = slideInitialSpeed;
                        _knockbackTimer = slideDuration;
                    }
                    break;

                case KnockbackPhase.Sliding:
                    _knockbackTimer -= Time.deltaTime;
                    float slideProgress = Mathf.Clamp01(1f - (_knockbackTimer / Mathf.Max(0.001f, slideDuration)));
                    _currentSlideSpeed = Mathf.Lerp(slideInitialSpeed, 0f, slideProgress);

                    if (IsLocalDriver)
                    {
                        Vector3 velocity = (_knockbackDir * _currentSlideSpeed) + (Vector3.up * groundedGravity);
                        characterController.Move(velocity * Time.deltaTime);
                    }

                    if (_knockbackTimer <= 0f)
                    {
                        _knockbackPhase = KnockbackPhase.GettingUp;
                        _knockbackTimer = BaseExplosionGetUpClipDuration / Mathf.Max(0.1f, explosionGetUpAnimSpeed);

                        // KnockedBack = false triggers transition from Explosion_End to Explosion_GetUp in Animator
                        playerAnimation?.PlayExplosionAnimation(false);
                    }
                    break;

                case KnockbackPhase.GettingUp:
                    _knockbackTimer -= Time.deltaTime;

                    if (IsLocalDriver)
                    {
                        characterController.Move(Vector3.up * (groundedGravity * Time.deltaTime));
                    }

                    if (_knockbackTimer <= 0f)
                    {
                        EndKnockback();
                    }
                    break;
            }
        }

        public void EndKnockback()
        {
            _knockbackPhase = KnockbackPhase.None;
            _verticalSpeed = 0f;
            _canDive = true;
            _canDash = true;
            _isRecoveringRotation = true;
            ResetRunStart();
            playerAnimation?.PlayExplosionAnimation(false);

            if (IsServerStarted)
            {
                IsEliminated.Value = false;
            }
            else if (IsOwner)
            {
                ServerClearEliminatedRpc();
            }
        }

        [ServerRpc]
        private void ServerClearEliminatedRpc()
        {
            IsEliminated.Value = false;
        }

        [Server]
        public void ServerRespawnAt(Vector3 position)
        {
            ServerSetEliminated(false);
            if (characterController != null)
            {
                characterController.enabled = false;
                transform.position = position;
                characterController.enabled = true;
            }
            else
            {
                transform.position = position;
            }
            ObserversRespawnAtRpc(position);
        }

        [ObserversRpc]
        private void ObserversRespawnAtRpc(Vector3 position)
        {
            gameObject.SetActive(true);
            if (characterController != null)
            {
                characterController.enabled = false;
                transform.position = position;
                characterController.enabled = true;
            }
            else
            {
                transform.position = position;
            }
            playerAnimation?.PlayExplosionAnimation(false);
            if (IsLocalDriver)
                SnapCameraTargetToAnchor();
        }

        #endregion
    }
}