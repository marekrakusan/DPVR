using UnityEngine;

/// <summary>
/// Runs the single delivery cycle for the yard: only after the final parcel
/// arrives at its landing zone, the gate opens, the truck enters, receives
/// the forklift load and leaves.
/// </summary>
public sealed class DeliveryTruckController : MonoBehaviour
{
    private const float VehicleSpeedMultiplier = 1.5f;
    private const float ReverseSpeedFactor = 0.8f;

    public ConveyorDropCoordinator coordinator;
    public ForkliftLoadArea forkliftLoad;
    public LevelOutcomeOverlay outcomeOverlay;
    public Transform truckVisual;
    public Transform cargoAnchor;
    public GameObject cargoCover;
    [Tooltip("Tarp ribs and side logos that are hidden with the tarp while the forklift loads the truck.")]
    public GameObject[] cargoPresentation;
    [Tooltip("The accessible side of the cargo bed. The forklift only has to bring its fork load close to this point.")]
    public Transform loadingPoint;
    public Transform gate;
    [Header("Route through the yard")]
    [Tooltip("First point south of the opened gate. The truck reaches this point straight ahead.")]
    public Vector3 gateEntryPosition = new Vector3(0f, 0f, 10.7f);

    [Tooltip("The loading stop is intentionally left of the gate and angled toward the courtyard.")]
    public Vector3 loadingStopPosition = new Vector3(-3f, 0f, 6.5f);

    [Tooltip("Root yaw at the loading stop. The vehicle model's cab faces local -Z.")]
    public float loadingStopYaw = 50f;

    [Tooltip("The truck reaches this point while reversing to the right, then faces the exit.")]
    public Vector3 reverseTurnPosition = new Vector3(3f, 0f, 8.2f);

    [Tooltip("Centre line in front of the open gate. The truck reaches it on a smooth forward curve before exiting.")]
    public Vector3 gateExitPosition = new Vector3(0.2f, 0f, 14.1f);

    [Tooltip("Position outside the north hall after the forward departure.")]
    public Vector3 exitPosition = new Vector3(0.2f, 0f, 25.5f);

    public float driveSpeed = 3.5f;
    public float reverseSpeed = 2.4f;
    public float turnSpeed = 105f;
    public float gateSpeed = 2.2f;
    [Tooltip("Maximum horizontal distance of the forklift's load from the accessible side of the cargo bed.")]
    public float loadingDistance = 1f;
    [Tooltip("Larger approach zone in which a loaded forklift raises its tines for the truck.")]
    [Min(0.01f)] public float forkliftLiftZoneDistance = 2.4f;
    [Tooltip("Extra distance added only on the accessible left side of the cargo bed while the forks are raised.")]
    [Min(0f)] public float forkliftLiftZoneLeftExtension = 1f;
    [Tooltip("How long the truck remains covered after coming to a complete stop before the tarp and side lettering are hidden.")]
    [Min(0f)] public float cargoPresentationHideDelay = 1f;

    private Vector3 gateClosedScale;
    private Vector3 gateClosedPosition;
    private float gateTopY;
    private Collider gateCollider;
    private State state;
    private float loadingTimer;
    private float cargoPresentationTimer;
    private RouteCurve activeCurve;
    private Vector3 curveStart;
    private Vector3 curveControlA;
    private Vector3 curveControlB;
    private Vector3 curveEnd;
    private Quaternion curveStartRotation;
    private Quaternion curveEndRotation;
    private float curveElapsed;
    private float curveDuration;
    private Bounds cargoSideLocalBounds;
    private bool hasCargoSideLocalBounds;
    private bool gateCloseStarted;
    private bool levelOutcomeShown;

    /// <summary>
    /// The packages are re-parented from the forks to the truck when loading
    /// starts. Keep this snapshot so the completed round can still be judged
    /// once the truck has departed and the gate is shut.
    /// </summary>
    public int LoadedPackageCount { get; private set; }

