using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Runtime-only later-level hazard. It watches actual package arrivals, so a
/// bomb never starts merely because a box was dispatched on a long conveyor.
/// All temporary geometry disappears with the scene and does not alter the
/// player's edited factory layout.
/// </summary>
[DefaultExecutionOrder(250)]
[DisallowMultipleComponent]
public sealed class BombHazardController : MonoBehaviour
{
    private const int FirstBombLevel = 3;
    private const float GroundHeight = 0.025f;
    // Keep the target visible for three full seconds before the fall starts.
    private const float TargetLeadTime = 3.0f;
    private const float BombFallHeight = 20f;
    private const float BombFallDuration = 1.55f;
    // The two deliberate strikes on a fully loaded decoy truck should be
    // immediate punctuation, not another long player-warning sequence.
    private const float LoadedTruckBombLeadTime = 2f - BombFallDuration;
    private const float LoadedTruckBombFallDuration = BombFallDuration;
    // A strike can clip a wheel, mast or fork tip rather than landing at the
    // transform pivot. Give the entire visible vehicle a modest safety
    // margin so every genuine edge hit costs speed.
    private const float ForkliftImpactPadding = 1.30f;
    private const float DirectForkliftHitRadius = 3.10f;
    private const float BombHitSpeedPenalty = 0.05f;
    // Ordinary Level-5 strikes may blanket the yard and roofs, but they must
    // never select either delivery truck.  The dedicated failure strike is
    // the only exception and is created explicitly below.
    private const float TruckExclusionPadding = 2.1f;
    private const int SampleRate = 22050;
    // Both hazard cues deliberately stay below the package-catch feedback in
    // the final mix. The impact is still distinct without masking a catch.
    private const float BombSoundVolume = 0.20f;
    private const float BombSoundImpactTime = 2f;
    private const float ExplosionCoreScale = 0.30f;
    private const float ExplosionMaximumScale = 5.7f;
    private const float ExplosionDuration = 0.52f;

    // Eight uneven long shards, separated by short fractured breaks. Their
    // deliberately irregular spacing keeps each impact looking like a broken
    // crater rather than a perfectly symmetric star.
    private static readonly float[] ScorchOutlineAngles =
    {
        0.00f, 0.28f, 0.72f, 1.11f,
        1.58f, 1.93f, 2.40f, 2.78f,
        3.14f, 3.47f, 3.91f, 4.25f,
        4.77f, 5.05f, 5.54f, 5.96f
    };

    private static readonly float[] ScorchOutlineRadii =
    {
        1.72f, 0.68f, 1.24f, 0.49f,
        1.88f, 0.72f, 1.42f, 0.52f,
        1.63f, 0.60f, 1.18f, 0.46f,
        1.94f, 0.74f, 1.36f, 0.54f
    };

    // Keep a direct reference as the runtime root uses DontSave. Depending
    // on Unity version, a generic scene search may omit such temporary
    // objects, whereas a campaign-end clean-up must always find this one.
    private static BombHazardController activeController;
    private bool levelFiveBarrageStopped;

    public static void StopLevelFiveBarrage()
    {
        if (activeController != null) activeController.levelFiveBarrageStopped = true;
    }

    private enum TargetKind
    {
        Yard,
        FixedYard,
        UpperYard,
        Building,
        Exterior,
        Conveyor,
        LevelFiveBuilding,
        LevelFiveScenery,
        LevelFiveYard,
        LevelFiveMainBuilding,
        LevelFiveLeftBuilding,
        LevelFiveRightBuilding
    }

    private readonly struct BombPlan
    {
        public readonly int PackageOrdinal;
        public readonly TargetKind Target;
        public readonly int Variant;

        public BombPlan(int packageOrdinal, TargetKind target, int variant)
        {
            PackageOrdinal = packageOrdinal;
            Target = target;
            Variant = variant;
        }
    }

    private readonly struct SurfaceImpact
    {
        public readonly Vector3 Position;
        public readonly Vector3 Normal;

        public SurfaceImpact(Vector3 position, Vector3 normal)
        {
            Position = position;
            Normal = normal.sqrMagnitude > 0.001f ? normal.normalized : Vector3.up;
        }
    }

    private ConveyorDropCoordinator coordinator;
    private ForkliftController forklift;
    private DeliveryTruckController deliveryTruck;
    private AudioSource soundSource;
    private AudioClip bombSoundClip;
    private bool bombAudioPaused;
    private Material bombMaterial;
    private Material bombFinMaterial;
    private Material targetMaterial;
    private Material targetCentreMaterial;
    private Material explosionMaterial;
    private Material scorchMaterial;
    private BombPlan[] plans;
    private readonly HashSet<int> startedPlans = new();
    private readonly List<Vector3> selectedImpactPositions = new();
    private int levelFiveBombSequence;
    // Markers, falling bombs, flashes and scorch marks are deliberately
    // runtime-only. Tracking their roots makes it possible to remove every
    // ordinary bomb consequence when a whole campaign has ended, while an
    // ordinary retry is still free to keep the current scene unchanged.
    private readonly List<GameObject> activeEffects = new();
    private GameObject speedPenaltySign;
    private float speedPenaltySignExpiry;
    private Camera gameplayCamera;
    private bool effectsClearedForCampaignEnd;

    /// <summary>
    /// Removes ordinary bomb visuals and their forklift speed effect after a
    /// complete campaign or a true Game Over. It intentionally is not used
    /// for a simple retry of the current round.
    /// </summary>
    public static void ClearCampaignEndConsequences()
    {
        var controller = activeController != null
            ? activeController
            : Object.FindAnyObjectByType<BombHazardController>();
        if (controller != null)
        {
            controller.ClearConsequencesForCampaignEnd();
        }

        // A previous Play session can leave DontSave roots behind when Unity
        // is configured not to reload the scene. Sweep those visual roots as
        // well, so an old crater can never appear under a brand-new target.
        DestroyOrphanedBombEffects();

        if (controller == null)
        {
            Object.FindAnyObjectByType<ForkliftController>()?.ClearBombSpeedPenalty();
        }
    }

    /// <summary>
    /// Stronger version of the campaign cleanup used at the precise instant
    /// the player starts a new game.  Some Unity Editor configurations retain
    /// DontSave objects until the end of the current frame; removing them
    /// immediately here prevents even a one-frame glimpse of an old scorch
    /// mark on a supposedly fresh yard.
    /// </summary>
    public static void ClearAllConsequencesImmediately()
    {
        ClearCampaignEndConsequences();

        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (candidate == null || !IsBombEffectObject(candidate))
            {
                continue;
            }

            candidate.SetActive(false);
            Object.DestroyImmediate(candidate);
        }

