using UnityEngine;

/// <summary>Uniform, centred menu coordinates across screen resolutions.</summary>
public static class GameMenuLayout
{
    public const float ReferenceWidth = 960f;
    public const float ReferenceHeight = 540f;
    public const float PauseButtonWidth = 270f;
    public const float PauseSidePadding = 26f;
    public const float PausePanelWidth = PauseButtonWidth + 2f * PauseSidePadding;

    public static float Scale => Mathf.Min(Screen.width / ReferenceWidth, Screen.height / ReferenceHeight);
    public static Vector3 Offset => new Vector3(
        (Screen.width - ReferenceWidth * Scale) * 0.5f,
        (Screen.height - ReferenceHeight * Scale) * 0.5f,
        0f);
    public static Matrix4x4 Matrix => Matrix4x4.TRS(Offset, Quaternion.identity, Vector3.one * Scale);
    public static float ScreenToReferenceY(float y) => (y - Offset.y) / Mathf.Max(0.001f, Scale);
}
