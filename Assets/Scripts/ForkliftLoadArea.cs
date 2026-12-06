using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Defines the usable loading area above the forklift tines. Parcels that
/// fall into a discharge zone are snapped into a 2 x 3 x 5 stack when this
/// area is directly above that zone.
/// </summary>
[DisallowMultipleComponent]
public sealed class ForkliftLoadArea : MonoBehaviour
{
    private const int Rows = 2;
    private const int Columns = 3;
    private const int Layers = 5;
    private const int PackagesPerLayer = Rows * Columns;

    [Tooltip("Empty child centred over the fork tines. Loaded parcels become its children.")]
    public Transform loadAnchor;

    [Header("Truck loading lift")]
    [Tooltip("The moving fork carriage in the imported model. It is found automatically when left empty.")]
    public Transform forkCarriage;
    [Tooltip("How far the tines and their parcel stack rise above their normal carrying height for truck loading.")]
    [Min(0f)] public float truckLiftHeight = 1.05f;
    [Tooltip("Duration of both the lift and the return stroke during truck loading.")]
    [Min(0.01f)] public float truckLiftDuration = 1f;

    [Header("Full-load reward")]
    [Tooltip("Colour used for the forklift's orange body panels after all 30 boxes are captured.")]
    public Color fullLoadRewardColor = new Color(0.08f, 0.65f, 0.15f, 1f);
    [Tooltip("Colour earned after two fully loaded deliveries during one campaign.")]
    public Color silverLoadRewardColor = new Color(0.68f, 0.72f, 0.76f, 1f);
    [Tooltip("Colour earned after three fully loaded deliveries during one campaign.")]
    public Color goldLoadRewardColor = new Color(0.93f, 0.65f, 0.08f, 1f);
    [Tooltip("How quickly the four-delivery rainbow finish cycles through its hues.")]
    [Min(0.01f)] public float rainbowHueSpeed = 0.18f;

    [Header("Capture footprint")]
    [Min(0.01f)] public float captureWidth = 1.40f;
    [Min(0.01f)] public float captureLength = 1.50f;

    [Header("2 rows x 3 fork positions x 5 layers")]
    [Min(0.01f)] public float rowSpacing = 0.64f;
    [Min(0.01f)] public float columnSpacing = 0.50f;
    [Min(0.01f)] public float layerSpacing = 0.38f;

    public const int Capacity = Rows * Columns * Layers;

    public int LoadedPackageCount => loadAnchor == null ? 0 : loadAnchor.childCount;
    public int CapturedPackageCount { get; private set; }
    public bool IsFull => LoadedPackageCount >= Capacity;
    public bool IsAtTruckLoadingHeight =>
        liftTarget > 0.001f && Mathf.Abs(currentLiftHeight - liftTarget) < 0.01f;

    private Vector3 loadAnchorRestLocalPosition;
    private Vector3 forkCarriageRestControllerLocalPosition;
    private bool hasLiftRestPose;
    private float currentLiftHeight;
    private float liftStartHeight;
    private float liftTarget;
    private float liftElapsed;
    private bool fullLoadRewardReady;
    private ForkliftFullLoadReward fullLoadRewardEffect;
    private float rainbowHue;
    private readonly List<OrangeMaterialSlot> orangeMaterialSlots = new();

    private readonly struct OrangeMaterialSlot
    {
        public readonly Renderer Renderer;
        public readonly int MaterialIndex;

        public OrangeMaterialSlot(Renderer renderer, int materialIndex)
        {
            Renderer = renderer;
            MaterialIndex = materialIndex;
        }
    }

    private void Awake()
    {
        EnsureLoadAnchor();
        DarkenForkTines();
        CacheLiftRestPose();

        // A reward unlocked in an earlier level belongs to the whole current
        // play session, so restore the green body when this level is loaded.
        if (LevelProgression.HasFullLoadForkliftReward)
        {
            ApplyFullLoadReward();
        }
    }

    private void DarkenForkTines()
    {
        var block = new MaterialPropertyBlock();
        var color = new Color(0.13f, 0.16f, 0.19f, 1f);
        foreach (var renderer in GetComponentsInChildren<Renderer>(true))
        {
            var part = renderer.gameObject.name;
            if (!part.StartsWith("Fork heel", System.StringComparison.OrdinalIgnoreCase) &&
                !part.StartsWith("Fork tine", System.StringComparison.OrdinalIgnoreCase) &&
                !part.StartsWith("Fork tip", System.StringComparison.OrdinalIgnoreCase)) continue;
            renderer.GetPropertyBlock(block);
            block.SetColor("_BaseColor", color);
            block.SetColor("_Color", color);
            renderer.SetPropertyBlock(block);
            block.Clear();
        }
    }

