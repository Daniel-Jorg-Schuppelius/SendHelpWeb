using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Die Schlüssel fremder Programme: anlegen, sperren, erneuern.</summary>
public sealed class AnbindungenModel(Anbindungen anbindungen, Bestaetigung bestaetigung, Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<AnbindungZeile> Liste { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }
    public string? Name { get; private set; }
    public bool NeuOffen { get; private set; }

    public void OnGet() => Liste = anbindungen.Liste();

    public IActionResult OnPostAnbindung(string? name, string? code) {
        Name = name = name?.Trim() ?? "";
        // Eine Anbindung liest dauerhaft Zeiten und Kunden und ändert Stammdaten, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (anbindungen.Liste().Exists(a => a.Name == name)) {
            Fehler = $"Die Anbindung „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", anbindungen.Anlegen(name), "Er wird nur jetzt angezeigt. Trag ihn im anderen Programm ein, etwa im Plugin von workDiary.");
            aenderungen.Von(User, "Programm angebunden", name);
            Name = null;
        }
        NeuOffen = Fehler is not null;
        OnGet();
        return Page();
    }

    public IActionResult OnPostAnbindungSperren(long id, bool sperren) {
        var name = anbindungen.Liste().Find(a => a.Id == id)?.Name;
        anbindungen.Sperren(id, sperren);
        if (name is not null) {
            aenderungen.Von(User, sperren ? "Anbindung gesperrt" : "Anbindung freigegeben", name);
        }
        return RedirectToPage();
    }

    public IActionResult OnPostAnbindungName(long id, string? name) {
        var alt = anbindungen.Liste().Find(a => a.Id == id)?.Name;
        if ((Fehler = anbindungen.Umbenennen(id, name)) is null) {
            aenderungen.Von(User, "Anbindung umbenannt", $"{alt} heißt jetzt {name?.Trim()}");
            return RedirectToPage();
        }
        OnGet();
        return Page();
    }

    public IActionResult OnPostAnbindungSchluessel(long id, string? code) {
        if (anbindungen.Liste().Find(a => a.Id == id)?.Name is not { } name) {
            return NotFound();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && anbindungen.SchluesselErneuern(id) is { } schluessel) {
            Neu = new Einmalig($"Neuer Schlüssel für {name}", schluessel, "Er wird nur jetzt angezeigt. Trag ihn im anderen Programm ein; der bisherige gilt nicht mehr.");
            aenderungen.Von(User, "Schlüssel einer Anbindung erneuert", name);
        }
        OnGet();
        return Page();
    }
}
