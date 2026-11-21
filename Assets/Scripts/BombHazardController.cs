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
    // A strike can clip a wheel, mast or fork tip rather than landing at the
    // transform pivot. Give the entire visible vehicle a modest safety
    // margin so every genuine edge hit costs speed.
    private const float ForkliftImpactPadding = 0.65f;
    private const float DirectForkliftHitRadius = 1.55f;
    private const float BombHitSpeedPenalty = 0.05f;
    private const int SampleRate = 22050;
    // Both hazard cues deliberately stay below the package-catch feedback in
    // the final mix. The impact is still distinct without masking a catch.
    private const float FallingWhistleVolume = 0.20f;
    private const float ExplosionVolume = 0.16f;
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

    private enum TargetKind
    {
        Yard,
        FixedYard,
        UpperYard,
        Building,
        Exterior,
        Conveyor,
        LevelFiveBuilding,
        LevelFiveScenery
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
    private AudioSource soundSource;
    private AudioClip fallingWhistleClip;
    private AudioClip explosionClip;
    private Material bombMaterial;
    private Material bombFinMaterial;
    private Material targetMaterial;
    private Material targetCentreMaterial;
    private Material explosionMaterial;
    private Material scorchMaterial;
    private BombPlan[] plans;
    private readonly HashSet<int> startedPlans = new();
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
        if (coordinator == null || (level != 5 && (plans == null || plans.Length == 0)))
        {
            enabled = false;
            return;
        }

        coordinator.PackageArrived += OnPackageArrived;
        CreateMaterials();
        CreateAudio();

        // Level 5 is deliberately a continuous air raid rather than another
        // package-ordinal script. It creates a new three-second target every
        // second from the start of the round.
        if (level == 5)
        {
            StartCoroutine(BombardLevelFive());
        }
    }

    private void Update()
    {
        UpdateSpeedPenaltySign();
    }

    private void OnDestroy()
    {
        if (activeController == this)
        {
            activeController = null;
        }

        if (coordinator != null) coordinator.PackageArrived -= OnPackageArrived;
        DestroyRuntimeObject(fallingWhistleClip);
        DestroyRuntimeObject(explosionClip);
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
        while (enabled && coordinator != null &&
               coordinator.DeliveredPackageCount < coordinator.maximumPackagesPerRound)
        {
            // Alternating targets makes exactly half of the impacts strike
            // roofs while the remainder pepper the rear yard, props and belts.
            var target = (levelFiveBombSequence & 1) == 0
                ? TargetKind.LevelFiveBuilding
                : TargetKind.LevelFiveScenery;
            StartCoroutine(DropBomb(new BombPlan(0, target, levelFiveBombSequence / 2)));
            levelFiveBombSequence++;
            yield return new WaitForSeconds(1f);
        }
    }

    private IEnumerator DropBomb(BombPlan plan)
    {
        var impact = ResolveImpact(plan);
        var marker = CreateTargetMarker(impact);
        var elapsed = 0f;
        while (elapsed < TargetLeadTime)
        {
            elapsed += Time.deltaTime;
            PulseMarker(marker, elapsed / TargetLeadTime);
            yield return null;
        }

        var bomb = CreateBombVisual(impact.Position + Vector3.up * BombFallHeight);
        PlayOneShot(fallingWhistleClip, FallingWhistleVolume);
        elapsed = 0f;
        while (elapsed < BombFallDuration)
        {
            elapsed += Time.deltaTime;
            var progress = Mathf.Clamp01(elapsed / BombFallDuration);
            bomb.transform.position = Vector3.Lerp(
                impact.Position + Vector3.up * BombFallHeight,
                // Keep every fall vertical, including on a sloped roof.
                impact.Position + Vector3.up * 0.30f,
                Mathf.SmoothStep(0f, 1f, progress));
            PulseMarker(marker, 1f + progress);
            yield return null;
        }

        // Keep the bomb visibly at the point of contact for one rendered
        // frame. The crater is made only after that contact frame, never at
        // the earlier yellow target-marker stage.
        if (bomb != null)
        {
            bomb.transform.position = impact.Position + impact.Normal * 0.30f;
        }
        yield return null;
        DestroyTrackedEffect(bomb);
        DestroyTrackedEffect(marker);
        Detonate(impact);
    }

    private void Detonate(SurfaceImpact impact)
    {
        PlayOneShot(explosionClip, ExplosionVolume);
        CreateExplosionFlash(impact);
        CreateScorchMark(impact);

        // Only the real forklift footprint counts; roofs, conveyors and
        // nearby scenery remain purely visual impacts. A vertical strike may
        // hit the cab or mast above the transform pivot, so do not reject it
        // merely because its contact point has a different Y coordinate.
        if (forklift != null && IsDirectForkliftImpact(impact.Position))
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
        var candidate = GetCandidatePosition(plan);
        if (Physics.Raycast(candidate + Vector3.up * 60f, Vector3.down, out var hit, 100f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            return new SurfaceImpact(hit.point, hit.normal);
        }

        var fallbackHeight = plan.Target == TargetKind.Building ||
                             plan.Target == TargetKind.LevelFiveBuilding
            ? 8.2f
            : GroundHeight;
        return new SurfaceImpact(new Vector3(candidate.x, fallbackHeight, candidate.z), Vector3.up);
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
            if (candidate == null || !candidate.scene.IsValid() || !IsBombEffectRoot(candidate.name))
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

    private static bool IsBombEffectRoot(string objectName)
    {
        return objectName == "Runtime_Bomb_Hazards" ||
               objectName == "Bomb_Impact_Target" ||
               objectName == "Falling_Bomb" ||
               objectName == "Bomb_Impact_Explosion" ||
               objectName == "Bomb_Scorch_8_Point" ||
               objectName == "Bomb_Speed_Penalty" ||
               objectName.StartsWith("Level5_Lure_Truck_", System.StringComparison.Ordinal);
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
            // Level 5 uses BombardLevelFive: a target is created each second
            // until the final package arrives, alternating roof and scenery.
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
        fallingWhistleClip = CreateFallingWhistleClip();
        explosionClip = CreateExplosionClip();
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
