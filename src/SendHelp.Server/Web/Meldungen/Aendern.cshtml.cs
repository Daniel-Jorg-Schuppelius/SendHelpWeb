using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Korrigiert eine Meldung nachträglich: Dringlichkeit, bei selbst notierten auch Kunde und Computer. Und löscht sie einzeln.</summary>
public sealed class MeldungAendernModel(Meldungen meldungen, Kunden kunden, Bestaetigung bestaetigung) : PageModel {
    public MeldungEinzelheiten Einzelheiten { get; private set; } = null!;
    public IReadOnlyList<(Kunde Kunde, IReadOnlyList<Computer> Computer)> Kunden { get; private set; } = [];
    public string? Fehler { get; private set; }

    /// <summary>Was ein Kunde mit GetHelp geschickt hat, bleibt an seinem Computer.</summary>
    public bool Eigene => Einzelheiten.Herkunft is not null;

    /// <summary>"k1" für einen Kunden, "c1-7" für dessen Computer 7.</summary>
    public string Wo { get; private set; } = "";

    public IActionResult OnGet(Guid id) {
        if (meldungen.Einzelheiten(id) is not { } e) {
            return NotFound();
        }
        Einzelheiten = e;
        if (Eigene) {
            Kunden = [.. kunden.Liste().Select(k => (k, (IReadOnlyList<Computer>)kunden.Computer(k.Id)))];
            Wo = Kunden.SelectMany(k => k.Computer).Any(c => c.Id == e.PlatzId) ? $"c{e.KundeId}-{e.PlatzId}" : $"k{e.KundeId}";
        }
        return Page();
    }

    public IActionResult OnPost(Guid id, Dringlichkeit? dringlichkeit, string? wo, string? text) {
        if (OnGet(id) is NotFoundResult nichts) {
            return nichts;
        }
        if (dringlichkeit is not { } neu || !Enum.IsDefined(neu)) {
            Fehler = "Bitte wählen, wie eilig es ist.";
            return Page();
        }
        // Der Browser zählt einen Zeilenumbruch einfach, geschickt werden zwei Zeichen.
        text = text?.ReplaceLineEndings("\n").Trim();
        if (Eigene && text is not null && text != Einzelheiten.Meldung.Text) {
            if (text.Length is 0 or > Grenzen.Text) {
                Fehler = text.Length == 0 ? "Bitte einen Text angeben." : "Der Text ist zu lang.";
                return Page();
            }
            meldungen.TextSetzen(id, text);
        }
        if (Eigene && wo != Wo) {
            if (NeuModel.WoLesen(wo) is not { } ziel || !meldungen.Umhaengen(id, ziel.Kunde, ziel.Platz)) {
                Fehler = "Diesen Kunden oder Computer gibt es nicht mehr.";
                return Page();
            }
        }
        if (neu != Einzelheiten.Meldung.Dringlichkeit) {
            meldungen.DringlichkeitSetzen(id, neu);
        }
        return RedirectToPage("/Meldungen/Meldung", new { id });
    }

    public IActionResult OnPostLoeschen(Guid id, string? code) {
        if (OnGet(id) is NotFoundResult nichts) {
            return nichts;
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is not null) {
            return Page();
        }
        meldungen.Loeschen(id);
        return Redirect("/leitstand");
    }
}
