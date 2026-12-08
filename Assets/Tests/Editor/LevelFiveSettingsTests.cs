using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Uses reflection because named test assemblies cannot reference the project's
// predefined Assembly-CSharp assembly. No game state is saved or modified.
public sealed class LevelFiveSettingsTests
{
    private const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static Type GameType(string name)
    {
        var type = Type.GetType(name + ", Assembly-CSharp");
        Assert.That(type, Is.Not.Null, "Could not find game type " + name);
        return type;
    }

    private static float FloatProperty(Type type, string name) =>
        (float)type.GetProperty(name, PublicStatic).GetValue(null);

    [Test]
    public void FifthLevelKeepsTimingMultipliersAndPenguinSchedule()
    {
        var progression = GameType("LevelProgression");
        var current = progression.GetProperty("CurrentLevel", PublicStatic);
        var select = progression.GetMethod("TrySelectLevel", PublicStatic);
        var previousLevel = (int)current.GetValue(null);
        try
        {
            Assert.That((bool)select.Invoke(null, new object[] { 5 }), Is.True);
            Assert.That(FloatProperty(progression, "ForkliftSpeedMultiplier"), Is.EqualTo(2.9296875f).Within(0.00001f));
            Assert.That(FloatProperty(progression, "ConveyorSpeedMultiplier"), Is.EqualTo(2.783203125f).Within(0.00001f));
            Assert.That(FloatProperty(progression, "ParcelSpeedFactor"), Is.EqualTo(0.95f).Within(0.00001f));
            Assert.That(FloatProperty(progression, "FallDelayMultiplier"), Is.EqualTo(0.253125f).Within(0.00001f));
            Assert.That(FloatProperty(progression, "FallIntervalReduction"), Is.EqualTo(0f));
            var packageMover = GameType("ConveyorPackageMover");
            Assert.That(FloatProperty(packageMover, "DropDuration"), Is.EqualTo(0.42f / 0.95f).Within(0.00001f));
            var penguin = GameType("PenguinEncounterController");
            var arrivals = (int[])penguin.GetField("LevelFiveBonusPenguinPackages", PrivateStatic).GetValue(null);
            CollectionAssert.AreEqual(new[] { 5, 10, 15, 20 }, arrivals);
            var descent = penguin.GetField("ExtraPenguinDescentDuration", PrivateStatic);
            Assert.That((float)descent.GetRawConstantValue(), Is.EqualTo(5f));
        }
        finally
        {
            select.Invoke(null, new object[] { previousLevel });
        }
    }

    [Test]
    public void FactoryYardKeepsParcelTimingInputs()
    {
        const string scenePath = "Assets/Scenes/FactoryYard.unity";
        var scene = SceneManager.GetSceneByPath(scenePath);
        var openedHere = !scene.IsValid() || !scene.isLoaded;
        if (openedHere) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
        try
        {
            var coordinators = FindComponents(scene, GameType("ConveyorDropCoordinator"));
            Assert.That(coordinators.Count, Is.EqualTo(1));
            var coordinator = coordinators[0];
            AssertField(coordinator, "minimumDelayBetweenFalls", 4f);
            AssertField(coordinator, "maximumDelayBetweenFalls", 7f);
            AssertField(coordinator, "minimumDispatchGap", 0.55f);
            Assert.That(coordinator.GetType().GetField("maximumPackagesPerRound").GetValue(coordinator), Is.EqualTo(30));
            var spawners = FindComponents(scene, GameType("ConveyorBoxSpawner"));
            Assert.That(spawners.Count, Is.EqualTo(2));
            foreach (var spawner in spawners)
            {
                AssertField(spawner, "beltSpeed", 1.55f);
                AssertField(spawner, "intervalSeconds", 7f);
            }
        }
        finally
        {
            if (openedHere) EditorSceneManager.CloseScene(scene, true);
        }
    }

    private static List<Component> FindComponents(Scene scene, Type type)
    {
        var result = new List<Component>();
        foreach (var root in scene.GetRootGameObjects()) result.AddRange(root.GetComponentsInChildren(type, true));
        return result;
    }

    private static void AssertField(Component component, string name, float expected)
    {
        var field = component.GetType().GetField(name);
        Assert.That(field, Is.Not.Null, name);
        Assert.That((float)field.GetValue(component), Is.EqualTo(expected).Within(0.00001f), name);
    }
}
