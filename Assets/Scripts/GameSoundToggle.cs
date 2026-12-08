using UnityEngine;

/// <summary>Shared sound switch for the main and pause menus.</summary>
public static class GameSoundToggle
{
    private static bool muted;
    private static float transitionGain = 1f;
    private static Texture2D speakerIcon;
    private static Texture2D mutedSpeakerIcon;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForNewSession()
    {
        muted = false;
        transitionGain = 1f;
        ApplyVolume();
    }

    public static void SetTransitionGain(float gain)
    {
        transitionGain = Mathf.Clamp01(gain);
        ApplyVolume();
    }

    private static void ApplyVolume()
    {
        AudioListener.volume = muted ? 0f : transitionGain;
    }

    public static void Draw(Rect rect)
    {
        if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
        {
            muted = !muted;
            ApplyVolume();
        }

        if (speakerIcon == null) speakerIcon = CreateSpeakerIcon(false);
        if (mutedSpeakerIcon == null) mutedSpeakerIcon = CreateSpeakerIcon(true);

        var labelStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleLeft,
            fontSize = Mathf.RoundToInt(rect.height * 0.7f),
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white },
        };
        var label = muted ? "OFF" : "ON";
        var labelWidth = labelStyle.CalcSize(new GUIContent(label)).x;
        var labelRect = new Rect(rect.xMax - labelWidth, rect.y, labelWidth, rect.height);
        var iconRect = new Rect(labelRect.x - 5f - rect.height, rect.y, rect.height, rect.height);
        GUI.DrawTexture(iconRect, muted ? mutedSpeakerIcon : speakerIcon, ScaleMode.ScaleToFit, true);
        GUI.Label(labelRect, label, labelStyle);
    }

    private static Texture2D CreateSpeakerIcon(bool crossedOut)
    {
        const int size = 32;
        var pixels = new Color32[size * size];
        var white = new Color32(240, 240, 240, 255);
        var red = new Color32(255, 80, 70, 255);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var body = x >= 3 && x <= 9 && y >= 12 && y <= 20;
                var cone = x >= 9 && x <= 18 && Mathf.Abs(y - 16) <= 4 + (x - 9) * 0.65f;
                var distance = Mathf.Sqrt((x - 17f) * (x - 17f) + (y - 16f) * (y - 16f));
                var waves = x >= 21 && (Mathf.Abs(distance - 7f) < 0.9f || Mathf.Abs(distance - 12f) < 0.9f);
                if (body || cone || waves) pixels[y * size + x] = white;
                if (crossedOut && x >= 3 && x <= 28 && Mathf.Abs(y - (31 - x)) <= 1)
                    pixels[y * size + x] = red;
            }
        }

        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = crossedOut ? "Muted speaker" : "Speaker",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave,
        };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }
}
