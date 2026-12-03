using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using CodexUsageWidget;

internal static class ClaudeVerification
{
    private static int checks;

    private const string Fixture = """
        {
          "five_hour": { "utilization": 42.5, "resets_at": "2026-12-04T15:00:00.000Z" },
          "seven_day": { "utilization": 17, "resets_at": "2026-12-10T00:00:00Z" },
          "seven_day_opus": null,
          "seven_day_sonnet": { "utilization": 3, "resets_at": "2026-12-10T00:00:00Z" }
        }
        """;

    public static void Run()
    {
        ParseFlatBuckets();
        ParseLimitsFallback();
        ClampAndMissingReset();
        RejectBadResponses();
        CredentialParsing();
        CredentialPathResolution();
        HttpRequest();
        Console.WriteLine($"Claude 검증 {checks}개 통과");
    }

    private static void ParseFlatBuckets()
    {
        var windows = ClaudeUsage.Parse(Fixture);
        Check(windows.Count == 3, "Claude 구간 추출");
        Check(windows[0].Key == "rolling" && windows[0].UsedPercent == 43, "5시간 사용률 반올림");
        Check(windows[0].Label == "5시간 한도" && windows[0].WindowMinutes == 300, "5시간 라벨·길이");
        Check(windows[1].Key == "weekly" && windows[1].UsedPercent == 17, "주간 사용률");
        Check(windows[2].Key == "sonnet" && windows[2].UsedPercent == 3, "모델별 주간 한도 포함");
        Check(windows[0].ResetsAt == new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(),
            "ISO 8601 리셋 시각 변환");
    }

    private static void ParseLimitsFallback()
    {
        const string json = """
            {
              "five_hour": null,
              "seven_day": null,
              "limits": [
                { "kind": "session", "percent": 12, "resets_at": "2026-12-04T15:00:00Z" },
                { "kind": "weekly_all", "percent": 34, "resets_at": "2026-12-10T00:00:00Z" },
                { "kind": "weekly_scoped", "percent": 5, "resets_at": "2026-12-10T00:00:00Z",
                  "scope": { "model": { "display_name": "Sonnet" } } }
              ]
            }
            """;
        var windows = ClaudeUsage.Parse(json);
        Check(windows.Count == 3, "limits 배열 폴백 추출");
        Check(windows.Single(window => window.Key == "rolling").UsedPercent == 12, "limits 세션 사용률");
        Check(windows.Single(window => window.Key == "weekly").UsedPercent == 34, "limits 주간 사용률");
        Check(windows.Single(window => window.Key == "sonnet").UsedPercent == 5, "limits 모델별 사용률");
    }

    private static void ClampAndMissingReset()
    {
        var high = ClaudeUsage.Parse("""{"five_hour":{"utilization":140,"resets_at":"2026-12-04T15:00:00Z"}}""").Single();
        Check(high.UsedPercent == 100, "사용률 상한 제한");
        var low = ClaudeUsage.Parse("""{"five_hour":{"utilization":-5,"resets_at":"2026-12-04T15:00:00Z"}}""").Single();
        Check(low.UsedPercent == 0, "사용률 하한 제한");
        var noReset = ClaudeUsage.Parse("""{"five_hour":{"utilization":10}}""").Single();
        Check(noReset.ResetsAt == 0, "리셋 시각이 없으면 0으로 표시");
        var epoch = ClaudeUsage.Parse("""{"five_hour":{"utilization":10,"resets_at":1764860400}}""").Single();
        Check(epoch.ResetsAt == 1764860400, "초 단위 리셋 시각 허용");
        var millis = ClaudeUsage.Parse("""{"five_hour":{"utilization":10,"resets_at":1764860400000}}""").Single();
        Check(millis.ResetsAt == 1764860400, "밀리초 리셋 시각 허용");
    }

    private static void RejectBadResponses()
    {
        Reject("", "빈 Claude 응답 거부");
        Reject("{}", "구간 없는 Claude 응답 거부");
        Reject("""{"five_hour":{"utilization":"높음"}}""", "숫자가 아닌 사용률 거부");
        Reject("""{"five_hour":{"resets_at":"2026-12-04T15:00:00Z"}}""", "사용률 없는 구간 거부");
    }