    /// <summary>
    /// Lets the board over the gate keep showing the transferred load until
    /// the whole level ends. A scene reload for the next level or a restart
    /// then creates a fresh controller and resets the board naturally.
    /// </summary>
    public bool ShouldHoldLoadCounterUntilLevelEnds => LoadedPackageCount > 0;

    /// <summary>
    /// Lets Level-5 runtime hazards continue through the last parcel and the
    /// loading decision, then stop once a completed or failed result is
    /// actually on screen.
    /// </summary>
    public bool IsLevelOutcomeShown => levelOutcomeShown;

    /// <summary>
    /// A screen-pinned counter could otherwise obscure the truck while it
    /// drives through the gate or manoeuvres in the courtyard.
    /// </summary>
    public bool IsCounterPinningSuppressed => state != State.Waiting && state != State.Finished;

    private enum State
    {
        Waiting,
        Opening,
        EnteringGate,
        Parking,
        RevealingCargo,
        WaitingForForklift,
        Loading,
        ReversingTurn,
        ExitingCourtyard,
        Leaving,
        Closing,
        Finished
    }

    private enum RouteCurve
    {
        None,
        Arrival,
        Reverse,
        Exit
    }

    private void Awake()
    {
        // Level 5 owns a second, stationary delivery truck outside the gate.
        // Ensure its runtime scenario exists even after retries or Editor
        // settings that retain a stale temporary object.
        if (LevelProgression.CurrentLevel == 5)
        {
            LevelFiveTruckScenario.EnsureForCurrentScene();
            LevelFiveExteriorCameraController.EnsureForCurrentScene();
        }

        // Only the automatic delivery truck is sped up here. The forklift is
        // controlled by its own level-based movement system.
        driveSpeed *= VehicleSpeedMultiplier;
        reverseSpeed *= VehicleSpeedMultiplier * ReverseSpeedFactor;
        EnsureTruckVisible();
        SetCargoPresentation(true);
        CacheCargoSideBounds();

        if (gate != null)
        {
            gateClosedScale = gate.localScale;
            gateClosedPosition = gate.position;
            gateTopY = gate.position.y + gate.lossyScale.y * 0.5f;
            gateCollider = gate.GetComponent<Collider>();
        }
    }

