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
    private const float FollowFocusWeight = 0.08f;
    private const float RotationFollowSpeed = 5f;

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
    }

    private void LateUpdate()
    {
        if (!exteriorViewActive)
        {
            TrySwitchToExteriorView();
            return;
        }

        UpdateExteriorView();
    }

    private void OnDestroy()
    {
        if (activeController == this)
        {
            activeController = null;
        }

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
        SetExteriorPose(true);
    }

    private void UpdateExteriorView()
    {
        if (exteriorCamera == null)
        {
            return;
        }

        if (exteriorTruck == null)
        {
            exteriorTruck = FindExteriorTruck();
        }

        SetExteriorPose(false);
    }

    private void SetExteriorPose(bool immediate)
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
            : new Vector3(25f, 0f, 29.75f);

        // Framing the midpoint guarantees that both the gate and waiting
        // truck stay in view. A small bias toward the forklift preserves its
        // legibility as it drives across the access road.
        var sharedFocus = (gatePosition + parkingPosition) * 0.5f;
        var focus = sharedFocus + Vector3.up * 1.45f;
        if (forklift != null)
        {
            focus = Vector3.Lerp(focus, forklift.transform.position + Vector3.up * 1.1f, FollowFocusWeight);
        }

        var position = sharedFocus + new Vector3(ViewEastOffset, ViewHeight, ViewNorthOffset);
        var rotation = Quaternion.LookRotation(focus - position, Vector3.up);
        if (immediate)
        {
            exteriorCamera.transform.SetPositionAndRotation(position, rotation);
        }
        else
        {
            exteriorCamera.transform.position = Vector3.Lerp(
                exteriorCamera.transform.position,
                position,
                1f - Mathf.Exp(-RotationFollowSpeed * Time.unscaledDeltaTime));
            exteriorCamera.transform.rotation = Quaternion.Slerp(
                exteriorCamera.transform.rotation,
                rotation,
                1f - Mathf.Exp(-RotationFollowSpeed * Time.unscaledDeltaTime));
        }
    }

    private Transform FindExteriorTruck()
    {
        var root = GameObject.Find("Level5_External_Parking_Truck");
        return root != null ? root.transform : null;
    }

    private void RestoreOriginalCamera()
    {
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
