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
    private const float ExteriorFieldOfView = 54f;
    // The delivery is intentionally seen from close range, approximately five
    // metres above ground. The gate remains on the left of the picture while
    // the east-side fence boundary stays visible on the right.
    private const float ViewHeight = 5f;
    private const float ViewEastOffset = 16f;
    private const float ViewNorthOffset = 14f;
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
    private GameObject rearThankYouSign;
    private Material rearThankYouSignMaterial;

    /// <summary>
    /// The rear delivery camera must show the physical yard only.  World
    /// overlays such as the facade counter use this to remain behind the
    /// building instead of being pinned in front of this camera.
    /// </summary>
    public static bool IsExteriorViewActive => activeController != null && activeController.exteriorViewActive;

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

        // The view changes only after an actual pallet load leaves the yard.
        // An empty forklift driving near the doorway therefore keeps the
        // established player view.
        if (forkliftLoad.LoadedPackageCount <= 0 ||
            forklift.transform.position.z <= deliveryTruck.gate.position.z + GateClearance)
        {
            return;
        }

        exteriorTruck = FindExteriorTruck();
        ActivateExteriorCamera();
    }

    private void ResolveReferences()
    {
        if (deliveryTruck == null)
        {
            deliveryTruck = Object.FindAnyObjectByType<DeliveryTruckController>();
        }

        if (forkliftLoad == null)
        {
            forkliftLoad = deliveryTruck != null && deliveryTruck.forkliftLoad != null
                ? deliveryTruck.forkliftLoad
                : Object.FindAnyObjectByType<ForkliftLoadArea>();
        }

        if (forklift == null)
        {
            forklift = Object.FindAnyObjectByType<ForkliftController>();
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
        // The north facade of the main hall is at Z = 25. The sign faces the
        // exterior delivery camera, which views this facade from the north.
        rearThankYouSign.transform.SetPositionAndRotation(
            new Vector3(0f, 5.55f, 25.14f),
            Quaternion.Euler(0f, 180f, 0f));

        var backing = GameObject.CreatePrimitive(PrimitiveType.Cube);
        backing.name = "Thank_You_Backdrop";
        backing.hideFlags = HideFlags.DontSave;
        backing.transform.SetParent(rearThankYouSign.transform, false);
        backing.transform.localPosition = Vector3.forward * 0.06f;
        backing.transform.localScale = new Vector3(13.0f, 2.65f, 0.08f);
        var backingCollider = backing.GetComponent<Collider>();
        if (backingCollider != null)
        {
            Destroy(backingCollider);
        }

        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        if (shader != null)
        {
            rearThankYouSignMaterial = new Material(shader)
            {
                hideFlags = HideFlags.DontSave
            };
            var backingRenderer = backing.GetComponent<Renderer>();
            if (backingRenderer != null)
            {
                if (rearThankYouSignMaterial.HasProperty("_BaseColor"))
                {
                    rearThankYouSignMaterial.SetColor("_BaseColor", new Color(0.035f, 0.055f, 0.075f));
                }
                else if (rearThankYouSignMaterial.HasProperty("_Color"))
                {
                    rearThankYouSignMaterial.color = new Color(0.035f, 0.055f, 0.075f);
                }
                backingRenderer.sharedMaterial = rearThankYouSignMaterial;
            }
        }

        var textObject = new GameObject("Thank_You_Text")
        {
            hideFlags = HideFlags.DontSave
        };
        textObject.transform.SetParent(rearThankYouSign.transform, false);
        // Local -Z is the exterior side after the root's 180-degree yaw.
        textObject.transform.localPosition = Vector3.back * 0.05f;
        var text = textObject.AddComponent<TextMesh>();
        text.text = "Thank you\nfor playing my game";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.fontSize = 72;
        text.characterSize = 0.115f;
        text.fontStyle = FontStyle.Bold;
        text.lineSpacing = 0.78f;
        text.color = new Color(1f, 0.84f, 0.22f);

        var textRenderer = textObject.GetComponent<MeshRenderer>();
        if (textRenderer != null)
        {
            textRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            textRenderer.receiveShadows = false;
        }
    }

    private void DestroyRearThankYouSign()
    {
        DestroyOrphanedRearThankYouSigns(null);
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
            if (candidate == null || candidate == except ||
                candidate.name != RearThankYouSignName || !candidate.scene.IsValid())
            {
                continue;
            }

            candidate.SetActive(false);
            Destroy(candidate);
        }
    }

    private void RestoreOriginalCamera()
    {
        exteriorViewActive = false;
        if (exteriorCamera != null)
        {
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
