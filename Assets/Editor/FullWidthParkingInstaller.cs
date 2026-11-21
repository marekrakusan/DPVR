using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Makes the north-side parking a continuous strip across the full width of
/// the factory, without rebuilding any building, fence, road or game object.
/// </summary>
public static class FullWidthParkingInstaller
{
    private const float ParkingDepth = 7f;
    private const float ParkingCentreZ = 25.75f;
    private const float FactoryWidth = 80f;
    private const float HalfLotWidth = FactoryWidth * 0.5f;
    private const float StripeSpacing = 4.85f;

    [MenuItem("Factory/Fix Parking/Extend Across Factory Width")]
    private static void ExtendAcrossFactoryWidth()
    {
        if (Application.isPlaying)
        {
            EditorUtility.DisplayDialog("Parking", "Stop Play mode before changing the parking.", "OK");
            return;
        }

        var parkingRoot = GameObject.Find("Parking_Areas")?.transform;
        var west = parkingRoot != null ? parkingRoot.Find("Parking_West") : null;
        var east = parkingRoot != null ? parkingRoot.Find("Parking_East") : null;
        if (west == null || east == null)
        {
            EditorUtility.DisplayDialog("Parking", "Parking_West and Parking_East were not found in FactoryYard.", "OK");
            return;
        }

        UpdateHalf(west, -HalfLotWidth * 0.5f);
        UpdateHalf(east, HalfLotWidth * 0.5f);

        EditorSceneManager.MarkSceneDirty(parkingRoot.gameObject.scene);
        EditorSceneManager.SaveScene(parkingRoot.gameObject.scene);
        Selection.activeGameObject = parkingRoot.gameObject;
        Debug.Log("Extended the north parking continuously across the factory width.");
    }

    private static void UpdateHalf(Transform lot, float centreX)
    {
        var surface = lot.Find("Parking_Surface");
        if (surface == null)
        {
            return;
        }

        var stripeMaterial = FindStripeMaterial(lot);
        var surfacePosition = surface.position;
        surface.position = new Vector3(centreX, surfacePosition.y, ParkingCentreZ);
        surface.localScale = new Vector3(HalfLotWidth, surface.localScale.y, ParkingDepth);
        EditorUtility.SetDirty(surface);

        var oldStripes = new List<GameObject>();
        for (var index = 0; index < lot.childCount; index++)
        {
            var child = lot.GetChild(index);
            if (child.name == "Diagonal_Bay")
            {
                oldStripes.Add(child.gameObject);
            }
        }

        foreach (var stripe in oldStripes)
        {
            Undo.DestroyObjectImmediate(stripe);
        }

        var xMin = centreX - HalfLotWidth * 0.5f;
        var xMax = centreX + HalfLotWidth * 0.5f;
        for (var x = xMin + 1.10f; x < xMax - 1.10f; x += StripeSpacing)
        {
            var start = new Vector3(x, 0.018f, ParkingCentreZ - ParkingDepth * 0.5f + 0.55f);
            var end = new Vector3(Mathf.Min(x + 2.15f, xMax - 0.45f), 0.018f, ParkingCentreZ - ParkingDepth * 0.5f + 4.10f);
            CreateStripe(lot, start, end, stripeMaterial);
        }
    }

    private static Material FindStripeMaterial(Transform lot)
    {
        foreach (var renderer in lot.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.gameObject.name == "Diagonal_Bay" && renderer.sharedMaterial != null)
            {
                return renderer.sharedMaterial;
            }
        }

        return null;
    }

    private static void CreateStripe(Transform parent, Vector3 start, Vector3 end, Material material)
    {
        var stripe = GameObject.CreatePrimitive(PrimitiveType.Cube);
        stripe.name = "Diagonal_Bay";
        stripe.transform.SetParent(parent, true);

        var direction = end - start;
        direction.y = 0f;
        var length = direction.magnitude;
        stripe.transform.position = (start + end) * 0.5f;
        stripe.transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
        stripe.transform.localScale = new Vector3(0.10f, 0.10f, length);

        var collider = stripe.GetComponent<Collider>();
        if (collider != null)
        {
            Object.DestroyImmediate(collider);
        }

        var renderer = stripe.GetComponent<Renderer>();
        if (renderer != null && material != null)
        {
            renderer.sharedMaterial = material;
        }
    }
}
