using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Ein Monat oder alles, was noch nicht abgerechnet ist.</summary>
public sealed class ZeitenModel(Zeiten zeiten, Kunden kunden, Ansicht ansicht) : PageModel {
    public DateOnly Monat { get; private set; }
    public bool Offen { get; private set; }
    public long? Kunde { get; private set; }
    public bool IstAktuell => Monat.AddMonths(1) > ansicht.Heute;
    public IReadOnlyList<Zeiteintrag> Liste { get; private set; } = [];
    public IReadOnlyList<Kunde> Kunden { get; private set; } = [];

    /// <summary>Jeder Tag des Monats, damit auch die Lücken zu sehen sind.</summary>
    public IReadOnlyList<Punkt> JeTag => [.. Enumerable.Range(0, DateTime.DaysInMonth(Monat.Year, Monat.Month)).Select(Monat.AddDays)
        .Select(tag => new Punkt($"{tag.Day}", $"{Ansicht.Wochentag(tag)}, {Ansicht.Kurzdatum(tag)}", Liste.Where(z => z.Tag == tag).Sum(z => z.Minuten)))];

    public static string Kurz(DateOnly monat) => Zeiten.Tagestext(monat)[..7];

    /// <summary>Die Auswahl, wie sie in Adressen steht.</summary>
    public string Auswahl(DateOnly? monat, bool offen, long? kunde) =>
        (offen ? "?offen=true" : $"?monat={Kurz(monat ?? Monat)}") + (kunde is { } k ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"&kunde={k}") : "");

    public IActionResult OnGet(string? monat, bool offen, long? kunde) {
        if (monat is not null && Zeiten.TagLesen(monat + "-01") is not { Year: > 2000 and < 9000 }) {
            return NotFound();
        }
        (Offen, Kunde, Kunden) = (offen, kunde, kunden.Liste());
        Monat = Zeiten.TagLesen(monat + "-01") ?? new DateOnly(ansicht.Heute.Year, ansicht.Heute.Month, 1);
        Liste = offen ? zeiten.NichtAbgerechnet(kunde) : zeiten.Monat(Monat, kunde);
        return Page();
    }

    /// <param name="gruppe">Alle gezeigten Einträge eines Kunden. Was erst später dazukam, bleibt so offen.</param>
    /// <param name="wieder">Ebenso, aber um "abgerechnet" zurückzunehmen.</param>
    /// <param name="id">Sonst die angehakten.</param>
    public IActionResult OnPostAbrechnen(string? gruppe, string? wieder, long[] id, string? monat, bool offen, long? kunde) {
        zeiten.Abrechnen((wieder ?? gruppe)?.Split(',').Select(t => long.TryParse(t, out var nr) ? nr : 0) ?? id, wieder is null ? ansicht.Jetzt.UtcDateTime : null);
        return RedirectToPage(new { monat = offen ? null : monat, offen = offen ? "true" : null, kunde });
    }
}
