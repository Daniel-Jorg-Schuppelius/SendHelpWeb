using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>
/// Die Zugänge zur Webübersicht: anlegen, umbenennen, zurücksetzen und löschen. Was einen Zugang öffnet oder neu
/// vergibt, verlangt einen frischen Einmalcode, denn ein Betreuer sieht alle Meldungen aller Kunden.
/// </summary>
public sealed class BetreuerModel(Anmeldung anmeldung, Bestaetigung bestaetigung, Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<Betreuerstand> Liste { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    /// <summary>Was im Feld für den neuen Namen stand, falls etwas nicht stimmte.</summary>
    public string? Name { get; private set; }

    public long Ich => User.Betreuer();

    public void OnGet() => Liste = anmeldung.Uebersicht();

    public IActionResult OnPostAnlegen(string? name, string? code, bool verwalter = false) {
        Name = name = name?.Trim() ?? "";
        if (name.Length is 0 or > Vertrag.Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (anmeldung.Liste().Exists(b => b.Name == name)) {
            Fehler = $"Den Betreuer „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            (Neu, Name) = (Einmalig.Zugang(name, anmeldung.Anlegen(name, verwalter)), null);
            aenderungen.Von(User, verwalter ? "Verwalter angelegt" : "Betreuer angelegt", name);
        }
        OnGet();
        return Page();
    }

    public IActionResult OnPostSpeichern(long id, string? name, string? mail) {
        var alt = anmeldung.Lesen(id);
        if ((Fehler = anmeldung.Aendern(id, name, mail)) is null) {
            if (anmeldung.Lesen(id) is { } neu && neu != alt) {
                aenderungen.Von(User, "Betreuer geändert", alt?.Name == neu.Name ? neu.Name : $"{alt?.Name} heißt jetzt {neu.Name}");
            }
            return RedirectToPage();
        }
        OnGet();
        return Page();
    }

    /// <summary>Neues Kennwort und neues Geheimnis, etwa nach einem verlorenen Handy. Alle Sitzungen des Betreuers enden.</summary>
    public IActionResult OnPostZuruecksetzen(long id, string? code) {
        if (anmeldung.Lesen(id) is not { } betreuer) {
            return NotFound();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = Einmalig.Zugang(betreuer.Name, anmeldung.Zuruecksetzen(betreuer.Name));
            aenderungen.Von(User, "Zugang eines Betreuers zurückgesetzt", betreuer.Name);
        }
        OnGet();
        return Page();
    }

    /// <summary>Gibt oder nimmt die Rolle des Verwalters. Sie öffnet alles, deshalb mit Einmalcode. Einer muss es immer bleiben.</summary>
    public IActionResult OnPostRolle(long id, bool verwalter, string? code) {
        if (anmeldung.Lesen(id) is not { } betreuer) {
            return NotFound();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            if (anmeldung.VerwalterSetzen(id, verwalter)) {
                aenderungen.Von(User, verwalter ? "Zum Verwalter gemacht" : "Rolle des Verwalters genommen", betreuer.Name);
                return RedirectToPage();
            }
            Fehler = "Das geht nicht: Mindestens ein Verwalter muss bleiben.";
        }
        OnGet();
        return Page();
    }

    /// <summary>Beendet alle Sitzungen eines anderen Betreuers, etwa wenn sein Browser irgendwo offen steht. Sein Zugang bleibt.</summary>
    public IActionResult OnPostAbmelden(long id) {
        if (id != Ich && anmeldung.Lesen(id) is { } betreuer) {
            anmeldung.SitzungenBeenden(betreuer.Name);
            aenderungen.Von(User, "Betreuer abgemeldet", betreuer.Name);
        }
        return RedirectToPage();
    }
}
