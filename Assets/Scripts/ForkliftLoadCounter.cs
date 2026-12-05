using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;

/// <summary>
/// Keeps the world-space counter above the main gate in sync with the number
/// of parcels currently caught on the forklift tines.
/// </summary>
[DisallowMultipleComponent]
public sealed class ForkliftLoadCounter : MonoBehaviour
{
    // Every facade panel extends 25 cm past the visible indicator content.
    // These values are kept together so the spacing and padding remain
    // consistent when the maximum number of lives changes in a later level.
    private const float IndicatorPadding = 0.25f;
    private const float ScoreVerticalPadding = 0.10f;
    private const float LifePanelExtraPadding = 0.16f;
    private const float SideIndicatorScale = 1.5f;
    private const float LifeIconSpacingX = 0.87f;
    private const float LifeIconSpacingY = 0.57f;
    private const float LifeIconVisualWidth = 0.72f;
    private const float LifeIconVisualHeight = 0.60f;
    private const float LifeIconVisualCenterX = 0.12f;
    private const float LifeIconVisualCenterY = 0.09f;
    // Move the outer facade panels out to the same side alignment as the
    // adjacent windows. These values are local to the central counter only;
    // no authored window is moved.
    private const float FirstLifeIconX = -7.10f;
    // Shift the total-score board just far enough right for its left edge to
    // line up with the adjacent window trim. The authored windows stay put.
    private const float ScoreIndicatorX = 6.55f;
    private const float ScoreCharacterSize = 0.15f;
    private const float CounterTopFallback = 1.10f;

    public TextMesh counterText;

    [Header("Zoom visibility")]
    [Tooltip("Keeps the complete counter frame visible at the top of the view when camera zoom would move the gate out of frame.")]
    public bool keepCounterVisibleWhileZoomed = true;
    [Tooltip("Vertical viewport position used by the counter while it is pinned to the upper edge of the view.")]
    [Range(0.5f, 0.98f)] public float pinnedViewportY = 0.90f;
    [Tooltip("Free horizontal border retained when the counter is pinned to the view.")]
    [Range(0f, 0.25f)] public float pinnedViewportHorizontalMargin = 0.06f;
    [Tooltip("The counter is moved no farther than this distance from the camera, keeping its red digits legible.")]
    [Min(1f)] public float pinnedMaximumDistance = 20f;

    [Header("Facade indicators")]
    [Tooltip("Small forklift symbols left of the board show the remaining campaign lives.")]
    public bool showFacadeIndicators = true;
    [Min(1)] public int lifeIconsPerRow = 5;

    private ForkliftLoadArea loadArea;
    private DeliveryTruckController deliveryTruck;
    private int lastCount = -1;
    private Transform counterFrame;
    private Vector3 counterFrameRestPosition;
    private Quaternion counterFrameRestRotation;
    private bool hasCounterFrameRestPose;
    private Renderer[] counterFrameRenderers;
    private ShadowCastingMode[] counterFrameRestShadowModes;
    private bool counterFramePinned;
    private bool counterFrameHiddenForExteriorView;
    private readonly Dictionary<Renderer, bool> counterFrameRestEnabled = new();
    private Transform indicatorRoot;
    private TextMesh totalScoreText;
    private GameObject livesBackdrop;
    private GameObject scoreBackdrop;
    private readonly List<GameObject> lifeIcons = new();
    private int lastLifeCount = -1;
    private int lastCampaignScore = -1;
    private float mainCounterTopLocalY = float.NaN;
    private bool hasFacadeWindowEdges;
    private float leftFacadeWindowRight;
    private float rightFacadeWindowLeft;

    private void OnEnable()
    {
        CacheCounterFrameRestPose();
        EnsureFacadeIndicators();
        Refresh();
    }

    private void Update()
    {
        Refresh();
        SetCounterFrameExteriorVisibility(LevelFiveExteriorCameraController.IsExteriorViewActive);
    }

    private void LateUpdate()
    {
        KeepCounterInView();
    }

