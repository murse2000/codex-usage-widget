namespace CodexUsageWidget;

/// <summary>
/// 현재 리셋 주기의 기록으로 계산한 소진 예상 시각과 주간 페이스 차이.
/// ExhaustAt은 리셋 전에 소진되는 경우에만 채운다.
/// </summary>
internal sealed record UsageForecast(
    string Service,
    string Key,
    string Label,
    int Remaining,
    long ResetsAt,
    DateTimeOffset ResetAt,
    DateTimeOffset? ExhaustAt,
    double BurnPerHour,
    double PaceDeltaPercent,
    bool HasPace);

internal sealed record UsageForecastSummary(string Text, bool Urgent);

internal static class UsageForecastCalculator
{
    /// <summary>오래된 소모 구간보다 최근 흐름을 반영하기 위해 최대 6시간만 사용한다.</summary>
    private static readonly TimeSpan AnalysisWindow = TimeSpan.FromHours(6);
    private static readonly TimeSpan MinimumSpan = TimeSpan.FromMinutes(10);
    private const double MinimumBurnPerHour = 0.1;
    private const double PaceWarningPercent = 10;

    internal static IReadOnlyList<UsageForecast> Build(IReadOnlyList<UsageHistoryPoint> points, DateTimeOffset now)
    {
        if (points.Count == 0) return Array.Empty<UsageForecast>();
        var nowUnix = now.ToUnixTimeSeconds();
        var analysisCutoff = (now - AnalysisWindow).ToUnixTimeSeconds();
        var forecasts = new List<UsageForecast>();

        var cycles = points
            .Where(point => point.TimestampUtc <= nowUnix && point.ResetsAt > nowUnix)
            .GroupBy(point => new { point.Service, point.Key, point.ResetsAt })
            .Where(group => group.Any())
            // 서비스·구간마다 아직 끝나지 않은 가장 최근 리셋 주기 하나만 쓴다.
            .GroupBy(group => new { group.Key.Service, group.Key.Key })
            .Select(group => group.OrderByDescending(cycle => cycle.Key.ResetsAt).First());

        foreach (var cycle in cycles)
        {
            var ordered = cycle.OrderBy(point => point.TimestampUtc).ToArray();
            var latest = ordered[^1];
            var resetAt = DateTimeOffset.FromUnixTimeSeconds(cycle.Key.ResetsAt);
            var remaining = Math.Clamp(latest.Remaining, 0, 100);
            var windowMinutes = WindowMinutes(cycle.Key.Service, cycle.Key.Key);

            var burn = BurnPerHour(ordered.Where(point => point.TimestampUtc >= analysisCutoff).ToArray());
            DateTimeOffset? exhaustAt = null;
            if (burn >= MinimumBurnPerHour && remaining > 0)
            {
                var predicted = DateTimeOffset.FromUnixTimeSeconds(latest.TimestampUtc).AddHours(remaining / burn);
                if (predicted > now && predicted < resetAt) exhaustAt = predicted;
            }

            var paceDelta = 0d;
            var hasPace = false;
            // 페이스는 하루 이상 긴 구간에서만 의미가 있다. 5시간 한도는 소진 예측만 쓴다.
            if (windowMinutes >= 10080)
            {
                var cycleStart = resetAt.AddMinutes(-windowMinutes);
                var elapsed = now - cycleStart;
                if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(windowMinutes))
                {
                    var elapsedPercent = elapsed.TotalMinutes / windowMinutes * 100;
                    if (elapsedPercent is >= 2 and <= 98)
                    {
                        paceDelta = (100 - remaining) - elapsedPercent;
                        hasPace = true;
                    }
                }
            }

            if (exhaustAt is null && !hasPace) continue;
            forecasts.Add(new UsageForecast(cycle.Key.Service, cycle.Key.Key, latest.Label, remaining,
                cycle.Key.ResetsAt, resetAt, exhaustAt, burn, paceDelta, hasPace));
        }

