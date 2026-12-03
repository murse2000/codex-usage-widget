using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CodexUsageWidget;

/// <summary>Claude 구독의 한 구간. UsedPercent는 API가 알려준 사용률이다.</summary>
internal sealed record ClaudeUsageWindow(string Key, string Label, int UsedPercent, int WindowMinutes, long ResetsAt);

internal sealed class ClaudeNotConfiguredException : Exception
{
    internal ClaudeNotConfiguredException(string message = "Claude Code 로그인 정보가 없습니다.") : base(message) { }
}

internal sealed class ClaudeAuthException : Exception
{
    internal ClaudeAuthException(string message = "Claude Code 로그인이 만료되었습니다.") : base(message) { }
}

internal sealed class ClaudeRateLimitException : Exception
{
    internal ClaudeRateLimitException() : base("Claude 사용량 요청이 제한되었습니다.") { }
}

internal sealed record ClaudeCredential(string Token, DateTimeOffset? ExpiresAt);

/// <summary>
/// Claude Code가 저장한 OAuth 자격 증명을 읽는다. 토큰은 화면·로그·설정에 남기지 않고
/// 사용량 조회 요청에만 쓴다.
/// </summary>
internal static class ClaudeCredentialStore
{
    internal static ClaudeCredential Read()
    {
        var readFailure = false;
        foreach (var path in CandidatePaths())
        {
            if (!File.Exists(path)) continue;
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                readFailure = true;
                continue;
            }
            var credential = ParseCredential(json);
            if (credential is null) continue;
            return Validate(credential);
        }

        // Claude Code가 Windows 자격 증명 관리자에 토큰을 보관하는 버전도 함께 확인한다.
        if (ReadWindowsCredential() is { } stored) return Validate(stored);

        throw new ClaudeNotConfiguredException(readFailure
            ? "Claude Code 로그인 정보를 읽을 수 없습니다."
            : "Claude Code 로그인 정보가 없습니다.");
    }

    private static ClaudeCredential Validate(ClaudeCredential credential)
    {
        if (credential.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow.AddMinutes(1))
            throw new ClaudeAuthException("Claude Code 로그인이 만료되었습니다. claude에서 다시 로그인하세요.");
        return credential;
    }

    internal static bool Exists()
        => CandidatePaths().Any(File.Exists) || ReadWindowsCredential() is not null;

    /// <summary>자격 증명 관리자의 blob을 문자열로 푼다. UTF-8 JSON과 UTF-16(BOM)을 허용한다.</summary>
    internal static string DecodeBlob(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).TrimEnd('\0');
        var text = Encoding.UTF8.GetString(bytes);
        var nul = text.IndexOf('\0');
        return (nul >= 0 ? text[..nul] : text);
    }

    private static ClaudeCredential? ReadWindowsCredential()
    {
        foreach (var target in new[] { "Claude Code-credentials", "Claude Code" })
        {
            if (!CredRead(target, GenericCredential, 0, out var handle) || handle == IntPtr.Zero) continue;
            try
            {
                var credential = Marshal.PtrToStructure<NativeCredential>(handle);
                if (credential.CredentialBlobSize <= 0 || credential.CredentialBlob == IntPtr.Zero) continue;
                var bytes = new byte[credential.CredentialBlobSize];
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                if (ParseCredential(DecodeBlob(bytes)) is { } parsed) return parsed;
            }
            finally
            {
                CredFree(handle);
            }
        }
        return null;
    }

    private const int GenericCredential = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredential
    {
        internal int Flags;
        internal int Type;
        internal IntPtr TargetName;
        internal IntPtr Comment;
        internal long LastWritten;
        internal int CredentialBlobSize;
        internal IntPtr CredentialBlob;
        internal int Persist;
        internal int AttributeCount;
        internal IntPtr Attributes;
        internal IntPtr TargetAlias;
        internal IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr credential);

    internal static string ResolvePath(string? configDirectory, string home)
        => string.IsNullOrWhiteSpace(configDirectory)
            ? Path.Combine(home, ".claude", ".credentials.json")
            : Path.Combine(configDirectory, ".credentials.json");

    internal static ClaudeCredential? ParseCredential(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("claudeAiOauth", out var oauth)
                || oauth.ValueKind != JsonValueKind.Object
                || !oauth.TryGetProperty("accessToken", out var tokenElement)
                || tokenElement.ValueKind != JsonValueKind.String)
                return null;
            var token = tokenElement.GetString();
            if (string.IsNullOrWhiteSpace(token)) return null;
            return new ClaudeCredential(token, ReadExpiry(oauth));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> CandidatePaths()
    {
        var configDirectory = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return ResolvePath(configDirectory, home);
        if (!string.IsNullOrWhiteSpace(configDirectory))
        {
            // 설정 폴더를 따로 쓰는 사용자도 홈의 기본 로그인을 함께 확인한다.
            yield return ResolvePath(null, home);
        }
    }

    private static DateTimeOffset? ReadExpiry(JsonElement oauth)
    {
        if (!oauth.TryGetProperty("expiresAt", out var element)) return null;
        double value;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (!element.TryGetDouble(out value)) return null;
        }
        else if (element.ValueKind == JsonValueKind.String)
        {
            if (!double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
        }
        else return null;
        if (!double.IsFinite(value) || value <= 0) return null;
        return value > 1_000_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)value)
            : DateTimeOffset.FromUnixTimeSeconds((long)value);
    }
}

