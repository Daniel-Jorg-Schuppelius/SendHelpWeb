using System.Globalization;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Web;

/// <summary>Texte und Zeiten der Webübersicht, dazu alles, was keine eigene Seite ist.</summary>
public sealed class Ansicht(Servicezeiten zeiten, TimeProvider uhr) {
    // Nicht "de-DE": Auf einem schlanken Linux ohne ICU gibt es diese Kultur nicht.
    private static readonly CultureInfo Deutsch = CultureInfo.InvariantCulture;
    private static readonly string[] Monatsnamen =
        ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];
    private static readonly string[] Wochentage = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];
    private const string EingabeFormat = "yyyy-MM-dd'T'HH:mm";
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(zeiten.Zeitzone);

    public DateTimeOffset Jetzt => uhr.GetUtcNow();

    public string Zeit(DateTime utc) {
        var (ort, heute) = (Ortszeit(utc), Ortszeit(Jetzt.UtcDateTime).Date);
        return ort.Date == heute ? ort.ToString("HH:mm", Deutsch)
            : ort.ToString(ort.Year == heute.Year ? "dd.MM. HH:mm" : "dd.MM.yyyy HH:mm", Deutsch);
    }

    public DateOnly Heute => Tag(Jetzt.UtcDateTime);

    public DateOnly Tag(DateTime utc) => DateOnly.FromDateTime(Ortszeit(utc));

    public static string Datum(DateOnly tag) => tag.ToString("dd.MM.yyyy", Deutsch);

    public static string Kurzdatum(DateOnly tag) => tag.ToString("dd.MM.", Deutsch);

    public static string Wochentag(DateOnly tag) => Wochentag(tag.DayOfWeek);

    public static string Wochentag(DayOfWeek tag) => Wochentage[(int)tag];

    public static string Takttext(Takt takt) => takt switch {
        Takt.Woche => "Jede Woche",
        Takt.ZweiWochen => "Alle zwei Wochen",
        Takt.Monat => "Jeden Monat am selben Tag",
        Takt.MonatWochentag => "Jeden Monat am selben Wochentag",
        Takt.Quartal => "Alle drei Monate",
        Takt.Halbjahr => "Alle sechs Monate",
        _ => "Jedes Jahr",
    };

    /// <summary>Genauer als in der Auswahl: Jeden Monat am 15. oder Jeden 2. Dienstag im Monat.</summary>
    public static string Rhythmus(Serie s) {
        var tag = DateOnly.FromDateTime(s.Beginn);
        var wochentag = Wochentag(tag);
        return s.Takt switch {
            Takt.Woche => $"Jeden {wochentag}",
            Takt.ZweiWochen => $"Alle zwei Wochen am {wochentag}",
            Takt.MonatWochentag => $"Jeden {(tag.Day > 28 ? "letzten" : $"{(tag.Day - 1) / 7 + 1}.")} {wochentag} im Monat",
            Takt.Jahr => $"Jedes Jahr am {tag.Day}. {Monatsnamen[tag.Month - 1]}",
            _ => $"{(s.Takt == Takt.Monat ? "Jeden Monat" : Takttext(s.Takt))} am {tag.Day}.{(tag.Day > 28 ? " oder am letzten Tag" : "")}",
        };
    }

    /// <returns>Name des Feiertags oder Urlaubs, oder null.</returns>
    public string? Frei(DateOnly tag) => zeiten.Frei(tag);

    public TimeOnly Uhrzeit(DateTime utc) => TimeOnly.FromDateTime(Ortszeit(utc));

    public static DateOnly Montag(DateOnly tag) => tag.AddDays(-((int)tag.DayOfWeek + 6) % 7);

    /// <summary>Nur Stunde und Minute, in Ortszeit.</summary>
    public string Uhr(DateTime utc) => Ortszeit(utc).ToString("HH:mm", Deutsch);

    /// <summary>Heute 10:00, Morgen 10:00 oder Di. 29.12. 10:00.</summary>
    public string Terminzeit(DateTime utc) {
        var tag = Tag(utc);
        return $"{(tag == Heute ? "Heute" : tag == Heute.AddDays(1) ? "Morgen" : $"{Wochentag(tag)[..2]}. {(tag.Year == Heute.Year ? Kurzdatum(tag) : Datum(tag))}")} {Uhr(utc)}";
    }

    public string Terminlang(DateTime utc) => $"{Wochentag(Tag(utc))}, {Datum(Tag(utc))}, um {Uhr(utc)} Uhr";

    /// <summary>Was der Kunde in seiner Meldung liest.</summary>
    public string Terminhinweis(DateTime utc, Terminart art) => $"Termin am {Terminlang(utc)} ({Terminarttext(art) switch { "Vor Ort" => "vor Ort", "Telefon" => "telefonisch", _ => "per Fernwartung" }}).";

    public static string Terminarttext(Terminart art) => art switch {
        Terminart.VorOrt => "Vor Ort",
        Terminart.Fernwartung => "Fernwartung",
        _ => "Telefon",
    };

    /// <summary>Farbe und Text, mit denen ein Termin im Leitstand steht.</summary>
    public (string? Art, string Text) Terminstand(Termin t) {
        var jetzt = Jetzt.UtcDateTime;
        var bis = (int)Math.Ceiling((t.Beginn - jetzt).TotalMinutes);
        return t.Ende <= jetzt ? ("warnung", "Vorbei, noch nicht abgehakt")
            : t.Beginn <= jetzt ? ("warnung", $"Läuft bis {Uhr(t.Ende)}")
            : t.Beginn - jetzt <= Termine.Vorlauf ? ("fehler", $"{Terminarttext(t.Art)}, in {bis} Min.")
            : (null, Terminarttext(t.Art));
    }

    /// <summary>Der nächste Arbeitstag um neun, oder der gewünschte Tag um dieselbe Zeit.</summary>
    public string Terminvorschlag(DateOnly? tag) {
        var morgens = tag?.ToDateTime(new TimeOnly(9, 0)) ?? NaechsterMorgen();
        // Heute um neun ist womöglich schon vorbei: dann die nächste volle Stunde.
        var jetzt = Ortszeit(Jetzt.UtcDateTime);
        return (tag == Heute && morgens < jetzt ? jetzt.Date.AddHours(Math.Min(23, jetzt.Hour + 1)) : morgens).ToString(EingabeFormat, CultureInfo.InvariantCulture);
    }

    public string Eingabe(DateTime utc) => Ortszeit(utc).ToString(EingabeFormat, CultureInfo.InvariantCulture);

    /// <summary>Montag, 28. Dezember</summary>
    public static string Datumlang(DateOnly tag) => $"{Wochentag(tag)}, {tag.Day}. {Monatsnamen[tag.Month - 1]}";

    public static string Monatsname(DateOnly tag) => Monatsnamen[tag.Month - 1];

    public static string Monat(DateOnly tag) => $"{Monatsnamen[tag.Month - 1]} {tag.Year}";

    /// <returns>Was an einer Zeiteingabe nicht stimmt, oder null.</returns>
    /// <param name="bisher">Beim Ändern der alte Tag: Er darf bleiben, auch wenn er schon länger her ist.</param>
    public string? ZeitPruefen(string? tag, int? minuten, string? wofuer, DateOnly? bisher = null, string? beginn = null) =>
        minuten is not (>= 1 and <= Zeiten.MinutenHoechstens) ? "Bitte 1 bis 1440 Minuten angeben."
        : Zeiten.TagLesen(tag) is not { } t || t != bisher && (t > Heute || t < Heute.AddYears(-1)) ? "Der Tag muss im letzten Jahr liegen."
        : !string.IsNullOrEmpty(beginn) && Zeiten.UhrLesen(beginn) is null ? "Die Uhrzeit stimmt nicht."
        : wofuer?.Length > Zeiten.WofuerZeichen ? "Der Text zur Zeit ist zu lang."
        : null;

    /// <summary>Beginn eines Kalendertags beim Betreuer, in UTC.</summary>
    public DateTime Tagesbeginn(DateOnly tag) => TimeZoneInfo.ConvertTimeToUtc(tag.ToDateTime(TimeOnly.MinValue), _zone);

    /// <summary>Wie lange etwas her ist, zum schnellen Einordnen: 24 Min., 2:19 Std. oder 3 Tage.</summary>
    public string Seit(DateTime utc) {
        var minuten = Math.Max(0, (int)(Jetzt.UtcDateTime - utc).TotalMinutes);
        return minuten < 60 ? $"{minuten} Min." : minuten < 24 * 60 ? Zeiten.Dauer(minuten) : minuten < 48 * 60 ? "1 Tag" : $"{minuten / (24 * 60)} Tage";
    }

    public bool Ueberfaellig(BetreuerMeldung m) => m is { Status: MeldungsStatus.Rueckruf, RueckrufUm: { } um } && um < Jetzt.UtcDateTime;

    /// <summary>Neun Uhr am nächsten Tag mit Service, freitags also am Montag.</summary>
    public DateTime NaechsterMorgen() {
        var tag = Heute.AddDays(1);
        for (var i = 0; i < 400 && zeiten.Tage.Length > 0 && !zeiten.IstServicetag(tag); i++) {
            tag = tag.AddDays(1);
        }
        return tag.ToDateTime(new TimeOnly(9, 0));
    }

    public string NaechsterMorgenText() => NaechsterMorgen() is var t && DateOnly.FromDateTime(t) is var tag && tag == Heute.AddDays(1) ? "Morgen 9:00"
        : $"{Wochentage[(int)t.DayOfWeek]}{(tag > Heute.AddDays(6) ? $" {Kurzdatum(tag)}" : "")} 9:00"; // Nach einem Urlaub sagt der Wochentag allein zu wenig.

    /// <summary>Die Knöpfe für schnelle Zusagen. Gerechnet wird beim Klick, die Seite kann schon länger offen sein.</summary>
    public DateTimeOffset? Schnellzusage(string? wann) => wann switch {
        "15" => Jetzt.AddMinutes(15),
        "60" => Jetzt.AddHours(1),
        "morgen" => new DateTimeOffset(NaechsterMorgen(), _zone.GetUtcOffset(NaechsterMorgen())),
        _ => null,
    };

    /// <summary>Vorschlag für das Zeitfeld: in einer halben Stunde, auf fünf Minuten gerundet.</summary>
    public string Rueckrufvorschlag() {
        var t = Ortszeit(Jetzt.UtcDateTime).AddMinutes(30);
        return t.AddMinutes((5 - t.Minute % 5) % 5).ToString(EingabeFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>Das Zeitfeld des Browsers kennt keine Zeitzone; gemeint ist die des Betreuers.</summary>
    public DateTimeOffset? AusEingabe(string? eingabe) =>
        DateTime.TryParseExact(eingabe, EingabeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ort) && !_zone.IsInvalidTime(ort)
            ? new DateTimeOffset(ort, _zone.GetUtcOffset(ort)) : null;

    public string Status(BetreuerMeldung m) => Status(m.Status, m.BestaetigtPer, m.RueckrufUm);

    public string Status(MeldungsStatus status, Weg? per, DateTime? rueckrufUm = null) => status switch {
        MeldungsStatus.Angekommen => "Neu",
        MeldungsStatus.Gesehen => per == Weg.Telefon ? "Per Telefon bestätigt" : "Gesehen",
        MeldungsStatus.Rueckruf => rueckrufUm is { } um ? $"Rückruf {Zeit(um)}" : "Rückruf zugesagt",
        _ => "Erledigt",
    };

    /// <summary>Rand, Farbe und Text, mit denen eine Meldung in jeder Liste steht.</summary>
    public (string? Kante, string? Art, string Text) Zeile(Listenzeile z) {
        var m = z.Meldung;
        if (m.AntwortUm is { } geantwortet) {
            return ("blau", "antwort", $"Antwort da, {Zeit(geantwortet)}");
        }
        if (Ueberfaellig(m)) {
            return ("rot", "fehler", $"Rückruf war {Zeit(m.RueckrufUm!.Value)}, seit {Seit(m.RueckrufUm.Value)} überfällig");
        }
        return m.Status switch {
            MeldungsStatus.Angekommen => m.Dringlichkeit switch {
                Dringlichkeit.Arbeitsunfaehig => ("rot", "fehler", Wartet(m)),
                Dringlichkeit.Stoert => ("gelb", "warnung", Wartet(m)),
                _ => ("blau", null, Wartet(m)),
            },
            MeldungsStatus.Erledigt => ("erledigt", null, z.Minuten > 0 ? $"Erledigt, {Zeiten.Dauer(z.Minuten)}" : "Erledigt"),
            MeldungsStatus.Gesehen when z.Gefragt => (null, null, $"{Dringlichkeitstext(m.Dringlichkeit)}, wartet auf Antwort des Kunden"),
            _ => (null, null, $"{Dringlichkeitstext(m.Dringlichkeit)}, {(z.Herkunft is { } h && m.Status == MeldungsStatus.Gesehen ? $"notiert ({Herkunftstext(h)})" : Status(m))}"),
        };
    }

    /// <summary>Die Marken einer Meldung. Die erste sagt, woran sie gerade hängt.</summary>
    /// <returns>Farbe als Klasse der Marke, null ohne, dazu der Text.</returns>
    public IReadOnlyList<(string? Art, string Text)> Marken(Listenzeile z) {
        var m = z.Meldung;
        if (m.Status == MeldungsStatus.Erledigt) {
            return [("gut", z.Minuten > 0 ? $"Erledigt, {Zeiten.Dauer(z.Minuten)}" : "Erledigt")];
        }
        var dringend = m.Dringlichkeit == Dringlichkeit.Arbeitsunfaehig;
        (string?, string) kannNicht = ("arbeitsunfaehig", Dringlichkeitstext(Dringlichkeit.Arbeitsunfaehig));
        if (m.Status == MeldungsStatus.Angekommen && m.AntwortUm is null) {
            return [dringend ? kannNicht : m.Dringlichkeit == Dringlichkeit.Stoert ? ("stoert", "Neu, stört") : ("neu", "Neu, Frage")];
        }
        (string?, string) stand = m.AntwortUm is not null ? ((string?)"neu", "Neue Antwort")
            : Ueberfaellig(m) ? ((string?)"stoert", "Rückruf überfällig")
            : m.Status == MeldungsStatus.Rueckruf ? (null, Status(m))
            : z.Gefragt ? (null, "Wartet auf Antwort des Kunden")
            : (null, z.Herkunft is null ? "In Arbeit" : "Notiert");
        return dringend ? [stand, kannNicht] : [stand];
    }

    /// <summary>Die Zeit, die bei diesem Stand zählt: wie lange jemand wartet, wann der Rückruf war, wann die Antwort kam.</summary>
    public string Wann(Listenzeile z, bool erledigtUm = false) {
        var m = z.Meldung;
        return m.AntwortUm is { } antwort ? Zeit(antwort) : Ueberfaellig(m) ? Zeit(m.RueckrufUm!.Value)
            : m.Status == MeldungsStatus.Angekommen ? $"seit {Seit(m.StatusUm)}" : Zeit(erledigtUm && m.Status == MeldungsStatus.Erledigt ? m.StatusUm : m.EingegangenUm);
    }

    private string Wartet(BetreuerMeldung m) => $"{Dringlichkeitstext(m.Dringlichkeit)}, wartet seit {Seit(m.StatusUm)}";

    /// <summary>Mit der Zahl der unbeantworteten davor, damit man sie auch am Reiter des Browsers sieht.</summary>
    public static string Titel(IReadOnlyList<Listenzeile> offene, string titel) =>
        offene.Count(z => z.Meldung.Status == MeldungsStatus.Angekommen || z.Meldung.AntwortUm is not null) is > 0 and var neue ? $"({neue}) {titel}" : titel;

    public static string Herkunftstext(Herkunft h) => h switch {
        Herkunft.Telefon => "Anruf",
        Herkunft.Mail => "E-Mail",
        _ => "Persönlich",
    };

    /// <summary>Zwei Buchstaben zum schnellen Wiederfinden, etwa "SM" für Steuerbüro Muster.</summary>
    public static string Kuerzel(string name) {
        var worte = name.Split([' ', '-', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).ToList();
        return string.Concat(worte.Select(w => char.ToUpper(w[0], Deutsch)));
    }

    /// <returns>Null bei Meldungen, die zu keinem bestimmten Computer gehören.</returns>
    public static string? Geraet(string rechner, string benutzer) => rechner.Length == 0 ? null : $"{rechner}, {benutzer}";

    /// <summary>Stunden, Minuten und Sekunden der Uhr. Das Skript zählt in derselben Form weiter.</summary>
    public static string Uhrzeit(TimeSpan dauer) => string.Create(Deutsch, $"{(int)dauer.TotalHours}:{dauer.Minutes:00}:{dauer.Seconds:00}");

    public static string Ganzzahl(double wert) => ((long)wert).ToString(Deutsch);

    public static string Dringlichkeitstext(Dringlichkeit d) => d switch {
        Dringlichkeit.Arbeitsunfaehig => "Kann nicht arbeiten",
        Dringlichkeit.Stoert => "Stört",
        _ => "Frage",
    };

    /// <summary>Die Nummer tippt der Kunde. In den Link kommen nur Ziffern und ein Plus am Anfang.</summary>
    public static string? Telefonlink(string? nummer) {
        var ziffern = string.Concat((nummer ?? "").Replace("(0)", "", StringComparison.Ordinal).Where(char.IsAsciiDigit));
        return ziffern.Length < 3 ? null : $"tel:{(nummer!.TrimStart().StartsWith('+') ? "+" : "")}{ziffern}";
    }

    public static string? Maillink(string? adresse) => Mailadresse.Gueltig(adresse) ? $"mailto:{Uri.EscapeDataString(adresse!).Replace("%40", "@", StringComparison.Ordinal)}" : null;

    internal DateTime Ortszeit(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, _zone);

    /// <summary>
    /// Der Browser führt nur das eine Skript von diesem Server aus und verbindet sich nur mit ihm. Geriete doch einmal
    /// fremder Text ungeschützt in eine Seite, bliebe er wirkungslos, denn Skripte mitten in der Seite sind verboten.
    /// </summary>
    public static async Task KoepfeSetzen(HttpContext http, RequestDelegate weiter) {
        var koepfe = http.Response.Headers;
        koepfe.ContentSecurityPolicy =
            "default-src 'none'; script-src 'self'; connect-src 'self'; style-src 'self'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
        koepfe.XContentTypeOptions = "nosniff";
        koepfe["Referrer-Policy"] = "no-referrer";
        koepfe.CacheControl = "no-store";
        // Der Browser fragt danach ein Jahr lang nie mehr unverschlüsselt. Ohne das ließe sich der erste Aufruf abfangen.
        if (http.Request.IsHttps) {
            koepfe.StrictTransportSecurity = "max-age=31536000";
        }
        await weiter(http);
        if (http.Response is { HasStarted: false, StatusCode: >= 400, ContentLength: null, ContentType: null }) {
            http.Response.ContentType = "text/plain; charset=utf-8";
            await http.Response.WriteAsync(http.Response.StatusCode switch {
                404 => "Diese Seite gibt es nicht.",
                400 => "Das Formular ist abgelaufen. Bitte die Seite neu laden.",
                403 => "Das darf nur ein Verwalter.",
                _ => "Das hat nicht geklappt.",
            });
        }
    }

    /// <summary>
    /// Kennwort und Meldungen sollen nie im Klartext durchs Netz. Seiten leiten um; die Schnittstelle lehnt ab,
    /// denn dort wäre der Schlüssel schon unterwegs gewesen, und eine Umleitung verdeckte den Fehler nur.
    /// </summary>
    public static Task NurVerschluesselt(HttpContext http, RequestDelegate weiter) {
        var (anfrage, host) = (http.Request, http.Request.Host);
        if (anfrage.IsHttps || host.Host is "localhost" or "127.0.0.1" or "[::1]") {
            return weiter(http);
        }
        if (anfrage.Path.StartsWithSegments("/api")) {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return http.Response.WriteAsJsonAsync(new FehlerAntwort("Nur über HTTPS."));
        }
        http.Response.Redirect($"https://{host.Host}{anfrage.PathBase}{anfrage.Path}{anfrage.QueryString}", permanent: false, preserveMethod: true);
        return Task.CompletedTask;
    }

    public static void Einrichten(WebApplication app) {
        app.MapRazorPages();
        foreach (var (weg, datei, art) in new[] {
            ("/uebersicht.css", "uebersicht.css", "text/css; charset=utf-8"), ("/favicon.ico", "symbol.svg", "image/svg+xml"),
            ("/sendhelp.js", "sendhelp.js", "text/javascript; charset=utf-8"), ("/diagramme.js", "diagramme.js", "text/javascript; charset=utf-8"), ("/chart.js", "chart.js", "text/javascript; charset=utf-8"),
        }) {
            app.MapGet(weg, () => Results.Stream(typeof(Ansicht).Assembly.GetManifestResourceStream(datei)!, art));
        }
        app.MapGet("/live", async (string? marke, Live live, HttpContext http) => Results.Text(await live.Warten(marke, http.RequestAborted))).RequireAuthorization();
        app.MapGet("/zeiten.csv", (string? monat, long? kunde, bool? offen, Zeiten zeiten) => offen is true
            ? Results.File(Zeiten.AlsCsv(zeiten.NichtAbgerechnet(kunde)), "text/csv; charset=utf-8", "zeiten-offen.csv")
            : Zeiten.TagLesen(monat + "-01") is { } tag
            ? Results.File(Zeiten.AlsCsv(zeiten.Monat(tag, kunde)), "text/csv; charset=utf-8", $"zeiten-{monat}.csv")
            : Results.NotFound()).RequireAuthorization();
        app.MapGet("/termin/{id:long}.ics", (long id, bool? reihe, Termine termine) => termine.Lesen(id) is { } t
            ? Results.File(reihe is true && t.SerieId is { } serie ? termine.AlsKalender(termine.DerReihe(serie)) : termine.AlsKalender(t),
                "text/calendar; charset=utf-8", reihe is true ? "termine.ics" : "termin.ics")
            : Results.NotFound()).RequireAuthorization();
        app.MapGet("/meldung/{id:guid}/bild", (Guid id, Meldungen meldungen) =>
            meldungen.Bild(id) is { } bild ? Results.Bytes(bild.Daten, bild.Typ) : Results.NotFound()).RequireAuthorization();
    }
}
