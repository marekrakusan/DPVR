using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// Displays the outcome only after the delivery truck has departed. Each
/// result is paired with the relevant Space-key action without adding a
/// canvas or a background panel to the scene.
/// </summary>
[DisallowMultipleComponent]
public sealed class LevelOutcomeOverlay : MonoBehaviour
{
    [Min(1)] public int requiredLoadedPackages = 25;
    [Min(0.1f)] public float nextLevelPromptDelay = 2f;
    public string completedLabel = "Level completed";
    public string nextLevelLabel = "NEXT LEVEL";
    public string failedLabel = "You failed!";
    public string restartLabel = "RESTART";
    public string gameOverLabel = "Game Over";
    public string saveScoreLabel = "SAVE SCORE";
    [Min(0f)] public float gameOverEntryDelay = 2f;

    private enum OutcomeState
    {
        Hidden,
        Completed,
        NextLevel,
        Failed,
        FinalRestart,
        GameOver,
        GameOverNoScore,
        ScoreEntry,
        FinalScoreEntry,
        FinalCompletedNoScore
    }

    private OutcomeState state;
    private float stateStartedAt;
    private int roundScore;
    private string playerName = string.Empty;
    private bool scoreFieldFocused;
    private float finalFadeStartedAt = -1f;

    // Applied only to the 3D world after the departing final truck has
    // cleared the building. Score entry and menus stay above this layer.
    private const float FinalFadeDuration = 4f;
    private const float FinalFadeOpacity = 0.94f;
    private bool FinalActionsReady => finalFadeStartedAt >= 0f &&
        Time.time >= finalFadeStartedAt + FinalFadeDuration + 2f;

    public static bool IsEnteringScore { get; private set; }

    private void Awake()
    {
        // The scene is reused for both rounds. Its success requirement is
        // selected before the truck evaluates the number of loaded parcels.
        requiredLoadedPackages = LevelProgression.RequiredLoadedPackages;
    }

    public void ShowResult(bool completed, int score = 0)
    {
        finalFadeStartedAt = -1f;
        roundScore = Mathf.Max(0, score);
        LevelProgression.RecordRoundScore(roundScore);
        if (completed)
        {
            LevelProgression.ClearFailedAttemptsForCurrentLevel();
            // The action is available on the same frame as the completion
            // text, rather than making the player wait for a second overlay
            // state before proceeding.
            state = LevelProgression.CanAdvance
                ? OutcomeState.NextLevel
                : OutcomeState.FinalRestart;
        }
        else
        {
            state = LevelProgression.RegisterFailedAttempt() ? OutcomeState.GameOver : OutcomeState.Failed;
        }
        stateStartedAt = Time.time;
    }

    /// <summary>
    /// Finishes the campaign through the Level-5 exterior truck. Unlike the
    /// ordinary final result, this immediately opens the score form (when
    /// the result qualifies), while the loaded truck is still visibly driving
    /// away on the exterior road.
    /// </summary>
    public void ShowFinalCompletionScoreEntry(int score)
    {
        finalFadeStartedAt = -1f;
        roundScore = Mathf.Max(0, score);
        LevelProgression.RecordRoundScore(roundScore);
        LevelProgression.ClearFailedAttemptsForCurrentLevel();
        state = LevelProgression.IsCampaignScoreInTopTen()
            ? OutcomeState.FinalScoreEntry
            : OutcomeState.FinalCompletedNoScore;
        stateStartedAt = Time.time;
        IsEnteringScore = false;
        scoreFieldFocused = false;
    }

    public void BeginFinalFade()
    {
        if (finalFadeStartedAt < 0f &&
            (state == OutcomeState.FinalScoreEntry || state == OutcomeState.FinalCompletedNoScore))
        {
            finalFadeStartedAt = Time.time;
            LevelFiveExteriorCameraController.BeginFinalSignFade(finalFadeStartedAt, FinalFadeDuration);
        }
    }

    private void Update()
    {
        // A pause menu owns Space while it is open, so a paused result cannot
        // accidentally advance or restart the level underneath the menu.
        if (GamePauseOverlay.IsPaused)
        {
            return;
        }

        if (state == OutcomeState.GameOver && Time.time - stateStartedAt >= gameOverEntryDelay)
        {
            state = LevelProgression.IsCampaignScoreInTopTen() ? OutcomeState.ScoreEntry : OutcomeState.GameOverNoScore;
            stateStartedAt = Time.time;
            IsEnteringScore = state == OutcomeState.ScoreEntry;
            scoreFieldFocused = false;
        }

        if (state == OutcomeState.FinalScoreEntry && FinalActionsReady)
        {
            IsEnteringScore = true;
        }

        if (state == OutcomeState.GameOverNoScore && Keyboard.current != null &&
            (Keyboard.current.spaceKey.wasPressedThisFrame || Keyboard.current.enterKey.wasPressedThisFrame ||
             Keyboard.current.numpadEnterKey.wasPressedThisFrame))
        {
            ReturnToMainMenu();
            return;
        }

        if ((state == OutcomeState.ScoreEntry || (state == OutcomeState.FinalScoreEntry && FinalActionsReady)) && Keyboard.current != null &&
            (Keyboard.current.enterKey.wasPressedThisFrame || Keyboard.current.numpadEnterKey.wasPressedThisFrame))
        {
            SaveScoreAndShowBestScores();
        }

        if (state == OutcomeState.NextLevel && Keyboard.current != null &&
            Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            AdvanceToNextLevel();
        }

        if (state == OutcomeState.Failed && Keyboard.current != null &&
            Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            RestartCurrentLevel();
        }

        if (state == OutcomeState.FinalRestart && Keyboard.current != null &&
            Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            RestartCampaign();
        }
    }

