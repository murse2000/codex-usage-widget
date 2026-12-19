using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexUsageWidget;

/// <summary>Gemini(Antigravity) 구독의 한 구간. UsedPercent는 사용률이다.</summary>
internal sealed record GeminiUsageWindow(string Key, string Label, int UsedPercent, int WindowMinutes, long ResetsAt);

internal sealed class GeminiNotConfiguredException : Exception
{
    internal GeminiNotConfiguredException(string message = "Antigravity CLI(agy)가 설치되지 않았습니다.") : base(message) { }
}

internal sealed class GeminiAuthException : Exception
{
    internal GeminiAuthException(string message = "Gemini 로그인이 필요합니다. 터미널에서 agy로 로그인하세요.") : base(message) { }
}

internal sealed class GeminiRateLimitException : Exception
{
    internal GeminiRateLimitException() : base("Gemini 사용량 요청이 제한되었습니다.") { }
}

/// <summary>
/// 공식 Antigravity CLI(agy)의 usage 명령으로 Gemini Models 그룹의 5시간·주간 한도를 읽는다.
/// 토큰을 직접 읽거나 저장하지 않고 CLI의 로그인 상태를 그대로 사용한다.
/// </summary>
internal static class GeminiUsage
{
    internal const int MaximumOutputSize = 1_048_576;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(35);

    internal static bool IsInstalled() => FindExecutable() is not null;

