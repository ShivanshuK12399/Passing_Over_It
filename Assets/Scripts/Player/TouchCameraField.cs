using UnityEngine;
using UnityEngine.EventSystems;
using Unity.Cinemachine;

namespace PassingOverIt.Player
{
    /// <summary>
    /// Touch drag zone covering the right half of the screen.
    /// Directly rotates the CinemachineOrbitalFollow camera when dragged.
    /// Action buttons (Jump, Dash) sit in front of this field in UI order and block touch drag.
    /// </summary>
    [DisallowMultipleComponent]
    public class TouchCameraField : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        [Header("Camera Reference")]
        public CinemachineCamera freeLookCam;
        [SerializeField] private CinemachineOrbitalFollow orbitalFollow;

        [Header("Sensitivity Settings")]
        public float sensitivityX = 0.15f;
        public float sensitivityY = 0.15f;
        public bool invertY = false;

        private void Awake()
        {
            if (freeLookCam == null)
            {
                Debug.LogError($"[TouchCameraField] Missing 'freeLookCam' reference on '{name}'. Assign it in the Inspector.", this);
            }

            if (orbitalFollow == null)
            {
                Debug.LogError($"[TouchCameraField] Missing 'orbitalFollow' reference on '{name}'. Assign it in the Inspector.", this);
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            // Touch started on right-side drag area
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (orbitalFollow == null) return;

            Vector2 delta = eventData.delta;

            // Apply horizontal orbit
            orbitalFollow.HorizontalAxis.Value += delta.x * sensitivityX;

            // Apply vertical orbit
            float yDelta = invertY ? delta.y : -delta.y;
            orbitalFollow.VerticalAxis.Value += yDelta * sensitivityY;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            // Touch released
        }
    }
}
