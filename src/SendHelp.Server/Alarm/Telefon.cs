using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace SendHelp.Server.Alarm;

public enum Anrufausgang {
    Gesehen, Rueckruf,

    /// <summary>Besetzt, nicht abgenommen oder ohne Tastendruck beendet, etwa von der Mailbox.</summary>
    OhneAntwort,

    /// <summary>Der Anruf kam gar nicht zustande: Anmeldung, Netz oder Programm.</summary>
    Stoerung,
}

public sealed record Anruf(Anrufausgang Ausgang, string? Einzelheit = null);

public interface ITelefon {
    bool Eingerichtet { get; }

    /// <summary>Ruft den Betreuer an und wartet auf eine Taste. Ein Abbruch legt auf und wirft <see cref="OperationCanceledException"/>.</summary>
    /// <param name="versuch">Der wievielte Anruf zu denselben Meldungen, ab 0. Bei mehreren Nummern ist jedes Mal die nächste dran.</param>
    Task<Anruf> Anrufen(string ansage, CancellationToken abbruch, int versuch = 0);
}

/// <summary>
/// Telefoniert mit baresip. Das Programm läuft nur für die Dauer eines Anrufs und nimmt Befehle allein über die
/// Standardeingabe an: Der Server gehört auch anderen Webs, und ein Steueranschluss im Netz hätte kein Kennwort.
/// </summary>
public sealed partial class Telefon(Anrufeinstellungen einstellungen, ILogger<Telefon> log) : ITelefon {
    private static readonly TimeSpan Anmeldefrist = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan Klingelfrist = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Gespraechsfrist = TimeSpan.FromMinutes(2);

    public bool Eingerichtet => einstellungen.Eingerichtet;

    // Diese Antworten bedeuten: Das Telefon war erreichbar oder ausgeschaltet, das Konto ist in Ordnung.
    [GeneratedRegex(@"\A(408|480|486|487|600|603)\b")]
    private static partial Regex NichtAbgenommen();

    // Zwischen den Meldungen stehen Zeitanzeige, Farbcodes und das Echo der Befehle, deshalb zählt nicht die ganze Zeile.
    [GeneratedRegex(@"(?<angemeldet>registered successfully)|reg: [^\r\n]*\(prio \d+\): (?<abgelehnt>[^\r\n]+)[\r\n]|(?<steht>Call established)|session closed: (?<ende>[^\r\n]*)[\r\n]|(?<ende>)terminated \(duration|DTMF event: '(?<taste>.)' \(end=0\)")]
    internal static partial Regex Ereignis();

    public async Task<Anruf> Anrufen(string ansage, CancellationToken abbruch, int versuch = 0) {
        // baresip und die Sprachausgabe sind Programme für Linux, und ihre Einstellungen nennen Pfade von dort.
        if (OperatingSystem.IsWindows()) {
            return new Anruf(Anrufausgang.Stoerung, "Unter Windows kann der Dienst nicht anrufen. Dort alarmiert nur die E-Mail.");
        }
        if (einstellungen.Fehler() is { } fehler) {
            return new Anruf(Anrufausgang.Stoerung, fehler);
        }
        // Nur für den eigenen Benutzer lesbar; das Kennwort liegt hier, solange der Anruf läuft.
        var ordner = Directory.CreateTempSubdirectory("sendhelp-anruf-").FullName;
        try {
            string Datei(string name) => Path.Combine(ordner, name);
            await Ansage.Erzeugen([
                new Satz(ansage, Datei("ansage.wav"), 3, 6),
                new Satz("Danke. Der Kunde sieht: gesehen.", Datei("gesehen.wav"), 1, 1),
                new Satz("Danke. Der Kunde sieht: Rückruf in zehn Minuten.", Datei("rueckruf.wav"), 1, 1),
            ], einstellungen, log, abbruch);
            await File.WriteAllTextAsync(Datei("config"), $"""
                sip_listen 0.0.0.0:0
                call_max_calls 1
                audio_source aufile,{Datei("ansage.wav")}
                audio_player aufile,/dev/null
                audio_alert aufile,/dev/null
                module_path /usr/lib/baresip/modules
                module stdio.so
                module g711.so
                module aufile.so
                module_app account.so
                module_app menu.so

                """, abbruch);
            await File.WriteAllTextAsync(Datei("accounts"),
                $"<sip:{einstellungen.Benutzer}@{einstellungen.SipServer}>;auth_pass={einstellungen.Kennwort};regint=300\n", abbruch);
            await File.WriteAllTextAsync(Datei("contacts"), "", abbruch);
            return await Fuehren(ordner, einstellungen.NummerBeim(versuch), abbruch);
        } catch (Exception e) when (e is not OperationCanceledException || !abbruch.IsCancellationRequested) {
            log.LogError(e, "Der Anruf ist gescheitert");
            return new Anruf(Anrufausgang.Stoerung, e.Message);
        } finally {
            Directory.Delete(ordner, recursive: true);
        }
    }

