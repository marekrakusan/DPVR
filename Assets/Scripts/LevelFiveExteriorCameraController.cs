using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Supplies the exterior view needed for the final delivery.  It is created
/// only during Level 5 and leaves the authored yard camera untouched: once a
/// loaded forklift has cleared the main gate, a temporary low camera frames
/// the entrance, loading road and the nearby edge of the exterior fence.
/// </summary>
[DefaultExecutionOrder(190)]
[DisallowMultipleComponent]
public sealed class LevelFiveExteriorCameraController : MonoBehaviour
{
    private const int LevelNumber = 5;
    private const float GateClearance = 0.35f;
    private const float ExteriorFieldOfView = 56f;
    // The delivery is intentionally seen from close range, approximately four
    // metres above ground. The gate remains on the left of the picture while
    // the east-side fence boundary stays visible on the right.
    private const float ViewHeight = 4f;
    private const float ViewEastOffset = 18f;
    private const float ViewNorthOffset = 16f;
    private const string RearThankYouSignName = "Rear_Wall_Thank_You_Sign";

    private static LevelFiveExteriorCameraController activeController;

    private ForkliftLoadArea forkliftLoad;
    private ForkliftController forklift;
    private DeliveryTruckController deliveryTruck;
    private Camera originalCamera;
    private CameraZoomController originalZoom;
    private bool originalCameraWasEnabled;
    private bool originalZoomWasEnabled;
    private string originalTag;
    private Camera exteriorCamera;
    private Transform exteriorTruck;
    private bool exteriorViewActive;
    private bool forkliftWasInsideGate;
    private GameObject rearThankYouSign;
    private Material rearThankYouSignMaterial;
    private Camera finalSignCamera;
    private RenderTexture finalSignTexture;
    private GameObject finalSignCopy;
    private TextMesh finalSignText;
    private Vector3 finalSignStartPosition;
    private Quaternion finalSignStartRotation;
    private Vector3 finalSignStartScale;
    private Vector3 finalSignPivotLocal;
    private Vector3 finalSignPivotWorld;
    private float finalSignTargetScale = 1f;
    private float finalSignFadeStartedAt;
    private float finalSignFadeDuration;
    private const int FinalSignLayer = 31;

    /// <summary>
    /// The rear delivery camera must show the physical yard only.  World
    /// overlays such as the facade counter use this to remain behind the
    /// building instead of being pinned in front of this camera.
    /// </summary>
    public static bool IsExteriorViewActive => activeController != null && activeController.exteriorViewActive;

    /// <summary>
    /// Returns the game to its authored yard camera before a campaign restart
    /// or menu transition.  Runtime billboards then resolve Camera.main from
    /// the normal player view rather than from the former Level-5 rear view.
    /// </summary>
    public static void ResetExteriorView()
    {
        foreach (var candidate in Resources.FindObjectsOfTypeAll<LevelFiveExteriorCameraController>())
        {
            if (candidate == null || !candidate.gameObject.scene.IsValid())
            {
                continue;
            }

            candidate.DestroyRearThankYouSign();
            candidate.RestoreOriginalCamera();
            Object.Destroy(candidate.gameObject);
        }

        // Cover an interrupted Play session where the controller was already
        // removed but its temporary camera object has not yet been collected.
        var orphanedCamera = GameObject.Find("Level5_Exterior_Delivery_Camera");
        if (orphanedCamera != null)
        {
            var camera = orphanedCamera.GetComponent<Camera>();
            if (camera != null) camera.enabled = false;
            orphanedCamera.tag = "Untagged";
            Object.Destroy(orphanedCamera);
        }

        DestroyOrphanedRearThankYouSigns(null);
        activeController = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InstallSceneLoadHook()
    {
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
    /// Keeps the Level-5 exterior view available after a retry even if the
    /// Editor retained an inactive runtime camera controller from an older
    /// round.
    /// </summary>
    public static void EnsureForCurrentScene()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || scene.name != "FactoryYard" ||
            LevelProgression.CurrentLevel != LevelNumber)
        {
            ResetExteriorView();
            return;
        }

        if (activeController != null && activeController.enabled &&
            activeController.gameObject.activeInHierarchy &&
            activeController.gameObject.scene == scene)
        {
            return;
        }

        foreach (var candidate in Resources.FindObjectsOfTypeAll<LevelFiveExteriorCameraController>())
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
        var root = new GameObject("Runtime_Level5_Exterior_Camera")
        {
            hideFlags = HideFlags.DontSave
        };
        root.AddComponent<LevelFiveExteriorCameraController>();
    }