    private void Reset()
    {
        EnsureLoadAnchor();
        CacheLiftRestPose();
    }

    private void Update()
    {
        if (!hasLiftRestPose)
        {
            CacheLiftRestPose();
        }

        if (!hasLiftRestPose || Mathf.Abs(currentLiftHeight - liftTarget) < 0.0001f)
        {
            UpdateRainbowReward();
            return;
        }

        liftElapsed = Mathf.Min(truckLiftDuration, liftElapsed + Time.deltaTime);
        var progress = Mathf.Clamp01(liftElapsed / Mathf.Max(0.01f, truckLiftDuration));
        currentLiftHeight = Mathf.Lerp(liftStartHeight, liftTarget, Mathf.SmoothStep(0f, 1f, progress));
        ApplyTruckLoadingLift();
        UpdateRainbowReward();
    }

    /// <summary>
    /// Raises the physical fork carriage and the package anchor over one
    /// second when the forklift enters the truck-loading area. Lowering uses
    /// the same smooth one-second stroke after the packages are transferred.
    /// </summary>
    public void SetTruckLoadingLift(bool raised)
    {
        EnsureLoadAnchor();
        if (!hasLiftRestPose)
        {
            CacheLiftRestPose();
        }

        if (!hasLiftRestPose)
        {
            return;
        }

        var requestedHeight = raised ? Mathf.Max(0f, truckLiftHeight) : 0f;
        if (Mathf.Abs(requestedHeight - liftTarget) < 0.0001f)
        {
            return;
        }

        liftStartHeight = currentLiftHeight;
        liftTarget = requestedHeight;
        liftElapsed = 0f;

        if (Mathf.Abs(liftStartHeight - liftTarget) < 0.0001f)
        {
            currentLiftHeight = liftTarget;
            ApplyTruckLoadingLift();
        }
    }

    /// <summary>
    /// Checks whether the fork footprint covers the parcel's discharge point.
    /// When it does, reparents the parcel to the next free stack position.
    /// </summary>
    public bool TryCatch(GameObject package, Vector3 dischargePoint)
    {
        if (package == null || loadAnchor == null || IsFull || !Covers(dischargePoint))
        {
            return false;
        }

        return AttachPackageToForklift(package);
    }

    /// <summary>
    /// Records a falling package as caught without requiring the physical
    /// fork footprint. This is used only by the typed <c>boxin</c> test code:
    /// packages still visibly travel and fall, but every one is loaded onto
    /// the forklift once it reaches a discharge zone.
    /// </summary>
    public bool TryCatchForBoxIn(GameObject package)
    {
        if (package == null || loadAnchor == null || IsFull)
        {
            return false;
        }

        return AttachPackageToForklift(package);
    }

    private bool AttachPackageToForklift(GameObject package)
    {
        var slot = LoadedPackageCount;
        package.transform.SetParent(loadAnchor, false);
        package.transform.localPosition = GetSlotPosition(slot);
        package.transform.localRotation = Quaternion.identity;
        package.transform.localScale = Vector3.one;
        package.name = $"Forklift_Load_{slot + 1:00}";

        // Capturing the thirtieth package qualifies for the reward, but the
        // visual reward is deliberately delayed until those packages have
        // really been transferred into the truck.
        fullLoadRewardReady = IsFull;
        CapturedPackageCount++;

        FactoryAudioController.PlayPackageCaught();

        return true;
    }

    /// <summary>
    /// Called only after the physical package transfer from the forks to the
    /// cargo bed. The burst is therefore never shown merely for catching the
    /// final box.
    /// </summary>
    public void CelebrateFullLoadAfterTransfer()
    {
        var shouldCelebrate = fullLoadRewardReady;
        fullLoadRewardReady = false;
        if (!shouldCelebrate)
        {
            return;
        }

        if (fullLoadRewardEffect == null)
        {
            fullLoadRewardEffect = GetComponent<ForkliftFullLoadReward>();
            if (fullLoadRewardEffect == null)
            {
                fullLoadRewardEffect = gameObject.AddComponent<ForkliftFullLoadReward>();
            }
        }

        fullLoadRewardEffect.Play(() =>
        {
            var previousTier = LevelProgression.ForkliftAppearanceTier;
            LevelProgression.RecordFullLoadDelivery();
            ApplyFullLoadReward();
            if (LevelProgression.ForkliftAppearanceTier != previousTier)
                PlayColorChangeSound();
        });
    }

