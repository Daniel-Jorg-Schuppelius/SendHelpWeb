using SendHelp.Server.Alarm;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class VerwaltungModel(
    Empfaengerzugaenge empfaenger, Anbindungen anbindungen, Anmeldung anmeldung, Betrieb betrieb, Alarmspeicher speicher, Bestaetigung bestaetigung, ITelefon telefon, IMailversand mail, Datenbank datenbank) : PageModel {
    public IReadOnlyList<EmpfaengerZeile> Empfaenger { get; private set; } = [];
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    public IReadOnlyList<AnbindungZeile> Anbindungen { get; private set; } = [];
    public IReadOnlyList<Betriebspunkt> Punkte { get; private set; } = [];
    public bool AnrufMoeglich => telefon.Eingerichtet;
    public bool MailMoeglich => mail.Eingerichtet;
    public string? Getestet { get; private set; }
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    public bool Verbunden(EmpfaengerZeile e) => betrieb.Verbunden(e);

    public void OnGet(string? getestet) {
        Getestet = getestet;
        Empfaenger = empfaenger.Liste();
        Betreuer = anmeldung.Liste();
        Anbindungen = anbindungen.Liste();
        Punkte = betrieb.Pruefen();
    }

    public IActionResult OnPostEmpfaenger(string? name, string? code) {
        name = name?.Trim() ?? "";
        // Ein Empfänger liest dauerhaft alle Meldungen mit, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (empfaenger.Liste().Exists(e => e.Name == name)) {
            Fehler = $"Den Empfänger „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", empfaenger.Anlegen(name, User.Betreuer()), "Er wird nur jetzt angezeigt. Trag ihn im Empfänger-Programm ein.");
        }
        OnGet(null);
        return Page();
    }

    public IActionResult OnPostSperren(string? name, bool sperren) {
        empfaenger.Sperren(name ?? "", sperren);
        return RedirectToPage();
    }

    public IActionResult OnPostAnbindung(string? name, string? code) {
        name = name?.Trim() ?? "";
        // Eine Anbindung liest dauerhaft Zeiten und Kunden und ändert Stammdaten, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (anbindungen.Liste().Exists(a => a.Name == name)) {
            Fehler = $"Die Anbindung „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", anbindungen.Anlegen(name), "Er wird nur jetzt angezeigt. Trag ihn im anderen Programm ein, etwa im Plugin von workDiary.");
        }
        OnGet(null);
        return Page();
    }

    public IActionResult OnPostEmpfaengerName(long id, string? name) => Geaendert(empfaenger.Umbenennen(id, name));

    public IActionResult OnPostAnbindungName(long id, string? name) => Geaendert(anbindungen.Umbenennen(id, name));

    /// <summary>Wie beim Einrichten: Der neue Schlüssel liest dauerhaft mit, deshalb mit Einmalcode.</summary>
    public IActionResult OnPostEmpfaengerSchluessel(long id, string? code) => NeuerSchluessel(code, empfaenger.Liste().Find(e => e.Id == id)?.Name,
        () => empfaenger.SchluesselErneuern(id), "Er wird nur jetzt angezeigt. Trag ihn im Empfänger-Programm ein; der bisherige gilt nicht mehr.");

    public IActionResult OnPostAnbindungSchluessel(long id, string? code) => NeuerSchluessel(code, anbindungen.Liste().Find(a => a.Id == id)?.Name,
        () => anbindungen.SchluesselErneuern(id), "Er wird nur jetzt angezeigt. Trag ihn im anderen Programm ein; der bisherige gilt nicht mehr.");

    private IActionResult Geaendert(string? fehler) {
        if ((Fehler = fehler) is null) {
            return RedirectToPage();
        }
        OnGet(null);
        return Page();
    }

    private IActionResult NeuerSchluessel(string? code, string? name, Func<string?> erneuern, string hinweis) {
        if (name is null) {
            return NotFound();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && erneuern() is { } schluessel) {
            Neu = new Einmalig($"Neuer Schlüssel für {name}", schluessel, hinweis);
        }
        OnGet(null);
        return Page();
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

    public IActionResult OnPostAnbindungSperren(long id, bool sperren) {
        anbindungen.Sperren(id, sperren);
        return RedirectToPage();
    }

    /// <summary>Für wen zählt, was an diesem Empfänger erledigt wird.</summary>
    public IActionResult OnPostZuordnen(long id, long? betreuer) {
        empfaenger.Zuordnen(id, betreuer);
        return RedirectToPage();
    }

    public IActionResult OnPostTesten(string? art) {
        if (art is not ("anruf" or "mail")) {
            return BadRequest();
        }
        speicher.TestWuenschen(art, betrieb.Jetzt);
        return RedirectToPage(new { getestet = art });
    }
}
