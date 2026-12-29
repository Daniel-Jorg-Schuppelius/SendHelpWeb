using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class MeldungenModel(Meldungen meldungen, Kunden kunden, Ansicht ansicht) : PageModel {
    public const int SucheZeichen = 200;
    private const string Merker = "Suche";

    public bool Alle { get; private set; }
    public bool Gesucht { get; private set; }
    public string? Suche { get; private set; }
    public Kunde? Kunde { get; private set; }
    public DateOnly? Woche { get; private set; }
    public MeldungsStatus? Status { get; private set; }
    public Dringlichkeit? Dringlichkeit { get; private set; }
    public IReadOnlyList<Kunde> Kunden { get; private set; } = [];
    public bool Gefiltert => Kunde is not null || Dringlichkeit is not null || Woche is not null;
    public IReadOnlyList<Listenzeile> Liste { get; private set; } = [];

    public IActionResult OnGet(bool alle, long? kunde, bool gesucht, string? woche, MeldungsStatus? status, Dringlichkeit? dringlichkeit) {
        if (kunde is { } id && (Kunde = kunden.Lesen(id)) is null || woche is not null && (Woche = Zeiten.TagLesen(woche)) is not { Year: > 2000 and < 9000 }) {
            return NotFound();
        }
        Suche = gesucht ? TempData.Peek(Merker) as string : null;
        Gesucht = Suche is not null;
        Status = !Gesucht && status is { } s && Enum.IsDefined(s) ? s : null;
        Dringlichkeit = dringlichkeit is { } d && Enum.IsDefined(d) ? d : null;
        Alle = (alle && Status is null) || Gesucht;
        Kunden = kunden.Liste();
        Liste = meldungen.Liste(!Alle && Status is not MeldungsStatus.Erledigt, kunde, Suche, Woche is { } tag ? (ansicht.Tagesbeginn(tag), ansicht.Tagesbeginn(tag.AddDays(7))) : null,
            dringlichkeit: Dringlichkeit, status: Status);
        return Page();
    }

    public IActionResult OnPost(string? suche, long? kunde, Dringlichkeit? dringlichkeit) {
        if (string.IsNullOrWhiteSpace(suche)) {
            TempData.Remove(Merker);
            return RedirectToPage(new { kunde, dringlichkeit });
        }
        TempData[Merker] = suche.Trim() is { Length: > SucheZeichen } lang ? lang[..SucheZeichen] : suche.Trim();
        return RedirectToPage(new { kunde, dringlichkeit, gesucht = true });
    }
}
