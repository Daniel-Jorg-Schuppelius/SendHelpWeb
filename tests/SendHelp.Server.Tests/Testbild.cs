using SkiaSharp;

namespace SendHelp.Server.Tests;

internal static class Testbild {
    /// <summary>40 x 20 Bildpunkte, links rot, rechts weiß.</summary>
    public static byte[] Png() => Schreiben(SKEncodedImageFormat.Png);
    public static byte[] Jpeg() => Schreiben(SKEncodedImageFormat.Jpeg);

    /// <summary>Prüfsumme eines PNG-Abschnitts.</summary>
    public static uint Crc32(ReadOnlySpan<byte> daten) {
        var crc = uint.MaxValue;
        foreach (var b in daten) {
            crc ^= b;
            for (var i = 0; i < 8; i++) {
                crc = (crc & 1) == 0 ? crc >> 1 : crc >> 1 ^ 0xEDB88320;
            }
        }
        return ~crc;
    }

    private static byte[] Schreiben(SKEncodedImageFormat format) {
        using var bild = new SKBitmap(40, 20);
        bild.Erase(SKColors.White);
        bild.Erase(SKColors.Red, new SKRectI(0, 0, 20, 20));
        using var daten = bild.Encode(format, 95);
        return daten.ToArray();
    }
}
