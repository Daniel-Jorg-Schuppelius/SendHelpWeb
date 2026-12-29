using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SendHelp.Server.Alarm;

/// <param name="Wiederholungen">Danach endet die Datei, und baresip legt auf. So endet auch ein Anruf bei der Mailbox.</param>
internal sealed record Satz(string Text, string Ziel, int Wiederholungen, int PauseSekunden) {
    public string Roh => Ziel + ".roh.wav";
}

/// <summary>Texte für den Anruf und die Tondateien dazu. Gesprochen wird auf dem Server, kein Text geht an einen Sprachdienst.</summary>
public static class Ansage {
    private const string Tasten = "Drücken Sie 1 für gesehen, 2 für Rückruf in zehn Minuten, 3 zum Wiederholen.";
    private const int KundenHoechstens = 5;
    private const int Kopf = 44;
    private const int Rate = 8000;
    private static readonly TimeSpan Sprechfrist = TimeSpan.FromSeconds(15);

    public const string Test = "Dies ist ein Testanruf. Drücken Sie zur Bestätigung die 1.";

    /// <param name="kunden">Je Meldung ein Eintrag. Vom Inhalt der Meldung wird nie etwas angesagt.</param>
    public static string Text(IReadOnlyList<string> kunden) {
        var namen = kunden.Distinct().Select(Sprechbar).ToList();
        var liste = string.Join(", ", namen.Take(KundenHoechstens).Select(n => "Kunde " + n))
            + (namen.Count > KundenHoechstens ? " und weitere" : "");
        return $"{(kunden.Count == 1 ? "Dringende Meldung" : $"{kunden.Count} dringende Meldungen")} von {liste}. {Tasten}";
    }

