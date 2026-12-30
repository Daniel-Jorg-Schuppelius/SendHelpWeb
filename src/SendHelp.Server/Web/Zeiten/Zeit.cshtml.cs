using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class ZeitModel(Zeiten zeiten, Kunden kunden, Anmeldung anmeldung, Ansicht ansicht) : PageModel {
    public IReadOnlyList<Kunde> Kunden { get; private set; } = [];
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    public long Kunde { get; private set; }
    public long? Wer { get; private set; }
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
        (Kunden, Betreuer, Kunde, Wer) = (kunden.Liste(), anmeldung.Liste(), z.KundeId, z.BetreuerId);
        Zurueck = Url.IsLocalUrl(zurueck) ? zurueck! : $"/zeiten?monat={ZeitenModel.Kurz(z.Tag)}";
        return Page();
    }

    /// <param name="kunde">Fehlt er, bleibt der Eintrag beim bisherigen Kunden und Betreuer.</param>
    public IActionResult OnPost(long id, string? tag, int? minuten, string? wofuer, string? beginn, string? zurueck, long? kunde, long? wer) {
        if (OnGet(id, zurueck) is NotFoundResult nichts) {
            return nichts;
        }
        Fehler = ansicht.ZeitPruefen(tag, minuten, wofuer, Eintrag.Tag, beginn);
        if (Fehler is null && kunde is { } neu && (neu != Eintrag.KundeId || wer != Eintrag.BetreuerId)) {
            Fehler = zeiten.Aendern(id, Zeiten.TagLesen(tag)!.Value, minuten!.Value, wofuer, Zeiten.UhrLesen(beginn), neu, wer);
        } else if (Fehler is null && !zeiten.Aendern(id, Zeiten.TagLesen(tag)!.Value, minuten!.Value, wofuer, Zeiten.UhrLesen(beginn))) {
            Fehler = "Der Eintrag ist schon abgerechnet.";
        }
        if (Fehler is null) {
            return LocalRedirect(Zurueck);
        }
        (Tag, Minuten, Wofuer, Beginn, Kunde, Wer) = (tag, minuten, wofuer, beginn, kunde ?? Kunde, kunde is null ? Wer : wer);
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
