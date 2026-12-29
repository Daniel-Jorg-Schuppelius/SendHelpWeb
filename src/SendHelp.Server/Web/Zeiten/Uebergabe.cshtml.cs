using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Bereitet noch nicht abgerechnete Zeiten für workDiary auf.</summary>
public sealed class UebergabeModel(Uebergabe uebergabe, Zeiten zeiten, Kunden kunden, Ansicht ansicht) : PageModel {
    public DateOnly? Monat { get; private set; }
    public long? Kunde { get; private set; }
    public string? Mail { get; private set; }
    public string? Fehler { get; private set; }
    public int? Fertig { get; private set; }
    public IReadOnlyList<Uebergabezeile> Zeilen { get; private set; } = [];
    public IReadOnlyDictionary<long, string> Projekte { get; private set; } = new Dictionary<long, string>();

    public string Auswahl => (Monat is { } m ? $"?monat={ZeitenModel.Kurz(m)}" : "?offen=true") + (Kunde is { } k ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"&kunde={k}") : "");

    public IActionResult OnGet(string? monat, long? kunde, int? fertig) {
        if (!string.IsNullOrEmpty(monat) && Zeiten.TagLesen(monat + "-01") is not { Year: > 2000 and < 9000 }) {
            return NotFound();
        }
        (Monat, Kunde, Fertig, Mail) = (Zeiten.TagLesen(monat + "-01"), kunde, fertig, uebergabe.Mail);
        Zeilen = uebergabe.Planen([.. (Monat is { } m ? zeiten.Monat(m, kunde) : zeiten.NichtAbgerechnet(kunde)).Where(z => z.AbgerechnetUm is null)]);
        Projekte = kunden.Projekte();
        return Page();
    }

    public IActionResult OnPostZuordnung(string? monat, long? kunde, string? mail, Dictionary<long, string?> projekt) {
        mail = mail?.Trim() ?? "";
        if (mail.Length > 0 && !Vertrag.Mailadresse.Gueltig(mail) || projekt.Values.Any(p => p?.Length > KundenGrenzen.Projekt)) {
            Fehler = mail.Length > 0 && !Vertrag.Mailadresse.Gueltig(mail) ? "Die E-Mail-Adresse stimmt nicht." : "Ein Projekt ist zu lang.";
            return OnGet(monat, kunde, null);
        }
        uebergabe.Mail = mail;
        foreach (var (id, wert) in projekt) {
            kunden.ProjektSetzen(id, wert);
        }
        return RedirectToPage(new { monat, kunde });
    }

    /// <param name="ids">Genau die gezeigten. Was inzwischen dazukam, bleibt für das nächste Mal.</param>
    public IActionResult OnPostDatei(string? monat, long? kunde, string? ids) {
        var liste = Gezeigte(ids);
        if (uebergabe.Mail is null || liste.Count == 0) {
            Fehler = liste.Count == 0 ? "Davon ist nichts mehr offen." : "Trag zuerst ein, mit welcher E-Mail-Adresse du in workDiary geführt wirst.";
            return OnGet(monat, kunde, null);
        }
        return File(uebergabe.Datei(liste), "text/csv; charset=utf-8", $"workdiary-{Zeiten.Tagestext(ansicht.Heute)}.csv");
    }

    public IActionResult OnPostFertig(string? monat, long? kunde, string? ids) {
        var liste = Gezeigte(ids);
        zeiten.Abrechnen(liste.Select(z => z.Id), ansicht.Jetzt.UtcDateTime);
        return RedirectToPage(new { monat, kunde, fertig = liste.Count });
    }

    private List<Zeiteintrag> Gezeigte(string? ids) {
        var nummern = (ids ?? "").Split(',').Select(t => long.TryParse(t, out var nr) ? nr : 0).ToHashSet();
        return zeiten.NichtAbgerechnet().FindAll(z => nummern.Contains(z.Id));
    }
}