    /// <summary>Zeichen wie &lt; liest pico2wave als Steuerbefehl.</summary>
    private static string Sprechbar(string name) => string.Join(' ', string.Concat(name.Replace("&", " und ", StringComparison.Ordinal)
        .Select(z => char.IsLetterOrDigit(z) || z is '-' or '.' ? z : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Spricht mit Piper, wenn es eingerichtet ist, sonst oder bei jedem Fehler mit pico2wave: Ein dringender Anruf darf
    /// nicht an der schöneren Stimme scheitern.
    /// </summary>
    internal static async Task Erzeugen(IReadOnlyList<Satz> saetze, Anrufeinstellungen einstellungen, ILogger log, CancellationToken abbruch,
        Func<Satz, CancellationToken, Task>? ersatz = null) {
        if (einstellungen.Piper.Length > 0) {
            try {
                await Piper(saetze, einstellungen, abbruch);
                await Umwandeln(saetze, abbruch);
                return;
            } catch (Exception e) when (!abbruch.IsCancellationRequested) {
                log.LogWarning(e, "Piper hat die Ansage nicht gesprochen, pico2wave springt ein");
            }
        }
        await Task.WhenAll(saetze.Select(s => (ersatz ?? Pico)(s, abbruch)));
        await Umwandeln(saetze, abbruch);
    }

    /// <summary>Alle Sätze in einem Lauf, denn das Laden der Stimme dauert länger als das Sprechen und braucht viel Speicher.</summary>
    private static async Task Piper(IReadOnlyList<Satz> saetze, Anrufeinstellungen einstellungen, CancellationToken abbruch) {
        var ordner = saetze[0].Ziel + ".piper";
        Directory.CreateDirectory(ordner);
        // Der Text kommt über die Standardeingabe, je Satz eine Zeile.
        using var piper = Process.Start(new ProcessStartInfo(einstellungen.Piper, ["--model", einstellungen.Stimme, "--output-dir", ordner]) {
            RedirectStandardInput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            // Die Bibliothek onnxruntime unter Piper meldet sonst Nutzungsdaten an Microsoft.
            Environment = { ["PYTHONUTF8"] = "1", ["ORT_DISABLE_TELEMETRY"] = "1" },
        })!;
        try {
            var meldungen = piper.StandardError.ReadToEndAsync(abbruch);
            foreach (var satz in saetze) {
                await piper.StandardInput.WriteAsync(satz.Text + "\n");
            }
            piper.StandardInput.Close();
            await piper.WaitForExitAsync(abbruch).WaitAsync(Sprechfrist, abbruch);
            if (piper.ExitCode != 0) {
                throw new InvalidOperationException($"Piper endete mit {piper.ExitCode}: {(await meldungen).Trim().Split('\n')[^1]}");
            }
        } catch {
            piper.Kill(entireProcessTree: true);
            throw;
        }
        // Piper benennt die Dateien nach einer Uhr, die nur vorwärts läuft. Die Reihenfolge ist also die der Sätze.
        var dateien = Directory.GetFiles(ordner, "*.wav").OrderBy(d => long.Parse(Path.GetFileNameWithoutExtension(d), CultureInfo.InvariantCulture)).ToList();
        if (dateien.Count != saetze.Count) {
            throw new InvalidDataException($"Piper hat {dateien.Count} statt {saetze.Count} Tondateien geschrieben.");
        }
        foreach (var (datei, satz) in dateien.Zip(saetze)) {
            File.Move(datei, satz.Roh, overwrite: true);
        }
    }

    private static async Task Pico(Satz satz, CancellationToken abbruch) {
        // Der Text ist ein eigenes Argument und läuft durch keine Shell.
        using var pico = Process.Start(new ProcessStartInfo("pico2wave", ["-l", "de-DE", "-w", satz.Roh, satz.Text]))!;
        try {
            await pico.WaitForExitAsync(abbruch).WaitAsync(Sprechfrist, abbruch);
        } catch {
            pico.Kill();
            throw;
        }
        if (pico.ExitCode != 0) {
            throw new InvalidOperationException($"pico2wave endete mit {pico.ExitCode}.");
        }
    }

    private static async Task Umwandeln(IReadOnlyList<Satz> saetze, CancellationToken abbruch) {
        foreach (var s in saetze) {
            await File.WriteAllBytesAsync(s.Ziel, MitPausen(await File.ReadAllBytesAsync(s.Roh, abbruch), s.Wiederholungen, s.PauseSekunden), abbruch);
            File.Delete(s.Roh);
        }
    }

    /// <summary>
    /// Eine Sekunde Stille vorweg, denn der Anfang geht beim Abheben oft verloren. Nach jeder Ansage Zeit für die Taste.
    /// Das Ergebnis hat die 8 kHz des Telefonnetzes: baresip rechnet nicht um, sondern schickt sonst doppelt so
    /// viele Pakete, wie die Gegenstelle abspielen kann, und das knackt.
    /// </summary>
    internal static byte[] MitPausen(byte[] wav, int wiederholungen, int pauseSekunden) {
        if (wav.Length <= Kopf || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(36, 4).SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)) != 1 || BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)) is < 2 * Rate or > 48000 ||
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)) != 16) {
            throw new InvalidDataException("Die Tondatei hat ein unerwartetes Format.");
        }
        var ton = Umrechnen(wav.AsSpan(Kopf), BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        var abstand = ton.Length + pauseSekunden * Rate;
        var laenge = 2 * (Rate + wiederholungen * abstand);
        var neu = new byte[Kopf + laenge];
        wav.AsSpan(0, Kopf).CopyTo(neu);
        BinaryPrimitives.WriteInt32LittleEndian(neu.AsSpan(4), neu.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(neu.AsSpan(24), Rate);
        BinaryPrimitives.WriteInt32LittleEndian(neu.AsSpan(28), 2 * Rate);
        BinaryPrimitives.WriteInt32LittleEndian(neu.AsSpan(40), laenge);
        for (var i = 0; i < wiederholungen; i++) {
            for (var n = 0; n < ton.Length; n++) {
                BinaryPrimitives.WriteInt16LittleEndian(neu.AsSpan(Kopf + 2 * (Rate + i * abstand + n)), ton[n]);
            }
        }
        return neu;
    }

    /// <summary>
    /// Rechnet auf die Rate des Telefonnetzes um: pico2wave liefert 16 kHz, Piper 22,05 kHz. Der Tiefpass entfernt dabei,
    /// was sich bei 8 kHz als Störgeräusch hineinspiegeln würde.
    /// </summary>
    private static short[] Umrechnen(ReadOnlySpan<byte> ton, int rate) {
        const double grenze = 3600;
        const double breite = 0.004; // Sekunden, die der Filter nach jeder Seite reicht.
        var proben = ton.Length / 2;
        var neu = new short[(int)((long)proben * Rate / rate)];
        for (var n = 0; n < neu.Length; n++) {
            var mitte = (double)n * rate / Rate;
            double wert = 0, summe = 0;
            for (var stelle = (int)Math.Ceiling(mitte - breite * rate); stelle <= mitte + breite * rate; stelle++) {
                var abstand = (stelle - mitte) / rate;
                var x = 2 * Math.PI * grenze * abstand;
                var gewicht = (Math.Abs(x) < 1e-9 ? 1 : Math.Sin(x) / x)
                    * (0.42 + 0.5 * Math.Cos(Math.PI * abstand / breite) + 0.08 * Math.Cos(2 * Math.PI * abstand / breite));
                summe += gewicht;
                if (stelle >= 0 && stelle < proben) {
                    wert += gewicht * BinaryPrimitives.ReadInt16LittleEndian(ton[(2 * stelle)..]);
                }
            }
            neu[n] = (short)Math.Clamp(Math.Round(wert / summe), short.MinValue, short.MaxValue);
        }
        return neu;
    }
}
