using UnityEngine;

/// <summary>
/// Keeps the current round while FactoryYard reloads itself. A fresh Play
/// session starts at Level 1 and successful rounds advance through Level 5.
/// </summary>
public static class LevelProgression
{
    private const int MaximumLevel = 5;
    private const float FirstLevelSpeedMultiplier = 1.2f;
    private const float FirstLevelDelayMultiplier = 0.8f;
    private const float PerLevelSpeedMultiplier = 1.25f;
    private const float PerLevelDelayMultiplier = 0.75f;
    private static int currentLevel = 1;
    // This count belongs to the whole campaign rather than one scene. A
    // fully loaded forklift earns a new appearance only after its parcels
    // have actually been transferred into the truck.
    private static int fullLoadDeliveryCount;
    // The colour codes are a temporary in-game visual choice. They take
    // priority over the earned tier and survive scene reloads, including a
    // campaign restart, until the current Play session ends.
    private static int forkliftAppearanceOverride = -1;
    private static readonly int[] bestRoundScores = new int[MaximumLevel + 1];
    private static readonly int[] bestRoundTiers = new int[MaximumLevel + 1];
    private static int remainingLives = 3;
    private static bool mainMenuVisible = true;
    private static bool bestScoresVisible;
    // Enabled by the hidden boxin test code. It lasts for the current
    // campaign (and therefore survives a normal scene reload), but a new
    // game or full campaign restart always restores ordinary catching.
    private static bool boxInEnabled;

    [System.Serializable]
    public struct ScoreEntry
    {
        public string name;
        public int score;
        public int forkliftTier;
    }

    [System.Serializable]
    private sealed class ScoreTable { public ScoreEntry[] entries; }

    private const string ScoreTableKey = "DPVR.BestScores";
    private const string ScoreTableBackupKey = "DPVR.BestScores.BeforeEditorImport";
    // Identifies the existing Mac build's old table without overwriting
    // unrelated players' already-saved results on other installations.
    private const string PreviousBuildScoreHash = "f89d7a858d468bfc8187a5c0bd4a74ed24569e53bd6255e630d168798cd00718";
    private static ScoreEntry[] scoreTable;

    public static int CurrentLevel => currentLevel;
    public static bool CanAdvance => currentLevel < MaximumLevel;
    public static int RequiredLoadedPackages => Mathf.Min(30, 24 + currentLevel);
    public static int ForkliftAppearanceTier =>
        forkliftAppearanceOverride >= 1 ? forkliftAppearanceOverride : fullLoadDeliveryCount;
    public static bool HasFullLoadForkliftReward => ForkliftAppearanceTier > 0;
    public static int FullLoadDeliveryCount => fullLoadDeliveryCount;
    public static int RemainingLives => remainingLives;
    public static bool IsMainMenuVisible => mainMenuVisible;
    public static bool IsBestScoresVisible => bestScoresVisible;
    public static bool IsBoxInEnabled => boxInEnabled;
    public static int CampaignScore
    {
        get
        {
            var total = 0;
            for (var level = 1; level <= MaximumLevel; level++) total += bestRoundScores[level];
            return total;
        }
    }

    // The first level uses the previous Level 2 tempo. Level 2 is a
    // further 5% faster; later levels retain their existing settings.
    private static float BaseLevelSpeedMultiplier =>
        currentLevel <= 2
            ? FirstLevelSpeedMultiplier * PerLevelSpeedMultiplier * (currentLevel == 2 ? 1.05f : 1f)
            : FirstLevelSpeedMultiplier * Mathf.Pow(PerLevelSpeedMultiplier, currentLevel - 1);
    public static float ForkliftSpeedMultiplier => BaseLevelSpeedMultiplier * (currentLevel == 2 ? 1.05f * 0.95f : currentLevel == 3 ? 1.10f : 1f);
    public static float ParcelSpeedFactor => currentLevel >= 2 ? 0.95f : 1f;
    public static float ConveyorSpeedMultiplier => BaseLevelSpeedMultiplier * ParcelSpeedFactor;
    public static float FallDelayMultiplier =>
        currentLevel <= 2
            ? FirstLevelDelayMultiplier * PerLevelDelayMultiplier * (currentLevel == 2 ? 0.95f : 1f)
            : FirstLevelDelayMultiplier * Mathf.Pow(PerLevelDelayMultiplier, currentLevel - 1);

