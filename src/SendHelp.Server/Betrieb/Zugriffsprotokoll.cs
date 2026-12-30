using System.Globalization;
using System.Net;

namespace SendHelp.Server;

public enum Zugang { Keiner, Programm, Webseite }

/// <param name="Um">In der Ortszeit des Servers.</param>
public sealed record Zugriff(DateTime Um, string Adresse, string Methode, string Pfad, int Status) {
    /// <summary>Der angemeldete Betreuer. Null ohne Anmeldung und in Zeilen von früher.</summary>
    public string? Wer { get; init; }

    private static readonly HashSet<string> Offen = new(["/uebersicht.css", "/sendhelp.js", "/diagramme.js", "/chart.js", "/favicon.ico"], StringComparer.OrdinalIgnoreCase);

    private bool Anmeldeseite => Pfad.TrimEnd('/').Equals("/anmelden", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ein falsches Kennwort oder ein falscher Code zeigt die Anmeldeseite noch einmal.</summary>
    public bool Fehlanmeldung => Methode == "POST" && Anmeldeseite && Status == StatusCodes.Status200OK;

    public bool Abgewiesen => Fehlanmeldung || Status >= 400 && Status != StatusCodes.Status499ClientClosedRequest;

    /// <summary>
    /// Welchen Zugang jemand gehabt haben muss, um diese Antwort zu bekommen. Ohne Anmeldung gibt es nur die Anmeldeseite mit
    /// ihrer Gestaltung, alles andere leitet dorthin um oder lehnt ab.
    /// </summary>
    public Zugang Art =>
        Methode == "POST" && Anmeldeseite && Status == StatusCodes.Status302Found ? Zugang.Webseite
        : Status is < 200 or >= 300 || Anmeldeseite || Offen.Contains(Pfad) ? Zugang.Keiner
        : Pfad.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? Zugang.Programm : Zugang.Webseite;

    /// <returns>Null bei einer unvollständigen Zeile.</returns>
    public static Zugriff? Lesen(string zeile) =>
        zeile.Split(' ') is [var um, var adresse, var methode, var pfad, var status, .. var mehr] && mehr.Length <= 1
        && DateTimeOffset.TryParse(um, CultureInfo.InvariantCulture, DateTimeStyles.None, out var zeit) && int.TryParse(status, NumberStyles.None, CultureInfo.InvariantCulture, out var nr)
            ? new(zeit.DateTime, adresse, methode, pfad, nr) { Wer = mehr is [{ Length: > 0 } wer] ? Uri.UnescapeDataString(wer) : null } : null;
}

/// <summary>Alles, was von einer Adresse kam.</summary>
/// <param name="Zugang">Der weitreichendste, den es von dort gab.</param>
public sealed record Besucher(string Adresse, Zugang Zugang, int Anfragen, int Abgewiesen, int Fehlanmeldungen, DateTime Zuerst, DateTime Zuletzt);

/// <summary>
/// Schreibt je Anfrage Zeit, Adresse des Besuchers, Methode, Pfad und Ergebnis in eine Datei pro Tag. Der Webserver davor
/// kennt nur den Proxy. Die Dateien liegen neben der Datenbank und damit im verschlüsselten Bereich, aber nicht in ihr:
/// In den Sicherungen blieben sie sonst über ihre Frist hinaus erhalten.
/// </summary>
public sealed class Zugriffsprotokoll(string ordner, Loeschfristen fristen, TimeProvider uhr, ILogger<Zugriffsprotokoll> log) {
    private const string Tagesformat = "yyyy-MM-dd";

    /// <summary>So viel liest die Webseite höchstens auf einmal, damit ein Ansturm sie nicht lahmlegt.</summary>
    public const long LesenHoechstens = 300 * 1024 * 1024;

    private readonly Lock _sperre = new();
    private DateOnly _gewarnt;

    /// <summary>Bytes am Tag. Wer den Dienst mit Anfragen überhäuft, soll nicht den Platz für die Datenbank füllen.</summary>
    internal long Hoechstens { get; init; } = 100 * 1024 * 1024;

    /// <summary>Gehört hinter die Auswertung von X-Forwarded-For und vor alles, was selbst antwortet.</summary>
    public async Task Mitschreiben(HttpContext http, RequestDelegate weiter) {
        var beginn = uhr.GetLocalNow();
        // Beides jetzt merken, denn spätere Schritte dürfen den Pfad umschreiben.
        var (adresse, pfad) = (http.Connection.RemoteIpAddress, http.Request.Path);
        var fertig = false;
        void Schreiben(int status) {
            if (!fertig) {
                fertig = true;
                // Erst jetzt gelesen: Wer es ist, steht erst nach der Anmeldung fest, und die kommt nach diesem Schritt.
                Anhaengen(beginn, adresse, http.Request.Method, pfad, status, http.User.Identity is { IsAuthenticated: true, Name: { } name } ? name : null);
            }
        }
        // Schon beim Beginn der Antwort: Eine Live-Verbindung bleibt stundenlang offen.
        http.Response.OnStarting(() => {
            Schreiben(http.Response.StatusCode);
            return Task.CompletedTask;
        });
        // Bricht der Besucher mitten in der Anfrage ab, beginnt keine Antwort mehr. Gerade solche Versuche sollen nicht fehlen.
        http.Response.OnCompleted(() => {
            Schreiben(StatusCodes.Status499ClientClosedRequest);
            return Task.CompletedTask;
        });
        try {
            await weiter(http);
        } catch {
            Schreiben(http.RequestAborted.IsCancellationRequested ? StatusCodes.Status499ClientClosedRequest : StatusCodes.Status500InternalServerError);
            throw;
        }
    }