    private void Awake()
    {
        activeController = this;
    }

    private void Start()
    {
        if (LevelProgression.CurrentLevel != LevelNumber)
        {
            enabled = false;
            return;
        }

        ResolveReferences();
        CreateRearThankYouSign();
    }

    private void LateUpdate()
    {
        if (!exteriorViewActive)
        {
            TrySwitchToExteriorView();
        }
        if (finalSignCamera != null && exteriorCamera != null)
        {
            finalSignCamera.transform.SetPositionAndRotation(
                exteriorCamera.transform.position, exteriorCamera.transform.rotation);
            AnimateFinalSign();
        }
    }

    private void OnDestroy()
    {
        if (activeController == this)
        {
            activeController = null;
        }

        DestroyRearThankYouSign();
        RestoreOriginalCamera();
    }

    private void TrySwitchToExteriorView()
    {
        ResolveReferences();
        if (forkliftLoad == null || forklift == null || deliveryTruck == null || deliveryTruck.gate == null)
        {
            return;
        }

        // Arm the transition only after seeing the current player inside the
        // yard. Catching a box can never turn an old outside position into a
        // camera switch: the loaded forklift must actually cross the gate.
        var gate = deliveryTruck.gate;
        var position = forklift.transform.position;
        var inside = position.z <= gate.position.z + GateClearance;
        if (inside)
        {
            forkliftWasInsideGate = true;
            return;
        }

        if (!forkliftWasInsideGate)
        {
            return;
        }
        forkliftWasInsideGate = false;

        // The gate is centred in the rear wall; do not switch for positions
        // beyond that wall which are not reached through the actual opening.
        var halfGateWidth = Mathf.Abs(gate.lossyScale.x) * 0.5f;
        if (Mathf.Abs(position.x - gate.position.x) > halfGateWidth + 0.5f) return;

        BombHazardController.StopLevelFiveBarrage();
        if (forkliftLoad.LoadedPackageCount <= 0) return;

        exteriorTruck = FindExteriorTruck();
        ActivateExteriorCamera();
    }

    private void ResolveReferences()
    {
        var scene = SceneManager.GetActiveScene();
        if (deliveryTruck != null && deliveryTruck.gameObject.scene == scene &&
            forkliftLoad != null && deliveryTruck.forkliftLoad == forkliftLoad &&
            forkliftLoad.isActiveAndEnabled && forklift != null &&
            forklift.isActiveAndEnabled && forklift.gameObject == forkliftLoad.gameObject)
        {
            return;
        }

        deliveryTruck = null;
        forkliftLoad = null;
        forklift = null;
        forkliftWasInsideGate = false;
        foreach (var candidate in Object.FindObjectsByType<DeliveryTruckController>())
        {
            if (candidate == null || candidate.gameObject.scene != scene ||
                !candidate.isActiveAndEnabled || candidate.forkliftLoad == null ||
                !candidate.forkliftLoad.isActiveAndEnabled || candidate.gate == null)
            {
                continue;
            }
            var player = candidate.forkliftLoad.GetComponent<ForkliftController>();
            if (player == null || !player.isActiveAndEnabled || player.gameObject.scene != scene)
            {
                continue;
            }
            deliveryTruck = candidate;
            forkliftLoad = candidate.forkliftLoad;
            forklift = player;
            break;
        }
    }

