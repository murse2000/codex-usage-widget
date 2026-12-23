using System.Globalization;
using System.Text.RegularExpressions;
using QRCoder;

namespace CodexUsageWidget;

/// <summary>
/// Android Flow Deck 설정에서 촬영해 주소·지문·토큰을 한 번에 등록할 수 있는 QR 코드를 만든다.
/// QR에는 연결 토큰이 들어가므로 PC 화면 노출에 주의해야 한다.
/// </summary>
internal static class FlowDeckQr
{
    internal const string AndroidInstallUrl = "https://github.com/murse2000/Android_streamdeck/releases/latest";
    private static readonly Regex AddressPattern = new("^[a-zA-Z0-9.-]+:[0-9]{1,5}$", RegexOptions.CultureInvariant);
    private static readonly Regex PinPattern = new("^[a-f0-9]{64}$", RegexOptions.CultureInvariant);

    internal static string CreatePayload(string address, string pin, string token)
    {
        if (string.IsNullOrWhiteSpace(address) || !AddressPattern.IsMatch(address))
            throw new ArgumentException("주소 형식이 올바르지 않습니다.", nameof(address));
        var colon = address.LastIndexOf(':');
        if (!int.TryParse(address[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
            throw new ArgumentException("포트 범위를 확인하세요.", nameof(address));
        if (pin is null || !PinPattern.IsMatch(pin))
            throw new ArgumentException("인증서 지문 형식이 올바르지 않습니다.", nameof(pin));
        if (!FlowDeckStore.IsToken(token))
            throw new ArgumentException("연결 토큰 형식이 올바르지 않습니다.", nameof(token));
        return $"flowdeck://connect?v=1&address={address}&pin={pin}&token={token}";
    }

    internal static byte[] CreatePng(string payload, int pixelsPerModule = 4)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }
}
