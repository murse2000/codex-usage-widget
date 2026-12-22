using Microsoft.Win32;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexUsageWidget;

internal sealed record ProgramEntry(string Id, string Path);

/// <summary>
/// launch 명령으로 실행할 수 있는 프로그램 ID 목록. 사용자가 PC UI에서 등록한 exe만 허용하며
/// 임의 경로·인자·URL·스크립트는 받지 않는다.
/// </summary>
internal sealed class ProgramRegistry
{
    private static readonly Regex IdPattern = new("^[a-zA-Z0-9_.-]{1,64}$", RegexOptions.CultureInvariant);
    private readonly object gate = new();
    private readonly string filePath;
    private readonly Dictionary<string, string> entries = new(StringComparer.Ordinal);
    private readonly List<string> order = new();

    internal ProgramRegistry(string? filePath = null)
    {
        this.filePath = Path.GetFullPath(filePath
            ?? Path.Combine(AppPaths.DataDirectory, "flowdeck", "programs.json"));
        Load();
    }

    internal IReadOnlyList<ProgramEntry> Entries
    {
        get
        {
            lock (gate) return order.Select(id => new ProgramEntry(id, entries[id])).ToArray();
        }
    }

    internal static bool IsValidId(string? id) => id is not null && IdPattern.IsMatch(id);

    internal bool TryResolve(string id, out string path)
    {
        path = "";
        if (!IsValidId(id)) return false;
        lock (gate)
        {
            if (!entries.TryGetValue(id!, out var candidate) || string.IsNullOrWhiteSpace(candidate)) return false;
            if (!Path.IsPathFullyQualified(candidate) || !File.Exists(candidate)) return false;
            if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            path = candidate;
            return true;
        }
    }

    internal bool TrySet(string id, string path, out string error)
    {
        error = "";
        if (!IsValidId(id)) { error = "프로그램 ID는 영문·숫자·_ . - 로 1~64자여야 합니다."; return false; }
        string full;
        try { full = Path.GetFullPath(path.Trim()); }
        catch (Exception error2) when (error2 is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "실행 파일 경로를 확인하세요.";
            return false;
        }
        if (!Path.IsPathFullyQualified(path.Trim()) || !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(full))
        {
            error = "존재하는 .exe 실행 파일만 등록할 수 있습니다.";
            return false;
        }
        lock (gate)
        {
            if (!entries.ContainsKey(id)) order.Add(id);
            entries[id] = full;
            return Save(out error);
        }
    }

    internal bool Remove(string id)
    {
        lock (gate)
        {
            if (!entries.Remove(id)) return false;
            order.Remove(id);
            Save(out _);
            return true;
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(filePath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(filePath));
                if (loaded is not null)
                {
                    foreach (var (id, path) in loaded)
                    {
                        if (!IsValidId(id) || string.IsNullOrWhiteSpace(path)) continue;
                        if (!entries.ContainsKey(id)) order.Add(id);
                        entries[id] = path;
                    }
                    return;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            entries.Clear();
            order.Clear();
        }
        SeedDefaults();
        Save(out _);
    }

    private void SeedDefaults()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var defaults = new (string Id, string? Path)[]
        {
            ("chrome", FindAppPath("chrome.exe") ?? FirstExisting(
                System.IO.Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                System.IO.Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                System.IO.Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"))),
            ("folder", FirstExisting(System.IO.Path.Combine(windows, "explorer.exe"), System.IO.Path.Combine(system, "explorer.exe"))),
            ("code", FindAppPath("Code.exe") ?? FirstExisting(
                System.IO.Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"),
                System.IO.Path.Combine(programFiles, "Microsoft VS Code", "Code.exe"))),
            ("term", FindAppPath("wt.exe") ?? FirstExisting(
                System.IO.Path.Combine(local, "Microsoft", "WindowsApps", "wt.exe"),
                System.IO.Path.Combine(system, "cmd.exe"))),
            ("note", FindAppPath("notepad.exe") ?? FirstExisting(System.IO.Path.Combine(system, "notepad.exe"))),
            ("calc", FindAppPath("calc.exe") ?? FirstExisting(System.IO.Path.Combine(system, "calc.exe"))),
        };
        foreach (var (id, path) in defaults)
        {
            order.Add(id);
            entries[id] = path ?? "";
        }
    }

    private static string? FindAppPath(string executable)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + executable);
                if (key?.GetValue(null) is string value)
                {
                    var candidate = value.Trim().Trim('"');
                    if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate)) return candidate;
                }
            }
            catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    private static string? FirstExisting(params string?[] candidates)
        => candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));

    private bool Save(out string error)
    {
        error = "";
        try
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in order) map[id] = entries[id];
            FlowDeckStore.WriteAtomic(filePath, JsonSerializer.Serialize(map));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = "프로그램 목록을 저장하지 못했습니다.";
            return false;
        }
    }
}
