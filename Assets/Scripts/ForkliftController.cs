using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Drives the forklift across the factory yard with WASD or the arrow keys.
/// Movement uses the world XZ ground plane and turns the visible front of the
/// forklift toward the direction of travel. Attach this component to
/// Forklift_Controller, the empty wrapper around the imported FBX model.
/// </summary>
[DisallowMultipleComponent]
public sealed class ForkliftController : MonoBehaviour
{
    [Min(0f)] public float movementSpeed = 4f;
    [Min(0f)] public float turnSpeedDegreesPerSecond = 720f;

    private float lockedHeight;
    private CharacterController collisionController;
    private AudioSource engineSource;
    private AudioSource nextEngineSource;
    private const float EngineLoopCrossfade = 0.25f;
    private bool engineCrossfading;
    private float engineCrossfadeElapsed;
    private float engineLevel = 0.034f;
    private float enginePitch = 0.85f;
    private bool engineStarted;
    private bool enginePaused;
    private Vector3 previousAudioPosition;
    // The penguin encounter grants a round-local bonus. It is deliberately
    // kept off LevelProgression, so every new/restarted level begins fairly.
    private float penguinSpeedMultiplier = 1f;
    // Bomb hits are round-local. Each direct hit removes five percent of the
    // remaining speed, while a floor keeps the forklift usable in Level 5.
    private float bombSpeedMultiplier = 1f;

    private void Awake()
    {
        // Level 2 keeps the same handling but covers ground 20% faster.
        movementSpeed *= LevelProgression.ForkliftSpeedMultiplier;
        lockedHeight = transform.position.y;
        collisionController = GetComponent<CharacterController>();
        var engineClip = Resources.Load<AudioClip>("Audio/ForkliftMotorLoop");
        if (engineClip != null)
        {
            engineSource = gameObject.AddComponent<AudioSource>();
            engineSource.playOnAwake = false;
            engineSource.loop = false;
            engineSource.spatialBlend = 0f;
            engineSource.clip = engineClip;
            engineSource.volume = engineLevel;
            engineSource.pitch = enginePitch;
            nextEngineSource = gameObject.AddComponent<AudioSource>();
            nextEngineSource.playOnAwake = false;
            nextEngineSource.loop = false;
            nextEngineSource.spatialBlend = 0f;
            nextEngineSource.clip = engineClip;
            nextEngineSource.volume = 0f;
            nextEngineSource.pitch = enginePitch;
        }
        previousAudioPosition = transform.position;
    }

    private void OnEnable()
    {
        previousAudioPosition = transform.position;
    }

    private void OnDisable()
    {
        if (engineSource != null) engineSource.Stop();
        if (nextEngineSource != null) nextEngineSource.Stop();
        engineCrossfading = false;
        engineCrossfadeElapsed = 0f;
        engineStarted = false;
        enginePaused = false;
    }

    private void LateUpdate()
    {
        if (engineSource == null) return;
        var paused = LevelProgression.IsMainMenuVisible || GamePauseOverlay.IsPaused || Time.timeScale <= 0f;
        if (paused)
        {
            if (engineStarted && !enginePaused)
            {
                engineSource.Pause();
                if (engineCrossfading) nextEngineSource.Pause();
                enginePaused = true;
            }
            previousAudioPosition = transform.position;
            return;
        }

        if (!engineStarted)
        {
            engineSource.Play();
            engineStarted = true;
        }
        else if (enginePaused)
        {
            engineSource.UnPause();
            if (engineCrossfading) nextEngineSource.UnPause();
            enginePaused = false;
        }

        var displacement = transform.position - previousAudioPosition;
        displacement.y = 0f;
        previousAudioPosition = transform.position;
        var speed = displacement.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
        var movement = Mathf.Clamp01(speed / Mathf.Max(0.1f, movementSpeed));
        engineLevel = Mathf.MoveTowards(engineLevel, Mathf.Lerp(0.034f, 0.17f, movement), Time.deltaTime * 0.5f);
        enginePitch = Mathf.MoveTowards(enginePitch, Mathf.Lerp(0.85f, 1.15f, movement), Time.deltaTime * 0.8f);
        engineSource.pitch = enginePitch;
        nextEngineSource.pitch = enginePitch;

        // Overlap the end with the beginning so MP3 boundary silence never
        // briefly interrupts the engine. Both sources share the same pitch.
        var remaining = engineSource.clip.length - engineSource.time;
        if (!engineCrossfading && (!engineSource.isPlaying || remaining <= EngineLoopCrossfade * enginePitch))
        {
            nextEngineSource.volume = 0f;
            nextEngineSource.Play();
            engineCrossfadeElapsed = 0f;
            engineCrossfading = true;
        }
        if (engineCrossfading)
        {
            engineCrossfadeElapsed += Time.deltaTime;
            var blend = Mathf.Clamp01(engineCrossfadeElapsed / EngineLoopCrossfade);
            engineSource.volume = engineLevel * (1f - blend);
            nextEngineSource.volume = engineLevel * blend;
            if (blend >= 1f)
            {
                engineSource.Stop();
                var previous = engineSource;
                engineSource = nextEngineSource;
                nextEngineSource = previous;
                engineCrossfading = false;
            }
        }
        else
        {
            engineSource.volume = engineLevel;
        }
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard == null)
        {
            return;
        }

