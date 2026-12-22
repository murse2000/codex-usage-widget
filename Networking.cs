using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace CodexUsageWidget;

internal sealed record DeckInterface(string Id, string Name, IPAddress Address);

/// <summary>바인딩 후보는 Up 상태인 RFC1918 사설 IPv4 인터페이스만 고른다.</summary>
internal static class DeckNetwork
{
    internal static bool IsPrivateIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    internal static IReadOnlyList<DeckInterface> GetPrivateInterfaces()
    {
        var result = new List<DeckInterface>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties properties;
                try { properties = nic.GetIPProperties(); }
                catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException) { continue; }
                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (!IsPrivateIPv4(unicast.Address)) continue;
                    result.Add(new DeckInterface(nic.Id, nic.Name, unicast.Address));
                }
            }
        }
        catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException)
        {
        }
        return result;
    }

    internal static bool TryResolveBindAddress(FlowDeckSettings settings, out IPAddress address,
        out string label, out string error)
    {
        address = IPAddress.None;
        label = "";
        error = "";
        if (settings.Mode == FlowDeckMode.UsbDebugging)
        {
            address = IPAddress.Loopback;
            label = "USB 디버깅 127.0.0.1";
            return true;
        }
        var candidates = GetPrivateInterfaces();
        DeckInterface? selected = null;
        if (!string.IsNullOrWhiteSpace(settings.InterfaceId))
        {
            selected = candidates.FirstOrDefault(item => item.Id == settings.InterfaceId);
            if (selected is null)
            {
                error = "선택한 사설 인터페이스를 찾을 수 없습니다.";
                return false;
            }
        }
        else
        {
            selected = candidates.FirstOrDefault();
            if (selected is null)
            {
                error = "사설 IPv4 인터페이스가 없습니다. Wi-Fi 또는 USB 테더링을 확인하세요.";
                return false;
            }
        }
        address = selected.Address;
        label = selected.Name + " " + selected.Address;
        return true;
    }
}

internal sealed record AdbDevice(string Serial, string State, bool Online);

internal static class AdbHelper
{
    internal static string? FindAdb()
    {
        var candidates = new List<string>();
        var home = Environment.GetEnvironmentVariable("ANDROID_HOME");
        var root = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        if (!string.IsNullOrWhiteSpace(home)) candidates.Add(Path.Combine(home, "platform-tools", "adb.exe"));
        if (!string.IsNullOrWhiteSpace(root)) candidates.Add(Path.Combine(root, "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe"));
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(directory.Trim().Trim('"'), "adb.exe")); }
            catch (ArgumentException) { }
        }
        return candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
    }

    internal static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var result = new List<AdbDevice>();
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith('*')) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            result.Add(new AdbDevice(parts[0], parts[1], parts[1] == "device"));
        }
        return result;
    }

    internal static IReadOnlyList<AdbDevice> ListDevices(string adb)
    {
        var result = Run(adb, new[] { "devices" }, 6000);
        return result.ExitCode == 0 ? ParseDevices(result.Output) : Array.Empty<AdbDevice>();
    }

    internal static bool ApplyReverse(string adb, string? serial, int port, out string error)
    {
        error = "";
        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(serial)) { arguments.Add("-s"); arguments.Add(serial.Trim()); }
        arguments.Add("reverse");
        arguments.Add($"tcp:{port}");
        arguments.Add($"tcp:{port}");
        var result = Run(adb, arguments, 6000);
        if (result.ExitCode == 0) return true;
        error = string.IsNullOrWhiteSpace(result.Output) ? "adb reverse를 적용하지 못했습니다." : result.Output.Trim();
        if (error.Length > 160) error = error[..160];
        return false;
    }

    internal static void RemoveReverse(string adb, string? serial, int port)
    {
        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(serial)) { arguments.Add("-s"); arguments.Add(serial.Trim()); }
        arguments.Add("reverse");
        arguments.Add("--remove");
        arguments.Add($"tcp:{port}");
        Run(adb, arguments, 4000);
    }

    private static (int ExitCode, string Output) Run(string adb, IReadOnlyList<string> arguments, int timeoutMs)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = adb,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is null) return (-1, "");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch { }
                return (-1, "adb 응답 시간이 초과되었습니다.");
            }
            var text = output.GetAwaiter().GetResult();
            var errorText = error.GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(errorText)) text = string.IsNullOrWhiteSpace(text) ? errorText : text + "\n" + errorText;
            return (process.ExitCode, text);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            return (-1, "adb를 실행하지 못했습니다.");
        }
    }
}
