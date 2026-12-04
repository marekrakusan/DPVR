using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

/// <summary>
/// Adds a few copies of the existing yard props near the rear fence, without
/// rebuilding or saving over the hand-edited scene. They are also visible in
/// the editor; their source objects and all existing scene objects stay intact.
/// </summary>
public static class ExteriorYardExtraProps
{
    private const string GroupName = "Additional_Rear_Yard_Props";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallRuntime()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        AddProps(SceneManager.GetActiveScene());
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => AddProps(scene);

#if UNITY_EDITOR
    [InitializeOnLoadMethod]
    private static void InstallEditor()
    {
        EditorSceneManager.sceneOpened -= OnEditorSceneOpened;
        EditorSceneManager.sceneOpened += OnEditorSceneOpened;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        EditorApplication.delayCall += AddEditorProps;
    }

    private static void OnEditorSceneOpened(Scene scene, OpenSceneMode mode) => AddProps(scene);

    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredEditMode)
            EditorApplication.delayCall += AddEditorProps;
    }

    private static void AddEditorProps()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode)
            AddProps(SceneManager.GetActiveScene());
    }
#endif

    private static void AddProps(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded || scene.name != "FactoryYard") return;
        var root = GameObject.Find("Exterior_Industrial_Props");
        if (root == null || root.scene != scene) return;
        var existingGroup = root.transform.Find(GroupName);
        if (existingGroup != null)
        {
            RelocateExisting(root.transform, existingGroup, "Crate_Stack_East_07", 21.1f, 18.5f);
            RelocateExisting(root.transform, existingGroup, "Barrel_Cluster_East_05", 23.1f, 18.5f);
            RelocateExisting(root.transform, existingGroup, "Pallet_Load_East_09", 21.1f, 16.2f);
            RelocateExisting(root.transform, existingGroup, "Cable_Reel_East_02", 23.1f, 15.6f);
            EnsureVisibleSideCopies(root.transform, existingGroup);
            return;
        }

        var group = new GameObject(GroupName) { hideFlags = HideFlags.DontSave };
        group.transform.SetParent(root.transform, false);

        // The original props are in the side strips (|X| >= 28) and the
        // northern fence is at Z 20.85. The truck's road is beyond the fence.
        foreach (var side in new[] { -1f, 1f })
        {
            var sideName = side < 0f ? "West" : "East";
            AddCopy(root.transform, group.transform, $"Crate_Stack_{sideName}_08", side * 27.8f, 18.5f);
            AddCopy(root.transform, group.transform, $"Barrel_Cluster_{sideName}_04", side * 30.5f, 18.4f);
            AddCopy(root.transform, group.transform, $"Pallet_Load_{sideName}_10", side * 33.2f, 18.5f);
            AddCopy(root.transform, group.transform, $"Cable_Reel_{sideName}_03", side * 36.0f, 18.5f);
            AddCopy(root.transform, group.transform, $"Crate_Stack_{sideName}_09", side * 38.3f, 18.4f);
        }

        // Place these objects beside the east hall, inside the fence and in
        // the area visible in the Level-5 exterior camera.
        AddCopy(root.transform, group.transform, "Crate_Stack_East_07", 21.1f, 18.5f);
        AddCopy(root.transform, group.transform, "Barrel_Cluster_East_05", 23.1f, 18.5f);
        AddCopy(root.transform, group.transform, "Pallet_Load_East_09", 21.1f, 16.2f);
        AddCopy(root.transform, group.transform, "Cable_Reel_East_02", 23.1f, 15.6f);
        EnsureVisibleSideCopies(root.transform, group.transform);
    }

    private static void EnsureVisibleSideCopies(Transform root, Transform group)
    {
        // Extend the row beside the hall into the rear-camera view. Keep the
        // existing pieces and any later manual adjustments untouched.
        AddCopyIfMissing(root, group, "Crate_Stack_East_06", 20.7f, 13.4f);
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_06", 23.0f, 12.9f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_08", 21.5f, 11.1f);
        AddCopyIfMissing(root, group, "Cable_Reel_East_01", 23.2f, 10.4f);
        AddCopyIfMissing(root, group, "Crate_Stack_East_05", 20.8f, 8.9f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_07", 22.8f, 7.8f);

        // Continue along the fenced side of the hall, with varied spacing
        // and staggered distances from the wall. Existing copies stay put.
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_07", 20.8f, 6.5f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_06", 23.0f, 5.3f);
        AddCopyIfMissing(root, group, "Crate_Stack_East_04", 21.2f, 3.6f);
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_08", 23.3f, 2.0f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_05", 20.8f, 0.6f);
        AddCopyIfMissing(root, group, "Crate_Stack_East_03", 22.8f, -1.0f);
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_09", 20.8f, -3.2f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_04", 23.1f, -4.5f);
        AddCopyIfMissing(root, group, "Crate_Stack_East_02", 21.2f, -6.4f);
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_03", 23.0f, -8.0f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_03", 20.9f, -9.8f);
        AddCopyIfMissing(root, group, "Crate_Stack_East_01", 22.9f, -11.2f);
        AddCopyIfMissing(root, group, "Barrel_Cluster_East_02", 20.8f, -13.1f);
        AddCopyIfMissing(root, group, "Pallet_Load_East_02", 23.1f, -14.6f);
    }

    private static void AddCopyIfMissing(Transform root, Transform group, string sourceName, float x, float z)
    {
        if (group.Find(sourceName + "_Rear_Extra") == null)
            AddCopy(root, group, sourceName, x, z);
    }

    private static void RelocateExisting(Transform sourceRoot, Transform group, string sourceName, float x, float z)
    {
        var item = group.Find(sourceName + "_Rear_Extra");
        if (item == null) { AddCopy(sourceRoot, group, sourceName, x, z); return; }
        var renderers = item.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return;
        var bounds = renderers[0].bounds;
        for (var i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
        var target = sourceRoot.TransformPoint(new Vector3(x, 0f, z));
        item.position += new Vector3(target.x - bounds.center.x, 0f, target.z - bounds.center.z);
    }

    private static void AddCopy(Transform sourceRoot, Transform group, string sourceName, float x, float z)
    {
        var source = sourceRoot.Find(sourceName);
        if (source == null) return;
        var copy = Object.Instantiate(source.gameObject, group);
        copy.name = sourceName + "_Rear_Extra";
        foreach (var child in copy.GetComponentsInChildren<Transform>(true))
            child.gameObject.hideFlags = HideFlags.DontSave;

        var renderers = copy.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
        {
            if (Application.isPlaying) Object.Destroy(copy);
            else Object.DestroyImmediate(copy);
            return;
        }
        var bounds = renderers[0].bounds;
        for (var i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
        var target = sourceRoot.TransformPoint(new Vector3(x, 0f, z));
        copy.transform.position += new Vector3(target.x - bounds.center.x, 0f, target.z - bounds.center.z);
    }
}