    private void ActivateExteriorCamera()
    {
        if (exteriorViewActive)
        {
            return;
        }

        originalCamera = Camera.main;
        if (originalCamera == null)
        {
            originalCamera = Object.FindAnyObjectByType<Camera>();
        }

        if (originalCamera == null)
        {
            return;
        }

        originalCameraWasEnabled = originalCamera.enabled;
        originalZoom = originalCamera.GetComponent<CameraZoomController>();
        originalZoomWasEnabled = originalZoom != null && originalZoom.enabled;
        originalTag = originalCamera.gameObject.tag;

        var cameraObject = new GameObject("Level5_Exterior_Delivery_Camera")
        {
            hideFlags = HideFlags.DontSave,
            tag = "MainCamera"
        };
        exteriorCamera = cameraObject.AddComponent<Camera>();
        exteriorCamera.CopyFrom(originalCamera);
        exteriorCamera.fieldOfView = ExteriorFieldOfView;
        exteriorCamera.useOcclusionCulling = false;
        exteriorCamera.enabled = true;

        // Only the temporary exterior camera keeps the MainCamera tag, so
        // existing billboards, counters and in-game effects naturally face
        // the right view without touching their scripts.
        originalCamera.gameObject.tag = "Untagged";
        originalCamera.enabled = false;
        if (originalZoom != null)
        {
            originalZoom.enabled = false;
        }

        exteriorViewActive = true;
        SetExteriorPose();
    }

    private void SetExteriorPose()
    {
        if (exteriorCamera == null)
        {
            return;
        }

        var gatePosition = deliveryTruck != null && deliveryTruck.gate != null
            ? deliveryTruck.gate.position
            : new Vector3(0f, 0f, 15f);
        var parkingPosition = exteriorTruck != null
            ? exteriorTruck.position
            : new Vector3(12f, 0f, 32f);

        // Framing the midpoint guarantees that both the gate and waiting
        // truck stay in view. A small bias toward the forklift preserves its
        // legibility as it drives across the access road.
        var sharedFocus = (gatePosition + parkingPosition) * 0.5f;
        var focus = sharedFocus + Vector3.up * 1.45f;
        if (forklift != null)
        {
            focus = Vector3.Lerp(focus, forklift.transform.position + Vector3.up * 1.1f, 0.08f);
        }

        var position = sharedFocus + new Vector3(ViewEastOffset, ViewHeight, ViewNorthOffset);
        var rotation = Quaternion.LookRotation(focus - position, Vector3.up);
        exteriorCamera.transform.SetPositionAndRotation(position, rotation);
    }

    private Transform FindExteriorTruck()
    {
        var root = GameObject.Find("Level5_External_Parking_Truck");
        return root != null ? root.transform : null;
    }

