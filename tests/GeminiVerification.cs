using System.Reflection;
using CodexUsageWidget;

internal static class GeminiVerification
{
    private static int checks;

    private const string UsageJson = """
        {
          "conversation_id": "",
          "status": "SUCCESS",
          "response": "Gemini Models\tWeekly Limit Remaining\t74%\t2026-12-03T07:26:58Z\n",
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {
                      "id": "gemini-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": 0.7399129867553711,
                      "reset_time": "2026-12-03T07:26:58Z"
                    },
                    {
                      "id": "gemini-5h",
                      "name": "Five Hour Limit Remaining",
                      "window": "5h",
                      "remaining_fraction": 0.9639720320701599,
                      "reset_time": "2026-11-29T17:37:26Z"
                    }
                  ]
                },
                {
                  "name": "Claude and GPT models",
                  "buckets": [
                    {
                      "id": "3p-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": 1,
                      "reset_time": "2026-12-06T13:12:54Z"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

    public static void Run(bool live = false)
    {
        ParseOfficialJson();
        ParseTextFallback();
        ParseErrors();
        TimestampParsing();
        Branding();
        if (live) Live();
        Console.WriteLine($"Gemini 검증 {checks}개 통과");
    }

    private static void Live()
    {
        Check(GeminiUsage.IsInstalled(), "Antigravity CLI 설치 감지");
        var windows = GeminiUsage.Read(TimeSpan.FromSeconds(45));
        Check(windows.Count is > 0 and <= 2, "실제 Antigravity CLI에서 Gemini 한도 조회");
        Check(windows.All(window => window.WindowMinutes is 300 or 10080 && window.UsedPercent is >= 0 and <= 100),
            "실제 Gemini 한도 범위");
        Console.WriteLine("실제 Gemini 한도: " + string.Join(", ", windows.Select(window =>
            $"{window.Label} {100 - window.UsedPercent}% 남음")));
        checks++;
    }

    private static void ParseOfficialJson()
    {
        var windows = GeminiUsage.ParseOutput(UsageJson);
        Check(windows.Count == 2, "Gemini Models 그룹에서 한도 2개 추출");
        Check(windows[0].Key == "rolling" && windows[0].Label == "5시간 한도" && windows[0].WindowMinutes == 300,
            "Gemini 5시간 한도 순서와 이름");
        Check(windows[0].UsedPercent == 4, "Gemini 5시간 사용률 반올림");
        Check(windows[1].Key == "weekly" && windows[1].Label == "주간 한도" && windows[1].WindowMinutes == 10080,
            "Gemini 주간 한도 이름");
        Check(windows[1].UsedPercent == 26, "Gemini 주간 사용률 반올림");
        Check(windows[0].ResetsAt == DateTimeOffset.Parse("2026-11-29T17:37:26Z").ToUnixTimeSeconds(),
            "Gemini 5시간 리셋 시각 변환");
        Check(windows[1].ResetsAt == DateTimeOffset.Parse("2026-12-03T07:26:58Z").ToUnixTimeSeconds(),
            "Gemini 주간 리셋 시각 변환");

        const string reversed = """
            {"status":"SUCCESS","command":{"data":{"groups":[
              {"name":"Claude and GPT models","buckets":[{"window":"5h","remaining_fraction":0.1,"reset_time":"2026-11-29T17:37:26Z"}]},
              {"name":"Gemini Models","buckets":[{"window":"5h","name":"Five Hour Limit Remaining","remaining_fraction":0.5,"reset_time":"2026-11-29T17:37:26Z"}]}
            ]}}}
            """;
        var picked = GeminiUsage.ParseOutput(reversed).Single();
        Check(picked.UsedPercent == 50, "다른 모델 그룹보다 Gemini Models 그룹 선택");
        Check(GeminiUsage.ParseOutput("Warning: telemetry notice\n" + UsageJson).Count == 2,
            "CLI 앞선 잡음이 있어도 JSON 파싱");
    }

    private static void ParseTextFallback()
    {
        const string output = "Gemini Models\tFive Hour Limit Remaining\t84%\t2026-11-30T10:00:00Z\r\n" +
            "Gemini Models\tWeekly Limit Remaining\t66%\t2026-12-05T00:00:00Z\n" +
            "Claude/GPT Models\tFive Hour Limit Remaining\t100%\t\n";
        var windows = GeminiUsage.ParseOutput(output);
        Check(windows.Count == 2 && windows[0].UsedPercent == 16 && windows[1].UsedPercent == 34,
            "탭 구분 텍스트에서 Gemini 한도 추출");
        Check(windows[0].ResetsAt == DateTimeOffset.Parse("2026-11-30T10:00:00Z").ToUnixTimeSeconds(),
            "텍스트 출력 리셋 시각 변환");

        const string responseOnly = """{"status":"SUCCESS","response":"Gemini Models\tWeekly Limit Remaining\t74%\t2026-12-03T07:26:58Z\n"}""";
        var fromResponse = GeminiUsage.ParseOutput(responseOnly).Single();
        Check(fromResponse.Key == "weekly" && fromResponse.UsedPercent == 26, "response 문자열만 있는 응답도 파싱");
    }

    private static void ParseErrors()
    {
        Check(Throws<GeminiAuthException>("""{"status":"ERROR","error":"Not authenticated"}"""),
            "미로그인 Gemini 응답을 인증 오류로 구분");
        Check(Throws<GeminiRateLimitException>("""{"status":"ERROR","error":"Too many requests"}"""),
            "Gemini 요청 제한 응답 구분");
        Check(Throws<InvalidDataException>("""{"status":"ERROR","error":"unexpected failure"}"""),
            "알 수 없는 Gemini 오류 거부");
        Check(Throws<InvalidDataException>("""{"status":"SUCCESS","command":{"data":{"groups":[]}}}"""),
            "빈 Gemini 그룹 거부");
        Check(Throws<InvalidDataException>("""{"status":"SUCCESS","command":{"data":{"groups":[{"name":"Other","buckets":[{"window":"5h","remaining_fraction":0.5}]}]}}}"""),
            "Gemini 그룹이 없는 응답 거부");
        Check(Throws<InvalidDataException>("""{"status":"SUCCESS","command":{"data":{"groups":[{"name":"Gemini Models","buckets":[]}]}}}"""),
            "Gemini 한도가 없는 응답 거부");
        Check(Throws<InvalidDataException>("   "), "빈 Gemini 출력 거부");
    }

    private static void TimestampParsing()
    {
        Check(GeminiUsage.ParseTimestamp("2026-11-30T10:00:00Z")
            == DateTimeOffset.Parse("2026-11-30T10:00:00Z").ToUnixTimeSeconds(), "ISO 8601 UTC 리셋 시각");
        Check(GeminiUsage.ParseTimestamp("1764860400") == 1764860400, "초 단위 숫자 리셋 시각");
        Check(GeminiUsage.ParseTimestamp("1764860400000") == 1764860400, "밀리초 숫자 리셋 시각");
        Check(GeminiUsage.ParseTimestamp("") == 0 && GeminiUsage.ParseTimestamp("not a date") == 0,
            "없거나 잘못된 리셋 시각은 0");
    }

    private static void Branding()
    {
        using (var logo = new Bitmap(18, 18))
        {
            using (var graphics = Graphics.FromImage(logo))
            {
                graphics.Clear(Color.White);
                ServiceLogos.Draw(graphics, "Gemini", new RectangleF(2, 2, 14, 14), Color.Black);
            }
            var dark = 0;
            for (var y = 0; y < logo.Height; y++)
                for (var x = 0; x < logo.Width; x++)
                    if (logo.GetPixel(x, y).GetBrightness() < 0.5f) dark++;
            Check(dark > 20, "Gemini 로고 렌더링");
            Check(logo.GetPixel(9, 9).GetBrightness() < 0.5f, "Gemini 로고 가운데 채움");
        }
        var tag = typeof(TaskbarBadge).GetMethod("Tag", BindingFlags.NonPublic | BindingFlags.Static)!;
        Check((string)tag.Invoke(null, new object[] { "Gemini" })! == "Ge", "아주 좁은 배지의 Gemini 태그");
        Check((string)tag.Invoke(null, new object[] { "Go" })! == "G", "아주 좁은 배지의 Go 태그 유지");
    }

    private static bool Throws<T>(string output) where T : Exception
    {
        try
        {
            GeminiUsage.ParseOutput(output);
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
}