        Object.FindAnyObjectByType<ForkliftController>()?.ClearBombSpeedPenalty();
    }

    /// <summary>
    /// Drops the two deliberate Level-5 trap strikes onto the loaded truck.
    /// They use the same marker, falling model, sound and impact effect as
    /// every normal bomb, and begin in the same frame: one above the cab and
    /// one above the cargo bed.  They are visual truck damage only, so they
    /// do not accidentally penalise a forklift parked beside the vehicle.
    /// </summary>
    public static IEnumerator DropLoadedYardTruckBombs(DeliveryTruckController truck)
    {
        var controller = activeController != null
            ? activeController
            : Object.FindAnyObjectByType<BombHazardController>();
        if (controller == null || truck == null)
        {
            yield break;
        }

        yield return controller.DropLoadedYardTruckBombsInternal(truck);
    }

    // The factory reloads the same scene between levels. Registering once
    // with sceneLoaded makes the hazards appear in Levels 3–5 as well as when
    // a level is reached via a skip code, rather than only on the first load.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InstallSceneLoadHook()
    {
        // This runs before the initial scene is loaded for a new Play
        // session. It removes any DontSave visuals that Unity may have kept
        // from the previous run when scene reload is disabled in the Editor.
        activeController = null;
        DestroyOrphanedBombEffects();
        SceneManager.sceneLoaded -= CreateForLoadedScene;
        SceneManager.sceneLoaded += CreateForLoadedScene;
    }

    private static void CreateForLoadedScene(Scene scene, LoadSceneMode mode)
    {
        if (!scene.IsValid() || scene.name != "FactoryYard")
        {
            return;
        }

        EnsureForCurrentScene();
    }

    /// <summary>
    /// Makes bomb hazards self-healing across retries, skip codes and Editor
    /// configurations that keep runtime DontSave objects alive. A disabled
    /// controller from an older round must never block Level 3–5 from
    /// receiving a fresh subscription to parcel-arrival events.
    /// </summary>
    public static void EnsureForCurrentScene()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || scene.name != "FactoryYard" ||
            LevelProgression.CurrentLevel < FirstBombLevel)
        {
            return;
        }

        if (activeController != null && activeController.enabled &&
            activeController.gameObject.activeInHierarchy &&
            activeController.gameObject.scene == scene)
        {
            return;
        }

        // A stopped controller belongs to a previous campaign end. Dispose
        // it before creating the new round's controller, rather than letting
        // its static reference suppress all later bomb plans.
        foreach (var candidate in Resources.FindObjectsOfTypeAll<BombHazardController>())
        {
            if (candidate == null || candidate.gameObject.scene != scene)
            {
                continue;
            }

            if (candidate.enabled && candidate.gameObject.activeInHierarchy)
            {
                activeController = candidate;
                return;
            }

            Object.Destroy(candidate.gameObject);
        }

        activeController = null;
        var root = new GameObject("Runtime_Bomb_Hazards") { hideFlags = HideFlags.DontSave };
        root.AddComponent<BombHazardController>();
    }

    private void Awake()
    {
        activeController = this;
    }

    private void Start()
    {
        var level = LevelProgression.CurrentLevel;
        plans = GetPlansForLevel(level);
        coordinator = Object.FindAnyObjectByType<ConveyorDropCoordinator>();
        forklift = Object.FindAnyObjectByType<ForkliftController>();
        deliveryTruck = Object.FindAnyObjectByType<DeliveryTruckController>();
        if (coordinator == null || (level != 5 && (plans == null || plans.Length == 0)))
        {
            enabled = false;
            return;
        }

        coordinator.PackageArrived += OnPackageArrived;
        CreateMaterials();
        CreateAudio();

        // Level 5 is deliberately a continuous air raid rather than another
        // package-ordinal script. It creates targets at random intervals
        // of one to three seconds from the start of the round.
        if (level == 5)
        {
            StartCoroutine(BombardLevelFive());
        }
    }

    private void Update()
    {
        if (soundSource != null && Time.timeScale == 0f && !bombAudioPaused)
        {
            soundSource.Pause();
            bombAudioPaused = true;
        }
        else if (soundSource != null && Time.timeScale > 0f && bombAudioPaused)
        {
            soundSource.UnPause();
            bombAudioPaused = false;
        }
        UpdateSpeedPenaltySign();
    }

    private void OnDestroy()
    {
        if (activeController == this)
        {
            activeController = null;
        }

        if (coordinator != null) coordinator.PackageArrived -= OnPackageArrived;
        // A restart can interrupt a bomb coroutine before it removes its
        // marker or flash. Keep the scorch marks, but remove these temporary
        // visuals immediately so they cannot remain on the roof.
        foreach (var effect in activeEffects)
        {
            if (effect == null || !IsTransientBombEffect(effect)) continue;
            effect.SetActive(false);
            Destroy(effect);
        }
        DestroyRuntimeObject(bombMaterial);
        DestroyRuntimeObject(bombFinMaterial);
        DestroyRuntimeObject(targetMaterial);
        DestroyRuntimeObject(targetCentreMaterial);
        DestroyRuntimeObject(explosionMaterial);
        DestroyRuntimeObject(scorchMaterial);
    }

    private void OnPackageArrived(int packageOrdinal, float arrivedAt)
    {
        if (plans == null)
        {
            return;
        }

        for (var index = 0; index < plans.Length; index++)
        {
            if (plans[index].PackageOrdinal == packageOrdinal && startedPlans.Add(index))
            {
                StartCoroutine(DropBomb(plans[index]));
            }
        }
    }

    private IEnumerator BombardLevelFive()
    {
        // Start at the beginning of the round: the marker lead time still
        // gives the player three seconds before the first physical impact.
        // The final barrage keeps running after parcel 30.  It stops only
        // when Level 5 has actually reached its result state, rather than
        // cutting off just as the player moves toward either truck.
        while (enabled && !levelFiveBarrageStopped && coordinator != null &&
               (deliveryTruck == null || !deliveryTruck.IsLevelOutcomeShown))
        {
            // Each complete six-strike wave puts two bombs in the usable
            // courtyard, one directly on a conveyor, and one on each
            // building: main hall, left hall and right hall. Each strike
            // chooses a fresh random position within its assigned area.
            StartCoroutine(DropBomb(GetLevelFiveBombPlan(levelFiveBombSequence)));
            levelFiveBombSequence++;
            yield return new WaitForSeconds(Random.Range(1f, 3f));
        }
    }

    private static BombPlan GetLevelFiveBombPlan(int sequence)
    {
        var wave = Mathf.Max(0, sequence) / 6;
        return (sequence % 6) switch
        {
            0 => new BombPlan(0, TargetKind.LevelFiveYard, wave * 3),
            1 => new BombPlan(0, TargetKind.LevelFiveMainBuilding, wave),
            2 => new BombPlan(0, TargetKind.Conveyor, wave),
            3 => new BombPlan(0, TargetKind.LevelFiveLeftBuilding, wave),
            4 => new BombPlan(0, TargetKind.LevelFiveYard, wave * 3 + 2),
            _ => new BombPlan(0, TargetKind.LevelFiveRightBuilding, wave)
        };
    }

    private IEnumerator DropBomb(BombPlan plan)
    {
        var impact = ResolveImpact(plan);
        yield return DropBombAtImpact(impact);
    }

    private IEnumerator DropLoadedYardTruckBombsInternal(DeliveryTruckController truck)
    {
        var bounds = GetTruckBounds(truck);
        var forward = truck.transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
        {
            forward = Vector3.forward;
        }
        forward.Normalize();

        // The truck model's cab faces local -Z.  The cargo anchor already
        // follows the actual loaded bed, including any user-adjusted scale.
        var cabCandidate = bounds.center - forward * Mathf.Max(0.9f, bounds.extents.z * 0.58f);
        var cargoCandidate = truck.cargoAnchor != null
            ? truck.cargoAnchor.position
            : bounds.center + forward * Mathf.Max(0.9f, bounds.extents.z * 0.42f);
        cabCandidate.y = bounds.max.y;
        cargoCandidate.y = bounds.max.y;

        var cabImpact = ResolveImpactAtPosition(cabCandidate, bounds.max.y);
        var cargoImpact = ResolveImpactAtPosition(cargoCandidate, bounds.max.y);

        // Start both standard bomb coroutines together.  Their target rings,
        // fall and explosion therefore remain exactly synchronised.
        StartCoroutine(DropBombAtImpact(
            cabImpact,
            false,
            LoadedTruckBombLeadTime,
            LoadedTruckBombFallDuration));
        StartCoroutine(DropBombAtImpact(
            cargoImpact,
            false,
            LoadedTruckBombLeadTime,
            LoadedTruckBombFallDuration,
            false));
        yield return new WaitForSeconds(LoadedTruckBombLeadTime + LoadedTruckBombFallDuration + 0.05f);
    }

    private IEnumerator DropBombAtImpact(
        SurfaceImpact impact,
        bool canAffectForklift = true,
        float targetLeadTime = TargetLeadTime,
        float bombFallDuration = BombFallDuration,
        bool playSound = true)
    {
        var marker = CreateTargetMarker(impact);
        var startedAt = Time.time;
        var fallAt = startedAt + targetLeadTime;
        var impactAt = fallAt + bombFallDuration;
        var soundAt = impactAt - BombSoundImpactTime;
        var soundStarted = false;
        while (Time.time < fallAt)
        {
            if (playSound && !soundStarted && Time.time >= soundAt)
            {
                PlayOneShot(bombSoundClip, BombSoundVolume);
                soundStarted = true;
            }
            PulseMarker(marker, (Time.time - startedAt) / Mathf.Max(0.01f, targetLeadTime));
            yield return null;
        }

        var bomb = CreateBombVisual(impact.Position + Vector3.up * BombFallHeight);
        while (Time.time < impactAt)
        {
            if (playSound && !soundStarted && Time.time >= soundAt)
            {
                PlayOneShot(bombSoundClip, BombSoundVolume);
                soundStarted = true;
            }
            var progress = Mathf.Clamp01((Time.time - fallAt) / Mathf.Max(0.01f, bombFallDuration));
            bomb.transform.position = Vector3.Lerp(
                impact.Position + Vector3.up * BombFallHeight,
                // Keep every fall vertical, including on a sloped roof.
                impact.Position + Vector3.up * 0.30f,
                Mathf.SmoothStep(0f, 1f, progress));
            PulseMarker(marker, 1f + progress);
            yield return null;
        }

        // Create the impact on the same frame the bomb reaches its target.
        if (bomb != null)
        {
            bomb.transform.position = impact.Position + impact.Normal * 0.30f;
        }
        DestroyTrackedEffect(bomb);
        DestroyTrackedEffect(marker);
        Detonate(impact, canAffectForklift);
    }

    private void Detonate(SurfaceImpact impact, bool canAffectForklift = true)
    {
        CreateExplosionFlash(impact);
        CreateScorchMark(impact);

        // Only the real forklift footprint counts; roofs, conveyors and
        // nearby scenery remain purely visual impacts. A vertical strike may
        // hit the cab or mast above the transform pivot, so do not reject it
        // merely because its contact point has a different Y coordinate.
        if (canAffectForklift && forklift != null && IsDirectForkliftImpact(impact.Position))
        {
            forklift.ApplyBombSpeedPenalty(BombHitSpeedPenalty);
            ShowSpeedPenaltySign();
        }
    }

    private bool IsDirectForkliftImpact(Vector3 impactPosition)
    {
        // Use the combined vehicle footprint, including the forks and mast.
        // An impact on the outer edge should count; visually clipping a wheel
        // must not look like a harmless near miss.
        var hasFootprint = false;
        var footprint = new Bounds();
        foreach (var collider in forklift.GetComponentsInChildren<Collider>(true))
        {
            if (!collider.enabled || !collider.gameObject.activeInHierarchy) continue;

            if (!hasFootprint)
            {
                footprint = collider.bounds;
                hasFootprint = true;
            }
            else
            {
                footprint.Encapsulate(collider.bounds);
            }

            var closest = collider.ClosestPoint(impactPosition);
            closest.y = impactPosition.y;
            if ((closest - impactPosition).sqrMagnitude <= ForkliftImpactPadding * ForkliftImpactPadding)
            {
                return true;
            }
        }

        if (hasFootprint &&
            impactPosition.x >= footprint.min.x - ForkliftImpactPadding &&
            impactPosition.x <= footprint.max.x + ForkliftImpactPadding &&
            impactPosition.z >= footprint.min.z - ForkliftImpactPadding &&
            impactPosition.z <= footprint.max.z + ForkliftImpactPadding)
        {
            return true;
        }

        var horizontal = impactPosition - forklift.transform.position;
        horizontal.y = 0f;
        return horizontal.sqrMagnitude <= DirectForkliftHitRadius * DirectForkliftHitRadius;
    }

    private SurfaceImpact ResolveImpact(BombPlan plan)
    {
        var candidate = GetSafeCandidatePosition(plan);
        var fallbackHeight = plan.Target == TargetKind.Building ||
                             plan.Target == TargetKind.LevelFiveBuilding ||
                             plan.Target == TargetKind.LevelFiveMainBuilding ||
                             plan.Target == TargetKind.LevelFiveLeftBuilding ||
                             plan.Target == TargetKind.LevelFiveRightBuilding
            ? 8.2f
            : GroundHeight;
        return ResolveImpactAtPosition(candidate, fallbackHeight);
    }

    private SurfaceImpact ResolveImpactAtPosition(Vector3 candidate, float fallbackHeight)
    {
        if (Physics.Raycast(candidate + Vector3.up * 60f, Vector3.down, out var hit, 100f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            return new SurfaceImpact(hit.point, hit.normal);
        }

        return new SurfaceImpact(new Vector3(candidate.x, fallbackHeight, candidate.z), Vector3.up);
    }

    private Vector3 GetSafeCandidatePosition(BombPlan plan)
    {
        // Keep the planned target type and timing, but randomize the point
        // within its area on every attempt and avoid repeating recent points.
        // Level 5 additionally routes ordinary strikes around both trucks.
        const int maxAttempts = 128;
        const float minimumSeparation = 0.4f;
        var avoidTrucks = LevelProgression.CurrentLevel == 5;
        var hasSafeFallback = false;
        var safeFallback = Vector3.zero;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var candidatePlan = new BombPlan(
                plan.PackageOrdinal,
                plan.Target,
                Random.Range(0, 192));
            var candidate = GetCandidatePosition(candidatePlan);
            var jitter = plan.Target == TargetKind.Conveyor ? new Vector2(0.06f, 0.7f)
                : plan.Target == TargetKind.FixedYard ? new Vector2(0.8f, 0.8f)
                : new Vector2(0.25f, 0.25f);
            candidate.x += Random.Range(-jitter.x, jitter.x);
            candidate.z += Random.Range(-jitter.y, jitter.y);

            if (avoidTrucks && IsInsideAnyTruckExclusion(candidate)) continue;
            if (!hasSafeFallback)
            {
                safeFallback = candidate;
                hasSafeFallback = true;
            }

            var distinct = true;
            foreach (var previous in selectedImpactPositions)
            {
                var dx = candidate.x - previous.x;
                var dz = candidate.z - previous.z;
                if (dx * dx + dz * dz < minimumSeparation * minimumSeparation)
                {
                    distinct = false;
                    break;
                }
            }
            if (distinct)
            {
                selectedImpactPositions.Add(candidate);
                return candidate;
            }
        }

        // Saturated areas can eventually run out of widely spaced points in
        // a long Level-5 barrage. Prefer another safe randomized point in the
        // same area, even if it is close to an earlier impact.
        if (hasSafeFallback)
        {
            selectedImpactPositions.Add(safeFallback);
            return safeFallback;
        }

        // A player-edited layout can make an entire target area unsafe. Use
        // the yard only in that exceptional case, never an occupied truck.
        for (var fallbackVariant = 0; fallbackVariant < 192; fallbackVariant++)
        {
            var fallback = GetLevelFiveYardPosition(Random.Range(0, 192));
            if (!IsInsideAnyTruckExclusion(fallback))
            {
                selectedImpactPositions.Add(fallback);
                return fallback;
            }
        }

        // The two truck exclusion areas cannot cover the entire yard, but
        // retain a deterministic last resort for a deliberately extreme
        // player-edited layout.
        return new Vector3(-6.25f, GroundHeight, -9.5f);
    }

    private static bool IsInsideAnyTruckExclusion(Vector3 candidate)
    {
        foreach (var truck in Resources.FindObjectsOfTypeAll<DeliveryTruckController>())
        {
            if (truck == null || !truck.gameObject.scene.IsValid() ||
                !truck.gameObject.activeInHierarchy)
            {
                continue;
            }

            if (TryGetTruckBounds(truck, out var bounds) &&
                IsInsideTruckExclusion(candidate, bounds))
            {
                return true;
            }
        }

        // The final-level parking truck is a runtime duplicate without a
        // DeliveryTruckController, so test its visual/collider bounds too.
        var exteriorTruck = GameObject.Find("Level5_External_Parking_Truck");
        return exteriorTruck != null && exteriorTruck.activeInHierarchy &&
               TryGetHierarchyBounds(exteriorTruck.transform, out var exteriorBounds) &&
               IsInsideTruckExclusion(candidate, exteriorBounds);
    }

    private static bool IsInsideTruckExclusion(Vector3 candidate, Bounds bounds)
    {
        var closestX = Mathf.Clamp(candidate.x, bounds.min.x, bounds.max.x);
        var closestZ = Mathf.Clamp(candidate.z, bounds.min.z, bounds.max.z);
        var deltaX = candidate.x - closestX;
        var deltaZ = candidate.z - closestZ;
        return deltaX * deltaX + deltaZ * deltaZ <= TruckExclusionPadding * TruckExclusionPadding;
    }

    private static Bounds GetTruckBounds(DeliveryTruckController truck)
    {
        if (TryGetTruckBounds(truck, out var bounds))
        {
            return bounds;
        }

        return new Bounds(
            truck.transform.position + Vector3.up * 1.5f,
            new Vector3(2.8f, 3f, 6.4f));
    }

    private static bool TryGetTruckBounds(DeliveryTruckController truck, out Bounds bounds)
    {
        if (truck != null && truck.truckVisual != null &&
            TryGetHierarchyBounds(truck.truckVisual, out bounds))
        {
            return true;
        }

        if (truck != null && TryGetHierarchyBounds(truck.transform, out bounds))
        {
            return true;
        }

        bounds = default;
        return false;
    }

    private static bool TryGetHierarchyBounds(Transform root, out Bounds bounds)
    {
        var hasBounds = false;
        bounds = default;
        if (root == null)
        {
            return false;
        }

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
            {
                continue;
            }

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

        foreach (var collider in root.GetComponentsInChildren<Collider>(true))
        {
            if (!collider.enabled || !collider.gameObject.activeInHierarchy)
            {
                continue;
            }

            if (!hasBounds)
            {
                bounds = collider.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(collider.bounds);
            }
        }

        return hasBounds;
    }

    private Vector3 GetCandidatePosition(BombPlan plan)
    {
        return plan.Target switch
        {
            TargetKind.Yard => GetActiveYardPosition(plan.Variant),
            TargetKind.FixedYard => GetFixedYardPosition(plan.Variant),
            TargetKind.UpperYard => GetUpperYardPosition(plan.Variant),
            TargetKind.Building => GetBuildingPosition(plan.Variant),
            TargetKind.Exterior => GetExteriorPosition(plan.Variant),
            TargetKind.Conveyor => GetConveyorPosition(plan.Variant),
            TargetKind.LevelFiveBuilding => GetLevelFiveBuildingPosition(plan.Variant),
            TargetKind.LevelFiveScenery => GetLevelFiveSceneryPosition(plan.Variant),
            TargetKind.LevelFiveYard => GetLevelFiveYardPosition(plan.Variant),
            TargetKind.LevelFiveMainBuilding => GetLevelFiveMainBuildingPosition(plan.Variant),
            TargetKind.LevelFiveLeftBuilding => GetLevelFiveSideBuildingPosition(plan.Variant, -1f),
            TargetKind.LevelFiveRightBuilding => GetLevelFiveSideBuildingPosition(plan.Variant, 1f),
            _ => Vector3.zero
        };
    }

    private Vector3 GetActiveYardPosition(int variant)
    {
        // Central aisle only: the marker is dangerous but gives the player
        // room to steer away before the vertically falling bomb arrives.
        var offsets = new[]
        {
            new Vector3(-3.4f, 0f, 2.8f),
            new Vector3(3.7f, 0f, 1.8f),
            new Vector3(-1.8f, 0f, -4.3f),
        };
        var source = forklift != null ? forklift.transform.position : new Vector3(0f, GroundHeight, -4f);
        var target = source + offsets[Mathf.Abs(variant) % offsets.Length];
        target.x = Mathf.Clamp(target.x, -6.4f, 6.4f);
        target.z = Mathf.Clamp(target.z, -10.5f, 7.5f);
        target.y = GroundHeight;
        return target;
    }

    private static Vector3 GetFixedYardPosition(int variant)
    {
        // Fixed, mutually different points keep the Level-3 six-bomb pattern
        // predictable without repeatedly placing a target under the forklift.
        var points = new[]
        {
            new Vector3(-5.4f, GroundHeight, -7.8f),
            new Vector3(4.6f, GroundHeight, -4.8f),
            new Vector3(-2.2f, GroundHeight, 2.4f),
            new Vector3(5.2f, GroundHeight, 4.6f),
            new Vector3(-5.0f, GroundHeight, -1.4f),
            new Vector3(1.4f, GroundHeight, -8.4f),
        };
        return points[Mathf.Abs(variant) % points.Length];
    }

    private static Vector3 GetUpperYardPosition(int variant)
    {
        var points = new[]
        {
            new Vector3(-4.5f, GroundHeight, 9.3f), new Vector3(-2.2f, GroundHeight, 10.2f),
            new Vector3(0f, GroundHeight, 9.6f), new Vector3(2.4f, GroundHeight, 10.3f),
            new Vector3(4.7f, GroundHeight, 9.2f),
        };
        return points[Mathf.Abs(variant) % points.Length];
    }

    private static Vector3 GetBuildingPosition(int variant)
    {
        // Raycasting from above uses the halls' current, user-authored roofs.
        var points = new[]
        {
            new Vector3(-16.4f, 0f, 1.5f), new Vector3(16.4f, 0f, 2.5f),
            new Vector3(-14.8f, 0f, 8.2f), new Vector3(14.8f, 0f, 8.8f),
            new Vector3(-7.6f, 0f, 17.2f), new Vector3(0f, 0f, 18.5f),
            new Vector3(7.6f, 0f, 17.2f), new Vector3(-18.0f, 0f, -4.5f),
        };
        return points[Mathf.Abs(variant) % points.Length];
    }

    private static Vector3 GetExteriorPosition(int variant)
    {
        var points = new[]
        {
            new Vector3(-24f, GroundHeight, 20f), new Vector3(-10f, GroundHeight, 25f),
            new Vector3(10f, GroundHeight, 25f), new Vector3(24f, GroundHeight, 20f),
        };
        return points[Mathf.Abs(variant) % points.Length];
    }

    private static Vector3 GetConveyorPosition(int variant)
    {
        var points = new[]
        {
            new Vector3(-10.2f, GroundHeight, -5.5f), new Vector3(10.2f, GroundHeight, -4.2f),
            new Vector3(-10.2f, GroundHeight, 4.8f), new Vector3(10.2f, GroundHeight, 4.8f),
        };
        return points[Mathf.Abs(variant) % points.Length];
    }

    private static Vector3 GetLevelFiveBuildingPosition(int sequence)
    {
        // A 12 x 4 roof grid, with a tiny cycle offset after the first pass,
        // provides a large set of visibly distinct building impacts.
        const int columns = 12;
        const int rows = 4;
        var safeSequence = Mathf.Max(0, sequence);
        var gridIndex = safeSequence % (columns * rows);
        var pass = safeSequence / (columns * rows);
        var column = gridIndex % columns;
        var row = gridIndex / columns;
        var x = Mathf.Lerp(-17.6f, 17.6f, column / (float)(columns - 1));
        var z = 16.2f + row * 2.35f;
        x += (pass % 5 - 2) * 0.11f;
        z += (pass / 5 % 5 - 2) * 0.09f;
        return new Vector3(x, 0f, z);
    }

    private static Vector3 GetLevelFiveSceneryPosition(int sequence)
    {
        // The other half of the Level-5 barrage deliberately uses the rear
        // yard, exterior concrete, scenery and conveyor vicinity instead of
        // repeatedly targeting one central forklift location.
        var points = new[]
        {
            new Vector3(-24.0f, GroundHeight, 20.0f),
            new Vector3(-22.5f, GroundHeight, 8.4f),
            new Vector3(-20.8f, GroundHeight, -4.6f),
            new Vector3(-13.4f, GroundHeight, 26.8f),
            new Vector3(-6.4f, GroundHeight, 27.4f),
            new Vector3(1.8f, GroundHeight, 27.2f),
            new Vector3(9.6f, GroundHeight, 26.6f),
            new Vector3(18.4f, GroundHeight, 26.1f),
            new Vector3(24.0f, GroundHeight, 20.0f),
            new Vector3(22.3f, GroundHeight, 7.6f),
            new Vector3(20.9f, GroundHeight, -5.2f),
            new Vector3(13.2f, GroundHeight, 27.8f),
        };
        var safeSequence = Mathf.Max(0, sequence);
        var point = points[safeSequence % points.Length];
        var pass = safeSequence / points.Length;
        point.x += (pass % 5 - 2) * 0.31f;
        point.z += (pass / 5 % 5 - 2) * 0.27f;
        return point;
    }

    private static Vector3 GetLevelFiveYardPosition(int sequence)
    {
        // A shuffled 16 x 12 courtyard grid supplies 192 unique safe ground
        // strikes before a new offset is ever needed.  It stays clear of the
        // side conveyors while still covering the whole playable yard.
        const int columns = 16;
        const int rows = 12;
        const int cellCount = columns * rows;
        var safeSequence = Mathf.Max(0, sequence);
        var pass = safeSequence / cellCount;
        var grid = (safeSequence * 37) % cellCount;
        var column = grid % columns;
        var row = grid / columns;
        var x = Mathf.Lerp(-6.25f, 6.25f, column / (float)(columns - 1));
        var z = Mathf.Lerp(-9.5f, 10.5f, row / (float)(rows - 1));
        x += (pass % 5 - 2) * 0.055f;
        z += (pass / 5 % 5 - 2) * 0.055f;
        return new Vector3(x, GroundHeight, z);
    }

    private static Vector3 GetLevelFiveMainBuildingPosition(int sequence)
    {
        // Wide, evenly distributed grid across the pitched main-hall roof.
        const int columns = 16;
        const int rows = 8;
        const int cellCount = columns * rows;
        var safeSequence = Mathf.Max(0, sequence);
        var pass = safeSequence / cellCount;
        var grid = (safeSequence * 29) % cellCount;
        var column = grid % columns;
        var row = grid / columns;
        var x = Mathf.Lerp(-13.8f, 13.8f, column / (float)(columns - 1));
        var z = Mathf.Lerp(16.4f, 23.7f, row / (float)(rows - 1));
        x += (pass % 5 - 2) * 0.055f;
        z += (pass / 5 % 5 - 2) * 0.045f;
        return new Vector3(x, 0f, z);
    }

    private static Vector3 GetLevelFiveSideBuildingPosition(int sequence, float side)
    {
        // The side halls use their own long grids.  A narrow X span keeps
        // every ray on the roof, while the many Z cells prevent repeat scars.
        const int columns = 4;
        const int rows = 32;
        const int cellCount = columns * rows;
        var safeSequence = Mathf.Max(0, sequence);
        var pass = safeSequence / cellCount;
        var grid = (safeSequence * 23) % cellCount;
        var column = grid % columns;
        var row = grid / columns;
        var localX = Mathf.Lerp(14.7f, 17.3f, column / (float)(columns - 1));
        var x = side < 0f ? -localX : localX;
        var z = Mathf.Lerp(-10.5f, 12.6f, row / (float)(rows - 1));
        x += side * (pass % 5 - 2) * 0.045f;
        z += (pass / 5 % 5 - 2) * 0.045f;
        return new Vector3(x, 0f, z);
    }

    private GameObject CreateTargetMarker(SurfaceImpact impact)
    {
        var marker = new GameObject("Bomb_Impact_Target") { hideFlags = HideFlags.DontSave };
        marker.transform.SetPositionAndRotation(
            impact.Position + impact.Normal * 0.018f,
            Quaternion.FromToRotation(Vector3.up, impact.Normal));

        var outer = CreatePrimitive("Outer_Ring", PrimitiveType.Cylinder, marker.transform, targetMaterial);
        outer.transform.localScale = new Vector3(1.12f, 0.009f, 1.12f);
        var centre = CreatePrimitive("Centre", PrimitiveType.Cylinder, marker.transform, targetCentreMaterial);
        centre.transform.localPosition = Vector3.up * 0.013f;
        centre.transform.localScale = new Vector3(0.77f, 0.009f, 0.77f);
        var horizontal = CreatePrimitive("Horizontal", PrimitiveType.Cube, marker.transform, targetMaterial);
        horizontal.transform.localPosition = Vector3.up * 0.026f;
        horizontal.transform.localScale = new Vector3(1.74f, 0.025f, 0.07f);
        var vertical = CreatePrimitive("Vertical", PrimitiveType.Cube, marker.transform, targetMaterial);
        vertical.transform.localPosition = Vector3.up * 0.026f;
        vertical.transform.localScale = new Vector3(0.07f, 0.025f, 1.74f);
        return TrackEffect(marker);
    }

    private GameObject CreateBombVisual(Vector3 position)
    {
        var root = new GameObject("Falling_Bomb") { hideFlags = HideFlags.DontSave };
        root.transform.position = position;
        var body = CreatePrimitive("Body", PrimitiveType.Capsule, root.transform, bombMaterial);
        body.transform.localScale = new Vector3(0.34f, 0.62f, 0.34f);
        var nose = CreatePrimitive("Nose", PrimitiveType.Sphere, root.transform, bombMaterial);
        nose.transform.localPosition = Vector3.up * 0.58f;
        nose.transform.localScale = new Vector3(0.35f, 0.26f, 0.35f);
        var tail = CreatePrimitive("Tail", PrimitiveType.Cylinder, root.transform, bombFinMaterial);
        tail.transform.localPosition = Vector3.down * 0.66f;
        tail.transform.localScale = new Vector3(0.21f, 0.08f, 0.21f);

        for (var index = 0; index < 4; index++)
        {
            var fin = CreatePrimitive("Fin", PrimitiveType.Cube, root.transform, bombFinMaterial);
            fin.transform.localPosition = Quaternion.Euler(0f, index * 90f, 0f) * new Vector3(0.30f, -0.48f, 0f);
            fin.transform.localRotation = Quaternion.Euler(0f, index * 90f, 0f);
            fin.transform.localScale = new Vector3(0.24f, 0.12f, 0.05f);
        }

        return TrackEffect(root);
    }

    private void PulseMarker(GameObject marker, float phase)
    {
        if (marker == null) return;
        var pulse = 1f + Mathf.Sin(Time.time * 7f) * 0.10f;
        marker.transform.localScale = Vector3.one * (pulse * (1f + phase * 0.06f));
    }

    private void CreateExplosionFlash(SurfaceImpact impact)
    {
        var root = new GameObject("Bomb_Impact_Explosion") { hideFlags = HideFlags.DontSave };
        root.transform.SetPositionAndRotation(
            impact.Position + impact.Normal * 0.14f,
            Quaternion.FromToRotation(Vector3.up, impact.Normal));
        var core = CreatePrimitive("Flash", PrimitiveType.Sphere, root.transform, explosionMaterial);
        core.transform.localScale = Vector3.one * ExplosionCoreScale;
        TrackEffect(root);
        StartCoroutine(ExpandExplosion(root.transform));
    }

    private IEnumerator ExpandExplosion(Transform root)
    {
        var elapsed = 0f;
        while (elapsed < ExplosionDuration && root != null)
        {
            elapsed += Time.deltaTime;
            root.localScale = Vector3.one * Mathf.Lerp(
                0.45f,
                ExplosionMaximumScale,
                Mathf.SmoothStep(0f, 1f, elapsed / ExplosionDuration));
            yield return null;
        }

        if (root != null) DestroyTrackedEffect(root.gameObject);
    }

    private void CreateScorchMark(SurfaceImpact impact)
    {
        var outlineCount = ScorchOutlineAngles.Length;
        var vertices = new Vector3[outlineCount + 1];
        var triangles = new int[outlineCount * 3];
        vertices[0] = Vector3.zero;
        // Rotate each irregular outline from its impact position so repeated
        // craters do not all face the same way, while keeping eight large
        // asymmetric points and the roughly three-times-larger footprint.
        var rotationOffset = Mathf.Repeat(
            impact.Position.x * 0.731f + impact.Position.z * 1.379f,
            1f) * Mathf.PI * 2f;
        for (var index = 0; index < outlineCount; index++)
        {
            var angle = ScorchOutlineAngles[index] + rotationOffset;
            var radius = ScorchOutlineRadii[index];
            vertices[index + 1] = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            triangles[index * 3] = 0;
            triangles[index * 3 + 1] = (index + 1) % outlineCount + 1;
            triangles[index * 3 + 2] = index + 1;
        }

        var scorch = new GameObject("Bomb_Scorch_8_Point") { hideFlags = HideFlags.DontSave };
        scorch.transform.SetPositionAndRotation(
            impact.Position + impact.Normal * 0.018f,
            Quaternion.FromToRotation(Vector3.up, impact.Normal));
        var filter = scorch.AddComponent<MeshFilter>();
        var mesh = new Mesh { name = "Bomb_Scorch_8_Point_Mesh", hideFlags = HideFlags.DontSave };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        filter.sharedMesh = mesh;
        var renderer = scorch.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = scorchMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        TrackEffect(scorch);
    }

    private GameObject TrackEffect(GameObject effect)
    {
        if (effect != null)
        {
            activeEffects.Add(effect);
        }

        return effect;
    }

    private void DestroyTrackedEffect(GameObject effect)
    {
        if (effect == null)
        {
            return;
        }

        activeEffects.Remove(effect);
        Destroy(effect);
    }

    private void ClearConsequencesForCampaignEnd()
    {
        if (effectsClearedForCampaignEnd)
        {
            return;
        }

        effectsClearedForCampaignEnd = true;
        StopAllCoroutines();
        if (coordinator != null)
        {
            coordinator.PackageArrived -= OnPackageArrived;
        }

        foreach (var effect in activeEffects)
        {
            if (effect != null)
            {
                // Destroy is deferred until the end of the frame. Hide the
                // effect first so a newly selected Play Game can never show
                // an old crater for even a single rendered frame.
                effect.SetActive(false);
                Destroy(effect);
            }
        }

        activeEffects.Clear();
        if (speedPenaltySign != null)
        {
            Destroy(speedPenaltySign);
            speedPenaltySign = null;
        }

        forklift?.ClearBombSpeedPenalty();
        enabled = false;
    }

    private static void DestroyOrphanedBombEffects()
    {
        // Do not search by component: the effects are intentionally simple
        // GameObjects and can be hidden with DontSave. Their distinct root
        // names let us clean only gameplay-created objects, never scene art.
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (candidate == null || !IsBombEffectObject(candidate))
            {
                continue;
            }

            // DontSave objects can survive when Unity keeps the current
            // scene in memory. Disable them before the deferred destruction
            // so the new game always starts on a visibly clean surface.
            candidate.SetActive(false);
            Object.Destroy(candidate);
        }
    }

    private static bool IsTransientBombEffect(GameObject candidate)
    {
        return candidate.name == "Bomb_Impact_Target" ||
               candidate.name == "Bomb_Impact_Explosion" ||
               candidate.name == "Falling_Bomb";
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    private static void InstallEditorTransientEffectCleanup()
    {
        UnityEditor.EditorApplication.playModeStateChanged -= OnEditorPlayModeChanged;
        UnityEditor.EditorApplication.playModeStateChanged += OnEditorPlayModeChanged;
        UnityEditor.EditorApplication.delayCall += CleanupEditorTransientEffects;
    }

    private static void OnEditorPlayModeChanged(UnityEditor.PlayModeStateChange state)
    {
        if (state == UnityEditor.PlayModeStateChange.EnteredEditMode)
            UnityEditor.EditorApplication.delayCall += CleanupEditorTransientEffects;
    }

    private static void CleanupEditorTransientEffects()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return;
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            // With scene reload disabled, Unity can retain the transient
            // root even after it no longer belongs to a valid scene. Only
            // target runtime-only roots, never persistent project assets.
            if (candidate == null || UnityEditor.EditorUtility.IsPersistent(candidate) ||
                (candidate.hideFlags & HideFlags.DontSave) == 0 || !IsTransientBombEffect(candidate)) continue;
            Object.DestroyImmediate(candidate);
        }
    }
