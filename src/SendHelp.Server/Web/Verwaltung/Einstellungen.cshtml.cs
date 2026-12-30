using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SendHelp.Server.Alarm;

namespace SendHelp.Server.Web;

/// <summary>Was sonst nur in der Einstellungsdatei stünde: Anruf, E-Mail, Löschfristen, Grenzwerte und die eigene Adresse.</summary>
public sealed class EinstellungenModel(
    Betriebseinstellungen speicher, Anrufeinstellungen anruf, Maileinstellungen mail, Loeschfristen fristen, Grenzwerte grenzen,
    Servicezeiten zeiten, Bestaetigung bestaetigung, IConfiguration konfiguration, Aenderungen aenderungen) : PageModel {
    public Anrufeinstellungen Anruf => anruf;
    public Maileinstellungen Mail => mail;
    public Loeschfristen Fristen { get; private set; } = fristen;
    public Grenzwerte Grenzen { get; private set; } = grenzen;
    public string Adresse { get; private set; } = speicher.Adresse;

    /// <summary>Was nur die Einstellungsdatei bestimmt, zum Nachlesen.</summary>
    public IReadOnlyList<(string Name, string Wert)> NurDatei => [
        ("Datenbank", konfiguration["Datenbank"] ?? "daten/sendhelp.db"),
        ("Lauscht auf", konfiguration["Urls"] ?? "http://localhost:5000"),
        ("Vertraute Proxys", konfiguration.GetSection("VertrauteProxys").Get<string[]>() is { Length: > 0 } proxys ? string.Join(", ", proxys) : "keine"),
        ("Zeitzone", zeiten.Zeitzone),
        ("Ansage am Telefon", anruf.Piper.Length > 0 ? $"Piper ({anruf.Piper})" : "pico2wave"),
    ];

    public string? Fehler { get; private set; }
    public string? Gespeichert { get; private set; }

    public void OnGet(string? gespeichert) => Gespeichert = gespeichert;

    public IActionResult OnPostAnruf(string? sipServer, string? benutzer, string? kennwort, string? nummer, DayOfWeek? testtag, string? testzeit, string? code) =>
        Speichern(code, "anruf", () => speicher.AnrufSpeichern(sipServer, benutzer, kennwort, nummer, testtag, Zeiten.UhrLesen(testzeit)));

    public IActionResult OnPostMail(string? an, string? von, string? server, int? port, string? benutzer, string? kennwort, bool verschluesselt, string? code) =>
        Speichern(code, "mail", () => speicher.MailSpeichern(an, von, server, port, benutzer, kennwort, verschluesselt));

    public IActionResult OnPostFristen(
        int bildHoechstens, int diagnose, int diagnoseHoechstens, int meldung, int arbeitsplatz, int zeit, int termin, int zugriff, string? code) {
        Fristen = new Loeschfristen {
            BildHoechstens = bildHoechstens, Diagnose = diagnose, DiagnoseHoechstens = diagnoseHoechstens, Meldung = meldung,
            Arbeitsplatz = arbeitsplatz, Zeit = zeit, Termin = termin, Zugriff = zugriff,
        };
        return Speichern(code, "fristen", () => speicher.FristenSpeichern(Fristen));
    }

    public IActionResult OnPostGrenzen(
        int arbeitsplaetzeJeKunde, int alarmeJeArbeitsplatz, int antwortenJeArbeitsplatz, int alarmeJeKunde, int registrierungenJeMinute, string? code) {
        Grenzen = new Grenzwerte {
            ArbeitsplaetzeJeKunde = arbeitsplaetzeJeKunde, AlarmeJeArbeitsplatz = alarmeJeArbeitsplatz, AntwortenJeArbeitsplatz = antwortenJeArbeitsplatz,
            AlarmeJeKunde = alarmeJeKunde, RegistrierungenJeMinute = registrierungenJeMinute,
        };
        return Speichern(code, "grenzen", () => speicher.GrenzenSpeichern(Grenzen));
    }

    public IActionResult OnPostAdresse(string? adresse, string? code) {
        Adresse = adresse ?? "";
        return Speichern(code, "adresse", () => speicher.AdresseSpeichern(adresse));
    }

    /// <summary>
    /// Wer hier ändert, bestimmt, wen der Dienst anruft, wohin Alarmmails gehen und wann Daten verschwinden.
    /// Deshalb reicht die Sitzung allein nicht.
    /// </summary>
    private IActionResult Speichern(string? code, string stelle, Func<string?> speichern) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && (Fehler = speichern()) is null) {
            aenderungen.Von(User, "Einstellungen geändert", stelle switch { "anruf" => "Anruf", "mail" => "E-Mail", "fristen" => "Löschfristen", "grenzen" => "Grenzwerte", _ => "Adresse der Webübersicht" });
            return RedirectToPage(null, null, new { gespeichert = stelle }, stelle);
        }
        return Page();
    }
}
