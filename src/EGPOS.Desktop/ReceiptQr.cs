using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;

namespace EGPOS.Desktop;

/// <summary>
/// Builds the QR image printed at the bottom of a receipt. The payload carries the
/// invoice number, date and total so a phone can read the sale back without the
/// receipt text.
/// </summary>
public static class ReceiptQr
{
    public static BitmapImage? Create(string payload, int pixelsPerModule = 6)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);

        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static string BuildPayload(string shopName, string invoiceNumber, DateTime when, decimal total, decimal tax, string? taxNumber)
    {
        var name = string.IsNullOrWhiteSpace(shopName) ? "EG SOFT" : shopName.Trim();
        var vat = string.IsNullOrWhiteSpace(taxNumber) ? "-" : taxNumber.Trim();
        return $"EGSOFT|{name}|INV:{invoiceNumber}|DATE:{when:yyyy-MM-dd HH:mm}|TOTAL:{total:0.00}|TAX:{tax:0.00}|VAT:{vat}";
    }
}
