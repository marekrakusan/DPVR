using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Adds the Level-5-only choice between the truck that arrives in the yard
/// (a decoy) and a second copy waiting on the north-side loading road. The
/// second vehicle is created at runtime from the current truck visual, which
/// means manual model, material and scale adjustments made in the scene are
/// inherited without changing the saved layout.
/// </summary>
[DefaultExecutionOrder(180)]
[DisallowMultipleComponent]
public sealed class LevelFiveTruckScenario : MonoBehaviour
{
    private const int LevelNumber = 5;
    private const int SampleRate = 22050;
    private const float ExternalLiftDistance = 3.2f;
    private const float ExternalLoadingDistance = 1.05f;
    private const float ExternalGateClearance = 0.35f;
    private const float LureBombFallHeight = 14f;
    private const float LureBombFallDuration = 1.1f;
    // These special Level-5 effects deliberately remain below the forklift
    // package-catch cue. They are separate from the general bomb hazards,
    // because their targets move with the decoy truck.
    private const float LureBombWhistleVolume = 0.16f;
    private const float LureBombExplosionVolume = 0.17f;

    private static LevelFiveTruckScenario activeScenario;

    private DeliveryTruckController decoyTruck;
    private ForkliftLoadArea forkliftLoad;
    private Transform externalTruckRoot;
    private Transform externalTruckVisual;
    private Transform externalCargoAnchor;
    private Transform externalLoadingPoint;
    private GameObject exteriorLoadingRoad;
    private Material exteriorLoadingRoadFallbackMaterial;
    private readonly List<GameObject> externalCargoPresentation = new();
    private bool externalTransferInProgress;
    private bool externalDeliveryComplete;
    private bool lureFailureStarted;
    private Material lureBombMaterial;
    private Material lureExplosionMaterial;
    private Material lureScorchMaterial;
    private AudioSource lureBombAudioSource;
    private AudioClip lureBombWhistleClip;
    private AudioClip lureBombExplosionClip;

    /// <summary>
    /// The delivery controller calls this only while it is waiting beside the
    /// in-yard decoy. Returning true gives the external loading zone exclusive
    /// control over the one-second fork-lift animation.
    /// </summary>
    public static bool TryHandleExternalTruckLoading(DeliveryTruckController truck)
    {
        return activeScenario != null && activeScenario.HandleExternalTruckLoading(truck);
    }