    private void AdvanceToNextLevel()
    {
        // Hide the action immediately so neither a double click nor Space can
        // start another transition while the current sounds fade out.
        state = OutcomeState.Hidden;
        SceneManager.sceneLoaded += RestoreAudioAfterSceneLoad;
        StartCoroutine(AdvanceAfterAudioFade());
    }

    private IEnumerator AdvanceAfterAudioFade()
    {
        const float fadeDuration = 0.2f;
        var elapsed = 0f;
        while (elapsed < fadeDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            GameSoundToggle.SetTransitionGain(1f - Mathf.Clamp01(elapsed / fadeDuration));
            yield return null;
        }

        LevelProgression.Advance();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private static void RestoreAudioAfterSceneLoad(Scene scene, LoadSceneMode mode)
    {
        SceneManager.sceneLoaded -= RestoreAudioAfterSceneLoad;
        GameSoundToggle.SetTransitionGain(1f);
    }

    private static void RestartCurrentLevel()
    {
        LevelFiveExteriorCameraController.ResetExteriorView();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private static void RestartCampaign()
    {
        LevelProgression.RestartCampaign();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private static void ReturnToMainMenu()
    {
        LevelProgression.ReturnToMainMenu();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private void SaveScoreAndShowBestScores()
    {
        IsEnteringScore = false;
        if (LevelProgression.IsCampaignScoreInTopTen()) LevelProgression.SubmitCampaignScore(playerName);
        LevelProgression.ReturnToMainMenu();
        // After confirming a new record, return directly to the table so the
        // player can immediately see the saved placement rather than being
        // dropped onto the ordinary main-menu choices first.
        LevelProgression.ShowBestScores(true);
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private void OnDisable()
    {
        IsEnteringScore = false;
        finalFadeStartedAt = -1f;
    }

    private void OnGUI()
    {
        // Higher GUI depths render first. This darkens the scene underneath
        // all menus; the result labels below are drawn after the dark layer.
        if (finalFadeStartedAt >= 0f &&
            (state == OutcomeState.FinalScoreEntry || state == OutcomeState.FinalCompletedNoScore))
        {
            var previousDepth = GUI.depth;
            GUI.depth = 10;
            var progress = Mathf.Clamp01((Time.time - finalFadeStartedAt) / FinalFadeDuration);
            var previousColor = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, Mathf.SmoothStep(0f, FinalFadeOpacity, progress));
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = previousColor;
            LevelFiveExteriorCameraController.DrawFinalSignOverlay(progress);
            GUI.depth = previousDepth;
        }
        // Avoid layering a level result underneath the pause menu. The
        // result state remains intact and returns as soon as the user resumes.
        if (state == OutcomeState.Hidden || GamePauseOverlay.IsPaused)
        {
            return;
        }

        var previousMatrix = GUI.matrix;
        GUI.matrix = GameMenuLayout.Matrix;
        try
        {
            DrawOutcomeContents();
        }
        finally
        {
            GUI.matrix = previousMatrix;
        }
    }

    private void DrawOutcomeContents()
    {
        var width = Mathf.Min(540f, GameMenuLayout.ReferenceWidth * 0.70f);
        var centreX = GameMenuLayout.ReferenceWidth * 0.5f;
        var centreY = GameMenuLayout.ReferenceHeight * 0.5f;
        var headlineStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = Mathf.RoundToInt(Mathf.Clamp(GameMenuLayout.ReferenceHeight * 0.058f, 30f, 54f)),
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white },
        };
        var restartStyle = new GUIStyle(headlineStyle)
        {
            fontSize = Mathf.RoundToInt(Mathf.Clamp(GameMenuLayout.ReferenceHeight * 0.031f, 17f, 28f)),
            fontStyle = FontStyle.Normal,
        };

        var buttonStyle = new GUIStyle(GUI.skin.button)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = restartStyle.fontSize,
            fontStyle = FontStyle.Bold,
            padding = new RectOffset(12, 12, 8, 8),
            wordWrap = false,
        };

        var headlineRect = new Rect(centreX - width * 0.5f, centreY - 44f, width, 88f);
        var finalHeadlineRect = new Rect(centreX - width * 0.5f, Mathf.Max(8f, GameMenuLayout.ReferenceHeight * 0.025f), width, 88f);
        var actionWidth = Mathf.Min(350f, GameMenuLayout.ReferenceWidth - 24f);
        var actionRect = new Rect(centreX - actionWidth * 0.5f, headlineRect.y + 86f, actionWidth, 48f);
        var restartWidth = Mathf.Min(actionWidth, buttonStyle.CalcSize(new GUIContent(restartLabel)).x + 20f);
        var restartRect = new Rect(centreX - restartWidth * 0.5f, actionRect.y, restartWidth, actionRect.height);
        var menuWidth = Mathf.Min(actionWidth, buttonStyle.CalcSize(new GUIContent("MAIN MENU")).x + 20f);
        var menuRect = new Rect(centreX - menuWidth * 0.5f, actionRect.y, menuWidth, actionRect.height);
        switch (state)
        {
            case OutcomeState.Completed:
                GUI.Label(headlineRect, completedLabel, headlineStyle);
                break;
            case OutcomeState.NextLevel:
            {
                GUI.Label(headlineRect, completedLabel, headlineStyle);
                var nextLabel = LevelProgression.CurrentLevel == 4
                    ? "FINAL LEVEL"
                    : nextLevelLabel;
                var nextWidth = Mathf.Min(actionWidth, buttonStyle.CalcSize(new GUIContent(nextLabel)).x + 20f);
                var nextRect = new Rect(centreX - nextWidth * 0.5f, actionRect.y, nextWidth, actionRect.height);
                if (GUI.Button(nextRect, nextLabel, buttonStyle))
                {
                    AdvanceToNextLevel();
                }
                break;
            }
            case OutcomeState.Failed:
                GUI.Label(headlineRect, failedLabel, headlineStyle);
                if (GUI.Button(restartRect, restartLabel, buttonStyle))
                {
                    RestartCurrentLevel();
                }
                break;
            case OutcomeState.FinalRestart:
                GUI.Label(headlineRect, completedLabel, headlineStyle);
                if (GUI.Button(restartRect, restartLabel, buttonStyle))
                {
                    RestartCampaign();
                }
                break;
            case OutcomeState.GameOver:
                GUI.Label(headlineRect, gameOverLabel, headlineStyle);
                break;
            case OutcomeState.ScoreEntry:
            case OutcomeState.FinalScoreEntry:
            {
                GUI.Label(
                    state == OutcomeState.FinalScoreEntry ? finalHeadlineRect : headlineRect,
                    state == OutcomeState.FinalScoreEntry ? "Game completed" : gameOverLabel,
                    headlineStyle);
                if (state == OutcomeState.FinalScoreEntry && !FinalActionsReady) break;
                var prompt = new GUIStyle(restartStyle) { fontSize = Mathf.Max(24, restartStyle.fontSize + 2), fontStyle = FontStyle.Bold };
                var nameStyle = new GUIStyle(GUI.skin.textField) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(26, restartStyle.fontSize + 5), fontStyle = FontStyle.Bold, padding = new RectOffset(10, 10, 8, 8) };
                GUI.Label(new Rect(centreX - width * 0.5f, headlineRect.y + 70f, width, 40f), $"Score: {LevelProgression.CampaignScore}   Name (max. 8)", prompt);
                GUI.SetNextControlName("ScoreName");
                playerName = GUI.TextField(new Rect(centreX - 155f, headlineRect.y + 116f, 310f, 54f), playerName, 8, nameStyle);
                if (!scoreFieldFocused)
                {
                    GUI.FocusControl("ScoreName");
                    scoreFieldFocused = true;
                }
                if (GUI.Button(new Rect(centreX - 135f, headlineRect.y + 184f, 270f, 50f), saveScoreLabel, buttonStyle)) SaveScoreAndShowBestScores();
                break;
            }
            case OutcomeState.FinalCompletedNoScore:
                GUI.Label(finalHeadlineRect, "Game completed", headlineStyle);
                var finalMenuY = GameMenuLayout.ReferenceHeight * 0.75f;
                if (LevelFiveExteriorCameraController.TryGetFinalSignBottom(out var signBottom))
                    finalMenuY = GameMenuLayout.ScreenToReferenceY(signBottom) + 18f;
                finalMenuY = Mathf.Clamp(finalMenuY, finalHeadlineRect.yMax + 8f, GameMenuLayout.ReferenceHeight - 48f);
                var finalMenuRect = new Rect(centreX - 135f, finalMenuY, 270f, 40f);
                if (FinalActionsReady && GUI.Button(finalMenuRect, "MAIN MENU", buttonStyle))
                {
                    LevelProgression.ReturnToMainMenu();
                    SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
                }
                break;
            case OutcomeState.GameOverNoScore:
                GUI.Label(headlineRect, gameOverLabel, headlineStyle);
                if (GUI.Button(menuRect, "MAIN MENU", buttonStyle))
                {
                    ReturnToMainMenu();
                }
                break;
        }
    }

}
