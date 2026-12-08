using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Displays the first-level objective at the centre of the game view.
/// It deliberately uses Unity's built-in IMGUI, so the scene needs no canvas,
/// fonts, prefabs or manual inspector setup.
/// </summary>
public sealed class LevelIntroOverlay : MonoBehaviour
{
    // Every menu is drawn inside a single landscape design area and then
    // uniformly scaled.  This prevents tall standalone-player windows from
    // stretching the vertical gaps between buttons and headings.
    private const float MenuReferenceWidth = 960f;
    private const float MenuReferenceHeight = 540f;
    [Min(0.1f)] public float duration = 3f;
    public string levelLabel = "Level 1";
    public string objectiveLabel = "25/30\nto pass";

    private float startedAt;
    private int menuSelection;
    private bool confirmingQuit;
    private int quitSelection;
    private bool showingControls;
    private const int MainMenuOptionCount = 4;

    private void Awake()
    {
        startedAt = Time.time;
        levelLabel = $"Level {LevelProgression.CurrentLevel}/5";
        objectiveLabel = $"{LevelProgression.RequiredLoadedPackages}/30\nto pass";
    }

    private void Start()
    {
        if (LevelProgression.IsMainMenuVisible) Time.timeScale = 0f;
    }

    private void Update()
    {
        if (!LevelProgression.IsMainMenuVisible) return;
        var keyboard = Keyboard.current;
        if (keyboard == null) return;

        if (LevelProgression.IsBestScoresVisible)
        {
            if (keyboard.escapeKey.wasPressedThisFrame || keyboard.enterKey.wasPressedThisFrame ||
                keyboard.numpadEnterKey.wasPressedThisFrame || keyboard.spaceKey.wasPressedThisFrame)
            {
                LevelProgression.ShowBestScores(false);
            }
            return;
        }

        if (showingControls)
        {
            if (keyboard.escapeKey.wasPressedThisFrame || keyboard.enterKey.wasPressedThisFrame ||
                keyboard.spaceKey.wasPressedThisFrame)
            {
                showingControls = false;
            }
            return;
        }

        if (confirmingQuit)
        {
            if (keyboard.leftArrowKey.wasPressedThisFrame || keyboard.upArrowKey.wasPressedThisFrame || keyboard.aKey.wasPressedThisFrame || keyboard.wKey.wasPressedThisFrame)
                quitSelection = 0;
            if (keyboard.rightArrowKey.wasPressedThisFrame || keyboard.downArrowKey.wasPressedThisFrame || keyboard.dKey.wasPressedThisFrame || keyboard.sKey.wasPressedThisFrame)
                quitSelection = 1;
            if (keyboard.escapeKey.wasPressedThisFrame) confirmingQuit = false;
            if (keyboard.enterKey.wasPressedThisFrame || keyboard.spaceKey.wasPressedThisFrame) ConfirmQuitChoice();
            return;
        }

        if (keyboard.upArrowKey.wasPressedThisFrame || keyboard.wKey.wasPressedThisFrame)
            menuSelection = (menuSelection + MainMenuOptionCount - 1) % MainMenuOptionCount;
        if (keyboard.downArrowKey.wasPressedThisFrame || keyboard.sKey.wasPressedThisFrame)
            menuSelection = (menuSelection + 1) % MainMenuOptionCount;
        if (keyboard.enterKey.wasPressedThisFrame || keyboard.spaceKey.wasPressedThisFrame) ActivateMainMenuSelection();
    }