    private void Refresh()
    {
        if (counterText == null)
        {
            counterText = GetComponent<TextMesh>();
        }

        if (counterText == null)
        {
            return;
        }

        // Resolve both references together: an old truck or inactive forklift
        // must never supply a previous round’s saved count.
        var activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (loadArea == null || loadArea.gameObject.scene != activeScene ||
            (!ForkliftLoadArea.IsCurrentPlayerLoadArea(loadArea) &&
             (deliveryTruck == null || !deliveryTruck.ShouldHoldLoadCounterUntilLevelEnds)))
        {
            loadArea = null;
            deliveryTruck = null;
            foreach (var candidate in Object.FindObjectsByType<ForkliftLoadArea>(FindObjectsSortMode.None))
            {
                if (!ForkliftLoadArea.IsCurrentPlayerLoadArea(candidate)) continue;
                loadArea = candidate;
                break;
            }
        }

        if (deliveryTruck == null || deliveryTruck.gameObject.scene != activeScene ||
            deliveryTruck.forkliftLoad != loadArea)
        {
            deliveryTruck = null;
            foreach (var candidate in Object.FindObjectsByType<DeliveryTruckController>(FindObjectsSortMode.None))
            {
                if (loadArea == null || candidate.gameObject.scene != activeScene || candidate.forkliftLoad != loadArea) continue;
                deliveryTruck = candidate;
                break;
            }
        }

        // Once boxes are transferred to the truck, the forklift anchor is
        // empty. Keep the recorded number illuminated above the gate for the
        // rest of this level, including the truck's departure and outcome.
        var count = deliveryTruck != null && deliveryTruck.ShouldHoldLoadCounterUntilLevelEnds
            ? deliveryTruck.LoadedPackageCount
            : loadArea != null ? loadArea.LoadedPackageCount : 0;
        if (count == lastCount)
        {
            RefreshFacadeIndicators();
            return;
        }

        lastCount = count;
        // Two red digits mimic a simple hockey-style scoreboard.
        counterText.text = count.ToString("00");
        RefreshFacadeIndicators();
    }

    private void EnsureFacadeIndicators()
    {
        if (!showFacadeIndicators || indicatorRoot != null || counterFrame == null)
        {
            return;
        }

        indicatorRoot = new GameObject("Counter_Facade_Indicators") { hideFlags = HideFlags.DontSave }.transform;
        indicatorRoot.SetParent(counterFrame, false);

        var counterTop = GetMainCounterTopLocalY();
        // Keep the black panels just behind the digits/icons but in front of
        // the facade, avoiding both wall occlusion and z-fighting.
        livesBackdrop = CreateBackdrop("Lives_Backdrop", indicatorRoot, new Vector3(FirstLifeIconX, counterTop, -0.14f), new Vector3(1f, 1f, 0.018f));
        // The score frame has the same top edge as the main count board.
        // Its text is 1.5× larger and the frame is fitted with the same
        // 25 cm clearance as the life symbols.
        scoreBackdrop = CreateBackdrop("Score_Backdrop", indicatorRoot, new Vector3(ScoreIndicatorX, counterTop, -0.14f), new Vector3(1f, 1f, 0.018f));

        totalScoreText = CreateIndicatorText("Total_Score", indicatorRoot, new Vector3(ScoreIndicatorX, counterTop - 0.5f, -0.16f), ScoreCharacterSize, new Color(0.86f, 0.10f, 0.04f));
        totalScoreText.anchor = TextAnchor.MiddleCenter;
        totalScoreText.alignment = TextAlignment.Center;
    }