        var input = Vector2.zero;
        // Keep WASD and arrow keys equivalent, including diagonal movement
        // when one horizontal and one vertical key are held together.
        if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) input.y += 1f;
        if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) input.y -= 1f;
        if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) input.x -= 1f;
        if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) input.x += 1f;

        if (input.sqrMagnitude < 0.0001f)
        {
            return;
        }

        var direction = new Vector3(input.x, 0f, input.y).normalized;
        TurnFrontToward(direction);

        var movement = direction * (movementSpeed * penguinSpeedMultiplier * bombSpeedMultiplier * Time.deltaTime);
        if (collisionController != null && collisionController.enabled)
        {
            // CharacterController.Move performs a swept collision check, so
            // the forklift stops at the solid hall walls and roof geometry.
            collisionController.Move(movement);
        }
        else
        {
            transform.position += movement;
        }

        var position = transform.position;
        position.y = lockedHeight;
        transform.position = position;
    }

    private void TurnFrontToward(Vector3 direction)
    {
        // In the wrapper's local coordinates, the visible forks/front point
        // along -Z. Therefore the wrapper's +Z must face opposite to the
        // requested travel direction.
        var targetRotation = Quaternion.LookRotation(-direction, Vector3.up);
        transform.rotation = Quaternion.RotateTowards(
            transform.rotation,
            targetRotation,
            turnSpeedDegreesPerSecond * Time.deltaTime);
    }

    /// <summary>
    /// Applies the penguin driver's 10% handling bonus for the remainder of
    /// this level. It never stacks, even if the encounter is evaluated twice.
    /// </summary>
    public void ApplyPenguinSpeedBonus(float multiplier)
    {
        penguinSpeedMultiplier = Mathf.Max(penguinSpeedMultiplier, Mathf.Max(1f, multiplier));
    }

    /// <summary>
    /// Each supplementary Level-5 penguin contributes its own driving bonus.
    /// A ceiling keeps three rescued penguins responsive without making the
    /// forklift uncontrollable.
    /// </summary>
    public void AddPenguinSpeedBonus(float multiplier)
    {
        penguinSpeedMultiplier = Mathf.Min(
            1.50f,
            penguinSpeedMultiplier * Mathf.Max(1f, multiplier));
    }

    /// <summary>
    /// Applies one direct bomb-hit penalty. It resets naturally with the next
    /// level scene, so the penalty never leaks into later rounds.
    /// </summary>
    public void ApplyBombSpeedPenalty(float percentage)
    {
        var retainedFraction = 1f - Mathf.Clamp01(percentage);
        bombSpeedMultiplier = Mathf.Max(0.60f, bombSpeedMultiplier * retainedFraction);
    }

    /// <summary>
    /// A completed campaign and a true Game Over clear all temporary bomb
    /// consequences. A normal retry still receives a fresh controller from
    /// the scene reload, so this method is intentionally not called there.
    /// </summary>
    public void ClearBombSpeedPenalty()
    {
        bombSpeedMultiplier = 1f;
    }
}
