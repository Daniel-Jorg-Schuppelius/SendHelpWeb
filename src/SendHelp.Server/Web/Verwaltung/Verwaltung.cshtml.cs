using SendHelp.Server.Alarm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Die erste Seite der Verwaltung: ob alles bereitsteht, was es gibt und was zuletzt geändert wurde.</summary>
public sealed class VerwaltungModel(
    Empfaengerzugaenge empfaenger, Anbindungen anbindungen, Anmeldung anmeldung, Betrieb betrieb, Alarmspeicher speicher, Bestaetigung bestaetigung, ITelefon telefon, IMailversand mail,
    Datenbank datenbank, Kunden kunden, Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<EmpfaengerZeile> Empfaenger { get; private set; } = [];
    public IReadOnlyList<Betreuerstand> Betreuer { get; private set; } = [];
    public IReadOnlyList<AnbindungZeile> Anbindungen { get; private set; } = [];
    public IReadOnlyList<Betriebspunkt> Punkte { get; private set; } = [];
    public IReadOnlyList<Aenderung> Letzte { get; private set; } = [];
    public int Kunden { get; private set; }
    public int Computer { get; private set; }
    public int Gesperrte { get; private set; }
    public bool AnrufMoeglich => telefon.Eingerichtet;
    public bool MailMoeglich => mail.Eingerichtet;
    public string? Getestet { get; private set; }
    public string? Fehler { get; private set; }

    public bool Verbunden(EmpfaengerZeile e) => betrieb.Verbunden(e);

    public void OnGet(string? getestet) {
        Getestet = getestet;
        Empfaenger = empfaenger.Liste();
        Betreuer = anmeldung.Uebersicht();
        Anbindungen = anbindungen.Liste();
        Punkte = betrieb.Pruefen();
        Letzte = aenderungen.Liste(hoechstens: 6);
        var computer = kunden.Computeruebersicht();
        (Kunden, Computer, Gesperrte) = (kunden.Liste().Count, computer.Count, computer.Count(c => c.Gesperrt));
    }

    /// <summary>
    /// Die ganze Datenbank als Datei, in sich stimmig und geprüft. Sie enthält alles, auch die Geheimnisse der Betreuer,
    /// deshalb nur mit frischem Einmalcode.
    /// </summary>
    public IActionResult OnPostSicherung(string? code) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            // Neben der Datenbank und nicht im Ordner für Vorläufiges: Dort könnten andere Benutzer des Rechners mitlesen.
            var datei = Path.Combine(Path.GetDirectoryName(datenbank.Pfad)!, $"abruf-{Guid.NewGuid():n}.db");
            try {
                aenderungen.Von(User, "Sicherung heruntergeladen"); // Vorher, damit es in der Kopie schon steht.
                datenbank.SichernNach(datei);
                var inhalt = new FileStream(datei, FileMode.Open, FileAccess.Read, FileShare.Delete, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                return File(inhalt, "application/octet-stream", $"sendhelp-{betrieb.Jetzt:yyyyMMdd-HHmmss}.db");
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Fehler = $"Die Sicherung ist gescheitert: {e.Message}";
                try {
                    System.IO.File.Delete(datei); // Sonst bliebe eine vollständige Kopie liegen, die keine Löschfrist kennt.
                } catch (Exception weg) when (weg is IOException or UnauthorizedAccessException) {
                    // Räumt der nächste Start des Dienstes weg.
                }
            }
        }
        OnGet(null);
        return Page();
    }

    public IActionResult OnPostTesten(string? art) {
        if (art is not ("anruf" or "mail")) {
            return BadRequest();
        }
        speicher.TestWuenschen(art, betrieb.Jetzt);
        return RedirectToPage(new { getestet = art });
    }
}