    private void RefreshFacadeIndicators()
    {
        if (!showFacadeIndicators)
        {
            return;
        }

        EnsureFacadeIndicators();
        CacheFacadeWindowEdges();
        var score = LevelProgression.CampaignScore;
        if (totalScoreText != null && score != lastCampaignScore)
        {
            lastCampaignScore = score;
            totalScoreText.text = $"Total: {score:00}";
            LayoutScoreBackdrop(hasFacadeWindowEdges ? rightFacadeWindowLeft : (float?)null);
        }

        var lives = LevelProgression.RemainingLives;
        if (lives == lastLifeCount)
        {
            return;
        }

        lastLifeCount = lives;
        foreach (var icon in lifeIcons)
        {
            if (icon != null) Destroy(icon);
        }
        lifeIcons.Clear();

        var firstLifeIconPosition = new Vector3(
            FirstLifeIconX,
            GetMainCounterTopLocalY() - IndicatorPadding - LifeIconVisualCenterY - LifeIconVisualHeight * 0.5f,
            -0.18f);
        if (hasFacadeWindowEdges)
        {
            // The black lives panel ends exactly at the outside trim of the
            // closest left-hand window. This uses the current scene objects,
            // so a later manual window move remains respected.
            var currentRight = firstLifeIconPosition.x +
                               (Mathf.Max(1, Mathf.Min(lives, lifeIconsPerRow)) - 1) * LifeIconSpacingX +
                               LifeIconVisualCenterX + LifeIconVisualWidth * 0.5f +
                               IndicatorPadding + LifePanelExtraPadding;
            firstLifeIconPosition.x += leftFacadeWindowRight - currentRight;
        }
        for (var index = 0; index < lives; index++)
        {
            var column = index % Mathf.Max(1, lifeIconsPerRow);
            var row = index / Mathf.Max(1, lifeIconsPerRow);
            var iconPosition = firstLifeIconPosition + new Vector3(
                column * LifeIconSpacingX,
                -row * LifeIconSpacingY,
                0f);
            var icon = CreateForkliftLifeIcon(indicatorRoot, iconPosition);
            lifeIcons.Add(icon);
        }

        if (livesBackdrop != null)
        {
            var rowCount = Mathf.Max(1, Mathf.CeilToInt(lives / (float)Mathf.Max(1, lifeIconsPerRow)));
            var columnCount = Mathf.Max(1, Mathf.Min(lives, lifeIconsPerRow));

            // Find the actual footprint of the outer forklift symbols, then
            // add exactly a quarter metre of black around all four edges.
            var left = firstLifeIconPosition.x + LifeIconVisualCenterX - LifeIconVisualWidth * 0.5f;
            var right = firstLifeIconPosition.x + (columnCount - 1) * LifeIconSpacingX +
                        LifeIconVisualCenterX + LifeIconVisualWidth * 0.5f;
            var bottom = firstLifeIconPosition.y - (rowCount - 1) * LifeIconSpacingY +
                         LifeIconVisualCenterY - LifeIconVisualHeight * 0.5f;
            var panelTop = GetMainCounterTopLocalY();

            livesBackdrop.transform.localScale = new Vector3(
                right - left + (IndicatorPadding + LifePanelExtraPadding) * 2f,
                panelTop - bottom + IndicatorPadding + LifePanelExtraPadding,
                0.018f);
            livesBackdrop.transform.localPosition = new Vector3(
                (left + right) * 0.5f,
                (panelTop + bottom - IndicatorPadding - LifePanelExtraPadding) * 0.5f,
                -0.14f);
        }
    }

    private static TextMesh CreateIndicatorText(string name, Transform parent, Vector3 localPosition, float characterSize, Color color)
    {
        var textObject = new GameObject(name) { hideFlags = HideFlags.DontSave };
        textObject.transform.SetParent(parent, false);
        textObject.transform.localPosition = localPosition;
        var text = textObject.AddComponent<TextMesh>();
        text.fontSize = 84;
        text.characterSize = characterSize;
        text.fontStyle = FontStyle.Bold;
        text.color = color;
        var renderer = text.GetComponent<Renderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return text;
    }

