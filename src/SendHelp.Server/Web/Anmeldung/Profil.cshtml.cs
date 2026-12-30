using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Was ein Betreuer an seinem eigenen Zugang selbst regelt, ohne die Verwaltung.</summary>
public sealed class ProfilModel(Anmeldung anmeldung, Bestaetigung bestaetigung, Aenderungen aenderungen) : PageModel {
    public Betreuerstand Ich { get; private set; } = null!;
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }
    public string? Hinweis { get; private set; }

    public IActionResult OnGet(string? hinweis = null) {
        if (anmeldung.Uebersicht().Find(b => b.Id == User.Betreuer()) is not { } ich) {
            return NotFound();
        }
        Ich = ich;
        Hinweis ??= hinweis switch { "mail" => "Gespeichert.", "andere" => "Alle anderen Sitzungen sind beendet.", _ => null };
        return Page();
    }

    public IActionResult OnPostMail(string? mail) {
        if (!string.IsNullOrWhiteSpace(mail) && !Vertrag.Mailadresse.Gueltig(mail.Trim())) {
            Fehler = "Die E-Mail-Adresse stimmt nicht.";
            return OnGet();
        }
        anmeldung.MailSetzen(User.Betreuer(), mail);
        return RedirectToPage(new { hinweis = "mail" });
    }

    public IActionResult OnPostAndere() {
        anmeldung.AndereSitzungenBeenden(User.Betreuer(), Sitzung.Lesen(HttpContext));
        return RedirectToPage(new { hinweis = "andere" });
    }

    public IActionResult OnPostKennwort(string? code) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && anmeldung.KennwortErneuern(User.Betreuer(), Sitzung.Lesen(HttpContext)) is { } kennwort) {
            Neu = new Einmalig($"Neues Kennwort für {User.Identity?.Name}", kennwort, "Es wird nur jetzt angezeigt. Das bisherige gilt nicht mehr, alle anderen Sitzungen sind beendet.");
            aenderungen.Von(User, "Eigenes Kennwort erneuert", User.Identity?.Name);
        }
        return OnGet();
    }
}