    private async Task<Anruf> Fuehren(string ordner, string nummer, CancellationToken abbruch) {
        using var baresip = Process.Start(new ProcessStartInfo("baresip", ["-f", ordner]) {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var ausgabe = new Ausgabe(baresip);
        async Task Befehl(string text) {
            await baresip.StandardInput.WriteAsync(text + "\n");
            await baresip.StandardInput.FlushAsync(CancellationToken.None);
        }
        try {
            var anmeldung = await ausgabe.Naechstes(Anmeldefrist, abbruch);
            if (anmeldung is null || !anmeldung.Groups["angemeldet"].Success) {
                return new Anruf(Anrufausgang.Stoerung, anmeldung is null
                    ? "Der SIP-Server antwortet nicht." : $"Der SIP-Server lehnt die Anmeldung ab: {anmeldung.Groups["abgelehnt"].Value}");
            }
            await Befehl("/dial " + nummer);

            var steht = false;
            var bis = Stopwatch.StartNew();
            while (await ausgabe.Naechstes((steht ? Gespraechsfrist : Klingelfrist) - bis.Elapsed, abbruch) is { } ereignis) {
                if (ereignis.Groups["ende"].Success) {
                    var grund = ereignis.Groups["ende"].Value.Trim();
                    return steht || NichtAbgenommen().IsMatch(grund)
                        ? new Anruf(Anrufausgang.OhneAntwort, steht ? "ohne Tastendruck beendet" : grund)
                        : new Anruf(Anrufausgang.Stoerung, $"Der SIP-Server verbindet nicht: {grund}");
                }
                if (ereignis.Groups["steht"].Success) {
                    steht = true;
                    bis.Restart();
                }
                switch (ereignis.Groups["taste"].Value) {
                    case "1":
                        await Bestaetigen("gesehen.wav");
                        return new Anruf(Anrufausgang.Gesehen);
                    case "2":
                        await Bestaetigen("rueckruf.wav");
                        return new Anruf(Anrufausgang.Rueckruf);
                    case "3":
                        await Befehl("/ausrc aufile," + Path.Combine(ordner, "ansage.wav"));
                        break;
                }
            }
            return new Anruf(Anrufausgang.OhneAntwort, steht ? "ohne Tastendruck beendet" : "nicht abgenommen");
        } finally {
            try {
                await Befehl("/quit"); // Legt auch auf.
                await baresip.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(4), CancellationToken.None);
            } catch (Exception e) when (e is TimeoutException or IOException) {
                baresip.Kill(entireProcessTree: true);
            }
        }

        async Task Bestaetigen(string datei) {
            // Die Taste gilt schon. Was ab hier schiefgeht, ändert daran nichts.
            try {
                await Befehl("/ausrc aufile," + Path.Combine(ordner, datei));
                while (await ausgabe.Naechstes(TimeSpan.FromSeconds(6), abbruch) is { } e && !e.Groups["ende"].Success) {
                }
            } catch (Exception e) when (e is IOException or OperationCanceledException) {
                log.LogInformation("Die Bestätigung wurde nicht zu Ende angesagt");
            }
        }
    }

    /// <summary>Sucht in dem, was baresip schreibt, das jeweils nächste Ereignis.</summary>
    private sealed class Ausgabe {
        private readonly Channel<string> _stuecke = Channel.CreateUnbounded<string>();
        private string _rest = "";

        public Ausgabe(Process programm) => _ = Task.WhenAll(Lesen(programm.StandardOutput), Lesen(programm.StandardError))
            .ContinueWith(_ => _stuecke.Writer.TryComplete(), TaskScheduler.Default);

        private async Task Lesen(StreamReader von) {
            var puffer = new char[4096];
            int anzahl;
            while ((anzahl = await von.ReadAsync(puffer)) > 0) {
                _stuecke.Writer.TryWrite(new string(puffer, 0, anzahl));
            }
        }

        /// <returns>Null, wenn die Frist abläuft.</returns>
        public async Task<Match?> Naechstes(TimeSpan frist, CancellationToken abbruch) {
            using var ablauf = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
            ablauf.CancelAfter(frist > TimeSpan.Zero ? frist : TimeSpan.Zero);
            while (true) {
                if (Ereignis().Match(_rest) is { Success: true } treffer) {
                    _rest = _rest[(treffer.Index + treffer.Length)..];
                    return treffer;
                }
                _rest = _rest.Length > 8192 ? _rest[^2048..] : _rest;
                try {
                    _rest += await _stuecke.Reader.ReadAsync(ablauf.Token);
                } catch (OperationCanceledException) when (!abbruch.IsCancellationRequested) {
                    return null;
                } catch (ChannelClosedException) {
                    throw new IOException("baresip hat sich unerwartet beendet.");
                }
            }
        }
    }
}