    private static GameObject CreateForkliftLifeIcon(Transform parent, Vector3 localPosition)
    {
        var icon = new GameObject("Life_Forklift") { hideFlags = HideFlags.DontSave };
        icon.transform.SetParent(parent, false);
        icon.transform.localPosition = localPosition;
        icon.transform.localScale = Vector3.one * SideIndicatorScale;
        CreateIconPart(icon.transform, "Body", new Vector3(-0.02f, 0f, 0f), new Vector3(0.27f, 0.12f, 0.025f), new Color(0.96f, 0.37f, 0.06f));
        CreateIconPart(icon.transform, "Cab", new Vector3(-0.09f, 0.10f, 0f), new Vector3(0.13f, 0.12f, 0.025f), new Color(0.16f, 0.18f, 0.20f));
        CreateIconPart(icon.transform, "Mast", new Vector3(0.15f, 0.10f, 0f), new Vector3(0.032f, 0.31f, 0.025f), new Color(0.72f, 0.75f, 0.78f));
        CreateIconPart(icon.transform, "Fork", new Vector3(0.24f, -0.035f, 0f), new Vector3(0.16f, 0.025f, 0.025f), new Color(0.72f, 0.75f, 0.78f));
        CreateIconPart(icon.transform, "WheelA", new Vector3(-0.11f, -0.090f, 0f), new Vector3(0.085f, 0.085f, 0.03f), Color.black, PrimitiveType.Sphere);
        CreateIconPart(icon.transform, "WheelB", new Vector3(0.09f, -0.090f, 0f), new Vector3(0.085f, 0.085f, 0.03f), Color.black, PrimitiveType.Sphere);
        return icon;
    }

    private static GameObject CreateBackdrop(string name, Transform parent, Vector3 localPosition, Vector3 localScale)
    {
        var backdrop = CreateIconPart(parent, name, localPosition, localScale, Color.black);
        return backdrop;
    }

    private static GameObject CreateIconPart(Transform parent, string name, Vector3 localPosition, Vector3 localScale, Color color, PrimitiveType primitive = PrimitiveType.Cube)
    {
        var part = GameObject.CreatePrimitive(primitive);
        part.name = name;
        part.hideFlags = HideFlags.DontSave;
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = localScale;
        var collider = part.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        var renderer = part.GetComponent<Renderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        var material = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard")) { hideFlags = HideFlags.DontSave };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        else if (material.HasProperty("_Color")) material.color = color;
        renderer.sharedMaterial = material;
        return part;
    }

    private void LayoutScoreBackdrop(float? desiredLeftEdge = null)
    {
        if (scoreBackdrop == null || totalScoreText == null || counterFrame == null)
        {
            return;
        }

        var renderer = totalScoreText.GetComponent<Renderer>();
        if (renderer == null)
        {
            return;
        }

        if (!TryGetCounterLocalBounds(renderer.bounds, out var digitBounds))
        {
            return;
        }

        if (desiredLeftEdge.HasValue)
        {
            // Align the score panel's outside edge with the closest right
            // window trim, not with an old hard-coded building coordinate.
            totalScoreText.transform.localPosition += Vector3.right *
                                                       (desiredLeftEdge.Value - (digitBounds.min.x - IndicatorPadding));
            if (!TryGetCounterLocalBounds(renderer.bounds, out digitBounds))
            {
                return;
            }
        }

        // Keep the panel top aligned with the main board, but use a tighter
        // vertical margin for the compact "Total" label and score.
        var panelTop = GetMainCounterTopLocalY();
        totalScoreText.transform.localPosition += Vector3.up *
                                                   (panelTop - ScoreVerticalPadding - digitBounds.max.y);

        if (!TryGetCounterLocalBounds(renderer.bounds, out digitBounds))
        {
            return;
        }

        var left = digitBounds.min.x - IndicatorPadding;
        var right = digitBounds.max.x + IndicatorPadding;
        var bottom = digitBounds.min.y - ScoreVerticalPadding;
        scoreBackdrop.transform.localScale = new Vector3(
            right - left,
            panelTop - bottom,
            0.018f);
        scoreBackdrop.transform.localPosition = new Vector3(
            (left + right) * 0.5f,
            (panelTop + bottom) * 0.5f,
            -0.14f);
    }