#endif

    private static bool IsBombEffectRoot(string objectName)
    {
        return objectName == "Runtime_Bomb_Hazards" ||
               objectName.StartsWith("Bomb_", System.StringComparison.Ordinal) ||
               objectName.StartsWith("Falling_Bomb", System.StringComparison.Ordinal) ||
               objectName.StartsWith("Level5_Lure_Truck_", System.StringComparison.Ordinal);
    }

    private static bool IsBombEffectObject(GameObject candidate)
    {
#if UNITY_EDITOR
        // Resources.FindObjectsOfTypeAll includes prefab assets. Never remove
        // an asset, even if an artist gave it the same name as an effect.
        if (UnityEditor.EditorUtility.IsPersistent(candidate)) return false;
#endif
        // A retained effect root may no longer belong to a valid scene when
        // Unity keeps the scene between Play sessions. Its DontSave flag and
        // distinctive name identify it without touching authored objects.
        if (IsBombEffectRoot(candidate.name) &&
            (candidate.hideFlags & HideFlags.DontSave) != 0)
        {
            return true;
        }

        // Older retained Play sessions can preserve the irregular scorch
        // mesh while dropping or changing the parent object's name.  The
        // generated mesh itself is always marked DontSave, unlike authored
        // factory geometry, so this recognises and clears that residue too.
        var filter = candidate.GetComponent<MeshFilter>();
        if (filter != null && filter.sharedMesh != null &&
            (filter.sharedMesh.hideFlags & HideFlags.DontSave) != 0 &&
            filter.sharedMesh.name.IndexOf("Scorch", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        for (var parent = candidate.transform.parent; parent != null; parent = parent.parent)
        {
            if (IsBombEffectRoot(parent.gameObject.name) &&
                (parent.gameObject.hideFlags & HideFlags.DontSave) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private void ShowSpeedPenaltySign()
    {
        if (forklift == null)
        {
            return;
        }

        if (speedPenaltySign != null)
        {
            Destroy(speedPenaltySign);
        }

        speedPenaltySign = new GameObject("Bomb_Speed_Penalty")
        {
            hideFlags = HideFlags.DontSave
        };
        speedPenaltySign.transform.SetParent(forklift.transform, false);
        // Keep the red warning slightly farther to the right than the green
        // bonus, so it remains readable beside rather than over the forklift.
        speedPenaltySign.transform.localPosition = new Vector3(2.65f, 2.35f, -0.25f);

        var text = speedPenaltySign.AddComponent<TextMesh>();
        text.text = "Speed -5";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.fontStyle = FontStyle.Bold;
        text.fontSize = 108;
        text.characterSize = 0.085f;
        text.color = new Color(1f, 0.18f, 0.16f, 1f);
        var renderer = text.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        speedPenaltySignExpiry = Time.time + 2.25f;
        UpdateSpeedPenaltySign();
    }

    private void UpdateSpeedPenaltySign()
    {
        if (speedPenaltySign == null)
        {
            return;
        }

        if (Time.time >= speedPenaltySignExpiry)
        {
            Destroy(speedPenaltySign);
            speedPenaltySign = null;
            return;
        }

        var camera = GetGameplayCamera();
        if (camera == null)
        {
            return;
        }

        PositionSpeedPenaltySign(camera);
        var toCamera = speedPenaltySign.transform.position - camera.transform.position;
        if (toCamera.sqrMagnitude > 0.0001f)
        {
            // TextMesh is readable from its local -Z direction.
            speedPenaltySign.transform.rotation = Quaternion.LookRotation(toCamera, camera.transform.up);
        }
    }

    private void PositionSpeedPenaltySign(Camera camera)
    {
        if (speedPenaltySign == null || forklift == null || camera == null)
        {
            return;
        }

        var side = camera.transform.right;
        side.y = 0f;
        if (side.sqrMagnitude < 0.0001f) side = forklift.transform.right;
        side.Normalize();
        var towardCamera = camera.transform.position - forklift.transform.position;
        towardCamera.y = 0f;
        if (towardCamera.sqrMagnitude > 0.0001f) towardCamera.Normalize();
        speedPenaltySign.transform.position = forklift.transform.position +
                                              side * 2.65f + Vector3.up * 2.35f +
                                              towardCamera * 0.15f;
    }

    private Camera GetGameplayCamera()
    {
        if (gameplayCamera != null && gameplayCamera.isActiveAndEnabled)
        {
            return gameplayCamera;
        }

        gameplayCamera = Camera.main;
        if (gameplayCamera == null)
        {
            gameplayCamera = Object.FindAnyObjectByType<Camera>();
        }

        return gameplayCamera;
    }

    private static BombPlan[] GetPlansForLevel(int level)
    {
        return level switch
        {
            // Six impacts arrive exactly on every fifth package. The three
            // fixed-yard targets and three roof targets are all different.
            3 => new[]
            {
                new BombPlan(5, TargetKind.FixedYard, 0),
                new BombPlan(10, TargetKind.Building, 0),
                new BombPlan(15, TargetKind.FixedYard, 1),
                new BombPlan(20, TargetKind.Building, 1),
                new BombPlan(25, TargetKind.FixedYard, 2),
                new BombPlan(30, TargetKind.Building, 2),
            },
            // Ten naturally spread strikes: approximately every third
            // delivery, using roofs, outer yard, props and conveyors as well
            // as the main courtyard.
            4 => new[]
            {
                new BombPlan(3, TargetKind.FixedYard, 3),
                new BombPlan(6, TargetKind.Building, 3),
                new BombPlan(9, TargetKind.Exterior, 0),
                new BombPlan(12, TargetKind.FixedYard, 4),
                new BombPlan(15, TargetKind.Building, 4),
                new BombPlan(18, TargetKind.UpperYard, 0),
                new BombPlan(21, TargetKind.FixedYard, 5),
                new BombPlan(24, TargetKind.Building, 5),
                new BombPlan(27, TargetKind.Exterior, 1),
                new BombPlan(30, TargetKind.Conveyor, 0),
            },
            // Level 5 uses BombardLevelFive until the outcome is shown.
            5 => null,
            _ => null
        };
    }

    private void CreateMaterials()
    {
        bombMaterial = CreateUnlitMaterial(new Color(0.075f, 0.085f, 0.10f));
        bombFinMaterial = CreateUnlitMaterial(new Color(0.32f, 0.34f, 0.36f));
        targetMaterial = CreateUnlitMaterial(new Color(1f, 0.84f, 0.05f));
        targetCentreMaterial = CreateUnlitMaterial(new Color(1f, 0.42f, 0.03f));
        explosionMaterial = CreateUnlitMaterial(new Color(1f, 0.48f, 0.05f));
        scorchMaterial = CreateUnlitMaterial(new Color(0.012f, 0.014f, 0.018f));
    }

    private static Material CreateUnlitMaterial(Color color)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ??
                     Shader.Find("Unlit/Color") ??
                     Shader.Find("Standard");
        var material = new Material(shader) { hideFlags = HideFlags.DontSave };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        else if (material.HasProperty("_Color")) material.color = color;
        return material;
    }

    private void CreateAudio()
    {
        soundSource = gameObject.AddComponent<AudioSource>();
        soundSource.playOnAwake = false;
        soundSource.spatialBlend = 0f;
        soundSource.dopplerLevel = 0f;
        soundSource.rolloffMode = AudioRolloffMode.Linear;
        bombSoundClip = Resources.Load<AudioClip>("Audio/Bomb_Falling_Explosion");
    }

    private void PlayOneShot(AudioClip clip, float volume)
    {
        if (soundSource != null && clip != null) soundSource.PlayOneShot(clip, volume);
    }

    private static AudioClip CreateFallingWhistleClip()
    {
        const float duration = 1.72f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        var phase = 0f;
        for (var index = 0; index < sampleCount; index++)
        {
            var progress = index / (float)(sampleCount - 1);
            var frequency = Mathf.Lerp(220f, 1260f, progress * progress);
            phase += Mathf.PI * 2f * frequency / SampleRate;
            var fadeIn = Mathf.Sin(Mathf.PI * Mathf.Clamp01(progress / 0.10f));
            var fadeOut = Mathf.Sin(Mathf.PI * Mathf.Clamp01((1f - progress) / 0.14f));
            var whistle = Mathf.Sin(phase) * 0.14f + Mathf.Sin(phase * 0.5f) * 0.035f;
            samples[index] = whistle * fadeIn * fadeOut;
        }

        var clip = AudioClip.Create("Bomb_Falling_Whistle", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static AudioClip CreateExplosionClip()
    {
        const float duration = 0.62f;
        var sampleCount = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[sampleCount];
        for (var index = 0; index < sampleCount; index++)
        {
            var time = index / (float)SampleRate;
            var progress = time / duration;
            var fadeOut = Mathf.Sin(Mathf.PI * Mathf.Clamp01((1f - progress) / 0.08f));
            var envelope = Mathf.Exp(-progress * 6f) * fadeOut;
            var lowBlast = Mathf.Sin(time * Mathf.PI * 2f * 52f) * 0.45f +
                           Mathf.Sin(time * Mathf.PI * 2f * 83f) * 0.23f;
            var crack = Mathf.Sin(time * Mathf.PI * 2f * 560f) * 0.08f +
                        Mathf.Sin(time * Mathf.PI * 2f * 940f) * 0.035f;
            samples[index] = Mathf.Clamp((lowBlast + crack) * envelope, -0.70f, 0.70f);
        }

        var clip = AudioClip.Create("Bomb_Impact_Explosion", sampleCount, 1, SampleRate, false);
        clip.SetData(samples, 0);
        clip.hideFlags = HideFlags.DontSave;
        return clip;
    }

    private static void DestroyRuntimeObject(Object runtimeObject)
    {
        if (runtimeObject != null) Object.Destroy(runtimeObject);
    }

    private GameObject CreatePrimitive(string name, PrimitiveType primitiveType, Transform parent, Material material)
    {
        var visual = GameObject.CreatePrimitive(primitiveType);
        visual.name = name;
        visual.hideFlags = HideFlags.DontSave;
        visual.transform.SetParent(parent, false);
        var collider = visual.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        var renderer = visual.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return visual;
    }
}
