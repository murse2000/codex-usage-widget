using System.Globalization;
using System.Text.RegularExpressions;

namespace CodexUsageWidget;

internal sealed record DeckAck(bool Ok, string? Error = null);

internal interface IActionExecutor
{
    bool LaunchProgram(string path, out string error);
    bool SendKey(string combination, out string error);
    bool Transport(string command, out string error);
    bool SetVolume(int value, out string error);
    bool ToggleMic(out string error);
}

/// <summary>
/// Android의 단축키 문자열을 가상키 목록으로 바꾼다. 수식키는 앞에, 일반 키는 하나만 허용한다.
/// </summary>
internal static class KeyCombination
{
    private static readonly Regex Pattern = new("^[a-zA-Z0-9]+(\\+[a-zA-Z0-9]+)*$", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, ushort> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0xA2,
        ["Control"] = 0xA2,
        ["Alt"] = 0xA4,
        ["Shift"] = 0xA0,
        ["Win"] = 0x5B,
        ["Windows"] = 0x5B,
    };

    private static readonly Dictionary<string, ushort> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Space"] = 0x20,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PgUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["PgDn"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["PrintScreen"] = 0x2C,
        ["Pause"] = 0x13,
    };

    internal static bool TryParse(string value, out IReadOnlyList<ushort> keys)
    {
        keys = Array.Empty<ushort>();
        if (string.IsNullOrEmpty(value) || value.Length > 64 || !Pattern.IsMatch(value)) return false;
        var tokens = value.Split('+');
        if (tokens.Length > 5) return false;

        var result = new List<ushort>(tokens.Length);
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            if (!Modifiers.TryGetValue(tokens[i], out var modifier)) return false;
            if (result.Contains(modifier)) return false;
            result.Add(modifier);
        }
        var last = tokens[^1];
        if (Modifiers.ContainsKey(last) || !TryKey(last, out var key)) return false;
        if (result.Contains(key)) return false;
        result.Add(key);
        keys = result;
        return true;
    }

    private static bool TryKey(string token, out ushort key)
    {
        key = 0;
        if (token.Length == 1)
        {
            var c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') { key = c; return true; }
            if (c is >= '0' and <= '9') { key = c; return true; }
        }
        if (token.Length is 2 or 3 && (token[0] is 'F' or 'f') && int.TryParse(token[1..], NumberStyles.None,
                CultureInfo.InvariantCulture, out var function) && function is >= 1 and <= 24)
        {
            key = (ushort)(0x70 + function - 1);
            return true;
        }
        if (NamedKeys.TryGetValue(token, out var named))
        {
            key = named;
            return true;
        }
        return false;
    }
}

internal sealed class ActionDispatcher
{
    private readonly ProgramRegistry programs;
    private readonly Func<string?> focusProgramId;
    private readonly Func<string?> focusShortcut;
    private readonly IActionExecutor executor;

    internal ActionDispatcher(ProgramRegistry programs, Func<string?> focusProgramId, Func<string?> focusShortcut,
        IActionExecutor executor)
    {
        this.programs = programs;
        this.focusProgramId = focusProgramId;
        this.focusShortcut = focusShortcut;
        this.executor = executor;
    }

    internal bool FocusActive { get; private set; }

    internal DeckAck Dispatch(string action, string value)
    {
        value ??= "";
        switch (action)
        {
            case "launch":
                return Launch(value);
            case "key":
                return SendKey(value);
            case "transport":
                return Transport(value);
            case "volume":
                return Volume(value);
            case "mic":
                return Mic(value);
            case "focus":
                return Focus(value);
            default:
                return new DeckAck(false, "지원하지 않는 동작입니다.");
        }
    }

    private DeckAck Launch(string value)
    {
        if (!ProgramRegistry.IsValidId(value) || !programs.TryResolve(value, out var path))
            return new DeckAck(false, "등록되지 않은 프로그램입니다.");
        var ok = executor.LaunchProgram(path, out var error);
        return ok ? new DeckAck(true) : new DeckAck(false, error);
    }

    private DeckAck SendKey(string value)
    {
        if (!KeyCombination.TryParse(value, out _))
            return new DeckAck(false, "지원하지 않는 단축키입니다.");
        var ok = executor.SendKey(value, out var error);
        return ok ? new DeckAck(true) : new DeckAck(false, error);
    }

    private DeckAck Transport(string value)
    {
        if (!DeckProtocol.TransportCommands.Contains(value))
            return new DeckAck(false, "지원하지 않는 미디어 명령입니다.");
        var ok = executor.Transport(value, out var error);
        return ok ? new DeckAck(true) : new DeckAck(false, error);
    }

    private DeckAck Volume(string value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var volume) || volume is < 0 or > 100)
            return new DeckAck(false, "볼륨은 0~100 사이의 정수여야 합니다.");
        var ok = executor.SetVolume(volume, out var error);
        return ok ? new DeckAck(true) : new DeckAck(false, error);
    }

    private DeckAck Mic(string value)
    {
        if (value.Length != 0) return new DeckAck(false, "마이크 명령 형식을 확인하세요.");
        var ok = executor.ToggleMic(out var error);
        return ok ? new DeckAck(true) : new DeckAck(false, error);
    }

    private DeckAck Focus(string value)
    {
        if (value.Length != 0) return new DeckAck(false, "집중 모드 명령 형식을 확인하세요.");
        var id = focusProgramId();
        if (!string.IsNullOrWhiteSpace(id))
        {
            if (!ProgramRegistry.IsValidId(id) || !programs.TryResolve(id!, out var path))
                return new DeckAck(false, "집중 모드 프로그램을 찾을 수 없습니다.");
            if (!executor.LaunchProgram(path, out var error)) return new DeckAck(false, error);
            FocusActive = !FocusActive;
            return new DeckAck(true);
        }
        var shortcut = focusShortcut();
        if (!string.IsNullOrWhiteSpace(shortcut))
        {
            if (!KeyCombination.TryParse(shortcut!, out _))
                return new DeckAck(false, "집중 모드 단축키 설정을 확인하세요.");
            if (!executor.SendKey(shortcut!, out var error)) return new DeckAck(false, error);
            FocusActive = !FocusActive;
            return new DeckAck(true);
        }
        return new DeckAck(false, "PC에 설정된 집중 모드 동작이 없습니다.");
    }
}