    private void CacheFacadeWindowEdges()
    {
        if (hasFacadeWindowEdges || counterFrame == null)
        {
            return;
        }

        var leftRight = float.NegativeInfinity;
        var rightLeft = float.PositiveInfinity;
        foreach (var windowRoot in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (windowRoot == null || windowRoot.name != "Front_Window" ||
                !windowRoot.gameObject.scene.IsValid() || !windowRoot.gameObject.activeInHierarchy ||
                !TryGetHierarchyLocalBounds(windowRoot, out var localBounds))
            {
                continue;
            }

            // Only use windows that share the main facade plane. Side-hall
            // windows have the same object name but sit on different walls.
            if (Mathf.Abs(localBounds.center.z) > 1.5f)
            {
                continue;
            }

            if (localBounds.max.x < 0f && localBounds.max.x > leftRight)
            {
                leftRight = localBounds.max.x;
            }
            if (localBounds.min.x > 0f && localBounds.min.x < rightLeft)
            {
                rightLeft = localBounds.min.x;
            }
        }

        if (!float.IsNegativeInfinity(leftRight) && !float.IsPositiveInfinity(rightLeft))
        {
            leftFacadeWindowRight = leftRight;
            rightFacadeWindowLeft = rightLeft;
            hasFacadeWindowEdges = true;
        }
    }

    private bool TryGetHierarchyLocalBounds(Transform root, out Bounds localBounds)
    {
        localBounds = default;
        var hasBounds = false;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !renderer.enabled)
            {
                continue;
            }

            if (!TryGetCounterLocalBounds(renderer.bounds, out var rendererBounds))
            {
                continue;
            }