    private static void CredentialParsing()
    {
        var millis = ClaudeCredentialStore.ParseCredential(
            """{"claudeAiOauth":{"accessToken":"sk-ant-test","expiresAt":1764860400000}}""");
        Check(millis?.Token == "sk-ant-test", "Claude 자격 증명 토큰 파싱");
        Check(millis?.ExpiresAt == DateTimeOffset.FromUnixTimeMilliseconds(1764860400000), "밀리초 만료 시각 파싱");
        var seconds = ClaudeCredentialStore.ParseCredential(
            """{"claudeAiOauth":{"accessToken":"sk-ant-test","expiresAt":1764860400}}""");
        Check(seconds?.ExpiresAt == DateTimeOffset.FromUnixTimeSeconds(1764860400), "초 단위 만료 시각 파싱");
        Check(ClaudeCredentialStore.ParseCredential("""{"claudeAiOauth":{"expiresAt":1}}""") is null,
            "토큰 없는 자격 증명 거부");
        Check(ClaudeCredentialStore.ParseCredential("not json") is null, "손상된 자격 증명 거부");

        const string blobJson = "{\"claudeAiOauth\":{\"accessToken\":\"sk-ant-blob\"}}";
        Check(ClaudeCredentialStore.DecodeBlob(Encoding.UTF8.GetBytes(blobJson)) == blobJson,
            "자격 증명 관리자 UTF-8 blob 해독");
        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes(blobJson)).ToArray();
        Check(ClaudeCredentialStore.DecodeBlob(utf16) == blobJson, "자격 증명 관리자 UTF-16 blob 해독");
        Check(ClaudeCredentialStore.DecodeBlob(Encoding.UTF8.GetBytes(blobJson + "\0"))
            == blobJson, "blob 끝 NUL 제거");
        Check(ClaudeCredentialStore.ParseCredential(ClaudeCredentialStore.DecodeBlob(Encoding.UTF8.GetBytes(blobJson)))
            is { Token: "sk-ant-blob" }, "blob에서 토큰 추출");
    }

    private static void CredentialPathResolution()
    {
        Check(ClaudeCredentialStore.ResolvePath(@"C:\cfg", @"C:\Users\me")
                == Path.Combine(@"C:\cfg", ".credentials.json"), "CLAUDE_CONFIG_DIR 경로 우선");
        Check(ClaudeCredentialStore.ResolvePath(null, @"C:\Users\me")
                == Path.Combine(@"C:\Users\me", ".claude", ".credentials.json"), "사용자 홈의 기본 자격 증명 경로");
        Check(ClaudeCredentialStore.ResolvePath("  ", @"C:\Users\me")
                == Path.Combine(@"C:\Users\me", ".claude", ".credentials.json"), "빈 설정 경로는 기본값 사용");
    }

    private static void HttpRequest()
    {
        var handler = new StubHandler(HttpStatusCode.OK, Fixture);
        using var client = new HttpClient(handler);
        var windows = ClaudeUsage.ReadAsync(client, "sk-ant-test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(windows.Count == 3, "Claude HTTP 조회");
        Check(handler.Request?.RequestUri?.AbsoluteUri == "https://api.anthropic.com/api/oauth/usage",
            "Claude 공개 사용량 엔드포인트 사용");
        Check(handler.Request?.Headers.Authorization?.Scheme == "Bearer"
            && handler.Request.Headers.Authorization.Parameter == "sk-ant-test", "Claude OAuth 토큰을 Bearer로 전송");
        Check(handler.Request?.Headers.TryGetValues("anthropic-beta", out var beta) == true
            && beta.Single() == "oauth-2025-04-20", "Claude OAuth beta 헤더 전송");
        Check(handler.Request?.Headers.UserAgent.ToString().StartsWith("CodexUsageWidget/", StringComparison.Ordinal) == true,
            "Claude 요청에 위젯 User-Agent 사용");

        Check(Error(new StubHandler(HttpStatusCode.Unauthorized, "")) is ClaudeAuthException, "401 Claude 인증 실패 구분");
        Check(Error(new StubHandler(HttpStatusCode.Forbidden, "")) is ClaudeAuthException, "403 Claude 인증 실패 구분");
        Check(Error(new StubHandler(HttpStatusCode.TooManyRequests, "")) is ClaudeRateLimitException, "429 Claude 요청 제한 구분");
        Check(Error(new StubHandler(HttpStatusCode.InternalServerError, "")) is HttpRequestException, "Claude 서버 오류 구분");
        Check(Error(new StubHandler(HttpStatusCode.OK, "{}")) is InvalidDataException, "형식이 다른 Claude 응답 거부");

        using var empty = new HttpClient(new StubHandler(HttpStatusCode.OK, Fixture));
        Check(Throws<ClaudeNotConfiguredException>(() => ClaudeUsage.ReadAsync(empty, " ", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()),
            "빈 Claude 토큰은 미설정으로 구분");
    }

    private static void Reject(string json, string name)
    {
        try
        {
            ClaudeUsage.Parse(json);
            Check(false, name);
        }
        catch (InvalidDataException)
        {
            checks++;
        }
    }

    private static Exception? Error(HttpMessageHandler handler)
    {
        using var client = new HttpClient(handler);
        try
        {
            ClaudeUsage.ReadAsync(client, "sk-ant-test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    private static void Check(bool condition, string name)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(name);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode status;
        private readonly string body;

        internal StubHandler(HttpStatusCode status, string body)
        {
            this.status = status;
            this.body = body;
        }

        internal HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            var content = new StringContent(body, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }
}
