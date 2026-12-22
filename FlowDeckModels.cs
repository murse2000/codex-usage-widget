namespace CodexUsageWidget;

internal enum FlowDeckMode
{
    WiFi,
    UsbDebugging,
}

/// <summary>Flow Deck 연결 설정. 토큰과 개인키는 설정 파일이 아닌 별도 보호 파일에 둔다.</summary>
internal sealed class FlowDeckSettings
{
    public bool Enabled { get; set; }
    public FlowDeckMode Mode { get; set; } = FlowDeckMode.WiFi;
    public int Port { get; set; } = 8765;
    public string? InterfaceId { get; set; }
    public string? AdbSerial { get; set; }
    public string? FocusProgramId { get; set; }
    public string? FocusShortcut { get; set; }

    internal void Normalize()
    {
        if (Port is < 1 or > 65535) Port = 8765;
        if (!Enum.IsDefined(Mode)) Mode = FlowDeckMode.WiFi;
    }
}

internal sealed record DeckTile(string Name, string Icon, string Kind, string Value, int Span, string Image = "");

internal sealed record DeckLimit(string Period, int? Remaining, long? ResetAt);

internal sealed record DeckServiceUsage(string Name, IReadOnlyList<DeckLimit> Limits);

internal sealed class DeckUsageSnapshot
{
    internal static readonly DeckUsageSnapshot Empty = new(Array.Empty<DeckServiceUsage>());

    internal DeckUsageSnapshot(IReadOnlyList<DeckServiceUsage> services) => Services = services;

    internal IReadOnlyList<DeckServiceUsage> Services { get; }
}

/// <summary>state에 항상 들어가는 값. Usage가 null이면 메시지에서 usage를 생략해 이전 목록을 유지한다.</summary>
internal sealed record DeckState(int Volume, bool MicMuted, bool Playing, bool Focus, DeckUsageSnapshot? Usage);

internal sealed record UsageWindowSnapshot(int UsedPercent, int DurationMinutes, long ResetsAt);

internal sealed record UsageAdapterInput
{
    public bool ShowCodex { get; init; }
    public UsageWindowSnapshot? CodexPrimary { get; init; }
    public UsageWindowSnapshot? CodexSecondary { get; init; }
    public bool CodexStale { get; init; }
    public bool CodexIsCodexOnly { get; init; }

    public bool ShowGo { get; init; }
    public IReadOnlyList<GoUsageWindow>? GoWindows { get; init; }
    public bool GoStale { get; init; }
    public bool GoAuthFailed { get; init; }
    public bool GoRateLimited { get; init; }

    public bool ShowClaude { get; init; }
    public IReadOnlyList<ClaudeUsageWindow>? ClaudeWindows { get; init; }
    public bool ClaudeStale { get; init; }
    public bool ClaudeAuthFailed { get; init; }
    public bool ClaudeRateLimited { get; init; }

    public bool ShowGemini { get; init; }
    public IReadOnlyList<GeminiUsageWindow>? GeminiWindows { get; init; }
    public bool GeminiStale { get; init; }
    public bool GeminiAuthFailed { get; init; }
    public bool GeminiRateLimited { get; init; }
}

internal static class UsageAdapter
{
    /// <summary>
    /// 기존 수집 결과를 Flow Deck protocol usage로 바꾼다. 새 조회나 추가 정보 전송은 하지 않는다.
    /// 표시 서비스 설정을 끈 서비스는 보내지 않고, 기간 매핑 규칙에 맞지 않는 구간은 버린다.
    /// </summary>
    internal static DeckUsageSnapshot Build(UsageAdapterInput input)
    {
        var services = new List<DeckServiceUsage>(4);

        if (input.ShowCodex && (input.CodexPrimary is not null || input.CodexSecondary is not null))
        {
            var limits = new List<DeckLimit>(2);
            Add(MatchMinutes(300, input.CodexPrimary, input.CodexStale), limits);
            Add(MatchMinutes(10080, input.CodexSecondary, input.CodexStale), limits);
            AddService(limits, input.CodexIsCodexOnly ? "Codex" : "ChatGPT", services);
        }

        if (input.ShowGo && input.GoWindows is { Count: > 0 } go)
        {
            var unreliable = input.GoStale || input.GoAuthFailed || input.GoRateLimited;
            var limits = new List<DeckLimit>(3);
            foreach (var window in go)
            {
                var period = window.Key == "monthly" ? "M" : MapMinutes(window.WindowMinutes);
                Add(period is null ? null : Limit(period, window.UsedPercent, window.ResetsAt, unreliable), limits);
            }
            AddService(limits, "OpenCode Go", services);
        }

        if (input.ShowClaude && input.ClaudeWindows is { Count: > 0 } claude)
        {
            var unreliable = input.ClaudeStale || input.ClaudeAuthFailed || input.ClaudeRateLimited;
            var limits = new List<DeckLimit>(3);
            foreach (var window in claude)
                Add(Limit(MapMinutes(window.WindowMinutes), window.UsedPercent, window.ResetsAt, unreliable), limits);
            AddService(limits, "Claude", services);
        }

        if (input.ShowGemini && input.GeminiWindows is { Count: > 0 } gemini)
        {
            var unreliable = input.GeminiStale || input.GeminiAuthFailed || input.GeminiRateLimited;
            var limits = new List<DeckLimit>(3);
            foreach (var window in gemini)
                Add(Limit(MapMinutes(window.WindowMinutes), window.UsedPercent, window.ResetsAt, unreliable), limits);
            AddService(limits, "Gemini", services);
        }

        return services.Count == 0 ? DeckUsageSnapshot.Empty : new DeckUsageSnapshot(services.ToArray());
    }

    private static DeckLimit? MatchMinutes(int minutes, UsageWindowSnapshot? window, bool unreliable)
        => window is null || window.DurationMinutes != minutes
            ? null
            : Limit(MapMinutes(minutes), window.UsedPercent, window.ResetsAt, unreliable);

    private static DeckLimit? Limit(string? period, int usedPercent, long resetsAt, bool unreliable)
    {
        if (period is null) return null;
        if (unreliable) return new DeckLimit(period, null, null);
        var remaining = 100 - Math.Clamp(usedPercent, 0, 100);
        return new DeckLimit(period, remaining, resetsAt > 0 ? resetsAt : null);
    }

    private static void Add(DeckLimit? limit, List<DeckLimit> limits)
    {
        if (limit is null || limits.Count >= 3) return;
        if (limits.Any(existing => existing.Period == limit.Period)) return;
        limits.Add(limit);
    }

    private static void AddService(List<DeckLimit> limits, string name, List<DeckServiceUsage> services)
    {
        if (limits.Count > 0) services.Add(new DeckServiceUsage(name, limits.ToArray()));
    }

    private static string? MapMinutes(int minutes) => minutes switch
    {
        300 => "5H",
        10080 => "W",
        _ => null,
    };
}
