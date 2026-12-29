using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>
/// Die Zugänge zur Webübersicht: anlegen, umbenennen, zurücksetzen und löschen. Was einen Zugang öffnet oder neu
/// vergibt, verlangt einen frischen Einmalcode, denn ein Betreuer sieht alle Meldungen aller Kunden.
/// </summary>
public sealed class BetreuerModel(Anmeldung anmeldung, Bestaetigung bestaetigung) : PageModel {
    public IReadOnlyList<Betreuerkonto> Liste { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    /// <summary>Was im Feld für den neuen Namen stand, falls etwas nicht stimmte.</summary>
    public string? Name { get; private set; }

    public long Ich => User.Betreuer();

    public void OnGet() => Liste = anmeldung.Liste();

    public IActionResult OnPostAnlegen(string? name, string? code) {
        Name = name = name?.Trim() ?? "";
        if (name.Length is 0 or > Vertrag.Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (anmeldung.Liste().Exists(b => b.Name == name)) {
            Fehler = $"Den Betreuer „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            (Neu, Name) = (Einmalig.Zugang(name, anmeldung.Anlegen(name)), null);
        }
        OnGet();
        return Page();
    }

    public IActionResult OnPostSpeichern(long id, string? name, string? mail) {
        if ((Fehler = anmeldung.Aendern(id, name, mail)) is null) {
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
        }
        OnGet();
        return Page();
    }
}
