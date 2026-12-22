using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexUsageWidget;

/// <summary>
/// 사용자가 고른 이미지 파일을 Flow Deck 아이콘용 48px 이하 PNG(base64)로 변환한다.
/// 프로토콜 64KiB·타일당 8KB 제한에 맞도록 필요하면 더 작은 크기로 줄인다.
/// </summary>
internal static class FlowDeckIconImage
{
    internal const int MaxSourceBytes = 10 * 1024 * 1024;

    internal static bool TryFromFile(string path, out string imageBase64, out string error)
    {
        imageBase64 = "";
        error = "";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = "이미지 파일을 찾을 수 없습니다.";
                return false;
            }
            if (info.Length > MaxSourceBytes)
            {
                error = "이미지 파일은 10MB 이하여야 합니다.";
                return false;
            }
            using var source = Image.FromFile(path);
            return TryFromImage(source, out imageBase64, out error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or OutOfMemoryException or ArgumentException or ExternalException)
        {
            error = "이미지 파일을 열지 못했습니다.";
            return false;
        }
    }

    internal static bool TryFromImage(Image source, out string imageBase64, out string error)
    {
        imageBase64 = "";
        error = "";
        if (source.Width <= 0 || source.Height <= 0)
        {
            error = "이미지 크기를 확인하세요.";
            return false;
        }
        foreach (var size in new[] { 48, 40, 32, 24, 16 })
        {
            using var canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(Color.Transparent);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var scale = Math.Min((float)size / source.Width, (float)size / source.Height);
                var width = Math.Max(1, (int)Math.Round(source.Width * scale));
                var height = Math.Max(1, (int)Math.Round(source.Height * scale));
                graphics.DrawImage(source, new Rectangle((size - width) / 2, (size - height) / 2, width, height));
            }
            using var stream = new MemoryStream();
            canvas.Save(stream, ImageFormat.Png);
            var encoded = Convert.ToBase64String(stream.ToArray());
            if (encoded.Length <= DeckProtocol.MaxIconImageLength)
            {
                imageBase64 = encoded;
                return true;
            }
        }
        error = "이미지를 8KB 이하 PNG로 줄이지 못했습니다. 더 단순한 이미지를 사용하세요.";
        return false;
    }

    internal static Image? TryDecode(string? imageBase64)
    {
        if (string.IsNullOrEmpty(imageBase64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(imageBase64);
            using var stream = new MemoryStream(bytes);
            using var decoded = Image.FromStream(stream);
            return new Bitmap(decoded);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OutOfMemoryException
            or ExternalException)
        {
            return null;
        }
    }
}