/// <summary>
/// Claude 구독 사용량을 OAuth 사용량 엔드포인트에서 읽는다. API가 알려주는 값은
/// 사용률이므로 화면에서는 100 - 사용률을 잔여량으로 쓴다.
/// </summary>
internal static class ClaudeUsage
{
    internal const string Endpoint = "https://api.anthropic.com/api/oauth/usage";
    internal const int MaximumResponseSize = 262144;

    private const string BetaHeader = "oauth-2025-04-20";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private static readonly BucketDefinition[] Definitions =
    {
        new("five_hour", "rolling", "5시간 한도", 300, "session", null),
        new("seven_day", "weekly", "주간 한도", 10080, "weekly_all", null),
        new("seven_day_opus", "opus", "Opus 주간", 10080, "weekly_scoped", "Opus"),
        new("seven_day_sonnet", "sonnet", "Sonnet 주간", 10080, "weekly_scoped", "Sonnet"),
        new("seven_day_fable", "fable", "Fable 주간", 10080, "weekly_scoped", "Fable"),
        new("seven_day_oauth_apps", "oauth", "OAuth 앱 주간", 10080, null, null)
    };

    internal static Task<IReadOnlyList<ClaudeUsageWindow>> ReadAsync(HttpClient client, string accessToken)
        => ReadAsync(client, accessToken, DefaultTimeout, CancellationToken.None);

    internal static async Task<IReadOnlyList<ClaudeUsageWindow>> ReadAsync(HttpClient client, string accessToken,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) throw new ClaudeNotConfiguredException();

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("anthropic-beta", BetaHeader);
        request.Headers.UserAgent.ParseAdd($"CodexUsageWidget/{AppUpdate.CurrentVersion.ToString(3)}");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ClaudeAuthException("Claude Code 로그인이 만료되었습니다. claude에서 다시 로그인하세요.");
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ClaudeRateLimitException();
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumResponseSize)
            throw new InvalidDataException("Claude 응답이 허용 크기를 초과했습니다.");

        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), deadline.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumResponseSize)
                throw new InvalidDataException("Claude 응답이 허용 크기를 초과했습니다.");
            buffer.Write(chunk, 0, read);
        }
        return Parse(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    internal static IReadOnlyList<ClaudeUsageWindow> Parse(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { throw new InvalidDataException("Claude 응답을 확인할 수 없습니다."); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Claude 응답을 확인할 수 없습니다.");
            var limits = root.TryGetProperty("limits", out var value) && value.ValueKind == JsonValueKind.Array
                ? value
                : default;

            var windows = new List<ClaudeUsageWindow>(Definitions.Length);
            foreach (var definition in Definitions)
            {
                if (!TryReadBucket(root, limits, definition, out var used, out var resetsAt)) continue;
                windows.Add(new ClaudeUsageWindow(definition.Key, definition.Label,
                    (int)Math.Round(Math.Clamp(used, 0, 100), MidpointRounding.AwayFromZero),
                    definition.WindowMinutes, resetsAt));
            }
            if (windows.Count == 0) throw new InvalidDataException("Claude 사용량을 확인할 수 없습니다.");
            return windows;
        }
    }

    private static bool TryReadBucket(JsonElement root, JsonElement limits, BucketDefinition definition,
        out double used, out long resetsAt)
    {
        used = 0;
        resetsAt = 0;
        if (root.TryGetProperty(definition.Property, out var bucket) && bucket.ValueKind == JsonValueKind.Object
            && TryReadNumber(bucket, "utilization", out used))
        {
            resetsAt = bucket.TryGetProperty("resets_at", out var reset) ? ReadTimestamp(reset) : 0;
            return true;
        }
        if (limits.ValueKind != JsonValueKind.Array || definition.LimitKind is null) return false;

        foreach (var entry in limits.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String
                || kind.GetString() != definition.LimitKind) continue;
            if (!MatchesScope(entry, definition.ModelName)) continue;
            if (!TryReadNumber(entry, "percent", out used)) continue;
            resetsAt = entry.TryGetProperty("resets_at", out var reset) ? ReadTimestamp(reset) : 0;
            return true;
        }
        return false;
    }

    private static bool MatchesScope(JsonElement entry, string? modelName)
    {
        var scoped = entry.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object;
        if (modelName is null) return !scoped;
        if (!scoped
            || !scope.TryGetProperty("model", out var model)
            || model.ValueKind != JsonValueKind.Object
            || !model.TryGetProperty("display_name", out var name)
            || name.ValueKind != JsonValueKind.String)
            return false;
        return string.Equals(name.GetString(), modelName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadNumber(JsonElement element, string property, out double value)
    {
        value = 0;
        if (!element.TryGetProperty(property, out var raw)) return false;
        if (raw.ValueKind == JsonValueKind.Number)
        {
            if (!raw.TryGetDouble(out value) || !double.IsFinite(value)) return false;
            return true;
        }
        if (raw.ValueKind == JsonValueKind.String
            && double.TryParse(raw.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value))
            return true;
        value = 0;
        return false;
    }

    private static long ReadTimestamp(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.ToUnixTimeSeconds();
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var value) && double.IsFinite(value) && value > 0)
            return (long)(value > 100_000_000_000 ? value / 1000 : value);
        return 0;
    }

    private sealed record BucketDefinition(string Property, string Key, string Label, int WindowMinutes,
        string? LimitKind, string? ModelName);
}