    /// <summary>
    /// Called by the normal truck at its own loading point. In Level 5 that
    /// truck is intentionally a trap: its load is moved first, then the
    /// runtime wreck sequence starts.
    /// </summary>
    public static bool TryStartLureTruckFailure(DeliveryTruckController truck)
    {
        return activeScenario != null && activeScenario.StartLureTruckFailure(truck);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InstallSceneLoadHook()
    {
        SceneManager.sceneLoaded -= CreateForLoadedScene;
        SceneManager.sceneLoaded += CreateForLoadedScene;
    }

    private static void CreateForLoadedScene(Scene scene, LoadSceneMode mode)
    {
        if (!scene.IsValid() || scene.name != "FactoryYard" ||
            LevelProgression.CurrentLevel != LevelNumber ||
            Object.FindAnyObjectByType<LevelFiveTruckScenario>() != null)
        {
            return;
        }

        var root = new GameObject("Runtime_Level5_Truck_Scenario")
        {
            hideFlags = HideFlags.DontSave
        };
        root.AddComponent<LevelFiveTruckScenario>();
    }

    private void Awake()
    {
        activeScenario = this;
    }

    private void Start()
    {
        if (LevelProgression.CurrentLevel != LevelNumber)
        {
            enabled = false;
            return;
        }

        decoyTruck = Object.FindAnyObjectByType<DeliveryTruckController>();
        forkliftLoad = decoyTruck != null && decoyTruck.forkliftLoad != null
            ? decoyTruck.forkliftLoad
            : Object.FindAnyObjectByType<ForkliftLoadArea>();

        if (decoyTruck == null || decoyTruck.truckVisual == null || forkliftLoad == null)
        {
            enabled = false;
            return;
        }

        CreateExternalParkingTruck();
    }

    private void OnDestroy()
    {
        if (activeScenario == this)
        {
            activeScenario = null;
        }

        DestroyRuntimeObject(lureBombMaterial);
        DestroyRuntimeObject(lureExplosionMaterial);
        DestroyRuntimeObject(lureScorchMaterial);
        DestroyRuntimeObject(lureBombWhistleClip);
        DestroyRuntimeObject(lureBombExplosionClip);
        DestroyRuntimeObject(exteriorLoadingRoad);
        DestroyRuntimeObject(exteriorLoadingRoadFallbackMaterial);
    }

    private bool HandleExternalTruckLoading(DeliveryTruckController truck)
    {
        if (truck != decoyTruck || externalTruckRoot == null || forkliftLoad == null)
        {
            return false;
        }

        // Once either Level-5 ending has started, prevent the ordinary truck
        // controller from taking a second transfer or a departure route.
        if (lureFailureStarted || externalDeliveryComplete || externalTransferInProgress)
        {
            return true;
        }

        if (forkliftLoad.LoadedPackageCount <= 0 || externalLoadingPoint == null)
        {
            return false;
        }

        // This extra check makes the objective genuinely outside the gate:
        // an enlarged loading range cannot be used through the building wall.
        if (decoyTruck.gate != null &&
            forkliftLoad.transform.position.z <= decoyTruck.gate.position.z + ExternalGateClearance)
        {
            return false;
        }

        var distance = HorizontalDistance(
            forkliftLoad.loadAnchor != null ? forkliftLoad.loadAnchor.position : forkliftLoad.transform.position,
            externalLoadingPoint.position);
        if (distance > ExternalLiftDistance)
        {
            SetExternalCargoPresentation(true);
            return false;
        }

        // The second truck is genuinely a duplicate while it waits in the
        // parking bay. Its tarp is opened only when the player has brought
        // a loaded forklift alongside the accessible cargo side.
        SetExternalCargoPresentation(false);
        forkliftLoad.SetTruckLoadingLift(true);
        if (distance <= ExternalLoadingDistance && forkliftLoad.IsAtTruckLoadingHeight)
        {
            StartCoroutine(TransferToExternalTruck());
        }

        return true;
    }

    private bool StartLureTruckFailure(DeliveryTruckController truck)
    {
        if (truck != decoyTruck || lureFailureStarted || externalDeliveryComplete || externalTransferInProgress)
        {
            return false;
        }

        if (!decoyTruck.BeginLevelFiveLureLoad())
        {
            return false;
        }

        lureFailureStarted = true;
        StartCoroutine(LureTruckFailureRoutine());
        return true;
    }

    private IEnumerator TransferToExternalTruck()
    {
        if (externalTransferInProgress || externalCargoAnchor == null || forkliftLoad == null)
        {
            yield break;
        }

        externalTransferInProgress = true;
        var transferredCount = TransferForkliftPackagesTo(externalCargoAnchor);
        FactoryAudioController.PlayTruckLoaded();
        forkliftLoad.CelebrateFullLoadAfterTransfer();

        // The boxes visibly leave the raised forks first; their return stroke
        // then takes the same smooth one second as the lift.
        forkliftLoad.SetTruckLoadingLift(false);
        yield return new WaitForSeconds(Mathf.Max(0.05f, forkliftLoad.truckLiftDuration));

        // The Level-5 exterior delivery ends with a visible five-bomb strike
        // on the unloaded truck. All impact points use its complete bounds,
        // including the temporarily hidden tarp, so the central hit is always
        // on the roof rather than on the road beside it.
        yield return StartCoroutine(DropExternalDeliveryBombs());

        externalDeliveryComplete = true;
        decoyTruck?.CompleteLevelFiveExternalDelivery(transferredCount);
    }

    private IEnumerator DropExternalDeliveryBombs()
    {
        if (externalTruckVisual == null)
        {
            yield break;
        }

        var bounds = GetCompleteRendererBounds(externalTruckVisual, externalTruckRoot.position);
        var roofY = bounds.max.y - 0.03f;
        var impacts = new[]
        {
            new Vector3(bounds.center.x, roofY, bounds.center.z),
            new Vector3(bounds.center.x - bounds.extents.x * 0.34f, roofY, bounds.center.z + bounds.extents.z * 0.24f),
            new Vector3(bounds.center.x + bounds.extents.x * 0.31f, roofY, bounds.center.z - bounds.extents.z * 0.27f),
            new Vector3(bounds.center.x - bounds.extents.x * 0.16f, roofY, bounds.center.z - bounds.extents.z * 0.38f),
            new Vector3(bounds.center.x + bounds.extents.x * 0.18f, roofY, bounds.center.z + bounds.extents.z * 0.38f)
        };

        for (var index = 0; index < impacts.Length; index++)
        {
            StartCoroutine(DropLureBomb(impacts[index], index * 0.14f));
        }

        yield return new WaitForSeconds(LureBombFallDuration + 0.14f * (impacts.Length - 1) + 0.28f);
    }

    private IEnumerator LureTruckFailureRoutine()
    {
        // Let the player register that the boxes are in the decoy before the
        // first bomb appears above its covered-off cargo bed.
        yield return new WaitForSeconds(0.45f);

        var bounds = GetRendererBounds(decoyTruck.truckVisual, decoyTruck.transform.position);
        var leftImpact = new Vector3(
            bounds.center.x - bounds.extents.x * 0.36f,
            bounds.max.y - 0.05f,
            bounds.center.z + bounds.extents.z * 0.18f);
        var rightImpact = new Vector3(
            bounds.center.x + bounds.extents.x * 0.28f,
            bounds.max.y - 0.05f,
            bounds.center.z - bounds.extents.z * 0.22f);

        StartCoroutine(DropLureBomb(leftImpact, 0f));
        StartCoroutine(DropLureBomb(rightImpact, 0.26f));
        yield return new WaitForSeconds(LureBombFallDuration + 0.75f);

        TurnDecoyIntoWreck();
        yield return new WaitForSeconds(0.35f);
        decoyTruck?.CompleteLevelFiveLureFailure();
    }

    private IEnumerator DropLureBomb(Vector3 impactPosition, float delay)
    {
        if (delay > 0f)
        {
            yield return new WaitForSeconds(delay);
        }

        var bomb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        bomb.name = "Level5_Lure_Truck_Bomb";
        bomb.hideFlags = HideFlags.DontSave;
        bomb.transform.position = impactPosition + Vector3.up * LureBombFallHeight;
        bomb.transform.localScale = Vector3.one * 0.48f;
        AssignMaterial(bomb.GetComponent<Renderer>(), GetLureBombMaterial());
        PlayLureBombSound(GetLureBombWhistleClip(), LureBombWhistleVolume);

        var elapsed = 0f;
        while (elapsed < LureBombFallDuration)
        {
            elapsed += Time.deltaTime;
            var progress = Mathf.Clamp01(elapsed / LureBombFallDuration);
            bomb.transform.position = Vector3.Lerp(
                impactPosition + Vector3.up * LureBombFallHeight,
                impactPosition + Vector3.up * 0.18f,
                Mathf.SmoothStep(0f, 1f, progress));
            bomb.transform.Rotate(220f * Time.deltaTime, 120f * Time.deltaTime, 75f * Time.deltaTime, Space.World);
            yield return null;
        }

        if (bomb != null)
        {
            Destroy(bomb);
        }

        CreateLureExplosion(impactPosition);
        PlayLureBombSound(GetLureBombExplosionClip(), LureBombExplosionVolume);
    }

    private void TurnDecoyIntoWreck()
    {
        if (decoyTruck == null || decoyTruck.truckVisual == null)
        {
            return;
        }

        if (decoyTruck.cargoAnchor != null)
        {
            for (var index = decoyTruck.cargoAnchor.childCount - 1; index >= 0; index--)
            {
                Destroy(decoyTruck.cargoAnchor.GetChild(index).gameObject);
            }
        }

        if (decoyTruck.cargoCover != null)
        {
            decoyTruck.cargoCover.SetActive(false);
        }

        if (decoyTruck.cargoPresentation != null)
        {
            foreach (var part in decoyTruck.cargoPresentation)
            {
                if (part != null) part.SetActive(false);
            }
        }

        foreach (var part in decoyTruck.truckVisual.GetComponentsInChildren<Transform>(true))
        {
            if (part == decoyTruck.truckVisual)
            {
                continue;
            }

            var loweredName = part.name.ToLowerInvariant();
            if (loweredName.Contains("wheel") || loweredName.Contains("aero") ||
                loweredName.Contains("tarp") || loweredName.Contains("dpvr_side") ||
                loweredName.Contains("dpvr_aero"))
            {
                part.gameObject.SetActive(false);
            }
        }

        // First remove the wheel and tarp geometry, then put the remaining
        // chassis down on the concrete rather than leaving it floating at the
        // original wheel height.
        var wreckBounds = GetRendererBounds(decoyTruck.truckVisual, decoyTruck.transform.position);
        decoyTruck.truckVisual.position += Vector3.up * (0.04f - wreckBounds.min.y);

        foreach (var renderer in decoyTruck.truckVisual.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.enabled && renderer.gameObject.activeInHierarchy)
            {
                ApplyBlackWreckColor(renderer);
            }
        }

        CreateWreckScorch(new Vector3(wreckBounds.center.x, 0.035f, wreckBounds.center.z));
    }

