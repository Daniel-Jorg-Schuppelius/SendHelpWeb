using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Wann jemand da ist, welche Feiertage gelten und wann Urlaub ist.</summary>
public sealed class ServicezeitenModel(Servicezeiten zeiten, Servicespeicher speicher, Termine termine, Ansicht ansicht) : PageModel {
    public static readonly DayOfWeek[] Woche = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public IReadOnlyCollection<DayOfWeek> Tage { get; private set; } = zeiten.Tage;
    public string? Von { get; private set; } = Zeiten.Uhrtext(zeiten.Von);
    public string? Bis { get; private set; } = Zeiten.Uhrtext(zeiten.Bis);
    public string? Hinweis { get; private set; } = zeiten.Hinweis;
    public Bundesland? Land { get; private set; } = zeiten.Land;
    public (string? Von, string? Bis, string? Name) Neu { get; private set; }

    public string? Fehler { get; private set; }
    public bool Gespeichert { get; private set; }

    public string Jetzt { get; private set; } = "";
    public IReadOnlyList<(Schliesszeit Zeit, int Termine)> Schliesszeiten { get; private set; } = [];
    public IReadOnlyList<(DateOnly Tag, string Name)> Feiertage { get; private set; } = [];

    public void OnGet(bool gespeichert) => (Gespeichert, _) = (gespeichert, Laden());

    public IActionResult OnPost(DayOfWeek[] tage, string? von, string? bis, string? hinweis, Bundesland? land) {
        if ((Fehler = speicher.Speichern(tage, Zeiten.UhrLesen(von), Zeiten.UhrLesen(bis), hinweis, land is { } l && Enum.IsDefined(l) ? l : null)) is null) {
            return RedirectToPage(new { gespeichert = true });
        }
        (Tage, Von, Bis, Hinweis, Land) = (tage, von, bis, hinweis, land);
        return Laden();
    }

    public IActionResult OnPostFrei(string? von, string? bis, string? name) {
        if (!string.IsNullOrEmpty(bis) && Zeiten.TagLesen(bis) is null) {
            Fehler = "Den letzten Tag gibt es nicht.";
        } else if ((Fehler = speicher.SchliesszeitSpeichern(Zeiten.TagLesen(von), Zeiten.TagLesen(bis), name)) is null) {
            return RedirectToPage(null, null, null, "frei");
        }
        Neu = (von, bis, name);
        return Laden();
    }

    public IActionResult OnPostFreiLoeschen(long id) {
        speicher.SchliesszeitLoeschen(id);
        return RedirectToPage(null, null, null, "frei");
    }

    private PageResult Laden() {
        var jetzt = ansicht.Jetzt.UtcDateTime;
        var info = zeiten.Auskunft(jetzt);
        Jetzt = info.Besetzt ? $"Gerade ist Servicezeit, bis {Zeiten.Uhrtext(info.Bis)} Uhr."
            : $"Gerade ist keine Servicezeit{(zeiten.Frei(ansicht.Heute) is { } grund ? $" ({grund})" : "")}."
              + (info.WiederBesetztUm is { } wieder ? $" Weiter geht es am {ansicht.Terminlang(wieder)}." : "");
        // Vergangenes bleibt gespeichert, denn die Auswertung rechnet damit, steht hier aber nicht mehr im Weg.
        Schliesszeiten = [.. zeiten.Schliesszeiten.Where(s => s.Bis >= ansicht.Heute)
            .Select(s => (s, termine.Zwischen(ansicht.Tagesbeginn(s.Von), ansicht.Tagesbeginn(s.Bis.AddDays(1))).Count(t => !t.Erledigt)))];
        Feiertage = zeiten.Land is not { } land ? [] : [.. Server.Feiertage.Im(ansicht.Heute.Year, land).Concat(Server.Feiertage.Im(ansicht.Heute.Year + 1, land))
            .Where(f => f.Tag >= ansicht.Heute && f.Tag < ansicht.Heute.AddYears(1))];
        return Page();
    }
}
