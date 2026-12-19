using QRCoder;

namespace SurveySystem.Web.Features.Forms;

public static class Qr
{
    /// <summary>QR code as an SVG data URI (CSP allows img-src data:; no inline style in the page).</summary>
    public static string DataUri(string text, int pixelsPerModule = 8)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(pixelsPerModule);
        return "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }
}