    // Subtract from both ends of the ordinary fall interval in levels 2–4.
    public static float FallIntervalReduction => currentLevel switch
    {
        2 => 1f,
        3 => 0.75f,
        4 => 0.5625f,
        _ => 0f
    };

    public static void Advance()
    {
        currentLevel = Mathf.Min(MaximumLevel, currentLevel + 1);
        // Level 1 starts with three lives. Reaching each later level adds a
        // number of new lives matching that level's ordinal, but never above
        // five through Level 4. The final level alone allows up to ten.
        var lifeCap = currentLevel >= MaximumLevel ? 10 : 5;
        remainingLives = Mathf.Min(lifeCap, remainingLives + currentLevel);
    }

    /// <summary>
    /// Selects a particular round without resetting the campaign rewards.
    /// It is used by the in-game skip codes for quick level checks.
    /// </summary>
    public static bool TrySelectLevel(int level)
    {
        if (level < 1 || level > MaximumLevel)
        {
            return false;
        }

        currentLevel = level;
        return true;
    }

    /// <summary>
    /// Records one complete 30-parcel delivery. The appearance thresholds are
    /// evaluated by the forklift: green at one delivery, silver at two, gold
    /// at three, and an animated rainbow from four onward.
    /// </summary>
    public static void RecordFullLoadDelivery()
    {
        // Four is the final visual tier. Keeping the counter capped makes the
        // value stable even if a future campaign contains additional rounds.
        fullLoadDeliveryCount = Mathf.Min(4, fullLoadDeliveryCount + 1);
    }

    /// <summary>
    /// Applies one of the four forklift paint tiers selected by an in-game
    /// colour code. Tier 1 is green, then silver, gold and animated rainbow.
    /// </summary>
    public static bool TrySetForkliftAppearanceTier(int tier)
    {
        if (tier < 1 || tier > 4)
        {
            return false;
        }

        forkliftAppearanceOverride = tier;
        return true;
    }

    /// <summary>
    /// Activates the typed box-in test mode for the current campaign. Every
    /// parcel is then treated as caught when it reaches its discharge zone,
    /// regardless of whether the forklift is beneath it.
    /// </summary>
    public static void EnableBoxIn()
    {
        boxInEnabled = true;
    }

    public static void RestartCampaign()
    {
        // A full campaign reset is the clean boundary for bomb marks and
        // temporary speed penalties. Do not call this for a simple retry.
        BombHazardController.ClearCampaignEndConsequences();
        // The Level-5 delivery view is a temporary camera. Restore and
        // dispose it before reopening Level 1 so world-space penguins and
        // forklift messages face the regular yard camera again.
        LevelFiveExteriorCameraController.ResetExteriorView();
        currentLevel = 1;
        fullLoadDeliveryCount = 0;
        System.Array.Clear(bestRoundScores, 0, bestRoundScores.Length);
        System.Array.Clear(bestRoundTiers, 0, bestRoundTiers.Length);
        remainingLives = 3;
        boxInEnabled = false;
    }

    public static void BeginNewGame()
    {
        RestartCampaign();
        mainMenuVisible = false;
        bestScoresVisible = false;
    }

    public static void ReturnToMainMenu()
    {
        RestartCampaign();
        mainMenuVisible = true;
        bestScoresVisible = false;
    }

    public static void ShowBestScores(bool visible) => bestScoresVisible = visible;

    public static void RecordRoundScore(int score)
    {
        score = Mathf.Max(0, score);
        var tier = ForkliftAppearanceTier;
        if (score > bestRoundScores[currentLevel] ||
            (score == bestRoundScores[currentLevel] && tier > bestRoundTiers[currentLevel]))
        {
            bestRoundScores[currentLevel] = score;
            bestRoundTiers[currentLevel] = tier;
        }
    }

    /// <summary>
    /// Used by the Level-5 decoy-truck failure: it clears only the current
    /// level's result, without changing points earned in earlier levels.
    /// </summary>
    public static void ResetCurrentLevelScore()
    {
        bestRoundScores[currentLevel] = 0;
        bestRoundTiers[currentLevel] = 0;
    }