    private void Update()
    {
        UpdateTruckMotionSound();

        switch (state)
        {
            case State.Waiting:
                // The conveyor layout can be refreshed in the editor after the
                // truck has been added. Recover the new coordinator instead of
                // leaving this delivery cycle attached to the destroyed one.
                if (coordinator == null)
                {
                    coordinator = Object.FindAnyObjectByType<ConveyorDropCoordinator>();
                }

                if (coordinator != null &&
                    coordinator.DeliveredPackageCount >= Mathf.Max(1, coordinator.maximumPackagesPerRound))
                {
                    // The gate must remain shut unless this level's full
                    // minimum objective was met. Checking the progression
                    // directly makes the rule apply equally to Levels 1–5
                    // (25, 26, 27, 28 and 29 packages), rather than only
                    // checking whether at least one package was caught.
                    var requiredPackages = LevelProgression.RequiredLoadedPackages;
                    if (forkliftLoad == null || forkliftLoad.LoadedPackageCount < requiredPackages)
                    {
                        state = State.Finished;
                        outcomeOverlay?.ShowResult(false, forkliftLoad != null ? forkliftLoad.CapturedPackageCount : 0);
                    }
                    else
                    {
                        state = State.Opening;
                    }
                }
                break;
            case State.Opening:
                if (SetGateOpen(true)) state = State.EnteringGate;
                break;
            case State.EnteringGate:
                EnsureTruckVisible();
                // The cab faces local -Z at yaw 0, so this is a forward drive
                // directly through the gate before the vehicle begins its turn.
                if (MoveAndRotate(gateEntryPosition, 0f, driveSpeed)) state = State.Parking;
                break;
            case State.Parking:
                // Stop a little left of the opening, with the cab angled into
                // the courtyard to leave an easy approach for the forklift.
                if (MoveAlongCurve(
                        RouteCurve.Arrival,
                        gateEntryPosition + Vector3.back * 1.35f,
                        loadingStopPosition - CabDirectionForYaw(loadingStopYaw) * 1.35f,
                        loadingStopPosition,
                        loadingStopYaw,
                        driveSpeed,
                        true))
                {
                    // Keep the tarp and side lettering on the motionless
                    // truck for one second, then reveal the cargo bed.
                    cargoPresentationTimer = Mathf.Max(0f, cargoPresentationHideDelay);
                    state = State.RevealingCargo;
                }
                break;
            case State.RevealingCargo:
                cargoPresentationTimer -= Time.deltaTime;
                if (cargoPresentationTimer <= 0f)
                {
                    SetCargoPresentation(false);
                    state = State.WaitingForForklift;
                }
                break;
            case State.WaitingForForklift:
            {
                // Level 5 adds a second, stationary truck outside the gate.
                // Its loading zone owns the fork lift while the player is
                // beside it, so this lure truck cannot lower the tines or
                // accidentally accept the same load at the same time.
                if (LevelProgression.CurrentLevel == 5 &&
                    LevelFiveTruckScenario.TryHandleExternalTruckLoading(this))
                {
                    break;
                }

                var shouldRaiseForks = IsForkliftInsideLiftZone();
                if (forkliftLoad != null)
                {
                    forkliftLoad.SetTruckLoadingLift(shouldRaiseForks);
                }

                // The forklift must complete its one-second lift before the
                // boxes are moved into the cargo bed. The actual transfer
                // still requires the tighter one-metre loading distance.
                if (CanLoadForklift() && forkliftLoad != null && forkliftLoad.IsAtTruckLoadingHeight)
                {
                    // The truck which drives into the yard in Level 5 is a
                    // deliberate decoy. Loading it ends the level in the
                    // dedicated wreck sequence instead of allowing this
                    // controller to drive its normal departure route.
                    if (LevelProgression.CurrentLevel == 5 &&
                        LevelFiveTruckScenario.TryStartLureTruckFailure(this))
                    {
                        break;
                    }

                    LoadedPackageCount = forkliftLoad.LoadedPackageCount;
                    LoadForkliftPackages();
                    forkliftLoad.SetTruckLoadingLift(false);
                    loadingTimer = 2.0f;
                    state = State.Loading;
                }
                break;
            }
            case State.Loading:
                loadingTimer -= Time.deltaTime;
                if (loadingTimer <= 0f)
                {
                    SetCargoPresentation(true);
                    state = State.ReversingTurn;
                }
                break;
            case State.ReversingTurn:
            {
                // Keep the cab facing opposite to the last portion of the
                // yellow reversing curve. The vehicle now begins its turn to
                // the green exit path only while it is already driving out,
                // instead of briefly pointing toward +Z at the end of reverse.
                var reverseControlA = Vector3.Lerp(loadingStopPosition, reverseTurnPosition, 0.24f) + new Vector3(0f, 0f, -0.55f);
                var reverseControlB = Vector3.Lerp(loadingStopPosition, reverseTurnPosition, 0.76f) + new Vector3(0f, 0f, 0.15f);
                if (MoveAlongCurve(
                        RouteCurve.Reverse,
                        reverseControlA,
                        reverseControlB,
                        reverseTurnPosition,
                        GetReverseEndYaw(reverseControlB),
                        reverseSpeed,
                        false))
                {
                    state = State.ExitingCourtyard;
                }
                break;
            }
            case State.ExitingCourtyard:
                // The final green arc moves back to the centre of the gate
                // before the truck drives out in a straight, safe line.
                if (MoveAlongCurve(
                        RouteCurve.Exit,
                        reverseTurnPosition + new Vector3(-0.15f, 0f, 1.8f),
                        gateExitPosition + Vector3.back * 1.3f,
                        gateExitPosition,
                        180f,
                        driveSpeed,
                        true))
                {
                    state = State.Leaving;
                }
                break;
            case State.Leaving:
            {
                // At yaw 180 the model's local -Z cab points along world +Z,
                // therefore this is a forward departure through the gate.
                var reachedRoadEnd = MoveAndRotate(exitPosition, 180f, driveSpeed);
                if (reachedRoadEnd)
                {
                    // Finish the gradual road fade on the exact frame that
                    // the truck reaches the outer end of the exit road.
                    FactoryAudioController.SetTruckDepartureProgress(1f);
                }

                // Close as soon as the complete visual truck has cleared the
                // opening, not after it reaches the distant end of the road.
                // The outcome belongs to that same moment, while the vehicle
                // continues its visible departure along the exterior road.
                if (!gateCloseStarted && (HasClearedGateForClosing() || reachedRoadEnd))
                {
                    gateCloseStarted = true;
                    if (!levelOutcomeShown)
                    {
                        levelOutcomeShown = true;
                        outcomeOverlay?.ShowResult(LoadedPackageCount >= outcomeOverlay.requiredLoadedPackages, LoadedPackageCount);
                    }
                }

                var gateClosed = gateCloseStarted && SetGateOpen(false);
                if (reachedRoadEnd)
                {
                    state = gateClosed ? State.Finished : State.Closing;
                }
                break;
            }
            case State.Closing:
                if (SetGateOpen(false))
                {
                    state = State.Finished;
                }
                break;
        }
    }

