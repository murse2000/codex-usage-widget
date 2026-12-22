using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Svg;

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
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                return TryFromSvgFile(path, out imageBase64, out error);
            if (path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                return TryFromWebpFile(path, out imageBase64, out error);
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

    private static bool TryFromSvgFile(string path, out string imageBase64, out string error)
    {
        imageBase64 = "";
        error = "";
        try
        {
            // 외부 엔티티·DTD를 금지하고 스크립트가 있는 SVG는 받지 않는다.
            var xml = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000,
            };
            using (var reader = XmlReader.Create(path, settings)) xml.Load(reader);
            if (xml.DocumentElement is null || !xml.DocumentElement.Name.Equals("svg", StringComparison.OrdinalIgnoreCase))
            {
                error = "SVG 파일을 확인하세요.";
                return false;
            }
            var text = xml.OuterXml;
            if (text.Contains("<script", StringComparison.OrdinalIgnoreCase)
                || text.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase))
            {
                error = "스크립트나 외부 엔티티가 포함된 SVG는 사용할 수 없습니다.";
                return false;
            }
            var document = SvgDocument.Open(path);
            var aspect = 1f;
            if (document.ViewBox.Width > 0 && document.ViewBox.Height > 0)
                aspect = document.ViewBox.Width / document.ViewBox.Height;
            else if (document.Width.Type == SvgUnitType.Pixel && document.Height.Type == SvgUnitType.Pixel
                && document.Width.Value > 0 && document.Height.Value > 0)
                aspect = document.Width.Value / document.Height.Value;
            var width = aspect >= 1f ? 192 : Math.Max(1, (int)Math.Round(192 * aspect));
            var height = aspect >= 1f ? Math.Max(1, (int)Math.Round(192 / aspect)) : 192;
            using var bitmap = document.Draw(width, height);
            return TryFromImage(bitmap, out imageBase64, out error);
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or FormatException or ExternalException)
        {
            error = "SVG 파일을 읽지 못했습니다. 지원되는 SVG인지 확인하세요.";
            return false;
        }
    }

    private static bool TryFromWebpFile(string path, out string imageBase64, out string error)
    {
        imageBase64 = "";
        error = "";
        try
        {
            using var webp = SkiaSharp.SKBitmap.Decode(path);
            if (webp is null)
            {
                error = "WebP 파일을 읽지 못했습니다. 지원되는 WebP인지 확인하세요.";
                return false;
            }
            using var image = SkiaSharp.SKImage.FromBitmap(webp);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var stream = new MemoryStream(data.ToArray());
            using var bitmap = new Bitmap(stream);
            return TryFromImage(bitmap, out imageBase64, out error);
        }
        catch (Exception)
        {
            error = "WebP 파일을 읽지 못했습니다. 지원되는 WebP인지 확인하세요.";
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
