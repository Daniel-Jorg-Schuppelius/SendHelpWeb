using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Die Empfänger-Programme der Betreuer: einrichten, zuordnen, sperren, Schlüssel erneuern.</summary>
public sealed class EmpfaengerModel(Empfaengerzugaenge empfaenger, Anmeldung anmeldung, Betrieb betrieb, Bestaetigung bestaetigung, Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<EmpfaengerZeile> Liste { get; private set; } = [];
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    /// <summary>Was im Feld für den neuen Namen stand, falls etwas nicht stimmte.</summary>
    public string? Name { get; private set; }
    public bool NeuOffen { get; private set; }

    public bool Verbunden(EmpfaengerZeile e) => betrieb.Verbunden(e);

    public void OnGet() => (Liste, Betreuer) = (empfaenger.Liste(), anmeldung.Liste());

    public IActionResult OnPostEmpfaenger(string? name, string? code) {
        Name = name = name?.Trim() ?? "";
        // Ein Empfänger liest dauerhaft alle Meldungen mit, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (empfaenger.Liste().Exists(e => e.Name == name)) {
            Fehler = $"Den Empfänger „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", empfaenger.Anlegen(name, User.Betreuer()), "Er wird nur jetzt angezeigt. Trag ihn im Empfänger-Programm ein.");
            aenderungen.Von(User, "Empfänger eingerichtet", name);
            Name = null;
        }
        NeuOffen = Fehler is not null;
        OnGet();
        return Page();
    }

    public IActionResult OnPostSperren(string? name, bool sperren) {
        if (empfaenger.Sperren(name ?? "", sperren)) {
            aenderungen.Von(User, sperren ? "Empfänger gesperrt" : "Empfänger freigegeben", name);
        }
        return RedirectToPage();
    }

    public IActionResult OnPostEmpfaengerName(long id, string? name) {
        var alt = empfaenger.Liste().Find(e => e.Id == id)?.Name;
        if ((Fehler = empfaenger.Umbenennen(id, name)) is null) {
            aenderungen.Von(User, "Empfänger umbenannt", $"{alt} heißt jetzt {name?.Trim()}");
            return RedirectToPage();
        }
        OnGet();
        return Page();
    }

    /// <summary>Wie beim Einrichten: Der neue Schlüssel liest dauerhaft mit, deshalb mit Einmalcode.</summary>
    public IActionResult OnPostEmpfaengerSchluessel(long id, string? code) {
        if (empfaenger.Liste().Find(e => e.Id == id)?.Name is not { } name) {
            return NotFound();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && empfaenger.SchluesselErneuern(id) is { } schluessel) {
            Neu = new Einmalig($"Neuer Schlüssel für {name}", schluessel, "Er wird nur jetzt angezeigt. Trag ihn im Empfänger-Programm ein; der bisherige gilt nicht mehr.");
            aenderungen.Von(User, "Schlüssel eines Empfängers erneuert", name);
        }
        OnGet();
        return Page();
    }

    /// <summary>Für wen zählt, was an diesem Empfänger erledigt wird.</summary>
    public IActionResult OnPostZuordnen(long id, long? betreuer) {
        if (empfaenger.Zuordnen(id, betreuer)) {
            var liste = empfaenger.Liste().Find(e => e.Id == id);
            aenderungen.Von(User, "Empfänger zugeordnet", $"{liste?.Name} zählt für {liste?.Betreuer ?? "niemanden"}");
        }
        return RedirectToPage();
    }
}