            if (!hasBounds)
            {
                localBounds = rendererBounds;
                hasBounds = true;
            }
            else
            {
                localBounds.Encapsulate(rendererBounds);
            }
        }

        return hasBounds;
    }

    private void CacheCounterFrameRestPose()
    {
        // This script sits on the Text child. Its parent is the complete dark
        // scoreboard frame, so moving that parent keeps both the frame and
        // digits together rather than leaving a floating number behind.
        counterFrame = transform.parent != null ? transform.parent : transform;
        counterFrameRestPosition = counterFrame.position;
        counterFrameRestRotation = counterFrame.rotation;
        hasCounterFrameRestPose = true;
    }

    private float GetMainCounterTopLocalY()
    {
        if (!float.IsNaN(mainCounterTopLocalY))
        {
            return mainCounterTopLocalY;
        }

        if (counterFrame == null)
        {
            mainCounterTopLocalY = CounterTopFallback;
            return mainCounterTopLocalY;
        }

        var top = float.NegativeInfinity;
        foreach (var renderer in counterFrame.GetComponentsInChildren<Renderer>(true))
        {
            if (indicatorRoot != null && renderer.transform.IsChildOf(indicatorRoot))
            {
                continue;
            }

            if (TryGetCounterLocalBounds(renderer.bounds, out var bounds))
            {
                top = Mathf.Max(top, bounds.max.y);
            }
        }

        mainCounterTopLocalY = float.IsNegativeInfinity(top) ? CounterTopFallback : top;
        return mainCounterTopLocalY;
    }

    private bool TryGetCounterLocalBounds(Bounds worldBounds, out Bounds localBounds)
    {
        localBounds = default;
        if (counterFrame == null)
        {
            return false;
        }

        var hasPoint = false;
        for (var x = -1; x <= 1; x += 2)
        {
            for (var y = -1; y <= 1; y += 2)
            {
                for (var z = -1; z <= 1; z += 2)
                {
                    var worldCorner = worldBounds.center + Vector3.Scale(
                        worldBounds.extents,
                        new Vector3(x, y, z));
                    var localCorner = counterFrame.InverseTransformPoint(worldCorner);
                    if (!hasPoint)
                    {
                        localBounds = new Bounds(localCorner, Vector3.zero);
                        hasPoint = true;
                    }
                    else
                    {
                        localBounds.Encapsulate(localCorner);
                    }
                }
            }
        }

        return hasPoint;
    }

    private void KeepCounterInView()
    {
        // In the Level-5 rear-camera shot the facade itself correctly hides
        // the counter.  Do not pin a duplicate of it in front of the camera.
        if (LevelFiveExteriorCameraController.IsExteriorViewActive)
        {
            RestoreCounterFrameRestPose();
            SetCounterFrameExteriorVisibility(true);
            return;
        }

        SetCounterFrameExteriorVisibility(false);
        if (!keepCounterVisibleWhileZoomed)
        {
            RestoreCounterFrameRestPose();
            return;
        }

        if (!hasCounterFrameRestPose || counterFrame == null)
        {
            CacheCounterFrameRestPose();
        }

        var sceneCamera = Camera.main;
        if (sceneCamera == null || counterFrame == null)
        {
            return;
        }

        // While the delivery vehicle uses the gate and courtyard, leave the
        // physical board on its facade. It must never float in front of, or
        // visually cover, the truck from the player's current camera view.
        if (deliveryTruck != null && deliveryTruck.IsCounterPinningSuppressed)
        {
            RestoreCounterFrameRestPose();
            return;
        }

        // Always project the original board position. Projecting its current
        // pinned position would make the counter creep further across the
        // screen on every frame.
        var restViewportPosition = sceneCamera.WorldToViewportPoint(counterFrameRestPosition);
        var shouldPin = restViewportPosition.z <= 0.01f ||
                         restViewportPosition.y > pinnedViewportY;
        if (!shouldPin)
        {
            RestoreCounterFrameRestPose();
            return;
        }

        var horizontalMargin = Mathf.Clamp(pinnedViewportHorizontalMargin, 0f, 0.25f);
        var pinnedX = Mathf.Clamp(
            restViewportPosition.x,
            horizontalMargin,
            1f - horizontalMargin);
        var pinnedDepth = Mathf.Clamp(
            restViewportPosition.z,
            1f,
            Mathf.Max(1f, pinnedMaximumDistance));
        var pinnedPosition = sceneCamera.ViewportToWorldPoint(
            new Vector3(pinnedX, Mathf.Clamp(pinnedViewportY, 0.5f, 0.98f), pinnedDepth));

        counterFrame.SetPositionAndRotation(
            pinnedPosition,
            // TextMesh is drawn toward its local -Z side. Keep that face and
            // the frame's front toward the camera after pinning it.
            Quaternion.LookRotation(pinnedPosition - sceneCamera.transform.position, sceneCamera.transform.up));
        SetCounterFramePinned(true);
    }

    private void RestoreCounterFrameRestPose()
    {
        SetCounterFramePinned(false);
        if (hasCounterFrameRestPose && counterFrame != null)
        {
            counterFrame.SetPositionAndRotation(counterFrameRestPosition, counterFrameRestRotation);
        }
    }

    private void SetCounterFramePinned(bool pinned)
    {
        if (counterFramePinned == pinned) return;
        CacheCounterFrameRenderers();
        if (counterFrameRenderers == null) return;

        for (var index = 0; index < counterFrameRenderers.Length; index++)
        {
            var renderer = counterFrameRenderers[index];
            if (renderer == null) continue;
            renderer.shadowCastingMode = pinned
                ? ShadowCastingMode.Off
                : counterFrameRestShadowModes[index];
        }

        counterFramePinned = pinned;
    }

    private void SetCounterFrameExteriorVisibility(bool hidden)
    {
        if (counterFrame == null || counterFrameHiddenForExteriorView == hidden)
        {
            return;
        }

        // Query each time on a state change: life icons may have been
        // recreated since the last visit, and must be hidden too.
        foreach (var renderer in counterFrame.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
            {
                continue;
            }

            if (!counterFrameRestEnabled.ContainsKey(renderer))
            {
                counterFrameRestEnabled.Add(renderer, renderer.enabled);
            }

            renderer.enabled = hidden ? false : counterFrameRestEnabled[renderer];
        }

        counterFrameHiddenForExteriorView = hidden;
    }

    private void CacheCounterFrameRenderers()
    {
        if (counterFrame == null || counterFrameRenderers != null) return;

        counterFrameRenderers = counterFrame.GetComponentsInChildren<Renderer>(true);
        counterFrameRestShadowModes = new ShadowCastingMode[counterFrameRenderers.Length];
        for (var index = 0; index < counterFrameRenderers.Length; index++)
        {
            counterFrameRestShadowModes[index] = counterFrameRenderers[index].shadowCastingMode;
        }
    }
}
