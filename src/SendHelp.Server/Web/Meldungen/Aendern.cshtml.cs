using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Korrigiert eine Meldung nachträglich: Dringlichkeit, bei selbst notierten auch Kunde und Computer. Und löscht sie einzeln.</summary>
public sealed class MeldungAendernModel(Meldungen meldungen, Kunden kunden, Anmeldung anmeldung, Kategorien kategorien, Aenderungen aenderungen, Bestaetigung bestaetigung) : PageModel {
    public IReadOnlyList<Kategorie> Kategorien { get; private set; } = [];

    /// <summary>Die anderen offenen Meldungen desselben Kunden, in denen diese aufgehen kann.</summary>
    public IReadOnlyList<Listenzeile> Andere { get; private set; } = [];
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    public long? Zustaendig { get; private set; }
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
        (Betreuer, Zustaendig) = (anmeldung.Liste(), meldungen.Zustaendig(id));
        Kategorien = kategorien.Liste();
        Andere = e.GehoertZu is not null ? [] : [.. meldungen.Liste(nurOffene: true, e.KundeId).Where(z => z.Meldung.Id != id && z.GehoertZu is null)];
        if (Eigene) {
            Kunden = [.. kunden.Liste().Select(k => (k, (IReadOnlyList<Computer>)kunden.Computer(k.Id)))];
            Wo = Kunden.SelectMany(k => k.Computer).Any(c => c.Id == e.PlatzId) ? $"c{e.KundeId}-{e.PlatzId}" : $"k{e.KundeId}";
        }
        return Page();
    }

    public IActionResult OnPost(Guid id, Dringlichkeit? dringlichkeit, string? wo, string? text, long? zustaendig, bool mitZustaendig = false, long? kategorie = null, bool mitKategorie = false) {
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
        // Nur wenn das Feld auf der Seite stand: Sonst nähme ein Formular ohne es die Meldung allen weg.
        if (mitZustaendig && zustaendig != Zustaendig) {
            meldungen.ZustaendigSetzen(id, zustaendig);
        }
        if (mitKategorie && kategorie != Einzelheiten.KategorieId) {
            meldungen.KategorieSetzen(id, kategorie);
        }
        return RedirectToPage("/Meldungen/Meldung", new { id });
    }

    /// <summary>Diese Meldung geht in einer anderen desselben Kunden auf, siehe <see cref="Meldungen.Zusammenfuehren"/>.</summary>
    public IActionResult OnPostZusammen(Guid id, Guid? ziel) {
        if (OnGet(id) is NotFoundResult nichts) {
            return nichts;
        }
        if (ziel is not { } andere) {
            Fehler = "Bitte die Meldung wählen, zu der diese gehört.";
            return Page();
        }
        if ((Fehler = meldungen.Zusammenfuehren(id, andere, User.Betreuer())) is not null) {
            return Page();
        }
        return RedirectToPage("/Meldungen/Meldung", new { id = andere });
    }

    public IActionResult OnPostLoeschen(Guid id, string? code) {
        if (OnGet(id) is NotFoundResult nichts) {
            return nichts;
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is not null) {
            return Page();
        }
        meldungen.Loeschen(id);
        aenderungen.Von(User, "Meldung gelöscht", $"{Einzelheiten.Meldung.Kunde}, eingegangen {Einzelheiten.Meldung.EingegangenUm:dd.MM.yyyy} UTC");
        return Redirect("/leitstand");
    }
}
