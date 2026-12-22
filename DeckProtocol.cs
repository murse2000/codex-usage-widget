using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexUsageWidget;

internal enum ClientMessageKind
{
    Hello,
    Action,
    Layout,
}

internal sealed class ClientMessage
{
    internal required ClientMessageKind Kind { get; init; }
    internal string Client { get; init; } = "";
    internal long ActionId { get; init; }
    internal string Action { get; init; } = "";
    internal string Value { get; init; } = "";
    internal int Profile { get; init; }
    internal IReadOnlyList<DeckTile> Tiles { get; init; } = Array.Empty<DeckTile>();
    internal bool IsOffer { get; init; }
}

/// <summary>
/// Flow Deck protocol v1의 JSON 검증과 직렬화. Android Link.kt/Deck.kt 규격과 일치시킨다.
/// </summary>
internal static class DeckProtocol
{
    internal const int Version = 1;
    internal const int MaxMessageBytes = 64 * 1024;
    internal const int MaxIconImageLength = 8192;
    internal const int MaxTiles = 60;
    internal const int MaxServiceCount = 12;
    internal const int MaxLimitsPerService = 3;

    internal static readonly string[] ProfileNames = { "기본", "개발", "미디어" };

    internal static readonly string[] Icons =
    {
        "chrome", "folder", "code", "term", "note", "calc", "copy", "paste", "cut", "save",
        "shot", "mic", "moon", "key", "star", "music", "back", "find", "play", "mute",
        "media", "volume",
    };

    internal static readonly string[] Kinds =
    {
        "key", "launch", "mic", "focus", "media", "volume", "transport",
    };

    internal static readonly string[] TransportCommands = { "prev", "toggle", "next", "mute", "up", "down" };