    private void CreateRearThankYouSign()
    {
        // This is a runtime-only sign so it never overwrites the user's
        // manually arranged building objects in the saved scene.
        DestroyOrphanedRearThankYouSigns(null);

        rearThankYouSign = new GameObject(RearThankYouSignName)
        {
            hideFlags = HideFlags.DontSave
        };
        // The marked part of the rear facade is to the left of the gate as
        // viewed by the exterior camera. Use the actual wall's bounds so the
        // sign follows manually adjusted building dimensions and position.
        var markedWall = GameObject.Find("Gate_Wall_Right");
        var markedRenderer = markedWall != null ? markedWall.GetComponent<Renderer>() : null;
        var signPosition = new Vector3(11.6f, 7.4f, 25.035f);
        if (markedRenderer != null)
        {
            var bounds = markedRenderer.bounds;
            signPosition = new Vector3(bounds.center.x, bounds.center.y + bounds.size.y * 0.10f + 2f, bounds.max.z + 0.035f);
        }
        rearThankYouSign.transform.SetPositionAndRotation(
            signPosition,
            Quaternion.Euler(0f, 180f, 0f));

        var textObject = new GameObject("Thank_You_Text")
        {
            hideFlags = HideFlags.DontSave
        };
        textObject.transform.SetParent(rearThankYouSign.transform, false);
        // Local -Z is the exterior side after the root's 180-degree yaw.
        textObject.transform.localPosition = Vector3.zero;
        var text = textObject.AddComponent<TextMesh>();
        text.text = "Thank you\nfor playing my game";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.fontSize = 82;
        text.characterSize = 0.165f;
        text.fontStyle = FontStyle.Bold;
        text.lineSpacing = 0.78f;
        text.color = Color.black;

        var textRenderer = textObject.GetComponent<MeshRenderer>();
        if (textRenderer != null)
        {
            // TextMesh's default GUI shader can draw through walls. Keep the
            // font atlas but use a depth-tested material so opaque geometry
            // correctly hides the lettering from the yard and other views.
            var depthShader = Resources.Load<Shader>("DepthTestedText");
            if (depthShader != null && textRenderer.sharedMaterial != null)
            {
                rearThankYouSignMaterial = new Material(textRenderer.sharedMaterial)
                {
                    hideFlags = HideFlags.DontSave,
                    shader = depthShader
                };
                textRenderer.sharedMaterial = rearThankYouSignMaterial;
            }
            textRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            textRenderer.receiveShadows = false;
        }
    }

    private void DestroyRearThankYouSign()
    {
        DestroyFinalSignOverlay();
        if (rearThankYouSign != null)
        {
            rearThankYouSign.SetActive(false);
            Destroy(rearThankYouSign);
        }
        rearThankYouSign = null;
        if (rearThankYouSignMaterial != null)
        {
            Destroy(rearThankYouSignMaterial);
            rearThankYouSignMaterial = null;
        }
    }

