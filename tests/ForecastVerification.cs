using CodexUsageWidget;

internal static class ForecastVerification
{
    private static int checks;
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    public static void Run()
    {
        LinearBurnBeforeReset();
        NoExhaustWhenResetComesFirst();
        FlatUsageHasNoForecast();
        ShortSpanIsIgnored();
        OldCycleIsIgnored();
        WeeklyPaceWarning();
        PaceBelowThreshold();
        MonthlyPaceIsSkipped();
        EarliestExhaustionWins();
        TrayIconLevels();
        TrayIconRendering();
        SaveTrayIconSamples();
        Console.WriteLine($"예측·트레이 검증 {checks}개 통과");
    }

    private static void LinearBurnBeforeReset()
    {
        var reset = Now.AddHours(4).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-2), 80, reset),
            Point(Now.AddHours(-1), 65, reset),
            Point(Now, 50, reset)
        };
        var forecast = UsageForecastCalculator.Build(points, Now).Single();
        Check(forecast.ExhaustAt is not null, "리셋 전 소진 예상 계산");
        Check(Math.Abs((forecast.ExhaustAt!.Value - Now.AddHours(50d / 15d)).TotalMinutes) < 1,
            "선형 소모 속도로 소진 시각 계산");
        Check(Math.Abs(forecast.BurnPerHour - 15) < 0.01, "시간당 소모량 계산");
        var summary = UsageForecastCalculator.Summarize(new[] { forecast }, Now);
        Check(summary?.Text.Contains("예상 소진 Codex 5시간", StringComparison.Ordinal) == true,
            "예측 요약에 서비스·구간 표시");
        Check(summary?.Urgent == false, "여유 있는 소진 예상은 긴급 아님");
    }

    private static void NoExhaustWhenResetComesFirst()
    {
        var reset = Now.AddHours(2).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-2), 80, reset),
            Point(Now.AddHours(-1), 65, reset),
            Point(Now, 50, reset)
        };
        var forecast = UsageForecastCalculator.Build(points, Now);
        Check(forecast.Count == 0, "리셋이 먼저 오면 소진 예상 없음");
        Check(UsageForecastCalculator.Summarize(forecast, Now) is null,
            "표시할 예측이 없으면 요약 없음");
    }

    private static void FlatUsageHasNoForecast()
    {
        var reset = Now.AddHours(4).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-2), 50, reset),
            Point(Now.AddHours(-1), 50, reset),
            Point(Now, 50, reset)
        };
        Check(UsageForecastCalculator.Build(points, Now).Count == 0, "소모가 없으면 예측하지 않음");
    }

    private static void ShortSpanIsIgnored()
    {
        var reset = Now.AddHours(4).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddMinutes(-5), 60, reset),
            Point(Now, 50, reset)
        };
        Check(UsageForecastCalculator.Build(points, Now).Count == 0, "10분 미만 기록으로 예측하지 않음");
    }

    private static void OldCycleIsIgnored()
    {
        var oldReset = Now.AddMinutes(-10).ToUnixTimeSeconds();
        var reset = Now.AddHours(4).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-3), 80, oldReset),
            Point(Now.AddHours(-2), 20, oldReset),
            Point(Now.AddMinutes(-20), 95, reset),
            Point(Now, 60, reset)
        };
        var forecast = UsageForecastCalculator.Build(points, Now).Single();
        Check(forecast.Remaining == 60, "이전 리셋 주기 기록을 현재 예측에서 제외");
        Check(forecast.ExhaustAt is not null, "현재 주기 기록으로 소진 예측");
        Check(forecast.BurnPerHour > 50, "이전 주기의 급감을 소모 속도로 쓰지 않음");
    }

    private static void WeeklyPaceWarning()
    {
        var reset = Now.AddDays(5).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-1), 50, reset, key: "10080", label: "주간"),
            Point(Now, 50, reset, key: "10080", label: "주간")
        };
        var forecast = UsageForecastCalculator.Build(points, Now).Single();
        Check(forecast.HasPace, "주간 구간의 페이스 계산");
        Check(Math.Abs(forecast.PaceDeltaPercent - (50 - 200d / 7d)) < 0.01, "경과 시간 대비 사용률 차이 계산");
        var summary = UsageForecastCalculator.Summarize(new[] { forecast }, Now);
        Check(summary?.Text.Contains("Codex 주간 페이스 +21%p", StringComparison.Ordinal) == true, "주간 페이스 경고 문구");
        Check(summary?.Urgent == true, "20%p 이상 페이스 차이는 긴급 표시");
    }

    private static void PaceBelowThreshold()
    {
        var reset = Now.AddDays(5).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-1), 75, reset, key: "10080", label: "주간"),
            Point(Now, 75, reset, key: "10080", label: "주간")
        };
        var forecast = UsageForecastCalculator.Build(points, Now).Single();
        Check(forecast.HasPace && forecast.PaceDeltaPercent < 10, "페이스는 계산하되 경고 기준 미만");
        Check(UsageForecastCalculator.Summarize(new[] { forecast }, Now) is null,
            "10%p 미만 페이스는 경고하지 않음");
        Check(!UsageForecastCalculator.IsPaceWarning(forecast), "페이스 경고 판정 기준");
    }

    private static void MonthlyPaceIsSkipped()
    {
        var reset = Now.AddDays(10).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-1), 50, reset, service: "Go", key: "monthly", label: "월간 한도"),
            Point(Now, 50, reset, service: "Go", key: "monthly", label: "월간 한도")
        };
        Check(UsageForecastCalculator.Build(points, Now).Count == 0,
            "길이를 알 수 없는 월간 구간은 페이스 계산 제외");
    }

    private static void EarliestExhaustionWins()
    {
        var codexReset = Now.AddHours(4).ToUnixTimeSeconds();
        var goReset = Now.AddHours(4).ToUnixTimeSeconds();
        var points = new[]
        {
            Point(Now.AddHours(-1), 80, codexReset),
            Point(Now, 30, codexReset),
            Point(Now.AddHours(-1), 90, goReset, service: "Go", key: "rolling", label: "5시간 한도"),
            Point(Now, 60, goReset, service: "Go", key: "rolling", label: "5시간 한도")
        };
        var forecasts = UsageForecastCalculator.Build(points, Now);
        var summary = UsageForecastCalculator.Summarize(forecasts, Now);
        Check(forecasts.Count == 2, "서비스별 예측 생성");
        Check(summary?.Text.Contains("Codex 5시간", StringComparison.Ordinal) == true
            && !summary.Text.Contains("Go 5시간", StringComparison.Ordinal),
            "가장 먼저 소진되는 구간 하나만 요약");
        Check(summary?.Urgent == true, "1시간 이내 소진 예상은 긴급 표시");
    }

    private static void TrayIconLevels()
    {
        Check(TrayUsageIcon.ColorFor(50, false) == Color.FromArgb(18, 137, 105), "트레이 아이콘 정상 색상");
        Check(TrayUsageIcon.ColorFor(20, false) == Color.FromArgb(173, 109, 20), "트레이 아이콘 경고 색상");
        Check(TrayUsageIcon.ColorFor(5, false) == Color.FromArgb(199, 58, 69), "트레이 아이콘 위험 색상");
        Check(TrayUsageIcon.ColorFor(50, true) == Color.FromArgb(112, 121, 134), "트레이 아이콘 지연 색상");
    }

    private static void TrayIconRendering()
    {
        using var bitmap = TrayUsageIcon.Render(50, false, 16);
        Check(bitmap.Width == 16 && bitmap.Height == 16, "트레이 아이콘 크기");
        var colors = new HashSet<int>();
        var hasText = false;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                colors.Add(pixel.ToArgb());
                if (pixel.A > 200 && pixel.R > 235 && pixel.G > 235 && pixel.B > 235) hasText = true;
            }
        }
        Check(colors.Count > 2 && hasText, "트레이 아이콘 배경과 숫자 렌더링");
        Check(colors.Contains(TrayUsageIcon.ColorFor(50, false).ToArgb()), "트레이 아이콘에 상태 색상 반영");

        using var full = TrayUsageIcon.Render(100, false, 16);
        Check(full.Width == 16, "100% 트레이 아이콘 렌더링");
        Check(TrayUsageIcon.Create(null, false) is null, "사용량이 없으면 트레이 아이콘을 만들지 않음");
        using var icon = TrayUsageIcon.Create(50, false);
        Check(icon is not null && icon.Width > 0, "트레이 Icon 생성");
    }

    private static void SaveTrayIconSamples()
    {
        Directory.CreateDirectory("obj/layout-verification");
        var samples = new[] { (100, false), (96, false), (20, false), (5, false), (50, true) };
        using var canvas = new Bitmap(16 * 8 * samples.Length, 16 * 8);
        using var graphics = Graphics.FromImage(canvas);
        graphics.Clear(Color.FromArgb(240, 244, 250));
        for (var index = 0; index < samples.Length; index++)
        {
            var (remaining, stale) = samples[index];
            using var icon = TrayUsageIcon.Render(remaining, stale, 16);
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            graphics.DrawImage(icon, new Rectangle(index * 16 * 8, 0, 16 * 8, 16 * 8));
        }
        canvas.Save("obj/layout-verification/tray-icons.png");
    }

    private static UsageHistoryPoint Point(DateTimeOffset time, int remaining, long resetsAt,
        string service = "Codex", string key = "300", string label = "5시간")
        => new(time.ToUnixTimeSeconds(), service, key, label, remaining, resetsAt);

    private static void Check(bool condition, string name)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(name);
    }
}
