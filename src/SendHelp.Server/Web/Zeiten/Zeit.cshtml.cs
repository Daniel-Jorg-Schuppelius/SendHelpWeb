using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class ZeitModel(Zeiten zeiten, Ansicht ansicht) : PageModel {
    public Zeiteintrag Eintrag { get; private set; } = null!;
    public string Zurueck { get; private set; } = "/zeiten";
    public string? Fehler { get; private set; }
    public string? Tag { get; private set; }
    public int? Minuten { get; private set; }
    public string? Wofuer { get; private set; }
    public string? Beginn { get; private set; }

    public IActionResult OnGet(long id, string? zurueck) {
        if (zeiten.Eintrag(id) is not { } z) {
            return NotFound();
        }
        (Eintrag, Tag, Minuten, Wofuer, Beginn) = (z, Zeiten.Tagestext(z.Tag), z.Minuten, z.Wofuer, Zeiten.Uhrtext(z.Beginn));
        Zurueck = Url.IsLocalUrl(zurueck) ? zurueck! : $"/zeiten?monat={ZeitenModel.Kurz(z.Tag)}";
        return Page();
    }

    public IActionResult OnPost(long id, string? tag, int? minuten, string? wofuer, string? beginn, string? zurueck) {
        if (OnGet(id, zurueck) is NotFoundResult nichts) {
            return nichts;
        }
        Fehler = ansicht.ZeitPruefen(tag, minuten, wofuer, Eintrag.Tag, beginn);
        if (Fehler is null && !zeiten.Aendern(id, Zeiten.TagLesen(tag)!.Value, minuten!.Value, wofuer, Zeiten.UhrLesen(beginn))) {
            Fehler = "Der Eintrag ist schon abgerechnet.";
        }
        if (Fehler is null) {
            return LocalRedirect(Zurueck);
        }
        (Tag, Minuten, Wofuer, Beginn) = (tag, minuten, wofuer, beginn);
        return Page();
    }

    public IActionResult OnPostLoeschen(long id, string? zurueck) {
        if (OnGet(id, zurueck) is NotFoundResult nichts) {
            return nichts;
        }
        if (!zeiten.Loeschen(id)) {
            Fehler = "Der Eintrag ist schon abgerechnet.";
            return Page();
        }
        return LocalRedirect(Zurueck);
    }

    /// <summary>Nimmt "abgerechnet" zurück und bleibt auf der Seite, denn meist soll danach etwas geändert werden.</summary>
    public IActionResult OnPostOeffnen(long id, string? zurueck) {
        zeiten.Abrechnen([id], null);
        return RedirectToPage(new { id, zurueck });
    }
}
