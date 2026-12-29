using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <param name="Fremde">Aus angebundenen Programmen, nur zum Ansehen.</param>
public sealed record Kalendertag(DateOnly Tag, IReadOnlyList<Termin> Termine, IReadOnlyList<Listenzeile> Rueckrufe, IReadOnlyList<Fremdtermin> Fremde) {
    public int Anzahl => Termine.Count + Rueckrufe.Count + Fremde.Count;
}

public sealed class TermineModel(Termine termine, Fremdtermine fremde, Meldungen meldungen, Ansicht ansicht) : PageModel {
    public DateOnly Montag { get; private set; }
    public IReadOnlyList<Kalendertag> Tage { get; private set; } = [];

    public IActionResult OnGet(string? woche) {
        if (woche is not null && Zeiten.TagLesen(woche) is not { Year: > 2000 and < 9000 }) {
            return NotFound();
        }
        Montag = Ansicht.Montag(Zeiten.TagLesen(woche) ?? ansicht.Heute);
        var liste = termine.Zwischen(ansicht.Tagesbeginn(Montag), ansicht.Tagesbeginn(Montag.AddDays(7)));
        var andere = fremde.Zwischen(ansicht.Tagesbeginn(Montag), ansicht.Tagesbeginn(Montag.AddDays(7)));
        var rueckrufe = meldungen.Liste(nurOffene: true).Where(z => z.Meldung is { Status: MeldungsStatus.Rueckruf, RueckrufUm: not null }).ToList();
        Tage = [.. Enumerable.Range(0, 7).Select(i => Montag.AddDays(i)).Select(tag => new Kalendertag(tag,
            [.. liste.Where(t => ansicht.Tag(t.Beginn) == tag)],
            [.. rueckrufe.Where(z => ansicht.Tag(z.Meldung.RueckrufUm!.Value) == tag).OrderBy(z => z.Meldung.RueckrufUm)],
            [.. andere.Where(f => ansicht.Tag(f.Beginn) == tag)]))
            // Das Wochenende steht nur da, wenn dort etwas liegt.
            .Where(t => t.Tag.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) || t.Tag == ansicht.Heute || t.Anzahl > 0)];
        return Page();
    }
}