    private void CreateExternalParkingTruck()
    {
        var sourceVisual = decoyTruck.truckVisual;
        CreateExteriorLoadingRoad();
        externalTruckRoot = new GameObject("Level5_External_Parking_Truck").transform;
        externalTruckRoot.gameObject.hideFlags = HideFlags.DontSave;
        externalTruckRoot.position = GetExteriorLoadingPosition();
        // The cab faces local -Z. This places its accessible cargo side toward
        // the approach from the gate while it sits lengthwise on the road.
        externalTruckRoot.rotation = Quaternion.Euler(0f, 90f, 0f);
        externalTruckRoot.localScale = decoyTruck.transform.lossyScale;

        var visualClone = Instantiate(sourceVisual.gameObject, externalTruckRoot, false);
        visualClone.name = "Level5_External_Truck_Visual";
        visualClone.transform.localPosition = sourceVisual.localPosition;
        visualClone.transform.localRotation = sourceVisual.localRotation;
        visualClone.transform.localScale = sourceVisual.localScale;
        externalTruckVisual = visualClone.transform;

        externalCargoAnchor = CreateMatchingAnchor(
            "Level5_External_Truck_Cargo",
            decoyTruck.cargoAnchor,
            new Vector3(0f, 1.18f, 1.15f));
        externalLoadingPoint = CreateMatchingAnchor(
            "Level5_External_Truck_Loading_Point",
            decoyTruck.loadingPoint,
            new Vector3(1.4f, 0.48f, 1.15f));

        CopyTruckCollider();
        CacheExternalCargoPresentation();
        SetExternalCargoPresentation(true);
    }

