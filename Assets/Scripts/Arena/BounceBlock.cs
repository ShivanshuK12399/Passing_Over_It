using System.Collections.Generic;
using UnityEngine;

namespace PassingOverIt.Arena
{
    /// <summary>
    /// Attached to Jump_Block obstacles. Pushes touching players away (side bumper)
    /// or launches them upward (top trampoline) and plays a snappy elastic squash-and-stretch
    /// pop animation on the block itself. Component disables itself when idle (zero per-frame cost).
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Collider))]
    public class BounceBlock : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Collider attached to this bounce block.")]
        [SerializeField] private Collider blockCollider;

        [Header("Bounce Physics")]
        [Tooltip("Horizontal push-back speed when hitting the side of the block (m/s).")]
        [SerializeField, Min(0f)] private float sideBounceSpeed = 18f;
        [Tooltip("Small upward hop velocity added on side bounce (m/s).")]
        [SerializeField, Min(0f)] private float sideBounceHop = 6f;
        [Tooltip("Duration in seconds for the side bounce push velocity to decay to zero.")]
        [SerializeField, Min(0.05f)] private float sideBounceDuration = 0.25f;
        [Tooltip("Upward launch velocity when landing on top of the block (m/s).")]
        [SerializeField, Min(0f)] private float topBounceVelocity = 22f;
        [Tooltip("Minimum delay between consecutive bounces for the same player (seconds).")]
        [SerializeField, Min(0.05f)] private float bounceCooldown = 0.15f;

        [Header("Box Bounce Animation")]
        [Tooltip("Total duration of the elastic squash-and-stretch animation (seconds).")]
        [SerializeField, Min(0.05f)] private float animDuration = 0.35f;
        [Tooltip("Maximum squash intensity along the hit axis (0.28 = 28% squash).")]
        [SerializeField, Range(0.05f, 0.5f)] private float squashAmount = 0.28f;

        public float SideBounceSpeed => sideBounceSpeed;
        public float SideBounceHop => sideBounceHop;
        public float SideBounceDuration => sideBounceDuration;
        public float TopBounceVelocity => topBounceVelocity;
        public float BounceCooldown => bounceCooldown;

        // Zero-GC collider lookup registry (avoids GetComponent on every CharacterController hit).
        private static readonly Dictionary<int, BounceBlock> BlocksByColliderId = new Dictionary<int, BounceBlock>(16);
        private static readonly List<BounceBlock> AllBlocks = new List<BounceBlock>(16);

        private Transform _transform;
        private int _colliderId;
        private Vector3 _baseScale;
        private Vector3 _squashAxis = Vector3.up;
        private float _animTimer;
        private bool _isAnimating;

        private const float Frequency = 22f;
        private const float DecayRate = 8.5f;

        public static bool TryGetFromCollider(Collider col, out BounceBlock block)
        {
            if (col == null)
            {
                block = null;
                return false;
            }
            return BlocksByColliderId.TryGetValue(col.GetInstanceID(), out block);
        }

        /// <summary>Finds the closest registered BounceBlock to a world position (for RPC animation sync).</summary>
        public static BounceBlock FindNearest(Vector3 worldPosition, float maxDistance = 1.5f)
        {
            BounceBlock best = null;
            float bestSqr = maxDistance * maxDistance;
            for (int i = 0; i < AllBlocks.Count; i++)
            {
                BounceBlock b = AllBlocks[i];
                if (b == null) continue;
                float sqr = (b._transform.position - worldPosition).sqrMagnitude;
                if (sqr <= bestSqr)
                {
                    bestSqr = sqr;
                    best = b;
                }
            }
            return best;
        }

        private void Awake()
        {
            _transform = transform;
            if (blockCollider == null)
            {
                Debug.LogError($"[BounceBlock] Missing 'blockCollider' reference on '{name}'. Assign it in the Inspector.", this);
            }
            _colliderId = blockCollider != null ? blockCollider.GetInstanceID() : 0;
            _baseScale = _transform.localScale;

            // Register in Awake because setting enabled = false skips OnEnable on load.
            if (!AllBlocks.Contains(this))
                AllBlocks.Add(this);
            if (_colliderId != 0)
                BlocksByColliderId[_colliderId] = this;

            enabled = false;
        }

        private void OnDestroy()
        {
            AllBlocks.Remove(this);
            if (_colliderId != 0 && BlocksByColliderId.TryGetValue(_colliderId, out BounceBlock existing) && existing == this)
                BlocksByColliderId.Remove(_colliderId);
        }

        /// <summary>Triggers the elastic squash-and-stretch pop animation along the hit axis.</summary>
        public void PlayBounceAnimation(Vector3 hitNormal)
        {
            if (_transform == null) return;

            // Convert hit normal into local space to squash along the actual impacted face.
            Vector3 localNormal = _transform.InverseTransformDirection(hitNormal);
            float ax = Mathf.Abs(localNormal.x);
            float ay = Mathf.Abs(localNormal.y);
            float az = Mathf.Abs(localNormal.z);

            if (ay >= ax && ay >= az)
                _squashAxis = Vector3.up;
            else if (ax >= az)
                _squashAxis = Vector3.right;
            else
                _squashAxis = Vector3.forward;

            _animTimer = 0f;
            _isAnimating = true;
            enabled = true;
        }

        private void Update()
        {
            if (!_isAnimating)
            {
                enabled = false;
                return;
            }

            _animTimer += Time.deltaTime;
            if (_animTimer >= animDuration)
            {
                _transform.localScale = _baseScale;
                _isAnimating = false;
                enabled = false;
                return;
            }

            // Damped elastic sine wave: starts with a quick squash, rebounds outward, settles smoothly.
            float wave = Mathf.Exp(-DecayRate * _animTimer) * Mathf.Cos(Frequency * _animTimer);
            float squash = -squashAmount * wave;
            float expand = squashAmount * 0.55f * wave;

            Vector3 scaleMult = new Vector3(
                _squashAxis.x > 0.5f ? 1f + squash : 1f + expand,
                _squashAxis.y > 0.5f ? 1f + squash : 1f + expand,
                _squashAxis.z > 0.5f ? 1f + squash : 1f + expand);

            _transform.localScale = Vector3.Scale(_baseScale, scaleMult);
        }
    }
}