    private void OnGUI()
    {
        if (LevelProgression.IsMainMenuVisible)
        {
            DrawMainMenu();
            return;
        }
        // The pause menu is the only overlay that should be visible while
        // the game is stopped. Its timer is already frozen by Time.time.
        if (GamePauseOverlay.IsPaused)
        {
            return;
        }

        if (Time.time - startedAt >= duration)
        {
            return;
        }

        var width = Mathf.Min(420f, Screen.width * 0.55f);
        var centreX = Screen.width * 0.5f;
        var centreY = Screen.height * 0.5f;

        // The objective is intentionally shown directly on the scene.  A
        // background panel made the short introduction look like a dialog and
        // obscured the factory behind it, so keep only the text itself.
        var panel = new Rect(centreX - width * 0.5f, centreY - 116f, width, 232f);

        var levelStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = Mathf.RoundToInt(Mathf.Clamp(Screen.height * 0.061f, 32f, 56f)),
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white },
        };
        var objectiveStyle = new GUIStyle(levelStyle)
        {
            fontSize = Mathf.RoundToInt(Mathf.Clamp(Screen.height * 0.039f, 22f, 36f)),
            fontStyle = FontStyle.Normal,
        };

        GUI.Label(new Rect(panel.x, panel.y + 28f, panel.width, 70f), levelLabel, levelStyle);
        GUI.Label(new Rect(panel.x, panel.y + 106f, panel.width, 88f), objectiveLabel, objectiveStyle);
    }

    private void DrawMainMenu()
    {
        var previousMatrix = GUI.matrix;
        var scale = Mathf.Min(Screen.width / MenuReferenceWidth, Screen.height / MenuReferenceHeight);
        var offset = new Vector3(
            (Screen.width - MenuReferenceWidth * scale) * 0.5f,
            (Screen.height - MenuReferenceHeight * scale) * 0.5f,
            0f);
        GUI.matrix = Matrix4x4.TRS(offset, Quaternion.identity, new Vector3(scale, scale, 1f));

        try
        {
            DrawMainMenuContents();
        }
        finally
        {
            GUI.matrix = previousMatrix;
        }
    }

    private void DrawMainMenuContents()
    {
        const float width = 440f;
        var x = (MenuReferenceWidth - width) * 0.5f;
        var title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 42, normal = { textColor = Color.white } };
        var button = new GUIStyle(GUI.skin.button)
        {
            fontStyle = FontStyle.Bold,
            fontSize = 22,
            normal = { textColor = Color.white },
            hover = { textColor = Color.white },
            active = { textColor = Color.white },
        };
        if (LevelProgression.IsBestScoresVisible)
        {
            DrawDarkPanel(new Rect(x - 26f, 45f, width + 52f, 450f));
            GUI.Label(new Rect(x, 61f, width, 58f), "BEST SCORE", title);
        }

        if (LevelProgression.IsBestScoresVisible)
        {
            var entries = LevelProgression.GetBestScores();
            var nameStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = 22, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            var dotStyle = new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.70f, 0.70f, 0.70f) } };
            var scoreStyle = new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleRight, normal = { textColor = Color.white } };
            const float rankWidth = 38f;
            const float nameWidth = 142f;
            const float swatchWidth = 24f;
            const float scoreWidth = 74f;
            const string dots = "................................................";
            for (var index = 0; index < entries.Length; index++)
            {
                var y = 136f + index * 29f;
                if (index % 2 == 0)
                {
                    DrawDarkPanel(new Rect(x + 12f, y, width - 24f, 28f), new Color(0.02f, 0.03f, 0.05f, 0.46f), false);
                }
                GUI.Label(new Rect(x, y, rankWidth, 28f), $"{index + 1}.", nameStyle);
                GUI.Label(new Rect(x + rankWidth, y, nameWidth, 28f), entries[index].name, nameStyle);
                GUI.Label(new Rect(x + rankWidth + nameWidth, y, width - rankWidth - nameWidth - scoreWidth - swatchWidth - 10f, 28f), dots, dotStyle);
                GUI.Label(new Rect(x + width - scoreWidth - swatchWidth - 8f, y, scoreWidth, 28f), entries[index].score.ToString(), scoreStyle);
                DrawForkliftSwatch(new Rect(x + width - swatchWidth, y + 5f, 18f, 18f), entries[index].forkliftTier);
            }
            if (GUI.Button(new Rect(x, 431f, width, 48f), "MAIN MENU", button)) LevelProgression.ShowBestScores(false);
            return;
        }

        if (showingControls)
        {
            DrawControlsMenu(x, width, title, button);
            return;
        }

        if (confirmingQuit)
        {
            DrawDarkPanel(new Rect(x - 26f, 160f, width + 52f, 190f));
            GUI.Label(new Rect(x, 188f, width, 50f), "Quit?", title);
            if (DrawSelectableButton(new Rect(x, 260f, width * 0.46f, 50f), "Yes", quitSelection == 0, button)) ConfirmQuit(true);
            if (DrawSelectableButton(new Rect(x + width * 0.54f, 260f, width * 0.46f, 50f), "No", quitSelection == 1, button)) ConfirmQuit(false);
            return;
        }

        const float firstButtonY = 165f;
        const float buttonHeight = 48f;
        const float buttonStep = 64f;
        var lastButtonY = firstButtonY + buttonStep * (MainMenuOptionCount - 1);
        const float verticalPadding = 30f;
        // Pause is drawn in screen pixels while this menu uses a scaled
        // reference canvas, so convert before comparing their widths.
        var scale = Mathf.Min(Screen.width / MenuReferenceWidth, Screen.height / MenuReferenceHeight);
        var pausePanelWidth = Mathf.Min(360f, Screen.width * 0.55f) + 48f;
        var mainPanelWidth = pausePanelWidth * 1.2f / Mathf.Max(0.001f, scale);
        var mainButtonWidth = Mathf.Min(width, Mathf.Max(1f, mainPanelWidth - 52f));
        var mainX = (MenuReferenceWidth - mainButtonWidth) * 0.5f;
        var mainPanel = new Rect(
            (MenuReferenceWidth - mainPanelWidth) * 0.5f,
            firstButtonY - verticalPadding,
            mainPanelWidth,
            (lastButtonY + buttonHeight + verticalPadding) - (firstButtonY - verticalPadding));
        DrawDarkPanel(mainPanel);
        if (DrawSelectableButton(new Rect(mainX, firstButtonY, mainButtonWidth, buttonHeight), "Play Game", menuSelection == 0, button))
        {
            BeginGame();
        }
        if (DrawSelectableButton(new Rect(mainX, firstButtonY + buttonStep, mainButtonWidth, buttonHeight), "Best Score", menuSelection == 1, button)) LevelProgression.ShowBestScores(true);
        if (DrawSelectableButton(new Rect(mainX, firstButtonY + buttonStep * 2f, mainButtonWidth, buttonHeight), "Controls", menuSelection == 2, button)) showingControls = true;
        if (DrawSelectableButton(new Rect(mainX, lastButtonY, mainButtonWidth, buttonHeight), "Quit", menuSelection == 3, button)) OpenQuitConfirmation();
        GameSoundToggle.Draw(new Rect(mainX + mainButtonWidth - 80f, mainPanel.yMax - 27f, 80f, 21f));
    }

    private void ActivateMainMenuSelection()
    {
        if (menuSelection == 0) BeginGame();
        else if (menuSelection == 1) LevelProgression.ShowBestScores(true);
        else if (menuSelection == 2) showingControls = true;
        else OpenQuitConfirmation();
    }

    private void DrawControlsMenu(float x, float width, GUIStyle title, GUIStyle button)
    {
        // Use the same compact, alternating-row treatment as Best Score so
        // the controls read as a simple reference table rather than a block
        // of instructions.
        const float panelTop = 45f;
        const float panelHeight = 450f;
        DrawDarkPanel(new Rect(x - 26f, panelTop, width + 52f, panelHeight));
        var controlsTitle = new GUIStyle(title)
        {
            fontSize = 40
        };
        GUI.Label(new Rect(x, panelTop + 16f, width, 60f), "CONTROLS", controlsTitle);

        var actionStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleLeft,
            fontSize = 20,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };
        var dotsStyle = new GUIStyle(actionStyle)
        {
            alignment = TextAnchor.MiddleLeft,
            normal = { textColor = new Color(0.70f, 0.70f, 0.70f) }
        };
        var bindingStyle = new GUIStyle(actionStyle)
        {
            alignment = TextAnchor.MiddleRight,
            normal = { textColor = Color.white }
        };

        // ForkliftController moves in world-space XZ: W/S change Z and A/D
        // change X. Keeping that notation here makes the directions precise
        // even after the forklift itself has rotated.
        var actions = new[]
        {
            "Forward (+Z)",
            "Backward (-Z)",
            "Left (-X)",
            "Right (+X)",
            "Zoom in / out"
        };
        var bindings = new[]
        {
            "W  /  ↑",
            "S  /  ↓",
            "A  /  ←",
            "D  /  →",
            "Mouse wheel"
        };

        const string dots = "................................................";
        const float rowHeight = 32f;
        var firstRow = panelTop + 96f;
        var bindingWidth = Mathf.Min(150f, width * 0.34f);
        var actionWidth = width * 0.50f;
        for (var index = 0; index < actions.Length; index++)
        {
            var y = firstRow + index * (rowHeight + 5f);
            if (index % 2 == 0)
            {
                DrawDarkPanel(new Rect(x + 12f, y, width - 24f, rowHeight), new Color(0.02f, 0.03f, 0.05f, 0.46f), false);
            }

            GUI.Label(new Rect(x + 20f, y, actionWidth, rowHeight), actions[index], actionStyle);
            GUI.Label(new Rect(x + actionWidth + 8f, y, width - actionWidth - bindingWidth - 36f, rowHeight), dots, dotsStyle);
            GUI.Label(new Rect(x + width - bindingWidth - 18f, y, bindingWidth, rowHeight), bindings[index], bindingStyle);
        }

        if (GUI.Button(new Rect(x, panelTop + panelHeight - 70f, width, 48f), "BACK", button))
        {
            showingControls = false;
        }
    }

    private void BeginGame()
    {
        // BeginNewGame resets the campaign and removes every tracked bomb
        // effect. Calling this at the actual Play Game action makes the
        // clean-surface boundary explicit even when the Editor keeps the
        // previous scene loaded between attempts.
        BombHazardController.ClearAllConsequencesImmediately();
        LevelProgression.BeginNewGame();
        Time.timeScale = 1f;
    }

    private void OpenQuitConfirmation()
    {
        confirmingQuit = true;
        quitSelection = 1;
    }

    private void ConfirmQuitChoice()
    {
        ConfirmQuit(quitSelection == 0);
    }

    private void ConfirmQuit(bool quit)
    {
        if (quit) Application.Quit();
        else confirmingQuit = false;
    }

    private static bool DrawSelectableButton(Rect rect, string label, bool selected, GUIStyle style)
    {
        var previous = GUI.color;
        if (selected) GUI.color = new Color(1f, 0.76f, 0.22f, 1f);
        var clicked = GUI.Button(rect, selected ? $">  {label}  <" : label, style);
        GUI.color = previous;
        return clicked;
    }

    private static void DrawDarkPanel(Rect rect, Color? color = null, bool drawBorder = true)
    {
        var previous = GUI.color;
        GUI.color = color ?? new Color(0.018f, 0.028f, 0.050f, 0.93f);
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        if (drawBorder)
        {
            GUI.color = new Color(0.34f, 0.42f, 0.52f, 0.82f);
            GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.y, 2f, rect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.xMax - 2f, rect.y, 2f, rect.height), Texture2D.whiteTexture);
        }
        GUI.color = previous;
    }

    private static void DrawForkliftSwatch(Rect rect, int tier)
    {
        // A small side-on forklift: coloured body, dark cab and wheels,
        // silver mast/forks. It communicates both the vehicle and its
        // achieved colour more clearly than a plain colour square.
        GUI.color = Color.black;
        GUI.DrawTexture(new Rect(rect.x + 2f, rect.y + rect.height - 4f, 5f, 4f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rect.x + 11f, rect.y + rect.height - 4f, 5f, 4f), Texture2D.whiteTexture);

        if (tier >= 4)
        {
            var rainbow = new[] { Color.red, new Color(1f, 0.55f, 0f), Color.yellow, Color.green, Color.cyan, new Color(0.38f, 0.20f, 0.95f) };
            var stripeWidth = 12f / rainbow.Length;
            for (var index = 0; index < rainbow.Length; index++)
            {
                GUI.color = rainbow[index];
                GUI.DrawTexture(new Rect(rect.x + 1f + stripeWidth * index, rect.y + 8f, stripeWidth + 0.5f, 6f), Texture2D.whiteTexture);
            }
        }
        else
        {
            var color = tier switch
            {
                1 => new Color(0.08f, 0.65f, 0.15f),
                2 => new Color(0.68f, 0.72f, 0.76f),
                3 => new Color(0.93f, 0.65f, 0.08f),
                _ => new Color(0.95f, 0.32f, 0.05f)
            };
            GUI.color = color;
            GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + 8f, 12f, 6f), Texture2D.whiteTexture);
        }

        GUI.color = new Color(0.12f, 0.14f, 0.16f);
        GUI.DrawTexture(new Rect(rect.x + 3f, rect.y + 3f, 6f, 6f), Texture2D.whiteTexture);
        GUI.color = new Color(0.72f, 0.75f, 0.78f);
        GUI.DrawTexture(new Rect(rect.x + 14f, rect.y + 2f, 2f, 13f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(rect.x + 16f, rect.y + 12f, 3f, 1.5f), Texture2D.whiteTexture);
        GUI.color = Color.white;
    }
}
