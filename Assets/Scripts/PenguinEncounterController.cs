using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Creates one penguin encounter from Level 2 onward. Its descent is planned
/// from the trigger parcel's expected arrival, then aligned to the real
/// arrival without interrupting the visible descent.
/// </summary>
[DisallowMultipleComponent]
public sealed class PenguinEncounterController : MonoBehaviour
{
    private const int FirstPenguinLevel = 2;
    private const float PerLevelTimingMultiplier = 0.8f;
    // Level five uses four independent bonus encounters. Unlike the primary
    // encounter in earlier levels, these do not reserve a conveyor pause.
    private static readonly int[] LevelFiveBonusPenguinPackages = { 5, 10, 15, 20 };
    private const float ExtraPenguinDescentDuration = 5f;
    private const float ExtraPenguinGroundDuration = 0.85f;

    private enum State
    {
        Waiting,
        Target,
        Descending,
        Landed,
        Boarding,
        Escaping,
        EscapeCrouching,
        EscapeJump,
        EscapeGlide,
        Finished
    }

    [Header("Scene references")]
    public ConveyorDropCoordinator coordinator;
    public ForkliftController forklift;
    public GameObject penguinPrefab;
    public Transform[] landingPoints;
    public Transform aPillarAnchor;
    public Transform driverSeatAnchor;

    [Header("Encounter timing")]
    [Min(1)] public int triggerDeliveredPackageCount = 15;
    [Min(0f)] public float targetLeadTime = 3f;
    [Tooltip("The penguin touches down this many seconds after package fifteen actually arrives.")]
    [Min(0f)] public float landingDelayAfterTriggerPackage = 2f;
    [Min(0.1f)] public float descentDuration = 8.5f;
    [Min(0.1f)] public float landedLifetime = 1f;
    [Min(0.1f)] public float boardingDuration = 1.18f;
    [Min(0.01f)] public float escapeArrivalTolerance = 0.08f;
    [Tooltip("No parcel may fall for this long after the penguin lands.")]
    [Min(0f)] public float lowerConveyorLandingPause = 5f;
    [Tooltip("Kept for both conveyor branches so the post-landing interval stays five seconds.")]
    [Min(0f)] public float upperConveyorLandingPause = 5f;

    [Header("Warning")]
    [Tooltip("Blinking facade text shown before the penguin starts descending.")]
    public string warningLabel = "Tučňák landing!";
    [Tooltip("Slow blink rate of the advance-warning text, in complete flashes per second.")]
    [Min(0.1f)] public float warningBlinkFrequency = 0.8f;

    [Header("Movement")]
    [Min(0.1f)] public float parachuteStartHeight = 30f;
    [Min(0.1f)] public float forkliftHitDistance = 1.7f;
    [Min(0.1f)] public float minimumLandingDistanceFromForklift = 2.4f;
    [Min(0.1f)] public float escapeSpeed = 6.5f;
    [Min(0.01f)] public float escapeWallClearance = 0.16f;
    [Min(0.01f)] public float groundClearance = 0.01f;
    [Min(0.01f)] public float parachuteSwayAmplitude = 0.36f;
    [Min(0.01f)] public float parachuteSwayFrequency = 1.1f;
    [Min(0.01f)] public float escapeSwayAngleDegrees = 8f;
    [Min(0.01f)] public float escapeSwayFrequency = 8f;
    [Tooltip("A brief, visible crouch before an uncaught penguin jumps toward the parachute escape.")]
    [Min(0.05f)] public float escapeCrouchDuration = 0.36f;
    [Range(0.40f, 0.95f)] public float escapeCrouchScaleY = 0.64f;
    [Min(0.1f)] public float escapeJumpDuration = 1.05f;
    [Min(0.1f)] public float escapeGlideDuration = 4.25f;
    [Min(1f)] public float forkliftSpeedBonusMultiplier = 1.10f;
    [Tooltip("Scales the penguin and its parachute together without changing the Blender source model.")]
    [Min(0.01f)] public float visualScaleMultiplier = 2.5f;

    private State state;
    private Transform landingPoint;
    private GameObject targetMarker;
    private GameObject warningSign;
    private TextMesh warningText;
    private Renderer warningRenderer;
    private Renderer warningGateRenderer;
    private Material warningDecorationMaterial;
    private Sprite warningImageSprite;
    private Texture2D warningImageTexture;
    private float warningShownAt;
    private GameObject penguin;
    private Vector3 landingPosition;
    private Vector3 descentStart;
    private Vector3 groundedRootPosition;
    private Vector3 boardStart;
    private Vector3 escapeDestination;
    private Vector3 escapeFootPosition;
    private Vector3 escapeJumpStart;
    private Vector3 escapeJumpApex;
    private Vector3 escapeGlideStart;
    private Vector3 escapeGlideDestination;
    private Camera gameplayCamera;
    private ForkliftLoadArea forkliftLoadArea;
    private Quaternion penguinBaseRotation;
    private Quaternion boardingStartRotation;
    private Transform escapeFootPivot;
    private Vector3 escapeRunBaseLocalScale;
    private GameObject speedBonusSign;
    private float stateElapsed;
    private float speedBonusSignExpiry;
    private float descentStartsAt;
    private float descentLandingAt;
    private bool speedBonusGranted;
    private bool penguinPauseConfigured;
    private bool escapeRunFinishesEncounter;
    private bool triggerPackageArrivalObserved;
    private bool levelThreeExtraPenguinStarted;
    private readonly HashSet<int> spawnedLevelFourExtraPenguins = new();
    private ConveyorDropCoordinator arrivalEventCoordinator;
    // The two supplementary Level-5 penguins are independent encounters.
    // They do not reserve belt pauses, but can be rescued for extra speed.
    private readonly HashSet<int> spawnedLevelFiveBonusPenguins = new();
    private readonly HashSet<int> spawnedLevelTwoPenguins = new();
    private bool levelTwoWarningPreannounced;
    private readonly List<GameObject> levelFiveBonusPenguins = new();
    private readonly List<GameObject> levelFiveBonusTargets = new();

    // This component must remain enabled in Level 5 so it can subscribe to
    // package arrivals and create the four independent bonus penguins.
    private bool IsEncounterEnabledForCurrentLevel =>
        LevelProgression.CurrentLevel >= FirstPenguinLevel;

    // Only the original encounter reserves a conveyor pause. Level 5 uses
    // bonus penguins exclusively, so it must never enter this state machine.
    private bool IsPrimaryEncounterEnabledForCurrentLevel =>
        IsEncounterEnabledForCurrentLevel && LevelProgression.CurrentLevel != 5 &&
        LevelProgression.CurrentLevel != 2;

    // Level 2 is the baseline for the new encounter. Every later level
    // shortens both the touchdown delay and the following quiet interval by
    // exactly twenty percent, independently of belt-speed multipliers.
    private float EncounterTimingMultiplier => Mathf.Pow(
        PerLevelTimingMultiplier,
        Mathf.Max(0, LevelProgression.CurrentLevel - FirstPenguinLevel));
    private float EffectiveLandingDelayAfterTrigger =>
        landingDelayAfterTriggerPackage * EncounterTimingMultiplier;
    private int EffectiveTriggerPackage =>
        LevelProgression.CurrentLevel == 3 || LevelProgression.CurrentLevel == 4
            ? 7 : triggerDeliveredPackageCount;
    private float EffectiveLowerConveyorLandingPause =>
        Mathf.Max(0f, lowerConveyorLandingPause * EncounterTimingMultiplier -
            (LevelProgression.CurrentLevel == 3 ? 2f : LevelProgression.CurrentLevel == 4 ? 2.5f : 0f));
    private float EffectiveUpperConveyorLandingPause =>
        Mathf.Max(0f, upperConveyorLandingPause * EncounterTimingMultiplier -
            (LevelProgression.CurrentLevel == 3 ? 2f : LevelProgression.CurrentLevel == 4 ? 2.5f : 0f));

    private void Awake()
    {
        // Level 1 has no penguin at all. In particular, do not subscribe to
        // the package event or reserve the hidden conveyor pause there.
        if (!IsEncounterEnabledForCurrentLevel)
        {
            state = State.Finished;
            enabled = false;
            return;
        }

        ResolveReferences();
        ConfigurePenguinLandingPause();
    }

    private void OnEnable()
    {
        if (!IsEncounterEnabledForCurrentLevel)
        {
            state = State.Finished;
            enabled = false;
            return;
        }

        ResolveReferences();
    }

    private void Start()
    {
        if (!IsEncounterEnabledForCurrentLevel) return;

        ResolveReferences();
        ConfigurePenguinLandingPause();
    }

    private void Update()
    {
        if (!IsEncounterEnabledForCurrentLevel) return;

        ResolveReferences();
        UpdateSpeedBonusSign();
        if (LevelProgression.CurrentLevel == 4)
        {
            TryPlanLevelFourExtraPenguin(15);
            TryPlanLevelFourExtraPenguin(23);
        }
        if (LevelProgression.CurrentLevel == 2)
        {
            TryPreannounceLevelTwoWarning();
            UpdateWarningSign();
        }
        if (!IsPrimaryEncounterEnabledForCurrentLevel)
        {
            return;
        }

        ConfigurePenguinLandingPause();
        switch (state)
        {
            case State.Waiting:
                TryBeginPlannedEncounter();
                break;
            case State.Target: UpdateTarget(); break;
            case State.Descending: UpdateDescent(); break;
            case State.Landed: UpdateLanded(); break;
            case State.Boarding: UpdateBoarding(); break;
            case State.Escaping: UpdateEscaping(); break;
            case State.EscapeCrouching: UpdateEscapeCrouch(); break;
            case State.EscapeJump: UpdateEscapeJump(); break;
            case State.EscapeGlide: UpdateEscapeGlide(); break;
        }
    }