    private static readonly Regex KeyPattern = new("^[a-zA-Z0-9]+(\\+[a-zA-Z0-9]+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex LaunchPattern = new("^[a-zA-Z0-9_.-]+$", RegexOptions.CultureInvariant);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    internal static bool TryParse(string json, out ClientMessage message, out string error)
    {
        message = null!;
        error = "";
        if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > MaxMessageBytes)
        {
            error = "메시지가 비어 있거나 허용 크기를 초과했습니다.";
            return false;
        }

        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "메시지 형식을 확인하세요.";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "메시지 형식을 확인하세요.";
                return false;
            }
            if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var versionValue) || versionValue != Version)
            {
                error = "지원하지 않는 프로토콜 버전입니다.";
                return false;
            }
            if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                error = "메시지 형식을 확인하세요.";
                return false;
            }

            switch (typeElement.GetString())
            {
                case "hello":
                    if (!root.TryGetProperty("client", out var client) || client.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(client.GetString()))
                    {
                        error = "hello 메시지를 확인하세요.";
                        return false;
                    }
                    message = new ClientMessage { Kind = ClientMessageKind.Hello, Client = client.GetString()! };
                    return true;

                case "action":
                    if (!TryReadLong(root, "id", out var id) || id <= 0)
                    {
                        error = "action id를 확인하세요.";
                        return false;
                    }
                    if (!root.TryGetProperty("action", out var actionName) || actionName.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(actionName.GetString()))
                    {
                        error = "action 형식을 확인하세요.";
                        return false;
                    }
                    if (!root.TryGetProperty("value", out var actionValue) || actionValue.ValueKind != JsonValueKind.String)
                    {
                        error = "action value는 문자열이어야 합니다.";
                        return false;
                    }
                    message = new ClientMessage
                    {
                        Kind = ClientMessageKind.Action,
                        ActionId = id,
                        Action = actionName.GetString()!,
                        Value = actionValue.GetString()!,
                    };
                    return true;

                case "layout":
                    if (!root.TryGetProperty("profile", out var profileElement) || profileElement.ValueKind != JsonValueKind.Number
                        || !profileElement.TryGetInt32(out var profile) || profile < 0 || profile >= ProfileNames.Length)
                    {
                        error = "프로필 범위를 확인하세요.";
                        return false;
                    }
                    if (!root.TryGetProperty("tiles", out var tilesElement) || tilesElement.ValueKind != JsonValueKind.Array
                        || tilesElement.GetArrayLength() > MaxTiles)
                    {
                        error = "버튼 목록을 확인하세요.";
                        return false;
                    }
                    var tiles = new List<DeckTile>(tilesElement.GetArrayLength());
                    foreach (var element in tilesElement.EnumerateArray())
                    {
                        if (!TryReadTile(element, out var tile, out error)) return false;
                        tiles.Add(tile);
                    }
                    message = new ClientMessage
                    {
                        Kind = ClientMessageKind.Layout,
                        Profile = profile,
                        Tiles = tiles.ToArray(),
                        IsOffer = false,
                    };
                    return true;

                default:
                    error = "지원하지 않는 메시지 형식입니다.";
                    return false;
            }
        }
    }

    internal static bool TryValidateOffer(int profile, IReadOnlyList<DeckTile> tiles, out string error)
    {
        if (profile < 0 || profile >= ProfileNames.Length)
        {
            error = "프로필 범위를 확인하세요.";
            return false;
        }
        if (tiles.Count < 1 || tiles.Count > MaxTiles)
        {
            error = "PC 배치 제안은 1~60개 버튼이어야 합니다.";
            return false;
        }
        foreach (var tile in tiles)
        {
            if (!TryValidateTile(tile, out error)) return false;
        }
        if (Encoding.UTF8.GetByteCount(SerializeOffer(profile, tiles)) > MaxMessageBytes)
        {
            error = "배치가 64KB 제한을 넘습니다. 이미지 아이콘 수나 크기를 줄이세요.";
            return false;
        }
        error = "";
        return true;
    }

    internal static bool TryValidateTile(DeckTile tile, out string error)
    {
        if (string.IsNullOrWhiteSpace(tile.Name) || tile.Name.Length > 16)
        {
            error = "버튼 이름은 1~16자여야 합니다.";
            return false;
        }
        if (!Icons.Contains(tile.Icon))
        {
            error = "허용하지 않는 아이콘입니다.";
            return false;
        }
        if (!Kinds.Contains(tile.Kind))
        {
            error = "허용하지 않는 버튼 종류입니다.";
            return false;
        }
        if (tile.Span < 1 || tile.Span > 6)
        {
            error = "버튼 너비는 1~6칸이어야 합니다.";
            return false;
        }
        if (tile.Value is null || tile.Value.Length > 64)
        {
            error = "버튼 값이 너무 깁니다.";
            return false;
        }
        switch (tile.Kind)
        {
            case "key":
                if (!KeyPattern.IsMatch(tile.Value)) { error = "단축키 형식을 확인하세요."; return false; }
                break;
            case "launch":
                if (!LaunchPattern.IsMatch(tile.Value)) { error = "프로그램 ID 형식을 확인하세요."; return false; }
                break;
            case "transport":
                if (!TransportCommands.Contains(tile.Value)) { error = "미디어 명령을 확인하세요."; return false; }
                break;
            case "volume":
            case "media":
                if (tile.Span < 2) { error = "미디어·볼륨 위젯은 최소 2칸이어야 합니다."; return false; }
                if (tile.Value.Length != 0) { error = "미디어·볼륨 위젯 값은 비어 있어야 합니다."; return false; }
                break;
            default:
                if (tile.Value.Length != 0) { error = "이 버튼 종류의 값은 비어 있어야 합니다."; return false; }
                break;
        }
        if (!TryValidateImage(tile.Image, out error)) return false;
        error = "";
        return true;
    }

    internal static bool TryValidateImage(string? image, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(image)) return true;
        if (image.Length > MaxIconImageLength)
        {
            error = "아이콘 이미지는 8KB 이하의 PNG만 사용할 수 있습니다.";
            return false;
        }
        byte[] data;
        try { data = Convert.FromBase64String(image); }
        catch (FormatException)
        {
            error = "아이콘 이미지 형식을 확인하세요.";
            return false;
        }
        if (data.Length < 8 || data[0] != 0x89 || data[1] != 0x50 || data[2] != 0x4E || data[3] != 0x47)
        {
            error = "아이콘은 PNG 이미지만 사용할 수 있습니다.";
            return false;
        }
        return true;
    }

    private static bool TryReadTile(JsonElement element, out DeckTile tile, out string error)
    {
        tile = null!;
        error = "";
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "버튼 형식을 확인하세요.";
            return false;
        }
        if (!TryReadString(element, "name", out var name) || !TryReadString(element, "icon", out var icon)
            || !TryReadString(element, "kind", out var kind) || !TryReadString(element, "value", out var value))
        {
            error = "버튼 형식을 확인하세요.";
            return false;
        }
        if (!element.TryGetProperty("span", out var spanElement) || spanElement.ValueKind != JsonValueKind.Number
            || !spanElement.TryGetInt32(out var span))
        {
            error = "버튼 너비를 확인하세요.";
            return false;
        }
        var image = "";
        if (element.TryGetProperty("image", out var imageElement))
        {
            if (imageElement.ValueKind != JsonValueKind.String)
            {
                error = "아이콘 이미지 형식을 확인하세요.";
                return false;
            }
            image = imageElement.GetString()!;
        }
        var candidate = new DeckTile(name, icon, kind, value, span, image);
        if (!TryValidateTile(candidate, out error)) return false;
        tile = candidate;
        return true;
    }

    private static bool TryReadString(JsonElement element, string name, out string value)
    {
        value = "";
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString()!;
        return true;
    }

    private static bool TryReadLong(JsonElement element, string name, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number) return false;
        return property.TryGetInt64(out value);
    }

    internal static string SerializeState(DeckState state)
    {
        using var stream = new MemoryStream(512);
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            writer.WriteString("type", "state");
            writer.WriteNumber("volume", Math.Clamp(state.Volume, 0, 100));
            writer.WriteBoolean("micMuted", state.MicMuted);
            writer.WriteBoolean("playing", state.Playing);
            writer.WriteBoolean("focus", state.Focus);
            if (state.Usage is not null)
            {
                writer.WritePropertyName("usage");
                WriteUsage(writer, state.Usage);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void WriteUsage(Utf8JsonWriter writer, DeckUsageSnapshot usage)
    {
        writer.WriteStartArray();
        foreach (var service in usage.Services.Take(MaxServiceCount))
        {
            writer.WriteStartObject();
            writer.WriteString("name", service.Name.Length <= 24 ? service.Name : service.Name[..24]);
            writer.WritePropertyName("limits");
            writer.WriteStartArray();
            foreach (var limit in service.Limits.Take(MaxLimitsPerService))
            {
                writer.WriteStartObject();
                writer.WriteString("period", limit.Period);
                if (limit.Remaining is { } remaining) writer.WriteNumber("remaining", Math.Clamp(remaining, 0, 100));
                else writer.WriteNull("remaining");
                if (limit.ResetAt is { } resetAt && resetAt > 0) writer.WriteNumber("resetAt", resetAt);
                else writer.WriteNull("resetAt");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    internal static string SerializeAck(long id, bool ok, string? error = null)
    {
        using var stream = new MemoryStream(128);
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            writer.WriteString("type", "ack");
            writer.WriteNumber("id", id);
            writer.WriteBoolean("ok", ok);
            if (!ok)
            {
                var message = string.IsNullOrWhiteSpace(error) ? "실행하지 못했습니다." : error;
                writer.WriteString("error", message.Length <= 100 ? message : message[..100]);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    internal static string SerializeOffer(int profile, IReadOnlyList<DeckTile> tiles)
        => SerializeLayoutMessage("layout.offer", profile, tiles);

    internal static string SerializeLayout(int profile, IReadOnlyList<DeckTile> tiles)
        => SerializeLayoutMessage("layout", profile, tiles);

    private static string SerializeLayoutMessage(string type, int profile, IReadOnlyList<DeckTile> tiles)
    {
        using var stream = new MemoryStream(1024);
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            writer.WriteString("type", type);
            writer.WriteNumber("profile", profile);
            writer.WritePropertyName("tiles");
            WriteTiles(writer, tiles);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void WriteTiles(Utf8JsonWriter writer, IReadOnlyList<DeckTile> tiles)
    {
        writer.WriteStartArray();
        foreach (var tile in tiles)
        {
            writer.WriteStartObject();
            writer.WriteString("name", tile.Name);
            writer.WriteString("icon", tile.Icon);
            writer.WriteString("kind", tile.Kind);
            writer.WriteString("value", tile.Value);
            writer.WriteNumber("span", tile.Span);
            if (!string.IsNullOrEmpty(tile.Image)) writer.WriteString("image", tile.Image);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}