    private Transform CreateMatchingAnchor(string objectName, Transform source, Vector3 fallbackPosition)
    {
        var result = new GameObject(objectName).transform;
        result.SetParent(externalTruckRoot, false);
        if (source != null)
        {
            result.localPosition = source.localPosition;
            result.localRotation = source.localRotation;
            result.localScale = source.localScale;
        }
        else
        {
            result.localPosition = fallbackPosition;
        }

        return result;
    }

    private void CopyTruckCollider()
    {
        var sourceCollider = decoyTruck.GetComponent<BoxCollider>();
        if (sourceCollider == null)
        {
            return;
        }

        var copy = externalTruckRoot.gameObject.AddComponent<BoxCollider>();
        copy.center = sourceCollider.center;
        copy.size = sourceCollider.size;
        copy.isTrigger = false;
    }

    private void CacheExternalCargoPresentation()
    {
        var presentationParts = new HashSet<Transform>();
        if (decoyTruck.cargoPresentation != null)
        {
            foreach (var sourcePart in decoyTruck.cargoPresentation)
            {
                var mappedPart = FindClonePart(sourcePart);
                if (mappedPart != null && presentationParts.Add(mappedPart))
                {
                    externalCargoPresentation.Add(mappedPart.gameObject);
                }
            }
        }

        // Keep a resilient name-based fallback for the imported truck
        // hierarchy. The aerodynamic arch is intentionally not cargo
        // presentation: it must remain on the normal, waiting second truck.
        foreach (var part in externalTruckVisual.GetComponentsInChildren<Transform>(true))
        {
            var loweredName = part.name.ToLowerInvariant();
            if (loweredName.Contains("cargo_tarp") || loweredName.Contains("tarp_rib") ||
                loweredName.Contains("dpvr_side"))
            {
                if (presentationParts.Add(part))
                {
                    externalCargoPresentation.Add(part.gameObject);
                }
            }
        }
    }