    /// <param name="wer">Der angemeldete Betreuer: So lässt sich nachlesen, wer etwas geändert oder gelöscht hat.</param>
    private void Anhaengen(DateTimeOffset beginn, IPAddress? adresse, string methode, PathString pfad, int status, string? wer) {
        // Nur der Pfad, kodiert und ohne den Teil nach dem Fragezeichen: So entstehen weder fremde Zeilen noch landen Eingaben hier.
        var ziel = pfad.ToUriComponent();
        var zeile = string.Create(CultureInfo.InvariantCulture,
            $"{beginn:yyyy-MM-ddTHH:mm:sszzz} {(adresse is { IsIPv4MappedToIPv6: true } ? adresse.MapToIPv4() : adresse)?.ToString() ?? "-"} {methode} {(ziel.Length > 200 ? ziel[..200] : ziel)} {status}{(wer is null ? "" : " " + Uri.EscapeDataString(wer))}\n");
        var tag = DateOnly.FromDateTime(beginn.DateTime);
        lock (_sperre) {
            try {
                Directory.CreateDirectory(ordner);
                var datei = new FileInfo(Datei(tag));
                if (!datei.Exists || datei.Length < Hoechstens) {
                    File.AppendAllText(datei.FullName, zeile);
                    return;
                }
                Warnen(tag, null, "Das Zugriffsprotokoll ist für heute voll, weitere Anfragen fehlen darin");
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Warnen(tag, e, "Das Zugriffsprotokoll lässt sich nicht schreiben"); // SendHelp muss trotzdem gehen.
            }
        }
    }

    private void Warnen(DateOnly tag, Exception? grund, string text) {
        if (_gewarnt != tag) {
            _gewarnt = tag;
            log.LogWarning(grund, "{Text}", text);
        }
    }

    private string Datei(DateOnly tag) => Path.Combine(ordner, $"zugriff-{tag.ToString(Tagesformat, CultureInfo.InvariantCulture)}.log");

    public DateOnly Heute => DateOnly.FromDateTime(uhr.GetLocalNow().DateTime);

    public List<DateOnly> Tage() => [.. Dateien().Select(d => d.Tag)];

    public long Groesse() => Dateien().Sum(d => new FileInfo(d.Pfad).Length);

    /// <param name="adresse">Nur diese, dann auch mit ihren letzten Zeilen.</param>
    /// <param name="zeilen">So viele davon, die neuesten zuerst.</param>
    public (List<Besucher> Besucher, List<Zugriff> Letzte) Auswerten(IEnumerable<DateOnly> tage, string? adresse, int zeilen) {
        var besucher = new Dictionary<string, Besucher>();
        var letzte = new Queue<Zugriff>();
        foreach (var z in tage.Order().SelectMany(Lesen)) {
            if (adresse is not null && z.Adresse != adresse) {
                continue;
            }
            var b = besucher.GetValueOrDefault(z.Adresse) ?? new Besucher(z.Adresse, Zugang.Keiner, 0, 0, 0, z.Um, z.Um);
            besucher[z.Adresse] = b with {
                Zugang = z.Art > b.Zugang ? z.Art : b.Zugang, Anfragen = b.Anfragen + 1, Abgewiesen = b.Abgewiesen + (z.Abgewiesen ? 1 : 0),
                Fehlanmeldungen = b.Fehlanmeldungen + (z.Fehlanmeldung ? 1 : 0), Zuletzt = z.Um,
            };
            if (adresse is not null) {
                letzte.Enqueue(z);
                if (letzte.Count > zeilen) {
                    letzte.Dequeue();
                }
            }
        }
        return ([.. besucher.Values], [.. letzte.Reverse()]);
    }

    private IEnumerable<Zugriff> Lesen(DateOnly tag) {
        if (!File.Exists(Datei(tag))) {
            yield break;
        }
        // Der Dienst schreibt derweil weiter an der Datei von heute.
        using var leser = new StreamReader(new FileStream(Datei(tag), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (leser.ReadLine() is { } zeile) {
            if (Zugriff.Lesen(zeile) is { } z) {
                yield return z;
            }
        }
    }

    private IEnumerable<(string Pfad, DateOnly Tag)> Dateien() {
        if (!Directory.Exists(ordner)) {
            yield break;
        }
        foreach (var datei in Directory.EnumerateFiles(ordner, "zugriff-*.log")) {
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(datei)["zugriff-".Length..], Tagesformat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var tag)) {
                yield return (datei, tag);
            }
        }
    }

    /// <summary>
    /// Entfernt Tage, bevor ihr ältester Eintrag die Frist erreicht. Ein Tag Reserve, weil der Server nachts aus sein kann.
    /// </summary>
    internal int Aufraeumen() {
        var letzter = Heute.AddDays(1 - fristen.Zugriff);
        var alte = Dateien().Where(d => d.Tag <= letzter).ToList();
        foreach (var (pfad, _) in alte) {
            File.Delete(pfad);
        }
        return alte.Count;
    }
}