    private void OnDisable()
    {
        FactoryAudioController.StopTruckMotion();
        FactoryAudioController.SetGateMotion(GateMotion.Stopped);
    }

    private void UpdateTruckMotionSound()
    {
        // The engine should fade as the truck recedes along the road, not as
        // the player zooms the camera. Every other part of the route resets
        // the multiplier so arriving, reversing and loading remain audible.
        FactoryAudioController.SetTruckDepartureProgress(
            state == State.Leaving ? GetOutboundRoadProgress() : 0f);

        switch (state)
        {
            case State.EnteringGate:
            case State.Parking:
            case State.ExitingCourtyard:
            case State.Leaving:
                FactoryAudioController.SetTruckMotion(TruckMotion.Forward);
                break;
            case State.ReversingTurn:
                FactoryAudioController.SetTruckMotion(TruckMotion.Reverse);
                break;
            default:
                FactoryAudioController.StopTruckMotion();
                break;
        }
    }

    private float GetOutboundRoadProgress()
    {
        var roadDirection = exitPosition - gateExitPosition;
        roadDirection.y = 0f;
        var roadLengthSquared = roadDirection.sqrMagnitude;
        if (roadLengthSquared < 0.0001f)
        {
            return 1f;
        }

        var truckOffset = transform.position - gateExitPosition;
        truckOffset.y = 0f;
        return Mathf.Clamp01(Vector3.Dot(truckOffset, roadDirection) / roadLengthSquared);
    }

    private bool MoveAndRotate(Vector3 targetPosition, float targetYaw, float speed)
    {
        transform.position = Vector3.MoveTowards(transform.position, targetPosition, speed * Time.deltaTime);
        var targetRotation = Quaternion.Euler(0f, targetYaw, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRotation, turnSpeed * Time.deltaTime);

        return Vector3.SqrMagnitude(transform.position - targetPosition) < 0.0001f &&
               Quaternion.Angle(transform.rotation, targetRotation) < 0.1f;
    }

    private bool HasClearedGateForClosing()
    {
        if (truckVisual != null && TryGetActiveRendererBounds(truckVisual, out var visualBounds))
        {
            // The vehicle drives towards increasing Z through a gate whose
            // plane is centred at gateClosedPosition.z. Give the rear a small
            // physical margin before the gate begins its downward motion.
            return visualBounds.min.z >= gateClosedPosition.z + 0.25f;
        }

        // Robust fallback for replacement models without renderers.
        return transform.position.z >= gateExitPosition.z + 3.5f;
    }