    private void SetExternalCargoPresentation(bool visible)
    {
        foreach (var part in externalCargoPresentation)
        {
            if (part != null)
            {
                part.SetActive(visible);
            }
        }
    }

    private Transform FindClonePart(GameObject sourcePart)
    {
        if (sourcePart == null || decoyTruck.truckVisual == null || externalTruckVisual == null)
        {
            return null;
        }

        var path = GetRelativePath(decoyTruck.truckVisual, sourcePart.transform);
        return string.IsNullOrEmpty(path) ? null : externalTruckVisual.Find(path);
    }

    private int TransferForkliftPackagesTo(Transform cargoAnchor)
    {
        if (forkliftLoad == null || forkliftLoad.loadAnchor == null || cargoAnchor == null)
        {
            return 0;
        }

        var count = forkliftLoad.loadAnchor.childCount;
        for (var index = count - 1; index >= 0; index--)
        {
            var package = forkliftLoad.loadAnchor.GetChild(index);
            package.SetParent(cargoAnchor, false);
            var column = index % 3;
            var row = (index / 3) % 2;
            var layer = index / 6;
            package.localPosition = new Vector3(
                (column - 1) * 0.58f,
                0.18f + layer * 0.38f,
                (row - 0.5f) * 0.78f);
            package.localRotation = Quaternion.identity;
            package.name = $"Level5_External_Load_{index + 1:00}";
        }

        return count;
    }

    private void CreateExteriorLoadingRoad()
    {
        // The grass strip beside the north facade is covered only in the final
        // level.  Keeping this visual road runtime-only protects any manual
        // adjustments the player made to the authored exterior layout.
        exteriorLoadingRoad = GameObject.CreatePrimitive(PrimitiveType.Cube);
        exteriorLoadingRoad.name = "Level5_Exterior_Loading_Road";
        exteriorLoadingRoad.hideFlags = HideFlags.DontSave;
        exteriorLoadingRoad.transform.position = new Vector3(16f, 0.013f, 23.4f);
        exteriorLoadingRoad.transform.localScale = new Vector3(30f, 0.018f, 12.2f);
        Destroy(exteriorLoadingRoad.GetComponent<Collider>());

        var renderer = exteriorLoadingRoad.GetComponent<Renderer>();
        var existingRoad = GameObject.Find("North_Access_Road");
        var existingRoadRenderer = existingRoad != null ? existingRoad.GetComponent<Renderer>() : null;
        if (renderer != null && existingRoadRenderer != null && existingRoadRenderer.sharedMaterial != null)
        {
            renderer.sharedMaterial = existingRoadRenderer.sharedMaterial;
            return;
        }

        exteriorLoadingRoadFallbackMaterial = CreateRuntimeMaterial(new Color(0.08f, 0.09f, 0.1f, 1f), 0.08f);
        AssignMaterial(renderer, exteriorLoadingRoadFallbackMaterial);
    }

