using QRCoder;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// Draws QR codes as rows of 0 and 1: the page paints them, so no HTML has to be trusted.
/// </summary>
internal static class QrCode
{
    /// <summary>
    /// Draws an address.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>One text of 0 and 1 per row.</returns>
    public static IReadOnlyList<string> Draw(Uri address)
    {
        using var code = QRCodeGenerator.GenerateQrCode(address.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
        return [.. code.ModuleMatrix.Select(row => string.Concat(row.Cast<bool>().Select(dark => dark ? '1' : '0')))];
    }
}
