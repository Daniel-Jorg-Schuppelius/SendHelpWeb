using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Was ein Betreuer an seinem eigenen Zugang selbst regelt, ohne die Verwaltung.</summary>
public sealed class ProfilModel(Anmeldung anmeldung, Bestaetigung bestaetigung, Aenderungen aenderungen) : PageModel {
    public Betreuerstand Ich { get; private set; } = null!;
    public Einmalig? Neu { get; private set; }

    /// <summary>Frisch erzeugte Wiederherstellungscodes. Sie stehen nur in dieser einen Antwort.</summary>
    public IReadOnlyList<string> Notcodes { get; private set; } = [];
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

    public IActionResult OnPostNotcodes(string? code) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Notcodes = anmeldung.NotcodesErzeugen(User.Betreuer());
            aenderungen.Von(User, "Wiederherstellungscodes erzeugt", User.Identity?.Name);
        }
        return OnGet();
    }

    /// <summary>Neues Handy: Hier gilt auch ein Wiederherstellungscode, denn das alte Geheimnis ist dann nicht mehr zur Hand.</summary>
    public IActionResult OnPostGeheimnis(string? code) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code, auchNotcode: true)) is null && anmeldung.GeheimnisErneuern(User.Betreuer(), Sitzung.Lesen(HttpContext)) is { } geheimnis) {
            var name = User.Identity?.Name ?? "";
            Neu = new Einmalig($"Neues Geheimnis für {name}", geheimnis, "Es wird nur jetzt angezeigt. Trag es in die Authenticator-App ein, von Hand oder als Adresse: "
                + $"otpauth://totp/SendHelp:{Uri.EscapeDataString(name)}?secret={geheimnis}&issuer=SendHelp . Das bisherige gilt nicht mehr, alle anderen Sitzungen sind beendet.");
            aenderungen.Von(User, "Eigene Authenticator-App neu eingerichtet", name);
        }
        return OnGet();
    }

    public IActionResult OnPostKennwort(string? code) {
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null && anmeldung.KennwortErneuern(User.Betreuer(), Sitzung.Lesen(HttpContext)) is { } kennwort) {
            Neu = new Einmalig($"Neues Kennwort für {User.Identity?.Name}", kennwort, "Es wird nur jetzt angezeigt. Das bisherige gilt nicht mehr, alle anderen Sitzungen sind beendet.");
            aenderungen.Von(User, "Eigenes Kennwort erneuert", User.Identity?.Name);
        }
        return OnGet();
    }
}