    private Vector3 GetExteriorLoadingPosition()
    {
        // Preserve the vertically corrected truck position the player set in
        // Unity rather than guessing a model-specific wheel Y.
        return new Vector3(20f, decoyTruck.transform.position.y, 25.75f);
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    private static string GetRelativePath(Transform root, Transform child)
    {
        if (root == null || child == null || root == child)
        {
            return string.Empty;
        }

        var segments = new Stack<string>();
        var current = child;
        while (current != null && current != root)
        {
            segments.Push(current.name);
            current = current.parent;
        }

        return current == root ? string.Join("/", segments) : string.Empty;
    }

    private static Bounds GetRendererBounds(Transform root, Vector3 fallbackPosition)
    {
        var hasBounds = false;
        var result = new Bounds(fallbackPosition, Vector3.one);
        if (root == null)
        {
            return result;
        }

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
            {
                continue;
            }

            if (!hasBounds)
            {
                result = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                result.Encapsulate(renderer.bounds);
            }
        }

        return result;
    }

    private static Bounds GetCompleteRendererBounds(Transform root, Vector3 fallbackPosition)
    {
        var hasBounds = false;
        var result = new Bounds(fallbackPosition, Vector3.one);
        if (root == null)
        {
            return result;
        }

        // Include disabled tarp and lettering renderers: those parts are
        // intentionally hidden during loading, but they still define the
        // actual cargo-roof height for the final bomb strike.
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!hasBounds)
            {
                result = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                result.Encapsulate(renderer.bounds);
            }
        }

        return result;
    }

    private void CreateLureExplosion(Vector3 position)
    {
        var flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        flash.name = "Level5_Lure_Truck_Explosion";
        flash.hideFlags = HideFlags.DontSave;
        flash.transform.position = position + Vector3.up * 0.22f;
        flash.transform.localScale = Vector3.one * 1.45f;
        AssignMaterial(flash.GetComponent<Renderer>(), GetLureExplosionMaterial());
        Destroy(flash.GetComponent<Collider>());
        Destroy(flash, 0.18f);
    }

    private void PlayLureBombSound(AudioClip clip, float volume)
    {
        if (clip == null)
        {
            return;
        }

        if (lureBombAudioSource == null)
        {
            lureBombAudioSource = gameObject.AddComponent<AudioSource>();
            lureBombAudioSource.playOnAwake = false;
            lureBombAudioSource.spatialBlend = 0f;
            lureBombAudioSource.dopplerLevel = 0f;
        }

        lureBombAudioSource.PlayOneShot(clip, volume);
    }

    private AudioClip GetLureBombWhistleClip()
    {
        if (lureBombWhistleClip != null)
        {
            return lureBombWhistleClip;
        }

        const float duration = 1.12f;
        var count = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[count];
        var phase = 0f;
        for (var index = 0; index < count; index++)
        {
            var progress = index / (float)(count - 1);
            var frequency = Mathf.Lerp(230f, 1160f, progress * progress);
            phase += Mathf.PI * 2f * frequency / SampleRate;
            var envelope = Mathf.Sin(Mathf.PI * Mathf.Clamp01(progress / 0.10f)) *
                           Mathf.Sin(Mathf.PI * Mathf.Clamp01((1f - progress) / 0.13f));
            samples[index] = (Mathf.Sin(phase) * 0.13f + Mathf.Sin(phase * 0.5f) * 0.03f) * envelope;
        }

        lureBombWhistleClip = AudioClip.Create("Level5_Lure_Bomb_Whistle", count, 1, SampleRate, false);
        lureBombWhistleClip.SetData(samples, 0);
        lureBombWhistleClip.hideFlags = HideFlags.DontSave;
        return lureBombWhistleClip;
    }

    private AudioClip GetLureBombExplosionClip()
    {
        if (lureBombExplosionClip != null)
        {
            return lureBombExplosionClip;
        }

        const float duration = 0.56f;
        var count = Mathf.CeilToInt(duration * SampleRate);
        var samples = new float[count];
        for (var index = 0; index < count; index++)
        {
            var time = index / (float)SampleRate;
            var progress = time / duration;
            var envelope = Mathf.Exp(-progress * 6.2f) *
                           Mathf.Sin(Mathf.PI * Mathf.Clamp01((1f - progress) / 0.09f));
            var bass = Mathf.Sin(time * Mathf.PI * 2f * 54f) * 0.46f +
                       Mathf.Sin(time * Mathf.PI * 2f * 84f) * 0.20f;
            var crack = Mathf.Sin(time * Mathf.PI * 2f * 530f) * 0.065f +
                        Mathf.Sin(time * Mathf.PI * 2f * 900f) * 0.025f;
            samples[index] = Mathf.Clamp((bass + crack) * envelope, -0.72f, 0.72f);
        }

        lureBombExplosionClip = AudioClip.Create("Level5_Lure_Bomb_Explosion", count, 1, SampleRate, false);
        lureBombExplosionClip.SetData(samples, 0);
        lureBombExplosionClip.hideFlags = HideFlags.DontSave;
        return lureBombExplosionClip;
    }

    private void CreateWreckScorch(Vector3 position)
    {
        var scorch = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        scorch.name = "Level5_Lure_Truck_Scorch";
        scorch.hideFlags = HideFlags.DontSave;
        scorch.transform.position = position;
        scorch.transform.localScale = new Vector3(2.2f, 0.01f, 1.5f);
        AssignMaterial(scorch.GetComponent<Renderer>(), GetLureScorchMaterial());
        Destroy(scorch.GetComponent<Collider>());
    }

    private void ApplyBlackWreckColor(Renderer renderer)
    {
        var materials = renderer.sharedMaterials;
        for (var index = 0; index < materials.Length; index++)
        {
            var material = materials[index];
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block, index);
            if (material != null && material.HasProperty("_BaseColor"))
            {
                block.SetColor("_BaseColor", new Color(0.025f, 0.025f, 0.025f, 1f));
            }

            if (material != null && material.HasProperty("_Color"))
            {
                block.SetColor("_Color", new Color(0.025f, 0.025f, 0.025f, 1f));
            }

            renderer.SetPropertyBlock(block, index);
        }
    }

    private Material GetLureBombMaterial()
    {
        if (lureBombMaterial == null)
        {
            lureBombMaterial = CreateRuntimeMaterial(new Color(0.045f, 0.045f, 0.05f, 1f), 0.18f);
        }

        return lureBombMaterial;
    }

    private Material GetLureExplosionMaterial()
    {
        if (lureExplosionMaterial == null)
        {
            lureExplosionMaterial = CreateRuntimeMaterial(new Color(1f, 0.32f, 0.035f, 1f), 0.42f);
        }

        return lureExplosionMaterial;
    }

    private Material GetLureScorchMaterial()
    {
        if (lureScorchMaterial == null)
        {
            lureScorchMaterial = CreateRuntimeMaterial(new Color(0.025f, 0.018f, 0.015f, 1f), 0f);
        }

        return lureScorchMaterial;
    }

    private static Material CreateRuntimeMaterial(Color color, float metallic)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        var material = new Material(shader) { hideFlags = HideFlags.DontSave };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.28f);
        return material;
    }

    private static void AssignMaterial(Renderer renderer, Material material)
    {
        if (renderer != null && material != null)
        {
            renderer.sharedMaterial = material;
        }
    }

    private static void DestroyRuntimeObject(Object runtimeObject)
    {
        if (runtimeObject != null)
        {
            Destroy(runtimeObject);
        }
    }
}
