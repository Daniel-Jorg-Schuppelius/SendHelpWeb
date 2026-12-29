using SendHelp.Server.Vertrag;
using SkiaSharp;

namespace SendHelp.Server;

/// <summary>
/// Liest ein eingesandtes Bild und schreibt es neu. Zum Betreuer gelangen so nur Bildpunkte und nichts,
/// was sonst noch in der Datei steckt.
/// </summary>
public static class Bildpruefung {
    // Ein großes Bild belegt entpackt 200 MB. Mehrere zugleich könnten den Server lahmlegen.
    private static readonly SemaphoreSlim Einzeln = new(1, 1);

    public static async Task<(string Typ, byte[] Daten)> NeuSchreibenAsync(byte[] eingang, CancellationToken abbruch) {
        await Einzeln.WaitAsync(abbruch);
        try {
            return await Task.Run(() => NeuSchreiben(eingang), abbruch);
        } finally {
            Einzeln.Release();
        }
    }

    private static (string Typ, byte[] Daten) NeuSchreiben(byte[] eingang) {
        using var daten = SKData.CreateCopy(eingang);
        using var leser = SKCodec.Create(daten);
        if (leser is null || leser.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)) {
            throw ApiFehler.Ungueltig("Das Bild muss PNG oder JPEG sein.");
        }
        // Vor dem Entpacken prüfen: Wenige Kilobyte können ein riesiges Bild ergeben.
        if ((long)leser.Info.Width * leser.Info.Height > Grenzen.ScreenshotBildpunkte) {
            throw ApiFehler.ZuGross("Das Bild hat zu viele Bildpunkte.");
        }
        using var bild = new SKBitmap(new SKImageInfo(leser.Info.Width, leser.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (leser.GetPixels(bild.Info, bild.GetPixels()) != SKCodecResult.Success) {
            throw ApiFehler.Ungueltig("Das Bild ist beschädigt.");
        }
        using var neu = bild.Encode(leser.EncodedFormat, 90);
        return (leser.EncodedFormat == SKEncodedImageFormat.Png ? "image/png" : "image/jpeg", neu.ToArray());
    }
}
