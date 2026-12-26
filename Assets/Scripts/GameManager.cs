using System;
using UnityEngine;
using PassingOverIt.Player;

/// <summary>
/// Core Game Manager singleton. Holds global state such as control mode (Touch vs Keyboard)
/// and notifies subscribers via C# delegates and events when settings change.
/// </summary>
[DisallowMultipleComponent]
public class GameManager : MonoBehaviour
{
    public static GameManager Instance { get; private set; }

    // Delegate & Event for control mode changes
    public delegate void ControlModeChangedHandler(bool isTouchEnabled);
    public static event ControlModeChangedHandler OnControlModeChanged;
    public static event Action<bool> OnTestingUnlockChanged;

    [Header("Input Control Settings")]
    [Tooltip("If true, Touch UI controls (Joystick, Jump, Dash) are enabled. If false, Keyboard controls are active and Touch UI is hidden.")]
    [SerializeField] private bool useTouchControls = true;

    [Header("Testing Settings")]
    [Tooltip("If true, shows Dash and Pass buttons and allows dashing without holding the bomb for testing.")]
    [SerializeField] private bool unlockAllButtonsForTesting = false;

    public bool UseTouchControls
    {
        get => useTouchControls;
        set
        {
            if (useTouchControls != value)
            {
                useTouchControls = value;
                OnControlModeChanged?.Invoke(useTouchControls);
            }
        }
    }

    public bool UnlockAllButtonsForTesting
    {
        get => unlockAllButtonsForTesting;
        set
        {
            if (unlockAllButtonsForTesting != value)
            {
                unlockAllButtonsForTesting = value;
                OnTestingUnlockChanged?.Invoke(unlockAllButtonsForTesting);
            }
        }
    }
    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

#if UNITY_ANDROID && !UNITY_EDITOR
        useTouchControls = true;
#endif
    }

    private void Start()
    {
        if (FishNet.InstanceFinder.TimeManager != null)
        {
            FishNet.InstanceFinder.TimeManager.SetTickRate(60);
        }

        // Notify subscribers of initial state
        OnControlModeChanged?.Invoke(useTouchControls);
        OnTestingUnlockChanged?.Invoke(unlockAllButtonsForTesting);
    }

    private void OnValidate()
    {
        if (Application.isPlaying)
        {
            OnControlModeChanged?.Invoke(useTouchControls);
            OnTestingUnlockChanged?.Invoke(unlockAllButtonsForTesting);
        }
    }
}