    /// <summary>
    /// Lets a falling conveyor parcel query the active forklift without a
    /// direct scene reference. The yard currently contains one forklift.
    /// </summary>
    public static bool TryCatchFallingPackage(GameObject package, Vector3 dischargePoint)
    {
        // A forklift carried away by the Level-5 truck can remain in memory
        // during a scene transition. Only an enabled, player-controlled
        // forklift in the active scene may catch a new parcel. Check every
        // eligible footprint instead of choosing an arbitrary stale object.
        foreach (var loadArea in UnityEngine.Object.FindObjectsByType<ForkliftLoadArea>(FindObjectsSortMode.None))
        {
            if (IsCurrentPlayerLoadArea(loadArea) && loadArea.TryCatch(package, dischargePoint))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Allows the <c>boxin</c> test mode to count a package after it has
    /// visibly reached the floor, even though its fork footprint was missed.
    /// </summary>
    public static bool TryCountBoxInPackage(GameObject package)
    {
        foreach (var loadArea in UnityEngine.Object.FindObjectsByType<ForkliftLoadArea>(FindObjectsSortMode.None))
        {
            if (IsCurrentPlayerLoadArea(loadArea) && loadArea.TryCatchForBoxIn(package))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsCurrentPlayerLoadArea(ForkliftLoadArea loadArea)
    {
        if (loadArea == null || !loadArea.isActiveAndEnabled ||
            loadArea.gameObject.scene != UnityEngine.SceneManagement.SceneManager.GetActiveScene())
        {
            return false;
        }

        var controller = loadArea.GetComponent<ForkliftController>();
        return controller != null && controller.isActiveAndEnabled;
    }

    /// <summary>
    /// Refreshes the body panels immediately after an in-game colour code is
    /// entered. Normal reward progression also uses the same appearance path.
    /// </summary>
    public void RefreshRewardAppearance()
    {
        if (LevelProgression.HasFullLoadForkliftReward)
        {
            ApplyFullLoadReward();
        }
    }

    private bool Covers(Vector3 dischargePoint)
    {
        // First use the authored anchor footprint. This is the precise area
        // shown by the fork-load gizmo in the scene.
        var localPoint = loadAnchor.InverseTransformPoint(dischargePoint);
        if (Mathf.Abs(localPoint.x) <= captureWidth * 0.5f &&
            Mathf.Abs(localPoint.z) <= captureLength * 0.5f)
        {
            return true;
        }

        // The imported forklift has long tines and the scene's load anchor
        // is intentionally stretched along them. A strict local-anchor test
        // was therefore too easy to miss by a few centimetres when the player
        // placed the visibly covered fork tips under a yellow drop area.
        // Keep the fallback in controller-local space so it rotates with the
        // forklift, and extend only the actual fork footprint—not the cabin.
        var rootPoint = transform.InverseTransformPoint(dischargePoint);
        var anchorInRootSpace = transform.InverseTransformPoint(loadAnchor.position);
        var anchorScale = loadAnchor.lossyScale;
        var halfWidth = Mathf.Max(captureWidth * Mathf.Abs(anchorScale.x) * 0.5f, 0.80f) + 0.30f;
        var halfLength = Mathf.Max(captureLength * Mathf.Abs(anchorScale.z) * 0.5f, 1.15f) + 0.55f;

        return Mathf.Abs(rootPoint.x - anchorInRootSpace.x) <= halfWidth &&
               Mathf.Abs(rootPoint.z - anchorInRootSpace.z) <= halfLength;
    }

    private Vector3 GetSlotPosition(int slot)
    {
        var layer = slot / PackagesPerLayer;
        var layerSlot = slot % PackagesPerLayer;
        // Fill each layer as pairs across both fork tines: first the middle
        // position, then the position nearest the truck, and finally the tips.
        // The forklift model's forks point along local -Z, so +Z is nearer the
        // truck and -Z is the end of the forks.
        var row = layerSlot % Rows;
        var pair = layerSlot / Rows;
        var column = pair == 0 ? 1 : pair == 1 ? 2 : 0;

        return new Vector3(
            (row - 0.5f) * rowSpacing,
            layer * layerSpacing,
            (column - 1f) * columnSpacing);
    }

    private void EnsureLoadAnchor()
    {
        if (loadAnchor != null)
        {
            return;
        }

        loadAnchor = transform.Find("Forklift_Load_Area");
        if (loadAnchor != null)
        {
            return;
        }

        var anchor = new GameObject("Forklift_Load_Area").transform;
        anchor.SetParent(transform, false);
        // The source forklift faces local -Z. This position centres the stack
        // above its two tines, with the first package resting on their top.
        anchor.localPosition = new Vector3(0f, 0.42f, -1.64f);
        anchor.localRotation = Quaternion.identity;
        loadAnchor = anchor;
    }

    private void CacheLiftRestPose()
    {
        if (loadAnchor == null)
        {
            return;
        }

        if (forkCarriage == null)
        {
            forkCarriage = FindDescendant(transform, "ForkCarriage_Pivot");
        }

        loadAnchorRestLocalPosition = loadAnchor.localPosition;
        if (forkCarriage != null)
        {
            forkCarriageRestControllerLocalPosition = transform.InverseTransformPoint(forkCarriage.position);
        }

        currentLiftHeight = 0f;
        liftStartHeight = 0f;
        liftTarget = 0f;
        liftElapsed = 0f;
        hasLiftRestPose = true;
    }

    private void ApplyTruckLoadingLift()
    {
        if (loadAnchor != null)
        {
            loadAnchor.localPosition = loadAnchorRestLocalPosition + Vector3.up * currentLiftHeight;
        }

        if (forkCarriage != null)
        {
            // The FBX has its own nested axes, so position the carriage from
            // the controller-root reference and lift it in world-up. This
            // stays vertical while the player turns the forklift.
            forkCarriage.position = transform.TransformPoint(
                forkCarriageRestControllerLocalPosition + Vector3.up * currentLiftHeight);
        }
    }

    private void PlayColorChangeSound()
    {
        var clip = Resources.Load<AudioClip>("Audio/ForkliftColorMagic");
        if (clip == null) return;
        var source = gameObject.AddComponent<AudioSource>();
        source.spatialBlend = 0f;
        source.volume = 0.35f;
        source.PlayOneShot(clip);
        Destroy(source, clip.length + 0.1f);
    }

    private void ApplyFullLoadReward()
    {
        CacheOrangeBodyMaterialSlots();
        var appearanceTier = LevelProgression.ForkliftAppearanceTier;
        if (appearanceTier <= 0)
        {
            return;
        }

        ApplyBodyColor(GetRewardColor(appearanceTier));
    }

    private void UpdateRainbowReward()
    {
        if (LevelProgression.ForkliftAppearanceTier < 4)
        {
            return;
        }

        rainbowHue = Mathf.Repeat(rainbowHue + Time.deltaTime * rainbowHueSpeed, 1f);
        ApplyBodyColor(Color.HSVToRGB(rainbowHue, 0.82f, 1f));
    }

    private Color GetRewardColor(int deliveryCount)
    {
        return deliveryCount switch
        {
            1 => fullLoadRewardColor,
            2 => silverLoadRewardColor,
            3 => goldLoadRewardColor,
            _ => Color.HSVToRGB(rainbowHue, 0.82f, 1f)
        };
    }

    private void ApplyBodyColor(Color color)
    {
        foreach (var slot in orangeMaterialSlots)
        {
            if (slot.Renderer == null)
            {
                continue;
            }

            var block = new MaterialPropertyBlock();
            slot.Renderer.GetPropertyBlock(block, slot.MaterialIndex);
            var material = slot.Renderer.sharedMaterials[slot.MaterialIndex];
            if (material != null && material.HasProperty("_BaseColor"))
            {
                block.SetColor("_BaseColor", color);
            }

            if (material != null && material.HasProperty("_Color"))
            {
                block.SetColor("_Color", color);
            }

            slot.Renderer.SetPropertyBlock(block, slot.MaterialIndex);
        }
    }

    private void CacheOrangeBodyMaterialSlots()
    {
        if (orangeMaterialSlots.Count > 0)
        {
            return;
        }

        foreach (var renderer in GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials;
            for (var index = 0; index < materials.Length; index++)
            {
                var material = materials[index];
                if (material != null && material.name.IndexOf("orange", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    orangeMaterialSlots.Add(new OrangeMaterialSlot(renderer, index));
                }
            }
        }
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

    private void OnDrawGizmosSelected()
    {
        if (loadAnchor == null)
        {
            return;
        }

        var previousMatrix = Gizmos.matrix;
        Gizmos.matrix = loadAnchor.localToWorldMatrix;
        Gizmos.color = new Color(0.1f, 0.9f, 1f, 0.9f);
        Gizmos.DrawWireCube(Vector3.zero, new Vector3(captureWidth, 0.03f, captureLength));
        Gizmos.DrawWireCube(
            new Vector3(0f, (Layers - 1) * layerSpacing * 0.5f, 0f),
            new Vector3(captureWidth, Layers * layerSpacing, captureLength));
        Gizmos.matrix = previousMatrix;
    }
}