    private static bool TryGetActiveRendererBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        var hasBounds = false;
        if (root == null) return false;

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        return hasBounds;
    }

    /// <summary>
    /// Travels a cubic Bezier segment. Arrival and departure follow the curve
    /// tangent; the yellow segment turns while reversing, which keeps the
    /// reverse manoeuvre believable rather than sliding through the corner.
    /// </summary>
    private bool MoveAlongCurve(
        RouteCurve curve,
        Vector3 controlA,
        Vector3 controlB,
        Vector3 targetPosition,
        float targetYaw,
        float speed,
        bool followForwardTangent)
    {
        if (activeCurve != curve)
        {
            activeCurve = curve;
            curveStart = transform.position;
            curveControlA = controlA;
            curveControlB = controlB;
            curveEnd = targetPosition;
            curveStartRotation = transform.rotation;
            curveEndRotation = Quaternion.Euler(0f, targetYaw, 0f);
            curveElapsed = 0f;
            curveDuration = Mathf.Max(0.08f, EstimateCurveLength(curveStart, curveControlA, curveControlB, curveEnd) /
                                                 Mathf.Max(0.01f, speed));
        }

        curveElapsed = Mathf.Min(curveDuration, curveElapsed + Time.deltaTime);
        var progress = Mathf.Clamp01(curveElapsed / curveDuration);
        // Ease only very slightly at the join points so each manoeuvre starts
        // and finishes without a visual jerk.
        var smoothProgress = Mathf.SmoothStep(0f, 1f, progress);
        transform.position = EvaluateCurve(curveStart, curveControlA, curveControlB, curveEnd, smoothProgress);

        if (followForwardTangent)
        {
            var tangent = EvaluateCurveTangent(curveStart, curveControlA, curveControlB, curveEnd, smoothProgress);
            if (tangent.sqrMagnitude > 0.0001f)
            {
                // The imported truck's cab looks along local -Z.
                var desiredRotation = Quaternion.LookRotation(-tangent.normalized, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation,
                    desiredRotation,
                    turnSpeed * Time.deltaTime);
            }
        }
        else
        {
            transform.rotation = Quaternion.Slerp(curveStartRotation, curveEndRotation, smoothProgress);
        }

        if (progress < 1f)
        {
            return false;
        }

        transform.position = curveEnd;
        transform.rotation = curveEndRotation;
        activeCurve = RouteCurve.None;
        return true;
    }

    private static Vector3 EvaluateCurve(Vector3 start, Vector3 controlA, Vector3 controlB, Vector3 end, float t)
    {
        var inverse = 1f - t;
        return inverse * inverse * inverse * start +
               3f * inverse * inverse * t * controlA +
               3f * inverse * t * t * controlB +
               t * t * t * end;
    }

    private static Vector3 EvaluateCurveTangent(Vector3 start, Vector3 controlA, Vector3 controlB, Vector3 end, float t)
    {
        var inverse = 1f - t;
        return 3f * inverse * inverse * (controlA - start) +
               6f * inverse * t * (controlB - controlA) +
               3f * t * t * (end - controlB);
    }

    private static float EstimateCurveLength(Vector3 start, Vector3 controlA, Vector3 controlB, Vector3 end)
    {
        const int samples = 20;
        var length = 0f;
        var previous = start;
        for (var index = 1; index <= samples; index++)
        {
            var point = EvaluateCurve(start, controlA, controlB, end, index / (float)samples);
            length += Vector3.Distance(previous, point);
            previous = point;
        }

        return length;
    }

    private static Vector3 CabDirectionForYaw(float yaw)
    {
        return Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
    }

    private float GetReverseEndYaw(Vector3 reverseControlB)
    {
        var finalTravelDirection = reverseTurnPosition - reverseControlB;
        if (finalTravelDirection.sqrMagnitude < 0.0001f)
        {
            return loadingStopYaw;
        }

        // The cab points along local -Z. Root +Z therefore points in the
        // opposite direction while the vehicle is reversing.
        return Quaternion.LookRotation(finalTravelDirection.normalized, Vector3.up).eulerAngles.y;
    }

    private void EnsureTruckVisible()
    {
        if (truckVisual == null)
        {
            return;
        }

        truckVisual.gameObject.SetActive(true);
        foreach (var renderer in truckVisual.GetComponentsInChildren<Renderer>(true))
        {
            renderer.enabled = true;
        }
    }

    private void SetCargoPresentation(bool visible)
    {
        if (cargoCover != null)
        {
            cargoCover.SetActive(visible);
        }

        if (cargoPresentation == null)
        {
            return;
        }

        foreach (var part in cargoPresentation)
        {
            if (part != null)
            {
                part.SetActive(visible);
            }
        }
    }

    private bool SetGateOpen(bool opening)
    {
        if (gate == null)
        {
            FactoryAudioController.SetGateMotion(GateMotion.Stopped);
            return true;
        }
        var targetHeightScale = opening ? gateClosedScale.y * 0.04f : gateClosedScale.y;
        var scale = gate.localScale;
        scale.y = Mathf.MoveTowards(scale.y, targetHeightScale, gateSpeed * Time.deltaTime);
        gate.localScale = scale;
        // Check the position after moving. The gate motor now stops on the
        // exact frame the door reaches its limit, then starts again only when
        // the door actually begins travelling in the other direction.
        var stillMoving = Mathf.Abs(scale.y - targetHeightScale) >= 0.001f;
        FactoryAudioController.SetGateMotion(stillMoving
            ? (opening ? GateMotion.Opening : GateMotion.Closing)
            : GateMotion.Stopped);
        var currentWorldHeight = gate.lossyScale.y;
        gate.position = new Vector3(gateClosedPosition.x, gateTopY - currentWorldHeight * 0.5f, gateClosedPosition.z);
        if (gateCollider != null) gateCollider.enabled = !opening;
        return Mathf.Abs(scale.y - targetHeightScale) < 0.001f;
    }

    private bool CanLoadForklift()
    {
        return IsForkliftWithinDistance(loadingDistance);
    }

    private bool IsForkliftInsideLiftZone()
    {
        return forkliftLoad != null && forkliftLoad.LoadedPackageCount > 0 &&
               IsForkliftWithinDistance(forkliftLiftZoneDistance + forkliftLiftZoneLeftExtension);
    }

    private bool IsForkliftWithinDistance(float maximumDistance)
    {
        if (forkliftLoad == null || forkliftLoad.LoadedPackageCount <= 0)
        {
            return false;
        }

        var forkLoadPosition = forkliftLoad.loadAnchor != null
            ? forkliftLoad.loadAnchor.position
            : forkliftLoad.transform.position;
        if (!TryGetCargoSideLocalBounds(out var cargoBounds))
        {
            // Keep the original point-distance behaviour as a safe fallback
            // when a different truck model does not include a cargo mesh.
            var cargoSidePosition = loadingPoint != null
                ? loadingPoint.position
                : cargoAnchor != null ? cargoAnchor.position : transform.position;
            forkLoadPosition.y = 0f;
            cargoSidePosition.y = 0f;
            return Vector3.Distance(forkLoadPosition, cargoSidePosition) <= Mathf.Max(0.01f, maximumDistance);
        }

        // The strip follows the actual cargo bed rather than a fixed world
        // radius. It consequently retains the correct size if the truck is
        // manually resized or rotated in Unity.
        var localForkPosition = transform.InverseTransformPoint(forkLoadPosition);
        var localLoadingPoint = loadingPoint != null
            ? transform.InverseTransformPoint(loadingPoint.position)
            : cargoBounds.center + Vector3.right * cargoBounds.extents.x;
        var accessibleSideIsPositiveX = localLoadingPoint.x >= cargoBounds.center.x;
        var sidePlaneX = accessibleSideIsPositiveX ? cargoBounds.max.x : cargoBounds.min.x;
        var signedOutwardDistance = accessibleSideIsPositiveX
            ? localForkPosition.x - sidePlaneX
            : sidePlaneX - localForkPosition.x;

        // A short inner allowance lets the fork tips reach just over the
        // truck side, while the vehicle itself remains solid to the forklift.
        const float insideCargoAllowance = 0.45f;
        var liesBesideAccessibleSide = signedOutwardDistance >= -insideCargoAllowance &&
                                       signedOutwardDistance <= Mathf.Max(0.01f, maximumDistance);
        var liesAlongCargoLength = localForkPosition.z >= cargoBounds.min.z &&
                                   localForkPosition.z <= cargoBounds.max.z;
        return liesBesideAccessibleSide && liesAlongCargoLength;
    }

    private void CacheCargoSideBounds()
    {
        hasCargoSideLocalBounds = false;
        TryGetCargoSideLocalBounds(out _);
    }

    private bool TryGetCargoSideLocalBounds(out Bounds localBounds)
    {
        if (hasCargoSideLocalBounds)
        {
            localBounds = cargoSideLocalBounds;
            return true;
        }

        var cargoBase = FindDescendant(truckVisual, "Cargo_Base");
        if (cargoBase != null && TryGetLocalBounds(cargoBase, out localBounds))
        {
            cargoSideLocalBounds = localBounds;
            hasCargoSideLocalBounds = true;
            return true;
        }

        // A BoxCollider already exists on the truck root and tracks the
        // current Unity-side vehicle dimensions. It is a robust fallback for
        // replacement models that do not expose Cargo_Base.
        var truckCollider = GetComponent<BoxCollider>();
        if (truckCollider != null)
        {
            localBounds = new Bounds(truckCollider.center, truckCollider.size);
            cargoSideLocalBounds = localBounds;
            hasCargoSideLocalBounds = true;
            return true;
        }

        localBounds = default;
        return false;
    }

    private bool TryGetLocalBounds(Transform root, out Bounds localBounds)
    {
        var hasBounds = false;
        localBounds = default;
        if (root == null)
        {
            return false;
        }

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            var rendererBounds = renderer.localBounds;
            for (var x = 0; x < 2; x++)
            {
                for (var y = 0; y < 2; y++)
                {
                    for (var z = 0; z < 2; z++)
                    {
                        var localCorner = new Vector3(
                            x == 0 ? rendererBounds.min.x : rendererBounds.max.x,
                            y == 0 ? rendererBounds.min.y : rendererBounds.max.y,
                            z == 0 ? rendererBounds.min.z : rendererBounds.max.z);
                        var truckLocalCorner = transform.InverseTransformPoint(
                            renderer.transform.TransformPoint(localCorner));
                        if (!hasBounds)
                        {
                            localBounds = new Bounds(truckLocalCorner, Vector3.zero);
                            hasBounds = true;
                        }
                        else
                        {
                            localBounds.Encapsulate(truckLocalCorner);
                        }
                    }
                }
            }
        }

        return hasBounds;
    }

    private static Transform FindDescendant(Transform root, string targetName)
    {
        if (root == null)
        {
            return null;
        }

        foreach (var candidate in root.GetComponentsInChildren<Transform>(true))
        {
            if (candidate.name == targetName)
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Transfers the fork load to this truck without beginning its departure.
    /// It is used only by the Level-5 decoy before the runtime scenario drops
    /// its five-bomb strike. A failed decoy delivery deliberately does not award a
    /// full-load forklift colour reward.
    /// </summary>
    public bool BeginLevelFiveLureLoad()
    {
        if (forkliftLoad == null || forkliftLoad.LoadedPackageCount <= 0 || cargoAnchor == null)
        {
            return false;
        }

        LoadedPackageCount = forkliftLoad.LoadedPackageCount;
        LoadForkliftPackages(false);
        forkliftLoad.SetTruckLoadingLift(false);
        state = State.Finished;
        return true;
    }

    /// <summary>
    /// Records the package transfer to the stationary truck outside the gate
    /// and finalises Level 5. The visible decoy remains parked inside the yard
    /// and never begins its automatic exit route.
    /// </summary>
    public void CompleteLevelFiveExternalDelivery(int loadedPackageCount)
    {
        if (levelOutcomeShown)
        {
            return;
        }

        LoadedPackageCount = Mathf.Max(0, loadedPackageCount);
        levelOutcomeShown = true;
        state = State.Finished;
        outcomeOverlay?.ShowFinalCompletionScoreEntry(LoadedPackageCount);
    }

    /// <summary>
    /// Shows the level failure only after the Level-5 lure crash is visible.
    /// Keeping it separate from <see cref="BeginLevelFiveLureLoad"/> lets the
    /// player see all five bombs strike the loaded truck first.
    /// </summary>
    public void CompleteLevelFiveLureFailure()
    {
        if (levelOutcomeShown)
        {
            return;
        }

        levelOutcomeShown = true;
        state = State.Finished;
        outcomeOverlay?.ShowResult(false, LoadedPackageCount);
    }

    private void LoadForkliftPackages(bool celebrateFullLoad = true)
    {
        if (forkliftLoad == null || forkliftLoad.loadAnchor == null || cargoAnchor == null) return;
        var count = forkliftLoad.loadAnchor.childCount;
        for (var index = count - 1; index >= 0; index--)
        {
            var package = forkliftLoad.loadAnchor.GetChild(index);
            package.SetParent(cargoAnchor, false);
            var column = index % 3;
            var row = (index / 3) % 2;
            var layer = index / 6;
            package.localPosition = new Vector3((column - 1) * 0.58f, 0.18f + layer * 0.38f, (row - 0.5f) * 0.78f);
            package.localRotation = Quaternion.identity;
        }

        FactoryAudioController.PlayTruckLoaded();

        // The full-load reward is intentionally triggered only after the
        // boxes have physically left the forklift and reached the truck.
        // The Level-5 decoy transfer is intentionally excluded because it
        // ends in a failed delivery rather than a completed round.
        if (celebrateFullLoad)
        {
            forkliftLoad.CelebrateFullLoadAfterTransfer();
        }
    }

    private void OnDrawGizmosSelected()
    {
        // Editor-only route preview: red arrival, yellow reverse, green exit.
        var arrivalStart = transform.position;
        Gizmos.color = new Color(1f, 0.18f, 0.08f, 0.95f);
        Gizmos.DrawLine(arrivalStart, gateEntryPosition);
        DrawCurve(
            gateEntryPosition,
            gateEntryPosition + Vector3.back * 1.35f,
            loadingStopPosition - CabDirectionForYaw(loadingStopYaw) * 1.35f,
            loadingStopPosition);

        Gizmos.color = new Color(1f, 0.9f, 0.08f, 0.95f);
        DrawCurve(
            loadingStopPosition,
            Vector3.Lerp(loadingStopPosition, reverseTurnPosition, 0.24f) + new Vector3(0f, 0f, -0.55f),
            Vector3.Lerp(loadingStopPosition, reverseTurnPosition, 0.76f) + new Vector3(0f, 0f, 0.15f),
            reverseTurnPosition);

        Gizmos.color = new Color(0.1f, 0.95f, 0.15f, 0.95f);
        DrawCurve(
            reverseTurnPosition,
            reverseTurnPosition + new Vector3(-0.15f, 0f, 1.8f),
            gateExitPosition + Vector3.back * 1.3f,
            gateExitPosition);
        Gizmos.DrawLine(gateExitPosition, exitPosition);

        Gizmos.color = Color.cyan;
        var point = loadingPoint != null ? loadingPoint.position : cargoAnchor != null ? cargoAnchor.position : transform.position;
        Gizmos.DrawWireSphere(point, loadingDistance);
    }

    private static void DrawCurve(Vector3 start, Vector3 controlA, Vector3 controlB, Vector3 end)
    {
        const int samples = 24;
        var previous = start;
        for (var index = 1; index <= samples; index++)
        {
            var point = EvaluateCurve(start, controlA, controlB, end, index / (float)samples);
            Gizmos.DrawLine(previous, point);
            previous = point;
        }
    }
}