    private void OnDestroy()
    {
        UnsubscribeFromPackageArrivals();
        DestroyRuntime(targetMarker);
        DestroyRuntime(warningSign);
        DestroyRuntime(warningDecorationMaterial);
        DestroyRuntime(warningImageSprite);
        DestroyRuntime(speedBonusSign);
        foreach (var extraPenguin in levelFiveBonusPenguins)
        {
            DestroyRuntime(extraPenguin);
        }
        levelFiveBonusPenguins.Clear();
        foreach (var target in levelFiveBonusTargets)
        {
            DestroyRuntime(target);
        }
        levelFiveBonusTargets.Clear();
        if (escapeFootPivot != null)
        {
            DestroyRuntime(escapeFootPivot.gameObject);
        }
        else if (state != State.Boarding)
        {
            DestroyRuntime(penguin);
        }
    }

    private void OnDisable()
    {
        UnsubscribeFromPackageArrivals();
    }

    private void TryBeginPlannedEncounter()
    {
        if (coordinator == null)
        {
            return;
        }

        if (coordinator.TryGetExpectedArrivalTime(EffectiveTriggerPackage, out var expectedArrivalAt))
        {
            var plannedLandingAt = expectedArrivalAt + EffectiveLandingDelayAfterTrigger;
            var plannedDescentAt = plannedLandingAt - descentDuration;
            var warningStartAt = plannedDescentAt - targetLeadTime;
            if (Time.time >= warningStartAt)
            {
                BeginTarget(plannedDescentAt, plannedLandingAt);
            }
            return;
        }

        // A fallback only matters if a scene is configured without the
        // shared scheduler. In the authored yard, the schedule is available
        // long before the trigger parcel reaches its discharge point.
        if (coordinator.DeliveredPackageCount >= EffectiveTriggerPackage)
        {
            BeginTarget(Time.time, Time.time + EffectiveLandingDelayAfterTrigger);
            SpawnPenguin();
        }
    }

    private void BeginTarget(float plannedDescentAt, float plannedLandingAt)
    {
        landingPoint = FindLandingPoint();
        if (landingPoint == null || penguinPrefab == null)
        {
            Debug.LogWarning("Penguin encounter needs a model and at least one landing point.");
            state = State.Finished;
            return;
        }

        landingPosition = landingPoint.position;
        descentStartsAt = plannedDescentAt;
        descentLandingAt = Mathf.Max(plannedDescentAt + 0.1f, plannedLandingAt);
        CreateWarningSign();
        stateElapsed = 0f;
        state = State.Target;
    }

    private void UpdateTarget()
    {
        stateElapsed += Time.deltaTime;
        UpdateWarningSign();

        if (Time.time >= descentStartsAt) SpawnPenguin();
    }

    private void PlayPenguinHelicopter()
    {
        var clip = Resources.Load<AudioClip>("Audio/PenguinHelicopter");
        if (clip == null) return;
        var source = gameObject.AddComponent<AudioSource>();
        source.spatialBlend = 0f;
        source.volume = 0.8f;
        source.PlayOneShot(clip);
        Destroy(source, clip.length + 0.1f);
    }

    private void PlayPenguinBoarding()
    {
        var clip = Resources.Load<AudioClip>("Audio/PenguinBoarding");
        if (clip == null) return;
        var source = gameObject.AddComponent<AudioSource>();
        source.spatialBlend = 0f;
        source.volume = 0.08f;
        source.PlayOneShot(clip);
        Destroy(source, clip.length + 0.1f);
    }

    private void SpawnPenguin()
    {
        DestroyRuntime(warningSign);
        warningSign = null;
        warningText = null;
        warningRenderer = null;

        // The warning owns the courtyard until it fades away. Creating the
        // marker only now guarantees it cannot blink underneath the text.
        if (targetMarker == null)
        {
            targetMarker = CreateTargetMarker(landingPosition);
            PlayPenguinHelicopter();
        }

        // Do not pass Quaternion.identity here: the imported FBX has a baked
        // -90 degree axis conversion. Keeping its source rotation is what
        // keeps the penguin upright and the canopy directly above it.
        penguin = Instantiate(penguinPrefab);
        penguinBaseRotation = penguin.transform.rotation;
        penguin.transform.position = landingPosition + Vector3.up * parachuteStartHeight;
        penguin.name = "Penguin_Parachute_Encounter";
        penguin.transform.localScale *= visualScaleMultiplier;
        foreach (var collider in penguin.GetComponentsInChildren<Collider>(true)) collider.enabled = false;

        FacePenguinToCamera();
        groundedRootPosition = GetGroundedRootPosition(landingPosition);
        penguin.transform.position = groundedRootPosition + Vector3.up * parachuteStartHeight;
        descentStart = penguin.transform.position;
        descentStartsAt = Time.time;
        if (descentLandingAt <= descentStartsAt + 0.05f)
        {
            descentLandingAt = descentStartsAt + Mathf.Max(0.1f, descentDuration);
        }
        stateElapsed = 0f;
        state = State.Descending;
    }

    private void UpdateDescent()
    {
        if (penguin == null) { state = State.Finished; return; }
        stateElapsed += Time.deltaTime;
        UpdateTargetMarker();
        var descentTime = Mathf.Max(0.01f, descentLandingAt - descentStartsAt);
        var progress = Mathf.Clamp01((Time.time - descentStartsAt) / descentTime);
        var eased = Mathf.SmoothStep(0f, 1f, progress);
        var position = Vector3.Lerp(descentStart, groundedRootPosition, eased);
        var swayEnvelope = Mathf.Sin(progress * Mathf.PI);
        position += GetCameraRight() * (Mathf.Sin(stateElapsed * parachuteSwayFrequency) * parachuteSwayAmplitude * swayEnvelope);
        penguin.transform.position = position;
        FacePenguinToCamera();
        if (progress < 1f) return;

        penguin.transform.position = groundedRootPosition;
        FacePenguinToCamera();
        SetParachuteVisible(penguin.transform, false);
        KeepPenguinAboveGround(landingPosition.y);
        DestroyRuntime(targetMarker);
        targetMarker = null;
        // The coordinator reserved this interval while planning, but the
        // quiet time itself begins here – on the frame the penguin reaches
        // the concrete rather than when parcel fifteen reached its zone.
        coordinator?.NotifyPenguinLanded(Time.time);
        stateElapsed = 0f;
        state = State.Landed;
    }

    private void UpdateLanded()
    {
        if (penguin == null) { state = State.Finished; return; }
        KeepPenguinAboveGround(landingPosition.y);
        if (TouchesForklift()) { BeginBoarding(); return; }
        stateElapsed += Time.deltaTime;
        if (stateElapsed >= landedLifetime) BeginEscape();
    }

    private void BeginBoarding()
    {
        if (forklift == null || penguin == null) { state = State.Finished; return; }

        if (escapeFootPivot != null)
        {
            penguin.transform.SetParent(null, true);
            DestroyRuntime(escapeFootPivot.gameObject);
            escapeFootPivot = null;
        }
        PlayPenguinBoarding();
        boardStart = penguin.transform.position;
        var seat = driverSeatAnchor != null ? driverSeatAnchor : forklift.transform;
        var seatedRotation = GetSeatedPenguinRotation(seat);
        // Begin precisely opposite to the final driving direction. Apply
        // this around world-up before the FBX base rotation so the penguin
        // remains upright throughout the visible half-turn.
        boardingStartRotation = Quaternion.AngleAxis(180f, Vector3.up) * seatedRotation;
        penguin.transform.rotation = boardingStartRotation;
        stateElapsed = 0f;
        state = State.Boarding;
    }

    private void UpdateBoarding()
    {
        if (penguin == null || forklift == null) { state = State.Finished; return; }
        stateElapsed += Time.deltaTime;
        var progress = Mathf.Clamp01(stateElapsed / boardingDuration);
        var smooth = Mathf.SmoothStep(0f, 1f, progress);
        var seat = driverSeatAnchor != null ? driverSeatAnchor : forklift.transform;
        penguin.transform.position = GetBoardingPosition(boardStart, GetLeftFrontPillarPosition(), seat.position, forklift.transform, smooth);
        // An explicit yaw avoids Quaternion.Slerp choosing an arbitrary
        // axis for an exact 180° turn; the model can never roll onto its side.
        penguin.transform.rotation = Quaternion.AngleAxis(180f * (1f - smooth), Vector3.up) *
                                     GetSeatedPenguinRotation(seat);
        if (progress < 1f) return;

        penguin.transform.SetParent(seat, true);
        penguin.transform.localPosition = Vector3.zero;
        penguin.transform.localRotation = Quaternion.Euler(0f, 180f, 0f) * penguinBaseRotation;
        if (!speedBonusGranted)
        {
            forklift.ApplyPenguinSpeedBonus(forkliftSpeedBonusMultiplier);
            speedBonusGranted = true;
            ShowSpeedBonusSign();
        }
        state = State.Finished;
    }

    private void BeginEscape()
    {
        if (penguin == null) { state = State.Finished; return; }
        BeginGroundEscape(FindOppositeConveyorPosition(penguin.transform.position), false);
    }