    public static bool RegisterFailedAttempt()
    {
        remainingLives = Mathf.Max(0, remainingLives - 1);
        var isGameOver = remainingLives == 0;
        if (isGameOver)
        {
            BombHazardController.ClearCampaignEndConsequences();
        }

        return isGameOver;
    }

    /// <summary>
    /// A manual restart from the pause menu is an abandoned attempt, so it
    /// consumes the same single life as an unsuccessful round. The failure
    /// overlay already calls RegisterFailedAttempt before its Restart button
    /// appears and must therefore not call this a second time.
    /// </summary>
    public static void RegisterManualRestart()
    {
        remainingLives = Mathf.Max(0, remainingLives - 1);
    }

    public static void ClearFailedAttemptsForCurrentLevel()
    {
        // The fifth completed round is the end of the whole game. Remove
        // accumulated bomb effects before the final outcome is displayed;
        // ordinary completed levels deliberately keep their current state.
        if (currentLevel >= MaximumLevel)
        {
            BombHazardController.ClearCampaignEndConsequences();
        }
    }

    public static ScoreEntry[] GetBestScores()
    {
        EnsureScoreTable();
        return scoreTable;
    }

    public static bool IsCampaignScoreInTopTen()
    {
        EnsureScoreTable();
        return CampaignScore > 0 && (scoreTable.Length < 10 || CampaignScore > scoreTable[scoreTable.Length - 1].score);
    }

    public static void SubmitCampaignScore(string playerName)
    {
        EnsureScoreTable();
        playerName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName.Trim();
        if (playerName.Length > 8) playerName = playerName.Substring(0, 8);
        var entries = new System.Collections.Generic.List<ScoreEntry>(scoreTable)
        {
            new ScoreEntry { name = playerName, score = CampaignScore, forkliftTier = ForkliftAppearanceTier }
        };
        entries.Sort((a, b) =>
        {
            var scoreComparison = b.score.CompareTo(a.score);
            return scoreComparison != 0 ? scoreComparison : b.forkliftTier.CompareTo(a.forkliftTier);
        });
        if (entries.Count > 10) entries.RemoveRange(10, entries.Count - 10);
        scoreTable = entries.ToArray();
        PlayerPrefs.SetString(ScoreTableKey, JsonUtility.ToJson(new ScoreTable { entries = scoreTable }));
        PlayerPrefs.Save();
    }

    private static void EnsureScoreTable()
    {
        if (scoreTable != null) return;
        var saved = PlayerPrefs.GetString(ScoreTableKey, string.Empty);
        saved = ImportDefaultScoresForBuild(saved);
        var parsed = string.IsNullOrEmpty(saved) ? null : JsonUtility.FromJson<ScoreTable>(saved);
        scoreTable = parsed?.entries ?? System.Array.Empty<ScoreEntry>();
    }

    private static string ImportDefaultScoresForBuild(string saved)
    {
#if UNITY_EDITOR
        return saved;
#else
        var defaults = Resources.Load<TextAsset>("DefaultBestScores");
        if (defaults == null || string.IsNullOrWhiteSpace(defaults.text)) return saved;

        var hasSavedScores = !string.IsNullOrEmpty(saved);
        if (hasSavedScores)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(saved);
                var hash = System.BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                if (hash != PreviousBuildScoreHash) return saved;
            }
        }

        var imported = defaults.text.Trim();
        var parsed = JsonUtility.FromJson<ScoreTable>(imported);
        if (parsed?.entries == null) return saved;
        if (hasSavedScores) PlayerPrefs.SetString(ScoreTableBackupKey, saved);
        PlayerPrefs.SetString(ScoreTableKey, imported);
        PlayerPrefs.Save();
        return imported;
#endif
    }

    // Runs once when a new Play session starts, including projects configured
    // to keep static data between editor Play sessions. It deliberately does
    // not run on SceneManager.LoadScene, so the next level survives the scene reset.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForNewPlaySession()
    {
        currentLevel = 1;
        fullLoadDeliveryCount = 0;
        forkliftAppearanceOverride = -1;
        System.Array.Clear(bestRoundScores, 0, bestRoundScores.Length);
        System.Array.Clear(bestRoundTiers, 0, bestRoundTiers.Length);
        remainingLives = 3;
        mainMenuVisible = true;
        bestScoresVisible = false;
        boxInEnabled = false;
    }
}