    private static void DestroyOrphanedRearThankYouSigns(GameObject except)
    {
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (candidate == null || candidate == except)
            {
                continue;
            }

            // With scene reload disabled, transient text meshes from a stopped
            // Play session can remain renderable even after their scene is gone.
            // Restrict cleanup outside a valid scene to DontSave objects so
            // project assets and authored objects are never removed.
            if (!candidate.scene.IsValid() && (candidate.hideFlags & HideFlags.DontSave) == 0)
            {
                continue;
            }

            // An interrupted Play session can leave the text child behind
            // independently of its temporary parent when scene reload is off.
            var text = candidate.GetComponent<TextMesh>();
            if (candidate.name != RearThankYouSignName &&
                (text == null || text.text == null ||
                 text.text.Replace("\r", "").Trim() != "Thank you\nfor playing my game"))
            {
                continue;
            }

            candidate.SetActive(false);
            Destroy(candidate);
        }
    }

    /// <summary>Detach the lettering as the final scene begins fading.</summary>
    public static void BeginFinalSignFade(float startedAt, float duration)
    {
        var owner = activeController;
        if (owner == null || !owner.exteriorViewActive ||
            !owner.CreateFinalSignOverlay()) return;

        owner.finalSignFadeStartedAt = startedAt;
        owner.finalSignFadeDuration = Mathf.Max(0.01f, duration);
        owner.finalSignStartPosition = owner.finalSignCopy.transform.position;
        owner.finalSignStartRotation = owner.finalSignCopy.transform.rotation;
        owner.finalSignStartScale = owner.finalSignCopy.transform.localScale;
        owner.ConfigureFinalSignPivot();
        // The detached copy starts in the same position and colour, so there is
        // only one visible inscription throughout the transition.
        owner.rearThankYouSign.SetActive(false);
        owner.AnimateFinalSign();
    }

    private void AnimateFinalSign()
    {
        if (finalSignCopy == null || finalSignText == null || exteriorCamera == null) return;
        var progress = Mathf.Clamp01((Time.time - finalSignFadeStartedAt) / finalSignFadeDuration);
        var smooth = Mathf.SmoothStep(0f, 1f, progress);
        finalSignText.color = Color.Lerp(Color.black, Color.white, smooth);

        var cameraTransform = exteriorCamera.transform;
        var facing = Quaternion.LookRotation(cameraTransform.forward, cameraTransform.up);
        var rotation = Quaternion.Slerp(finalSignStartRotation, facing, smooth);
        var scale = finalSignStartScale * Mathf.Lerp(1f, finalSignTargetScale, smooth);
        // Rotate and enlarge about the f. Its actual world position remains
        // fixed, so the first letter stays in place on the screen as well.
        finalSignCopy.transform.SetPositionAndRotation(
            finalSignPivotWorld - rotation * Vector3.Scale(finalSignPivotLocal, scale), rotation);
        finalSignCopy.transform.localScale = scale;
    }

    private void ConfigureFinalSignPivot()
    {
        var textRenderer = finalSignText.GetComponent<Renderer>();
        if (textRenderer == null) return;

        // The second line is wider and centred; its first glyph f is next to
        // the lower-left edge of the text bounds. Use the actual generated
        // bounds instead of assuming a fixed sign size or camera resolution.
        var bounds = textRenderer.localBounds;
        var fInText = new Vector3(bounds.min.x + bounds.size.x * 0.012f,
            bounds.min.y + bounds.size.y * 0.22f, bounds.center.z);
        finalSignPivotLocal = finalSignCopy.transform.InverseTransformPoint(
            finalSignText.transform.TransformPoint(fInText));
        finalSignPivotWorld = finalSignCopy.transform.TransformPoint(finalSignPivotLocal);
        var centreLocal = finalSignCopy.transform.InverseTransformPoint(
            finalSignText.transform.TransformPoint(bounds.center));

        // At the end the text plane is parallel to the camera. Solve the
        // scale that puts its centre on the centre line of the screen while
        // keeping f fixed, even if the user's camera or sign size changes.
        var cameraTransform = exteriorCamera.transform;
        var facing = Quaternion.LookRotation(cameraTransform.forward, cameraTransform.up);
        var centreFromPivot = facing * Vector3.Scale(centreLocal - finalSignPivotLocal, finalSignStartScale);
        var centreWidth = Vector3.Dot(cameraTransform.right, centreFromPivot);
        var pivotOffset = Vector3.Dot(cameraTransform.right, finalSignPivotWorld - cameraTransform.position);
        if (Mathf.Abs(centreWidth) > 0.0001f)
        {
            var target = -pivotOffset / centreWidth;
            if (target > 0f && !float.IsInfinity(target) && !float.IsNaN(target))
                finalSignTargetScale = Mathf.Max(1f, target);
        }
    }

    public static bool TryGetFinalSignBottom(out float guiY)
    {
        guiY = 0f;
        var owner = activeController;
        if (owner == null || owner.finalSignText == null || owner.exteriorCamera == null) return false;
        var renderer = owner.finalSignText.GetComponent<Renderer>();
        if (renderer == null) return false;
        var bounds = renderer.localBounds;
        var transform = owner.finalSignText.transform;
        var lowestY = float.PositiveInfinity;
        for (var x = 0; x < 2; x++)
        for (var y = 0; y < 2; y++)
        for (var z = 0; z < 2; z++)
        {
            var local = new Vector3(x == 0 ? bounds.min.x : bounds.max.x,
                y == 0 ? bounds.min.y : bounds.max.y, z == 0 ? bounds.min.z : bounds.max.z);
            var screen = owner.exteriorCamera.WorldToScreenPoint(transform.TransformPoint(local));
            if (screen.z <= 0f) continue;
            lowestY = Mathf.Min(lowestY, screen.y);
        }
        if (float.IsInfinity(lowestY)) return false;
        guiY = Screen.height - lowestY;
        return true;
    }

    /// <summary>Draw only the detached lettering above the final scene fade.</summary>
    public static void DrawFinalSignOverlay(float progress)
    {
        if (activeController == null || !activeController.exteriorViewActive ||
            activeController.finalSignTexture == null) return;
        var oldColor = GUI.color;
        GUI.color = Color.white;
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), activeController.finalSignTexture);
        GUI.color = oldColor;
    }

    private bool CreateFinalSignOverlay()
    {
        if (rearThankYouSign == null || exteriorCamera == null || Screen.width < 1 || Screen.height < 1)
            return false;

        finalSignCopy = Instantiate(rearThankYouSign);
        finalSignCopy.name = "Final_Sign_Overlay_Copy";
        finalSignCopy.hideFlags = HideFlags.DontSave;
        var text = finalSignCopy.GetComponentInChildren<TextMesh>();
        if (text == null)
        {
            Destroy(finalSignCopy);
            finalSignCopy = null;
            return false;
        }
        finalSignText = text;
        text.gameObject.name = "Final_Sign_Overlay_Text";
        text.gameObject.layer = FinalSignLayer;
        text.color = Color.black;
        finalSignCopy.layer = FinalSignLayer;

        finalSignTexture = new RenderTexture(Screen.width, Screen.height, 24, RenderTextureFormat.ARGB32)
        {
            name = "Final_Sign_Overlay_Texture",
            hideFlags = HideFlags.DontSave
        };
        finalSignTexture.Create();
        var cameraObject = new GameObject("Final_Sign_Overlay_Camera") { hideFlags = HideFlags.DontSave };
        finalSignCamera = cameraObject.AddComponent<Camera>();
        finalSignCamera.CopyFrom(exteriorCamera);
        finalSignCamera.transform.SetPositionAndRotation(exteriorCamera.transform.position, exteriorCamera.transform.rotation);
        finalSignCamera.tag = "Untagged";
        finalSignCamera.cullingMask = 1 << FinalSignLayer;
        exteriorCamera.cullingMask &= ~(1 << FinalSignLayer);
        finalSignCamera.clearFlags = CameraClearFlags.SolidColor;
        finalSignCamera.backgroundColor = Color.clear;
        finalSignCamera.allowHDR = false;
        finalSignCamera.targetTexture = finalSignTexture;
        finalSignCamera.depth = exteriorCamera.depth + 1f;
        finalSignCamera.enabled = true;
        return true;
    }

    private void DestroyFinalSignOverlay()
    {
        if (finalSignCamera != null)
        {
            finalSignCamera.enabled = false;
            Destroy(finalSignCamera.gameObject);
            finalSignCamera = null;
        }
        if (finalSignCopy != null)
        {
            finalSignCopy.SetActive(false);
            Destroy(finalSignCopy);
            finalSignCopy = null;
            finalSignText = null;
        }
        if (finalSignTexture != null)
        {
            finalSignTexture.Release();
            Destroy(finalSignTexture);
            finalSignTexture = null;
        }
    }

    private void RestoreOriginalCamera()
    {
        exteriorViewActive = false;
        if (exteriorCamera != null)
        {
            // Destroy is deferred until the end of the frame. Stop this
            // camera being selected as Camera.main during the scene reload.
            exteriorCamera.enabled = false;
            exteriorCamera.gameObject.tag = "Untagged";
            Destroy(exteriorCamera.gameObject);
            exteriorCamera = null;
        }

        if (originalCamera == null)
        {
            return;
        }

        originalCamera.gameObject.tag = string.IsNullOrEmpty(originalTag) ? "MainCamera" : originalTag;
        originalCamera.enabled = originalCameraWasEnabled;
        if (originalZoom != null)
        {
            originalZoom.enabled = originalZoomWasEnabled;
        }
    }
}