    private void BeginGroundEscape(Vector3 destination, bool finishesEncounter)
    {
        if (penguin == null) { state = State.Finished; return; }
        escapeDestination = destination;
        escapeRunFinishesEncounter = finishesEncounter;
        var runDirection = escapeDestination - penguin.transform.position;
        runDirection.y = 0f;
        if (runDirection.sqrMagnitude < 0.0001f) runDirection = Vector3.right;

        var footPosition = GetPenguinFootPosition();
        footPosition.y = landingPosition.y + groundClearance + 0.10f;
        escapeFootPosition = footPosition;
        // The opposite-conveyor target uses the visual model's root height.
        // The run pivot instead travels on the concrete at the feet height.
        escapeDestination.y = escapeFootPosition.y;
        escapeFootPivot = new GameObject("Penguin_Run_Foot_Pivot")
        {
            hideFlags = HideFlags.DontSave
        }.transform;
        escapeFootPivot.position = footPosition;
        escapeFootPivot.rotation = Quaternion.LookRotation(runDirection.normalized, Vector3.up);
        penguin.transform.SetParent(escapeFootPivot, true);
        penguin.transform.rotation = escapeFootPivot.rotation * penguinBaseRotation;

        // Give the feet a tiny clearance once before the run begins. After
        // that only the foot pivot moves; nothing is snapped upward each
        // frame, so the penguin cannot appear to hop.
        KeepPenguinAboveGround(landingPosition.y);
        escapeRunBaseLocalScale = penguin.transform.localScale;
        stateElapsed = 0f;
        state = State.Escaping;
    }

    private void UpdateEscaping()
    {
        if (penguin == null || escapeFootPivot == null) { state = State.Finished; return; }
        if (!GamePauseOverlay.IsPaused && Time.timeScale > 0f && TouchesForklift())
        {
            BeginBoarding();
            return;
        }
        stateElapsed += Time.deltaTime;
        var toDestination = escapeDestination - escapeFootPosition;
        toDestination.y = 0f;
        if (toDestination.sqrMagnitude > escapeArrivalTolerance * escapeArrivalTolerance)
        {
            var travelDirection = toDestination.normalized;
            escapeFootPosition = Vector3.MoveTowards(
                escapeFootPosition,
                escapeDestination,
                escapeSpeed * Time.deltaTime);
            escapeFootPivot.position = escapeFootPosition;

            // Rotate around the feet rather than translating the body from
            // side to side. The pitch axis is world X, making the head sway
            // visibly along Z while the grounded point remains fixed.
            var sway = Mathf.Sin(stateElapsed * escapeSwayFrequency) * escapeSwayAngleDegrees;
            escapeFootPivot.rotation =
                Quaternion.AngleAxis(sway, Vector3.right) *
                Quaternion.LookRotation(travelDirection, Vector3.up);
            return;
        }

        if (escapeRunFinishesEncounter)
        {
            FinishPenguinEscape();
        }
        else
        {
            BeginEscapeCrouch();
        }
    }

    private void BeginEscapeCrouch()
    {
        if (penguin == null || escapeFootPivot == null)
        {
            state = State.Finished;
            return;
        }

        // Lock the feet to the concrete while the upper body compresses. The
        // following upward leap therefore reads as a deliberate push-off,
        // instead of as an object that simply starts flying.
        stateElapsed = 0f;
        state = State.EscapeCrouching;
    }

    private void UpdateEscapeCrouch()
    {
        if (penguin == null || escapeFootPivot == null)
        {
            state = State.Finished;
            return;
        }

        stateElapsed += Time.deltaTime;
        var progress = Mathf.Clamp01(stateElapsed / Mathf.Max(0.05f, escapeCrouchDuration));
        var crouch = Mathf.SmoothStep(0f, 1f, progress);
        SetEscapeVisualScale(Mathf.Lerp(1f, escapeCrouchScaleY, crouch));
        if (progress >= 1f) BeginEscapeJump();
    }

    private void BeginEscapeJump()
    {
        if (penguin == null) { state = State.Finished; return; }

        // Return to normal height on the moment of take-off. The feet remain
        // at their contact point until the actual jump begins one line below.
        SetEscapeVisualScale(1f);

        // The pivot owns the model during the grounded run. Detach before
        // flying so the foot point remains fixed only during that run.
        penguin.transform.SetParent(null, true);
        DestroyRuntime(escapeFootPivot.gameObject);
        escapeFootPivot = null;

        escapeJumpStart = penguin.transform.position;
        var side = Mathf.Abs(escapeDestination.x) > 0.01f
            ? Mathf.Sign(escapeDestination.x)
            : Mathf.Sign(escapeJumpStart.x);
        if (Mathf.Abs(side) < 0.01f) side = 1f;

        var feetToRootHeight = GetRootHeightAboveFeet();
        var roofClearance = FindHighestHallRoofY() + 1.50f + feetToRootHeight;
        escapeJumpApex = new Vector3(
            escapeJumpStart.x + side * 3.2f,
            Mathf.Max(escapeJumpStart.y + 2.4f, roofClearance),
            escapeJumpStart.z);
        SetParachuteVisible(penguin.transform, false);
        escapeGlideDestination = GetEscapeGlideDestination();
        FacePenguinAlong(GetEscapeFlightDirection());
        stateElapsed = 0f;
        state = State.EscapeJump;
    }

    private void SetEscapeVisualScale(float verticalMultiplier)
    {
        if (penguin == null) return;
        if (escapeRunBaseLocalScale.sqrMagnitude < 0.0001f)
        {
            escapeRunBaseLocalScale = penguin.transform.localScale;
        }

        // Keep the current sole position, rather than the pivot's origin:
        // imported models often have their root several centimetres above the
        // floor and that offset differs from the visual foot position.
        var currentFootY = GetPenguinFootPosition().y;
        var scale = escapeRunBaseLocalScale;
        scale.y *= verticalMultiplier;
        penguin.transform.localScale = scale;

        // Renderer bounds are used because the imported model's root is not
        // guaranteed to sit exactly at the soles of the penguin's feet.
        var footOffset = currentFootY - GetPenguinFootPosition().y;
        penguin.transform.position += Vector3.up * footOffset;
    }

    private void UpdateEscapeJump()
    {
        if (penguin == null) { state = State.Finished; return; }
        stateElapsed += Time.deltaTime;
        var progress = Mathf.Clamp01(stateElapsed / escapeJumpDuration);
        penguin.transform.position = GetJumpPosition(escapeJumpStart, escapeJumpApex, progress);
        FacePenguinAlong(GetEscapeFlightDirection());
        if (progress < 1f) return;

        SetParachuteVisible(penguin.transform, true);
        StartCoroutine(AnimateParachuteOpening(penguin.transform));
        escapeGlideStart = penguin.transform.position;
        stateElapsed = 0f;
        state = State.EscapeGlide;
    }

    private void UpdateEscapeGlide()
    {
        if (penguin == null) { state = State.Finished; return; }
        stateElapsed += Time.deltaTime;
        var progress = Mathf.Clamp01(stateElapsed / escapeGlideDuration);
        var velocity = (escapeJumpApex - escapeJumpStart) / Mathf.Max(0.01f, escapeJumpDuration);
        var position = GetGlidePosition(escapeGlideStart, escapeGlideDestination, velocity, progress, escapeGlideDuration);
        penguin.transform.position = position;
        FacePenguinAlong(GetEscapeFlightDirection());
        if (progress < 1f) return;

        penguin.transform.position = escapeGlideDestination;
        SetParachuteVisible(penguin.transform, false);
        KeepPenguinAboveGround(landingPosition.y);
        BeginGroundEscape(GetGreenEdgeDestination(), true);
    }

    private void CreateWarningSign()
    {
        // The landing callout introduces the penguin in Level 2 only.
        // Later levels keep the encounter and target marker without repeating
        // the large facade message.
        if (LevelProgression.CurrentLevel != FirstPenguinLevel)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(warningLabel)) return;

        warningShownAt = Time.time;
        PlayPenguinHelicopter();
        warningSign = new GameObject("Penguin_Approach_Warning") { hideFlags = HideFlags.DontSave };
        var image = Resources.Load<Texture2D>("Images/PenguinLandingWarning");
        warningImageTexture = image;
        if (image != null)
        {
            if (warningImageSprite != null) DestroyRuntime(warningImageSprite);
            warningImageSprite = Sprite.Create(image, new Rect(0f, 0f, image.width, image.height),
                new Vector2(0.5f, 0.5f), image.width / 18f);
            warningImageSprite.hideFlags = HideFlags.DontSave;
            var spriteRenderer = warningSign.AddComponent<SpriteRenderer>();
            spriteRenderer.sprite = warningImageSprite;
            warningRenderer = spriteRenderer;
        }
        else
        {
            // Keep a readable warning if the image is missing from a custom build.
            warningText = warningSign.AddComponent<TextMesh>();
            warningText.text = warningLabel.Replace(" landing", "\nlanding");
            warningText.anchor = TextAnchor.MiddleCenter;
            warningText.alignment = TextAlignment.Center;
            warningText.fontStyle = FontStyle.Bold;
            warningText.fontSize = 152;
            warningText.characterSize = 0.195f;
            warningText.color = Color.black;
            warningRenderer = warningText.GetComponent<Renderer>();
            CreateWarningDecoration();
        }
        var warningTruck = Object.FindAnyObjectByType<DeliveryTruckController>();
        warningGateRenderer = warningTruck != null && warningTruck.gate != null
            ? warningTruck.gate.GetComponentInChildren<Renderer>() : null;
        if (warningRenderer != null)
        {
            warningRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            warningRenderer.receiveShadows = false;
        }