        return forecasts;
    }

    internal static UsageForecastSummary? Summarize(IReadOnlyList<UsageForecast> forecasts, DateTimeOffset now)
    {
        var parts = new List<string>(2);
        var urgent = false;

        var exhaustion = forecasts
            .Where(forecast => forecast.ExhaustAt is { } at && at < forecast.ResetAt)
            .OrderBy(forecast => forecast.ExhaustAt)
            .FirstOrDefault();
        if (exhaustion?.ExhaustAt is { } exhaustAt)
        {
            var left = exhaustAt - now;
            urgent = left <= TimeSpan.FromHours(1);
            parts.Add($"예상 소진 {DisplayName(exhaustion)} {FormatWhen(exhaustAt, now)}");
        }

        var pace = forecasts
            .Where(forecast => forecast.HasPace && forecast.PaceDeltaPercent >= PaceWarningPercent)
            .OrderByDescending(forecast => forecast.PaceDeltaPercent)
            .FirstOrDefault();
        if (pace is not null)
        {
            var delta = (int)Math.Round(pace.PaceDeltaPercent);
            parts.Add($"{WindowShort(pace.Service, pace.Key)} 페이스 +{delta}%p");
            if (delta >= 20) urgent = true;
        }

        return parts.Count == 0 ? null : new UsageForecastSummary(string.Join(" · ", parts), urgent);
    }

    internal static bool IsPaceWarning(UsageForecast forecast)
        => forecast.HasPace && forecast.PaceDeltaPercent >= PaceWarningPercent;

    internal static string DisplayName(UsageForecast forecast) => forecast.Service switch
    {
        "Codex" => forecast.Key switch
        {
            "300" => "Codex 5시간",
            "10080" => "Codex 주간",
            _ => $"Codex {forecast.Label}"
        },
        "Go" => forecast.Key switch
        {
            "rolling" => "Go 5시간",
            "weekly" => "Go 주간",
            "monthly" => "Go 월간",
            _ => $"Go {forecast.Label}"
        },
        "Gemini" => forecast.Key switch
        {
            "rolling" => "Gemini 5시간",
            "weekly" => "Gemini 주간",
            _ => $"Gemini {forecast.Label}"
        },
        _ => $"{forecast.Service} {forecast.Label}"
    };

    private static string WindowShort(string service, string key) => key switch
    {
        "300" or "rolling" => $"{ServiceShort(service)} 5시간",
        "10080" or "weekly" => $"{ServiceShort(service)} 주간",
        "monthly" => $"{ServiceShort(service)} 월간",
        _ => "사용량"
    };

    private static string ServiceShort(string service) => service switch
    {
        "Codex" => "Codex",
        "Claude" => "Claude",
        "Go" => "Go",
        "Gemini" => "Gemini",
        _ => service
    };

    private static string FormatWhen(DateTimeOffset value, DateTimeOffset now)
        => value.ToLocalTime().Date == now.ToLocalTime().Date
            ? value.ToLocalTime().ToString("HH:mm")
            : value.ToLocalTime().ToString("M/d HH:mm");

    private static int WindowMinutes(string service, string key) => service == "Codex"
        ? int.TryParse(key, out var minutes) ? minutes : 0
        : key switch
        {
            "rolling" => 300,
            "weekly" => 10080,
            // 월간 리셋 주기는 API가 길이를 주지 않으므로 페이스 계산에서 제외한다.
            _ => 0
        };

    /// <summary>최소제곱 직선의 기울기로 시간당 잔여량 감소폭을 구한다.</summary>
    private static double BurnPerHour(IReadOnlyList<UsageHistoryPoint> points)
    {
        if (points.Count < 2) return 0;
        var origin = points[0].TimestampUtc;
        var span = points[^1].TimestampUtc - origin;
        if (span < MinimumSpan.TotalSeconds) return 0;

        double count = points.Count;
        double sumX = 0, sumY = 0, sumXY = 0, sumXX = 0;
        foreach (var point in points)
        {
            var x = (point.TimestampUtc - origin) / 3600d;
            var y = point.Remaining;
            sumX += x;
            sumY += y;
            sumXY += x * y;
            sumXX += x * x;
        }
        var denominator = count * sumXX - sumX * sumX;
        if (denominator <= 0) return 0;
        var slope = (count * sumXY - sumX * sumY) / denominator;
        return Math.Max(0, -slope);
    }
}
