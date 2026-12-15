namespace CodexUsageWidget;

/// <summary>
/// 게이지 색을 남은 양에 따라 이어지게 계산한다. 80% 이상은 초록, 30~80%는
/// 노랑에서 초록으로 부드럽게 변하고, 30% 미만은 경고색, 10% 미만은 위험색을 쓴다.
/// </summary>
internal static class UsagePalette
{
    private static readonly Color Amber = Color.FromArgb(214, 168, 38);
    internal static readonly Color Green = Color.FromArgb(18, 137, 105);

    internal static Color ForRemaining(int remaining, Color warning, Color danger)
    {
        var value = Math.Clamp(remaining, 0, 100);
        if (value < 10) return danger;
        if (value < 30) return warning;
        if (value >= 80) return Green;
        var amount = (value - 30) / 50f;
        return Blend(Amber, Green, amount);
    }

    private static Color Blend(Color from, Color to, float amount)
        => Color.FromArgb(
            (int)Math.Clamp(from.R + (to.R - from.R) * amount, 0, 255),
            (int)Math.Clamp(from.G + (to.G - from.G) * amount, 0, 255),
            (int)Math.Clamp(from.B + (to.B - from.B) * amount, 0, 255));
}