        UpdateWarningSign();
    }

    private void CreateWarningDecoration()
    {
        if (warningRenderer == null) return;
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
        if (shader == null) return;
        if (warningDecorationMaterial != null) DestroyRuntime(warningDecorationMaterial);
        warningDecorationMaterial = new Material(shader) { hideFlags = HideFlags.DontSave };
        var bounds = warningRenderer.localBounds;
        var width = Mathf.Max(0.5f, bounds.size.x);
        var height = Mathf.Max(0.5f, bounds.size.y);
        var centre = bounds.center;
        var iconY = bounds.min.y - height * 0.24f;

        var panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
        panel.name = "Penguin_Warning_Backdrop";
        panel.hideFlags = HideFlags.DontSave;
        panel.transform.SetParent(warningSign.transform, false);
        panel.transform.localPosition = new Vector3(centre.x, centre.y - height * 0.14f, 0.04f);
        panel.transform.localScale = new Vector3(width * 1.16f, height * 1.43f, 1f);
        var collider = panel.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        var panelRenderer = panel.GetComponent<Renderer>();
        panelRenderer.sharedMaterial = warningDecorationMaterial;
        panelRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        panelRenderer.receiveShadows = false;
        var block = new MaterialPropertyBlock();
        var panelColor = new Color(0.96f, 0.86f, 0.58f, 0.92f);
        block.SetColor("_Color", panelColor);
        block.SetColor("_BaseColor", panelColor);
        panelRenderer.SetPropertyBlock(block);

        var iconWidth = width * 0.22f;
        var iconHeight = height * 0.18f;
        var arc = new Vector3[13];
        for (var i = 0; i < arc.Length; i++)
        {
            var angle = Mathf.PI * (1f - i / 12f);
            arc[i] = new Vector3(centre.x + Mathf.Cos(angle) * iconWidth * 0.5f,
                iconY + Mathf.Sin(angle) * iconHeight, -0.06f);
        }
        var ink = new Color(0.10f, 0.20f, 0.24f, 1f);
        CreateWarningStroke("Parachute_Canopy", arc, width * 0.012f, ink);
        var bottom = new Vector3(centre.x, iconY - iconHeight * 0.6f, -0.06f);
        CreateWarningStroke("Parachute_Left_Rope", new[] { arc[0], bottom }, width * 0.008f, ink);
        CreateWarningStroke("Parachute_Right_Rope", new[] { arc[arc.Length - 1], bottom }, width * 0.008f, ink);
        CreateWarningStroke("Parachute_Centre_Rope", new[] { arc[arc.Length / 2], bottom }, width * 0.008f, ink);
    }

    private void CreateWarningStroke(string name, Vector3[] points, float thickness, Color color)
    {
        var child = new GameObject(name) { hideFlags = HideFlags.DontSave };
        child.transform.SetParent(warningSign.transform, false);
        var line = child.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.sharedMaterial = warningDecorationMaterial;
        line.startColor = color;
        line.endColor = color;
        line.startWidth = line.endWidth = thickness;
        line.numCapVertices = 4;
        line.positionCount = points.Length;
        line.SetPositions(points);
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
    }

    private void UpdateWarningSign()
    {
        if (warningSign == null || warningRenderer == null) return;

        var camera = GetGameplayCamera();
        if (camera == null) return;

        var facadePosition = GetWarningYardPosition();
        warningSign.transform.SetPositionAndRotation(
            facadePosition,
            // A TextMesh draws its readable side along local -Z.
            Quaternion.LookRotation(facadePosition - camera.transform.position, camera.transform.up));

        if (warningImageTexture == null) KeepWarningClearOfGate(camera);

        var visible = !GamePauseOverlay.IsPaused &&
                      Mathf.Repeat((Time.time - warningShownAt) * Mathf.Max(0.1f, warningBlinkFrequency), 1f) < 0.64f;
        foreach (var renderer in warningSign.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = warningImageTexture == null && visible;
    }

    private void OnGUI()
    {
        if (warningSign == null || warningImageTexture == null || GamePauseOverlay.IsPaused ||
            Mathf.Repeat((Time.time - warningShownAt) * Mathf.Max(0.1f, warningBlinkFrequency), 1f) >= 0.64f) return;
        var camera = GetGameplayCamera();
        if (camera == null) return;

        // The illustration is an overlay: its transparent lower part cannot
        // intersect the floor and its complete bounds stay on the screen.
        const float margin = 12f;
        var bottomLimit = Screen.height * 0.5f - margin;
        var topLimit = margin;
        if (warningGateRenderer != null &&
            TryGetScreenBounds(camera, warningGateRenderer.bounds, out var gateBounds))
        {
            var belowGate = Screen.height - gateBounds.yMin + 8f;
            // Avoid the gate when enough of the upper half remains to show
            // a useful image; otherwise prioritize keeping the image visible.
            if (belowGate <= Screen.height * 0.25f)
                topLimit = Mathf.Max(topLimit, belowGate);
        }
        var aspect = warningImageTexture.width / (float)warningImageTexture.height;
        var maxHeight = Mathf.Max(1f, bottomLimit - topLimit);
        var width = Mathf.Min(Screen.width * 0.70f, maxHeight * aspect);
        var height = width / aspect;
        var yardPoint = camera.WorldToScreenPoint(GetWarningYardPosition());
        var targetTop = Screen.height - yardPoint.y - height * 0.5f;
        var top = Mathf.Clamp(targetTop, topLimit, Mathf.Max(topLimit, bottomLimit - height));
        var rect = new Rect((Screen.width - width) * 0.5f, top, width, height);
        GUI.DrawTexture(rect, warningImageTexture, ScaleMode.ScaleToFit, true);
    }

    private void KeepWarningClearOfGate(Camera camera)
    {
        if (warningRenderer == null || warningGateRenderer == null ||
            !TryGetScreenBounds(camera, warningRenderer.bounds, out var textBounds) ||
            !TryGetScreenBounds(camera, warningGateRenderer.bounds, out var gateBounds)) return;
        foreach (var child in warningSign.GetComponentsInChildren<Renderer>(true))
        {
            if (!TryGetScreenBounds(camera, child.bounds, out var part)) continue;
            textBounds = Rect.MinMaxRect(Mathf.Min(textBounds.xMin, part.xMin),
                Mathf.Min(textBounds.yMin, part.yMin), Mathf.Max(textBounds.xMax, part.xMax),
                Mathf.Max(textBounds.yMax, part.yMax));
        }
        if (!textBounds.Overlaps(gateBounds)) return;

        var screenPosition = camera.WorldToScreenPoint(warningSign.transform.position);
        var pixelsDown = textBounds.yMax - gateBounds.yMin + 8f;
        var shifted = camera.ScreenToWorldPoint(new Vector3(
            screenPosition.x, screenPosition.y - pixelsDown, screenPosition.z));
        warningSign.transform.position = shifted;
    }

    private static bool TryGetScreenBounds(Camera camera, Bounds bounds, out Rect result)
    {
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (var x = 0; x < 2; x++)
        for (var y = 0; y < 2; y++)
        for (var z = 0; z < 2; z++)
        {
            var point = new Vector3(x == 0 ? bounds.min.x : bounds.max.x,
                y == 0 ? bounds.min.y : bounds.max.y, z == 0 ? bounds.min.z : bounds.max.z);
            var projected = camera.WorldToScreenPoint(point);
            if (projected.z <= 0f) continue;
            min = Vector2.Min(min, projected);
            max = Vector2.Max(max, projected);
        }
        if (float.IsInfinity(min.x)) { result = default; return false; }
        result = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return true;
    }

    private static Vector3 GetWarningYardPosition()
    {
        // Move five metres in positive Z, toward the gate. The spot remains
        // on clear central concrete and below the closest screen-pinned counter.
        return new Vector3(0f, 0.25f, 6.1f);
    }

    private void UpdateTargetMarker()
    {
        UpdateTargetMarker(targetMarker);
    }

    private static void UpdateTargetMarker(GameObject marker)
    {
        if (marker == null) return;

        var pulse = 1.04f + 0.14f * Mathf.Sin(Time.time * 3.6f);
        marker.transform.localScale = new Vector3(pulse, 1f, pulse);
        var visible = Mathf.Repeat(Time.time * 1.2f, 1f) < 0.64f;
        foreach (var renderer in marker.GetComponentsInChildren<Renderer>(true)) renderer.enabled = visible;
    }

    private void ConfigurePenguinLandingPause()
    {
        if (penguinPauseConfigured || coordinator == null) return;
        if (LevelProgression.CurrentLevel == 2)
        {
            coordinator.ConfigureLevelTwoPenguinPauses(ExtraPenguinDescentDuration, targetLeadTime, 3f);
            penguinPauseConfigured = true;
            return;
        }
        if (!IsPrimaryEncounterEnabledForCurrentLevel) return;

        coordinator.ConfigurePenguinLandingPause(
            EffectiveTriggerPackage,
            EffectiveLandingDelayAfterTrigger,
            EffectiveLowerConveyorLandingPause,
            EffectiveUpperConveyorLandingPause);
        penguinPauseConfigured = true;
    }

    private void SubscribeToPackageArrivals()
    {
        if (arrivalEventCoordinator == coordinator || coordinator == null)
        {
            return;
        }

        UnsubscribeFromPackageArrivals();
        coordinator.PackageArrived += OnPackageArrived;
        arrivalEventCoordinator = coordinator;
    }

    private void UnsubscribeFromPackageArrivals()
    {
        if (arrivalEventCoordinator == null)
        {
            return;
        }

        arrivalEventCoordinator.PackageArrived -= OnPackageArrived;
        arrivalEventCoordinator = null;
    }

    private void OnPackageArrived(int packageOrdinal, float arrivedAt)
    {
        TryStartLevelFiveBonusPenguin(packageOrdinal);
        // A missing schedule should not prevent a Level 4 bonus penguin.
        if (LevelProgression.CurrentLevel == 4 && (packageOrdinal == 15 || packageOrdinal == 23))
            StartLevelFourExtraPenguin(packageOrdinal);
        if (LevelProgression.CurrentLevel == 3 && packageOrdinal == 18 &&
            !levelThreeExtraPenguinStarted && penguinPrefab != null)
        {
            var position = FindLevelFiveBonusLandingPosition();
            if (position.HasValue)
            {
                levelThreeExtraPenguinStarted = true;
                StartCoroutine(DropLevelFiveBonusPenguin(position.Value, packageOrdinal));
            }
        }
        if (LevelProgression.CurrentLevel == 2)
        {
            TryStartLevelTwoPenguin(packageOrdinal);
            return;
        }

        // Level-five penguins are intentionally independent bonuses; they
        // must not run the normal landing-pause planner.
        if (LevelProgression.CurrentLevel == 5)
        {
            return;
        }

        if (packageOrdinal != EffectiveTriggerPackage || triggerPackageArrivalObserved)
        {
            return;
        }

        triggerPackageArrivalObserved = true;
        var targetLandingAt = arrivedAt + EffectiveLandingDelayAfterTrigger;
        descentLandingAt = targetLandingAt;

        // The expected time begins the descent early. The actual event only
        // retimes the endpoint: restarting descent from the current pose
        // would visibly brake the penguin for a frame when the trigger box arrives.
        switch (state)
        {
            case State.Waiting:
                BeginTarget(arrivedAt, targetLandingAt);
                SpawnPenguin();
                break;
            case State.Target:
                descentStartsAt = Time.time;
                SpawnPenguin();
                break;
            case State.Descending:
                break;
        }
    }

    private void TryPlanLevelFourExtraPenguin(int packageOrdinal)
    {
        if (coordinator == null || penguinPrefab == null ||
            spawnedLevelFourExtraPenguins.Contains(packageOrdinal) ||
            !coordinator.TryGetExpectedArrivalTime(packageOrdinal, out var arrival)) return;

        // Start the five-second descent early, so touchdown follows this
        // particular package instead of several later packages.
        var touchdown = arrival + EffectiveLandingDelayAfterTrigger;
        if (Time.time >= touchdown - ExtraPenguinDescentDuration)
            StartLevelFourExtraPenguin(packageOrdinal);
    }

    private void StartLevelFourExtraPenguin(int packageOrdinal)
    {
        if (spawnedLevelFourExtraPenguins.Contains(packageOrdinal) || penguinPrefab == null) return;
        var position = FindLevelFiveBonusLandingPosition();
        if (!position.HasValue) return;
        spawnedLevelFourExtraPenguins.Add(packageOrdinal);
        StartCoroutine(DropLevelFiveBonusPenguin(position.Value, packageOrdinal));
    }

    private void TryPreannounceLevelTwoWarning()
    {
        if (levelTwoWarningPreannounced || coordinator == null || penguinPrefab == null ||
            coordinator.DeliveredPackageCount >= 5 ||
            !coordinator.TryGetExpectedArrivalTime(5, out var arrival)) return;
        // Catching can happen during the falling animation, so start one
        // second before the earliest possible catch rather than floor contact.
        var startsAt = arrival - ConveyorPackageMover.DropDuration - 1f;
        if (Time.time < startsAt) return;
        levelTwoWarningPreannounced = true;
        if (warningSign == null) CreateWarningSign();
    }

    private void TryStartLevelTwoPenguin(int packageOrdinal)
    {
        if ((packageOrdinal != 5 && packageOrdinal != 15) ||
            spawnedLevelTwoPenguins.Contains(packageOrdinal) || penguinPrefab == null) return;
        var position = FindLevelFiveBonusLandingPosition();
        if (!position.HasValue) return;
        spawnedLevelTwoPenguins.Add(packageOrdinal);
        StartCoroutine(DropLevelTwoPenguin(position.Value, packageOrdinal));
    }

    private IEnumerator DropLevelTwoPenguin(Vector3 position, int threshold)
    {
        if (threshold == 5)
        {
            levelTwoWarningPreannounced = true;
            if (warningSign == null) CreateWarningSign();
            yield return new WaitForSeconds(targetLeadTime);
            if (warningSign != null)
                StartCoroutine(FinishWarningCycle(warningSign));
        }
        yield return StartCoroutine(DropLevelFiveBonusPenguin(position, threshold));
    }

    private IEnumerator FinishWarningCycle(GameObject sign)
    {
        var frequency = Mathf.Max(0.1f, warningBlinkFrequency);
        var phase = Mathf.Repeat((Time.time - warningShownAt) * frequency, 1f);
        var remaining = (1f - phase) / frequency;
        yield return new WaitForSeconds(remaining);
        if (sign != warningSign) yield break;
        DestroyRuntime(sign);
        warningSign = null;
        warningText = null;
        warningRenderer = null;
    }

    private void TryStartLevelFiveBonusPenguin(int packageOrdinal)
    {
        if (LevelProgression.CurrentLevel != 5 ||
            System.Array.IndexOf(LevelFiveBonusPenguinPackages, packageOrdinal) < 0 ||
            spawnedLevelFiveBonusPenguins.Contains(packageOrdinal) ||
            penguinPrefab == null)
        {
            return;
        }

        var position = FindLevelFiveBonusLandingPosition();
        if (!position.HasValue)
        {
            return;
        }

        spawnedLevelFiveBonusPenguins.Add(packageOrdinal);
        StartCoroutine(DropLevelFiveBonusPenguin(position.Value, packageOrdinal));
    }

    private IEnumerator DropLevelFiveBonusPenguin(Vector3 groundPosition, int packageOrdinal)
    {
        var extraPenguin = Instantiate(penguinPrefab);
        if (extraPenguin == null)
        {
            yield break;
        }

        extraPenguin.name = $"Level5_Bonus_Penguin_{packageOrdinal:00}";
        extraPenguin.hideFlags = HideFlags.DontSave;
        extraPenguin.transform.localScale *= visualScaleMultiplier;
        foreach (var collider in extraPenguin.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }

        SetParachuteVisible(extraPenguin.transform, true);
        var baseRotation = extraPenguin.transform.rotation;
        var groundedPosition = GetGroundedRootPosition(extraPenguin.transform, groundPosition);
        var startPosition = groundedPosition + Vector3.up * parachuteStartHeight;
        var target = CreateTargetMarker(groundPosition);
        PlayPenguinHelicopter();
        levelFiveBonusTargets.Add(target);
        extraPenguin.transform.position = startPosition;
        levelFiveBonusPenguins.Add(extraPenguin);

        var elapsed = 0f;
        while (elapsed < ExtraPenguinDescentDuration && extraPenguin != null)
        {
            elapsed += Time.deltaTime;
            var progress = Mathf.Clamp01(elapsed / ExtraPenguinDescentDuration);
            var position = Vector3.Lerp(startPosition, groundedPosition, Mathf.SmoothStep(0f, 1f, progress));
            var sway = Mathf.Sin(elapsed * parachuteSwayFrequency + packageOrdinal) *
                       parachuteSwayAmplitude * Mathf.Sin(progress * Mathf.PI);
            extraPenguin.transform.position = position + GetCameraRight() * sway;
            FaceExtraPenguinToCamera(extraPenguin.transform, baseRotation);
            UpdateTargetMarker(target);
            yield return null;
        }

        if (extraPenguin == null)
        {
            yield break;
        }

        extraPenguin.transform.position = groundedPosition;
        SetParachuteVisible(extraPenguin.transform, false);
        KeepRootAboveGround(extraPenguin.transform, groundPosition.y);
        DestroyLevelFiveBonusTarget(target);

        var groundedElapsed = 0f;
        while (groundedElapsed < ExtraPenguinGroundDuration && extraPenguin != null)
        {
            if (TouchesForklift(extraPenguin.transform))
            {
                yield return StartCoroutine(BoardLevelFiveBonusPenguin(extraPenguin, baseRotation, packageOrdinal));
                yield break;
            }

            groundedElapsed += Time.deltaTime;
            KeepRootAboveGround(extraPenguin.transform, groundPosition.y);
            yield return null;
        }

        levelFiveBonusPenguins.Remove(extraPenguin);
        yield return StartCoroutine(EscapeLevelFiveBonusPenguin(extraPenguin, groundedPosition, baseRotation, packageOrdinal));
    }

    private Vector3? FindLevelFiveBonusLandingPosition()
    {
        if (landingPoints == null || landingPoints.Length == 0)
        {
            return null;
        }

        var start = Random.Range(0, landingPoints.Length);
        for (var offset = 0; offset < landingPoints.Length; offset++)
        {
            var candidate = landingPoints[(start + offset) % landingPoints.Length];
            if (candidate == null)
            {
                continue;
            }

            // Avoid landing directly on top of the active main penguin while
            // keeping the supplementary drops genuinely random in the yard.
            var delta = candidate.position - landingPosition;
            delta.y = 0f;
            if (penguin != null && delta.sqrMagnitude < 3.5f * 3.5f)
            {
                continue;
            }

            return candidate.position;
        }

        return landingPoints[start] != null ? landingPoints[start].position : null;
    }

    private void FaceExtraPenguinToCamera(Transform extraPenguin, Quaternion baseRotation)
    {
        var camera = GetGameplayCamera();
        if (extraPenguin == null || camera == null)
        {
            return;
        }

        var toCamera = camera.transform.position - extraPenguin.position;
        toCamera.y = 0f;
        if (toCamera.sqrMagnitude < 0.0001f)
        {
            toCamera = -camera.transform.forward;
            toCamera.y = 0f;
        }

        // The beak points along the model's converted local +Z axis. Aim the
        // root at the camera so the viewer sees the face, not the back.
        extraPenguin.rotation = Quaternion.LookRotation(toCamera.normalized, Vector3.up) * baseRotation;
    }

    private IEnumerator BoardLevelFiveBonusPenguin(GameObject bonusPenguin, Quaternion baseRotation, int packageOrdinal)
    {
        if (bonusPenguin == null || forklift == null)
        {
            yield break;
        }

        PlayPenguinBoarding();
        var seat = driverSeatAnchor != null ? driverSeatAnchor : forklift.transform;
        var startPosition = bonusPenguin.transform.position;
        var seatSideOffset = (packageOrdinal & 1) == 0 ? 0.18f : -0.18f;
        // Keep each extra penguin close to the steering wheel and let the
        // seat's own orientation determine the final, upright pose.
        var targetLocalPosition = new Vector3(seatSideOffset, 0.08f, 0.12f);
        var seatedRotation = GetSeatedPenguinRotation(seat, baseRotation);
        // Slerp can choose a sideways axis for an exact half-turn.  The
        // explicit world-up yaw below keeps the bonus penguins vertical,
        // matching the main penguin's visible boarding movement.
        bonusPenguin.transform.rotation = Quaternion.AngleAxis(180f, Vector3.up) * seatedRotation;
        var elapsed = 0f;
        while (elapsed < boardingDuration && bonusPenguin != null)
        {
            elapsed += Time.deltaTime;
            var progress = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / boardingDuration));
            var targetPosition = seat.TransformPoint(targetLocalPosition);
            var position = GetBoardingPosition(startPosition, GetLeftFrontPillarPosition(), targetPosition, forklift.transform, progress);
            var rotation = Quaternion.AngleAxis(180f * (1f - progress), Vector3.up) *
                           GetSeatedPenguinRotation(seat, baseRotation);
            bonusPenguin.transform.SetPositionAndRotation(position, rotation);
            yield return null;
        }

        if (bonusPenguin == null)
        {
            yield break;
        }

        bonusPenguin.transform.SetParent(seat, true);
        bonusPenguin.transform.localPosition = targetLocalPosition;
        bonusPenguin.transform.localRotation = Quaternion.Euler(0f, 180f, 0f) * baseRotation;
        levelFiveBonusPenguins.Remove(bonusPenguin);
        forklift.AddPenguinSpeedBonus(forkliftSpeedBonusMultiplier);
        ShowSpeedBonusSign();
    }

    private Vector3 GetLeftFrontPillarPosition()
    {
        // The forklift's forks face local -Z; its left side is therefore +X.
        // The scene's existing A-pillar anchor is on the other side. Mirror
        // its lateral coordinate, preserving its user-adjusted height/depth.
        var local = aPillarAnchor != null
            ? forklift.transform.InverseTransformPoint(aPillarAnchor.position)
            : new Vector3(0.45f, 1.58f, -0.3f);
        local.x = Mathf.Max(0.1f, Mathf.Abs(local.x));
        return forklift.transform.TransformPoint(local);
    }

    private static Vector3 GetBoardingPosition(Vector3 start, Vector3 pillar, Vector3 seat, Transform forkliftTransform, float progress)
    {
        // Approach the outside of the left pillar first, visibly swing around
        // its front, then move the short remaining distance into the seat.
        // Using a fixed side and radius keeps the same path for a catch by the
        // body or by the tips of the forks, and for all bonus penguins.
        const float radius = 0.55f;
        const float approachEnd = 0.30f;
        const float orbitEnd = 0.86f;
        var outside = forkliftTransform.right * radius;
        Vector3 position;
        if (progress < approachEnd)
        {
            var t = Mathf.SmoothStep(0f, 1f, progress / approachEnd);
            position = Vector3.Lerp(start, pillar + outside, t);
        }
        else if (progress < orbitEnd)
        {
            var t = Mathf.SmoothStep(0f, 1f, (progress - approachEnd) / (orbitEnd - approachEnd));
            position = pillar + Quaternion.AngleAxis(190f * t, Vector3.up) * outside;
        }
        else
        {
            var t = Mathf.SmoothStep(0f, 1f, (progress - orbitEnd) / (1f - orbitEnd));
            var orbitExit = pillar + Quaternion.AngleAxis(190f, Vector3.up) * outside;
            position = Vector3.Lerp(orbitExit, seat, t);
        }
        position.y = Mathf.Lerp(start.y, seat.y, progress) + Mathf.Sin(progress * Mathf.PI) * 0.45f;
        return position;
    }

    private IEnumerator EscapeLevelFiveBonusPenguin(GameObject bonusPenguin, Vector3 groundedPosition, Quaternion baseRotation, int packageOrdinal)
    {
        if (bonusPenguin == null)
        {
            yield break;
        }

        // Mirror the normal penguin's route: a grounded run toward the
        // opposite conveyor, a visible crouch and leap, then parachute flight
        // out through the side of the yard.
        var side = Mathf.Sign(groundedPosition.x);
        if (Mathf.Abs(side) < 0.01f) side = 1f;
        var runDestination = new Vector3(-side * 8f, groundedPosition.y, groundedPosition.z);
        var runPosition = bonusPenguin.transform.position;
        var runScale = bonusPenguin.transform.localScale;
        while (bonusPenguin != null && HorizontalDistanceSquared(runPosition, runDestination) > escapeArrivalTolerance * escapeArrivalTolerance)
        {
            if (!GamePauseOverlay.IsPaused && Time.timeScale > 0f && TouchesForklift(bonusPenguin.transform))
            {
                yield return StartCoroutine(BoardLevelFiveBonusPenguin(bonusPenguin, baseRotation, packageOrdinal));
                yield break;
            }
            var direction = runDestination - runPosition;
            direction.y = 0f;
            runPosition = Vector3.MoveTowards(runPosition, runDestination, escapeSpeed * Time.deltaTime);
            bonusPenguin.transform.position = runPosition;
            var sway = Mathf.Sin(Time.time * escapeSwayFrequency) * escapeSwayAngleDegrees;
            bonusPenguin.transform.rotation = Quaternion.AngleAxis(sway, Vector3.right) *
                                              Quaternion.LookRotation(direction.normalized, Vector3.up) * baseRotation;
            KeepRootAboveGround(bonusPenguin.transform, groundedPosition.y);
            yield return null;
        }

        if (bonusPenguin == null)
        {
            yield break;
        }

        // Check the final step too: it may have ended the run right beside
        // the forklift, before the next iteration can test contact.
        if (!GamePauseOverlay.IsPaused && Time.timeScale > 0f && TouchesForklift(bonusPenguin.transform))
        {
            yield return StartCoroutine(BoardLevelFiveBonusPenguin(bonusPenguin, baseRotation, packageOrdinal));
            yield break;
        }

        var crouchElapsed = 0f;
        while (crouchElapsed < escapeCrouchDuration && bonusPenguin != null)
        {
            crouchElapsed += Time.deltaTime;
            var crouch = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(crouchElapsed / escapeCrouchDuration));
            bonusPenguin.transform.localScale = new Vector3(runScale.x, runScale.y * Mathf.Lerp(1f, escapeCrouchScaleY, crouch), runScale.z);
            KeepRootAboveGround(bonusPenguin.transform, groundedPosition.y);
            yield return null;
        }

        if (bonusPenguin == null)
        {
            yield break;
        }

        bonusPenguin.transform.localScale = runScale;
        var jumpStart = bonusPenguin.transform.position;
        var escapeDirection = new Vector3(-side, 0f, 0.20f).normalized;
        var jumpApex = new Vector3(
            jumpStart.x + escapeDirection.x * 3.2f,
            Mathf.Max(jumpStart.y + 2.4f, FindHighestHallRoofY() + 2.0f),
            jumpStart.z + escapeDirection.z * 3.2f);
        yield return StartCoroutine(MoveBonusPenguin(bonusPenguin, jumpStart, jumpApex, escapeJumpDuration, baseRotation, escapeDirection, false, Vector3.zero));

        if (bonusPenguin == null)
        {
            yield break;
        }

        SetParachuteVisible(bonusPenguin.transform, true);
        StartCoroutine(AnimateParachuteOpening(bonusPenguin.transform));
        var grass = GameObject.Find("Exterior_Grass_Ground");
        var edgeX = -side * 98f;
        if (grass != null && TryGetActiveRendererBounds(grass.transform, out var grassBounds))
        {
            edgeX = side > 0f ? grassBounds.min.x + 1.5f : grassBounds.max.x - 1.5f;
        }

        var glideDestination = new Vector3(edgeX, groundedPosition.y + 0.5f, jumpApex.z + 4.2f);
        yield return StartCoroutine(MoveBonusPenguin(bonusPenguin, jumpApex, glideDestination, escapeGlideDuration, baseRotation, escapeDirection, true, (jumpApex - jumpStart) / Mathf.Max(0.01f, escapeJumpDuration)));
        if (bonusPenguin != null)
        {
            DestroyRuntime(bonusPenguin);
        }
    }

    private IEnumerator MoveBonusPenguin(
        GameObject bonusPenguin,
        Vector3 start,
        Vector3 destination,
        float duration,
        Quaternion baseRotation,
        Vector3 facing,
        bool gliding,
        Vector3 initialVelocity)
    {
        var elapsed = 0f;
        while (elapsed < duration && bonusPenguin != null)
        {
            elapsed += Time.deltaTime;
            var progress = Mathf.Clamp01(elapsed / Mathf.Max(0.01f, duration));
            bonusPenguin.transform.position = gliding
                ? GetGlidePosition(start, destination, initialVelocity, progress, duration)
                : GetJumpPosition(start, destination, progress);
            bonusPenguin.transform.rotation = Quaternion.LookRotation(facing, Vector3.up) * baseRotation;
            yield return null;
        }
    }

    private void DestroyLevelFiveBonusTarget(GameObject target)
    {
        if (target == null)
        {
            return;
        }

        levelFiveBonusTargets.Remove(target);
        DestroyRuntime(target);
    }

    private Quaternion GetSeatedPenguinRotation(Transform seat)
    {
        return seat.rotation * Quaternion.Euler(0f, 180f, 0f) * penguinBaseRotation;
    }

    private static Quaternion GetSeatedPenguinRotation(Transform seat, Quaternion baseRotation)
    {
        return seat.rotation * Quaternion.Euler(0f, 180f, 0f) * baseRotation;
    }

    private void ShowSpeedBonusSign()
    {
        DestroyRuntime(speedBonusSign);
        if (forklift == null) return;

        speedBonusSign = new GameObject("Penguin_Speed_Bonus")
        {
            hideFlags = HideFlags.DontSave
        };
        speedBonusSign.transform.SetParent(forklift.transform, false);
        speedBonusSign.transform.localPosition = new Vector3(2.05f, 2.35f, -0.25f);

        var text = speedBonusSign.AddComponent<TextMesh>();
        text.text = "Speed +10";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.fontStyle = FontStyle.Bold;
        text.fontSize = 108;
        text.characterSize = 0.085f;
        text.color = new Color(0.35f, 1f, 0.34f, 1f);
        var renderer = text.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        speedBonusSignExpiry = Time.time + 2.25f;
        UpdateSpeedBonusSign();
    }

    private void UpdateSpeedBonusSign()
    {
        if (speedBonusSign == null) return;
        if (Time.time >= speedBonusSignExpiry)
        {
            DestroyRuntime(speedBonusSign);
            speedBonusSign = null;
            return;
        }

        var camera = GetGameplayCamera();
        if (camera == null) return;
        PositionSpeedBonusSign(camera);
        var toCamera = speedBonusSign.transform.position - camera.transform.position;
        if (toCamera.sqrMagnitude > 0.0001f)
        {
            // TextMesh is readable from local -Z.
            speedBonusSign.transform.rotation = Quaternion.LookRotation(toCamera, camera.transform.up);
        }
    }

    private void PositionSpeedBonusSign(Camera camera)
    {
        if (speedBonusSign == null || forklift == null || camera == null)
        {
            return;
        }

        // Preserve the established +10 offset, but keep it on the visible
        // side of the forklift instead of letting steering rotate it behind
        // the cab from the main gameplay camera.
        var side = camera.transform.right;
        side.y = 0f;
        if (side.sqrMagnitude < 0.0001f) side = forklift.transform.right;
        side.Normalize();
        var towardCamera = camera.transform.position - forklift.transform.position;
        towardCamera.y = 0f;
        if (towardCamera.sqrMagnitude > 0.0001f) towardCamera.Normalize();
        speedBonusSign.transform.position = forklift.transform.position +
                                            side * 2.05f + Vector3.up * 2.35f +
                                            towardCamera * 0.15f;
    }

    private void FacePenguinToCamera()
    {
        if (penguin == null) return;
        var camera = GetGameplayCamera();
        if (camera == null) return;

        var toCamera = camera.transform.position - penguin.transform.position;
        toCamera.y = 0f;
        if (toCamera.sqrMagnitude < 0.0001f)
        {
            toCamera = -camera.transform.forward;
            toCamera.y = 0f;
        }
        // The current imported rig is upright with the parachute above it,
        // but its visible beak is opposite the FBX forward axis. Reverse the
        // camera vector so the penguin descends face-first toward the main
        // camera rather than showing its back.
        FacePenguinAlong(toCamera);
    }

    private void FacePenguinAlong(Vector3 direction)
    {
        if (penguin == null) return;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;

        // The exported penguin's beak points along its local +Z axis after
        // the FBX axis conversion. Reapply that conversion after the desired
        // yaw so no pitch/roll is introduced into the vertical parachute rig.
        penguin.transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up) * penguinBaseRotation;
    }

    private Vector3 GetCameraRight()
    {
        var camera = GetGameplayCamera();
        if (camera == null) return Vector3.right;

        var right = camera.transform.right;
        right.y = 0f;
        return right.sqrMagnitude > 0.0001f ? right.normalized : Vector3.right;
    }

    private Camera GetGameplayCamera()
    {
        if (gameplayCamera != null && gameplayCamera.isActiveAndEnabled) return gameplayCamera;
        gameplayCamera = Camera.main;
        if (gameplayCamera == null) gameplayCamera = UnityEngine.Object.FindAnyObjectByType<Camera>();
        return gameplayCamera;
    }

    private Vector3 GetGroundedRootPosition(Vector3 groundPosition)
    {
        return GetGroundedRootPosition(penguin != null ? penguin.transform : null, groundPosition);
    }

    private Vector3 GetGroundedRootPosition(Transform root, Vector3 groundPosition)
    {
        var groundedPosition = groundPosition;
        if (root == null || !TryGetActiveRendererBounds(root, out var bounds))
        {
            groundedPosition.y += groundClearance;
            return groundedPosition;
        }

        var rootToLowestVisiblePoint = bounds.min.y - root.position.y;
        groundedPosition.y = groundPosition.y + groundClearance - rootToLowestVisiblePoint;
        return groundedPosition;
    }

    private void KeepPenguinAboveGround(float groundY)
    {
        KeepRootAboveGround(penguin != null ? penguin.transform : null, groundY);
    }

    private void KeepRootAboveGround(Transform root, float groundY)
    {
        if (root == null || !TryGetActiveRendererBounds(root, out var bounds)) return;
        var correction = groundY + groundClearance - bounds.min.y;
        if (correction > 0f) root.position += Vector3.up * correction;
    }

    private Vector3 FindOppositeConveyorPosition(Vector3 from)
    {
        var landingSide = Mathf.Sign(landingPosition.x);
        if (Mathf.Abs(landingSide) < 0.01f) landingSide = Mathf.Sign(from.x);
        if (Mathf.Abs(landingSide) < 0.01f) landingSide = 1f;
        var oppositeSide = -landingSide;

        var closest = new Vector3(oppositeSide * 8f, groundedRootPosition.y, from.z);
        var closestDistance = float.PositiveInfinity;
        var conveyorNames = new[] { "Conveyor_Left", "Conveyor_Right_Mirrored" };
        foreach (var conveyorName in conveyorNames)
        {
            var conveyor = GameObject.Find(conveyorName);
            if (conveyor == null || !TryGetActiveRendererBounds(conveyor.transform, out var bounds)) continue;
            if (Mathf.Sign(bounds.center.x) != oppositeSide) continue;

            var conveyorPoint = bounds.ClosestPoint(from);
            var awayFromConveyor = from - conveyorPoint;
            awayFromConveyor.y = 0f;
            if (awayFromConveyor.sqrMagnitude < 0.0001f) continue;
            var candidate = conveyorPoint + awayFromConveyor.normalized * escapeWallClearance;
            candidate.y = groundedRootPosition.y;
            var horizontalDistance = HorizontalDistanceSquared(from, candidate);
            if (horizontalDistance >= closestDistance) continue;

            closest = candidate;
            closestDistance = horizontalDistance;
        }

        return closest;
    }

    private Vector3 GetPenguinFootPosition()
    {
        if (penguin != null && TryGetActiveRendererBounds(penguin.transform, out var bounds))
        {
            return new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        }

        return penguin != null ? penguin.transform.position : landingPosition;
    }

    private float GetRootHeightAboveFeet()
    {
        return penguin == null ? 0f : Mathf.Max(0f, penguin.transform.position.y - GetPenguinFootPosition().y);
    }

    private float FindHighestHallRoofY()
    {
        var roofTop = 10.8f;
        foreach (var hallName in new[] { "North_Main_Hall", "West_Hall", "East_Hall" })
        {
            var hall = GameObject.Find(hallName);
            if (hall != null && TryGetActiveRendererBounds(hall.transform, out var bounds))
            {
                roofTop = Mathf.Max(roofTop, bounds.max.y);
            }
        }

        return roofTop;
    }

    private Vector3 GetEscapeFlightDirection()
    {
        // Use the planned glide line for both the leap and the parachute
        // descent. The penguin is therefore seen in profile, facing the
        // direction in which it escapes instead of turning back to camera.
        var direction = escapeGlideDestination - escapeJumpStart;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f)
        {
            var side = Mathf.Sign(escapeDestination.x);
            if (Mathf.Abs(side) < 0.01f) side = 1f;
            direction = new Vector3(side, 0f, 0.25f);
        }

        return direction.normalized;
    }

    private Vector3 GetGreenEdgeDestination()
    {
        // Continue the escape across the grass after landing beyond the
        // fence. The visible grass mesh defines the actual outer edge, so
        // this also follows future hand-adjustments to the yard size.
        var side = Mathf.Sign(escapeGlideDestination.x);
        if (Mathf.Abs(side) < 0.01f) side = Mathf.Sign(escapeDestination.x);
        if (Mathf.Abs(side) < 0.01f) side = 1f;

        var edgeX = side * 98f;
        var grass = GameObject.Find("Exterior_Grass_Ground");
        if (grass != null && TryGetActiveRendererBounds(grass.transform, out var grassBounds))
        {
            edgeX = side > 0f ? grassBounds.max.x - 1.5f : grassBounds.min.x + 1.5f;
        }

        return new Vector3(edgeX, landingPosition.y, escapeGlideDestination.z);
    }

    private void FinishPenguinEscape()
    {
        if (escapeFootPivot != null)
        {
            DestroyRuntime(escapeFootPivot.gameObject);
            escapeFootPivot = null;
            penguin = null;
        }
        else
        {
            DestroyRuntime(penguin);
            penguin = null;
        }

        state = State.Finished;
    }

    private Vector3 GetEscapeGlideDestination()
    {
        var side = Mathf.Abs(escapeDestination.x) > 0.01f
            ? Mathf.Sign(escapeDestination.x)
            : Mathf.Sign(escapeJumpStart.x);
        if (Mathf.Abs(side) < 0.01f) side = 1f;

        var fence = GameObject.Find(side > 0f ? "Fence_East" : "Fence_West");
        var outsideX = side * 42.5f;
        if (fence != null && TryGetActiveRendererBounds(fence.transform, out var fenceBounds))
        {
            outsideX = side > 0f ? fenceBounds.max.x + 2.5f : fenceBounds.min.x - 2.5f;
        }

        // A small Z drift keeps the descent visibly diagonal even from the
        // high camera, while the sideward path carries the penguin past the
        // fence and away from the production yard.
        var targetZ = Mathf.Clamp(escapeDestination.z + 4.2f, -26f, 18f);
        var destinationFoot = new Vector3(outsideX, landingPosition.y, targetZ);
        return GetGroundedRootPosition(destinationFoot);
    }

    private Transform FindLandingPoint()
    {
        if (landingPoints == null || landingPoints.Length == 0) return null;
        var start = Random.Range(0, landingPoints.Length);
        for (var offset = 0; offset < landingPoints.Length; offset++)
        {
            var candidate = landingPoints[(start + offset) % landingPoints.Length];
            if (candidate == null) continue;
            if (forklift == null) return candidate;
            var delta = candidate.position - forklift.transform.position;
            delta.y = 0f;
            if (delta.sqrMagnitude >= minimumLandingDistanceFromForklift * minimumLandingDistanceFromForklift) return candidate;
        }

        return landingPoints[start];
    }

    private bool TouchesForklift()
    {
        return penguin != null && TouchesForklift(penguin.transform);
    }

    private bool TouchesForklift(Transform penguinTransform)
    {
        if (forklift == null || penguinTransform == null) return false;
        if (forkliftLoadArea != null && forkliftLoadArea.loadAnchor != null)
        {
            // The load anchor is centred directly over the two tines, so this
            // gives the visible forks their own reliable capture footprint.
            var localPoint = forkliftLoadArea.loadAnchor.InverseTransformPoint(penguinTransform.position);
            var forkWidth = forkliftLoadArea.captureWidth * 0.5f + forkliftHitDistance * 0.35f;
            var forkLength = forkliftLoadArea.captureLength * 0.5f + forkliftHitDistance * 0.45f;
            if (Mathf.Abs(localPoint.x) <= forkWidth && Mathf.Abs(localPoint.z) <= forkLength) return true;
        }

        foreach (var collider in forklift.GetComponentsInChildren<Collider>(true))
        {
            if (!collider.enabled || !collider.gameObject.activeInHierarchy) continue;
            if (IsWithinHorizontalDistance(collider.ClosestPoint(penguinTransform.position), penguinTransform.position, forkliftHitDistance)) return true;
        }

        // Accept contact with either the vehicle body or its forward fork
        // footprint if a visual part has no collider. The visible forklift
        // front points along local -Z.
        var bodyCentre = forklift.transform.position;
        var forkCentre = bodyCentre - forklift.transform.forward * 1.15f;
        return IsWithinHorizontalDistance(bodyCentre, penguinTransform.position, forkliftHitDistance) ||
               IsWithinHorizontalDistance(forkCentre, penguinTransform.position, forkliftHitDistance);
    }

    private void ResolveReferences()
    {
        if (coordinator == null) coordinator = UnityEngine.Object.FindAnyObjectByType<ConveyorDropCoordinator>();
        if (forklift == null) forklift = UnityEngine.Object.FindAnyObjectByType<ForkliftController>();
        if (forkliftLoadArea == null) forkliftLoadArea = UnityEngine.Object.FindAnyObjectByType<ForkliftLoadArea>();
        SubscribeToPackageArrivals();
    }

    private static bool IsWithinHorizontalDistance(Vector3 first, Vector3 second, float distance)
    {
        return HorizontalDistanceSquared(first, second) <= distance * distance;
    }

    private static float HorizontalDistanceSquared(Vector3 first, Vector3 second)
    {
        var delta = first - second;
        delta.y = 0f;
        return delta.sqrMagnitude;
    }

    private static bool TryGetActiveRendererBounds(Transform root, out Bounds bounds)
    {
        var hasBounds = false;
        bounds = default;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else bounds.Encapsulate(renderer.bounds);
        }

        return hasBounds;
    }

    private static Vector3 GetJumpPosition(Vector3 start, Vector3 apex, float progress)
    {
        var position = Vector3.Lerp(start, apex, progress);
        var heightProgress = 1f - (1f - progress) * (1f - progress);
        position.y = Mathf.Lerp(start.y, apex.y, heightProgress);
        return position;
    }

    private static Vector3 GetGlidePosition(Vector3 start, Vector3 end, Vector3 velocity, float progress, float duration)
    {
        var t = Mathf.Clamp01(progress);
        var t2 = t * t;
        var t3 = t2 * t;
        velocity.y = 0f;
        var tangent = velocity * duration;
        var position = (2f * t3 - 3f * t2 + 1f) * start +
            (t3 - 2f * t2 + t) * tangent + (-2f * t3 + 3f * t2) * end;
        position.y = Mathf.Lerp(start.y, end.y, t3);
        return position;
    }

    private IEnumerator AnimateParachuteOpening(Transform root)
    {
        var parts = new List<Transform>();
        var scales = new List<Vector3>();
        foreach (var part in root.GetComponentsInChildren<Transform>(true))
        {
            if (part == root) continue;
            var name = part.name.ToLowerInvariant();
            if (!name.Contains("parachute") && !name.Contains("canopy") && !name.Contains("line")) continue;
            var parent = part.parent;
            var nested = false;
            while (parent != null && parent != root)
            {
                var parentName = parent.name.ToLowerInvariant();
                if (parentName.Contains("parachute") || parentName.Contains("canopy") || parentName.Contains("line"))
                {
                    nested = true;
                    break;
                }
                parent = parent.parent;
            }
            if (nested) continue;
            parts.Add(part);
            scales.Add(part.localScale);
        }
        const float duration = 0.4f;
        var elapsed = 0f;
        while (elapsed < duration && root != null)
        {
            var scale = Mathf.Lerp(0.3f, 1f, Mathf.SmoothStep(0f, 1f, elapsed / duration));
            for (var i = 0; i < parts.Count; i++)
                if (parts[i] != null) parts[i].localScale = scales[i] * scale;
            yield return null;
            elapsed += Time.deltaTime;
        }
        for (var i = 0; i < parts.Count; i++)
            if (parts[i] != null) parts[i].localScale = scales[i];
    }

    private static void SetParachuteVisible(Transform root, bool visible)
    {
        foreach (var part in root.GetComponentsInChildren<Transform>(true))
        {
            if (part == root) continue;
            var name = part.name.ToLowerInvariant();
            if (name.Contains("parachute") || name.Contains("canopy") || name.Contains("line")) part.gameObject.SetActive(visible);
        }
    }

    private static GameObject CreateTargetMarker(Vector3 position)
    {
        var root = new GameObject("Penguin_Landing_Target") { hideFlags = HideFlags.DontSave };
        root.transform.position = position + Vector3.up * 0.012f;
        CreateMarkerDisc("Outer_Ring", root.transform, 0f, 2.70f, new Color(1f, 0.12f, 0.06f));
        CreateMarkerDisc("Inner_Ring", root.transform, 0.01f, 1.64f, new Color(1f, 0.94f, 0.64f));
        CreateMarkerDisc("Bullseye", root.transform, 0.02f, 0.58f, new Color(1f, 0.12f, 0.06f));
        return root;
    }

    private static void CreateMarkerDisc(string name, Transform parent, float height, float diameter, Color color)
    {
        var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        disc.name = name;
        disc.hideFlags = HideFlags.DontSave;
        disc.transform.SetParent(parent, false);
        disc.transform.localPosition = Vector3.up * height;
        disc.transform.localScale = new Vector3(diameter, 0.01f, diameter);
        var collider = disc.GetComponent<Collider>();
        if (collider != null) UnityEngine.Object.Destroy(collider);
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
        var material = new Material(shader) { hideFlags = HideFlags.DontSave };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        else if (material.HasProperty("_Color")) material.color = color;
        disc.GetComponent<Renderer>().sharedMaterial = material;
    }

    private static void DestroyRuntime(UnityEngine.Object runtimeObject)
    {
        if (runtimeObject != null) UnityEngine.Object.Destroy(runtimeObject);
    }
}