    /// <summary>PATH와 공식 CLI의 기본 설치 경로에서 agy.exe를 찾는다.</summary>
    internal static string? FindExecutable()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>(8)
        {
            Path.Combine(local, "agy", "bin", "agy.exe"),
            Path.Combine(home, ".local", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "Antigravity", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "agy", "agy.exe")
        };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try { candidates.Add(Path.Combine(directory.Trim('"'), "agy.exe")); }
            catch (ArgumentException) { }
        }
        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return null;
    }

    internal static IReadOnlyList<GeminiUsageWindow> Read(TimeSpan? timeout = null)
    {
        var executable = FindExecutable()
            ?? throw new GeminiNotConfiguredException();
        return ParseOutput(Run(executable, timeout ?? DefaultTimeout));
    }

    /// <summary>격리된 빈 폴더에서 자동 업데이트 없이 공식 usage 명령만 실행한다.</summary>
    private static string Run(string executable, TimeSpan timeout)
    {
        var workspace = Path.Combine(AppPaths.DataDirectory, "agy-workspace");
        Directory.CreateDirectory(workspace);
        var info = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workspace,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        info.ArgumentList.Add("usage");
        info.ArgumentList.Add("--json");
        // 공식 CLI의 자동 업데이트와 버전 확인 출력을 막는다. 문자열 "true"만 인식한다.
        info.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        info.Environment["NO_COLOR"] = "1";

        using var process = new Process { StartInfo = info };
        var gate = new object();
        var output = new StringBuilder();
        var error = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) AppendLimited(output, e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) AppendLimited(error, e.Data);
        };
        try
        {
            if (!process.Start()) throw new GeminiNotConfiguredException("Antigravity CLI(agy)를 실행할 수 없습니다.");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new GeminiNotConfiguredException("Antigravity CLI(agy)를 실행할 수 없습니다.");
        }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 1000, int.MaxValue)))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw new TimeoutException("Antigravity CLI 사용량 조회 시간이 초과되었습니다.");
        }
        process.WaitForExit();
        string stdout, stderr;
        lock (gate)
        {
            stdout = output.ToString();
            stderr = error.ToString();
        }
        if (process.ExitCode != 0)
            ThrowFailure(stderr.Trim().Length > 0 ? stderr : stdout);
        return stdout;
    }

    private static void AppendLimited(StringBuilder builder, string line)
    {
        if (builder.Length + line.Length + 1 <= MaximumOutputSize) builder.AppendLine(line);
    }

    internal static IReadOnlyList<GeminiUsageWindow> ParseOutput(string output)
    {
        var text = output.Trim().TrimStart('\uFEFF');
        if (text.Length == 0) throw new InvalidDataException("Gemini 사용량 응답이 비어 있습니다.");
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            JsonDocument? document = null;
            try { document = JsonDocument.Parse(text[start..(end + 1)]); }
            catch (JsonException) { }
            if (document is not null)
            {
                using (document) return ParseDocument(document.RootElement);
            }
        }
        return ParseText(text);
    }

    private static IReadOnlyList<GeminiUsageWindow> ParseDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Gemini 응답을 확인할 수 없습니다.");
        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
            && !string.Equals(status.GetString(), "SUCCESS", StringComparison.OrdinalIgnoreCase))
        {
            var message = ReadString(root, "error") ?? ReadString(root, "response") ?? status.GetString() ?? string.Empty;
            ThrowFailure(message);
        }

        if (root.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.Object
            && command.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            return ParseGroups(groups);
        }

        // 일부 버전은 groups 대신 response 문자열에 같은 표를 담는다.
        var response = ReadString(root, "response");
        if (!string.IsNullOrWhiteSpace(response)) return ParseText(response);
        throw new InvalidDataException("Gemini 사용량 그룹을 찾을 수 없습니다.");
    }

    private static IReadOnlyList<GeminiUsageWindow> ParseGroups(JsonElement groups)
    {
        JsonElement? gemini = null;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;
            var name = ReadString(group, "name");
            if (name is not null && name.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                gemini = group;
                break;
            }
        }
        if (gemini is not { } target
            || !target.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Gemini 사용량 그룹을 찾을 수 없습니다.");

        var rolling = default(GeminiUsageWindow?);
        var weekly = default(GeminiUsageWindow?);
        foreach (var bucket in buckets.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object) continue;
            var window = ReadString(bucket, "window")?.Trim().ToLowerInvariant() ?? string.Empty;
            var name = ReadString(bucket, "name") ?? string.Empty;
            var isFiveHour = window == "5h" || name.Contains("five hour", StringComparison.OrdinalIgnoreCase)
                || name.Contains("5-hour", StringComparison.OrdinalIgnoreCase);
            var isWeekly = window is "weekly" or "7d" || name.Contains("weekly", StringComparison.OrdinalIgnoreCase);
            if (!isFiveHour && !isWeekly) continue;
            if (!TryReadFraction(bucket, out var remaining)) continue;
            var reset = ReadReset(bucket);
            var used = (int)Math.Round(Math.Clamp((1 - remaining) * 100, 0, 100), MidpointRounding.AwayFromZero);
            if (isFiveHour)
                rolling ??= new GeminiUsageWindow("rolling", "5시간 한도", used, 300, reset);
            else
                weekly ??= new GeminiUsageWindow("weekly", "주간 한도", used, 10080, reset);
        }
        var windows = new List<GeminiUsageWindow>(2);
        if (rolling is not null) windows.Add(rolling);
        if (weekly is not null) windows.Add(weekly);
        if (windows.Count == 0) throw new InvalidDataException("Gemini 사용량을 확인할 수 없습니다.");
        return windows;
    }

    private static IReadOnlyList<GeminiUsageWindow> ParseText(string text)
    {
        var rolling = default(GeminiUsageWindow?);
        var weekly = default(GeminiUsageWindow?);
        foreach (var raw in text.Split('\n'))
        {
            var fields = raw.TrimEnd('\r').Split('\t');
            if (fields.Length != 4 || !fields[0].Contains("Gemini", StringComparison.OrdinalIgnoreCase)) continue;
            if (!fields[2].Trim().EndsWith('%')) continue;
            if (!double.TryParse(fields[2].Trim()[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var remaining)
                || !double.IsFinite(remaining)) continue;
            var reset = ParseTimestamp(fields[3]);
            var used = (int)Math.Round(Math.Clamp(100 - remaining, 0, 100), MidpointRounding.AwayFromZero);
            var kind = fields[1].Trim();
            if (kind.Contains("Weekly", StringComparison.OrdinalIgnoreCase))
                weekly ??= new GeminiUsageWindow("weekly", "주간 한도", used, 10080, reset);
            else if (kind.Contains("Five", StringComparison.OrdinalIgnoreCase))
                rolling ??= new GeminiUsageWindow("rolling", "5시간 한도", used, 300, reset);
        }
        var windows = new List<GeminiUsageWindow>(2);
        if (rolling is not null) windows.Add(rolling);
        if (weekly is not null) windows.Add(weekly);
        if (windows.Count == 0) throw new InvalidDataException("Gemini 사용량을 확인할 수 없습니다.");
        return windows;
    }

    private static bool TryReadFraction(JsonElement bucket, out double fraction)
    {
        fraction = 0;
        if (!bucket.TryGetProperty("remaining_fraction", out var value)
            && !bucket.TryGetProperty("remainingFraction", out value)) return false;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out fraction)) { }
        else if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out fraction)) { }
        else return false;
        if (!double.IsFinite(fraction)) return false;
        fraction = Math.Clamp(fraction, 0, 1);
        return true;
    }

    private static long ReadReset(JsonElement bucket)
    {
        foreach (var name in new[] { "reset_time", "resetTime" })
            if (bucket.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return ParseTimestamp(value.GetString());
        return 0;
    }

    internal static long ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number > 0)
            return number > 100_000_000_000 ? number / 1000 : number;
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.ToUnixTimeSeconds();
        return 0;
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void ThrowFailure(string? message)
    {
        var text = message?.Trim() ?? string.Empty;
        if (IsAuthenticationFailure(text)) throw new GeminiAuthException();
        if (IsRateLimitFailure(text)) throw new GeminiRateLimitException();
        var detail = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (detail.Length > 160) detail = detail[..160];
        throw new InvalidDataException(detail.Length == 0
            ? "Gemini 사용량을 확인할 수 없습니다."
            : $"Antigravity CLI 오류: {detail}");
    }

    private static bool IsAuthenticationFailure(string text)
        => ContainsAny(text, "not authenticated", "not logged in", "unauthenticated", "unauthorized",
            "authentication", "sign in", "log in", "login", "credentials", "invalid_grant",
            "token expired", "401");

    private static bool IsRateLimitFailure(string text)
        => ContainsAny(text, "rate limit", "rate-limit", "too many requests", "429",
            "resource exhausted", "quota exceeded");

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(needle => text.Contains(needle, StringComparison.OrdinalIgnoreCase));
}
