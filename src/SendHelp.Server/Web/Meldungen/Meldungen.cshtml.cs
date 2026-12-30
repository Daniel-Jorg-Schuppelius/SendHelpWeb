using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class MeldungenModel(Meldungen meldungen, Kunden kunden, Anmeldung anmeldung, Kategorien kategorien, Aenderungen aenderungen, Ansicht ansicht) : PageModel {
    /// <summary>Im Filter: Meldungen, die noch niemand übernommen hat.</summary>
    public const long Niemand = 0;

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
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    /// <summary>Nur Meldungen dieses Betreuers, oder <see cref="Niemand"/>.</summary>
    public long? Zustaendig { get; private set; }
    public DateOnly? Von { get; private set; }
    public DateOnly? Bis { get; private set; }
    public string? Hinweis { get; private set; }
    public IReadOnlyList<Kategorie> Kategorien { get; private set; } = [];
    public long? Kategorie { get; private set; }
    public bool Gefiltert => Kunde is not null || Dringlichkeit is not null || Woche is not null || Zustaendig is not null || Von is not null || Bis is not null || Kategorie is not null;

    /// <summary>Die Auswahl als Adresse, für Reiter, Datei und den Weg zurück nach einer Sammelaktion.</summary>
    public string Adresse(MeldungsStatus? status, bool alle, string? handler = null) => "/meldungen" + QueryString.Create(new Dictionary<string, string?> {
        ["handler"] = handler, ["alle"] = alle ? "true" : null, ["status"] = status?.ToString(), ["kunde"] = Kunde?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["dringlichkeit"] = Dringlichkeit?.ToString(),
        ["woche"] = Woche is { } w ? Zeiten.Tagestext(w) : null, ["zustaendig"] = Zustaendig?.ToString(System.Globalization.CultureInfo.InvariantCulture), ["von"] = Von is { } v ? Zeiten.Tagestext(v) : null,
        ["bis"] = Bis is { } b ? Zeiten.Tagestext(b) : null, ["gesucht"] = Gesucht ? "true" : null, ["kategorie"] = Kategorie?.ToString(System.Globalization.CultureInfo.InvariantCulture),
    }.Where(p => p.Value is not null)!);
    public IReadOnlyList<Listenzeile> Liste { get; private set; } = [];

    public IActionResult OnGet(bool alle, long? kunde, bool gesucht, string? woche, MeldungsStatus? status, Dringlichkeit? dringlichkeit,
        long? zustaendig = null, string? von = null, string? bis = null, int? geaendert = null, long? kategorie = null) {
        if (kunde is { } id && (Kunde = kunden.Lesen(id)) is null || woche is not null && (Woche = Zeiten.TagLesen(woche)) is not { Year: > 2000 and < 9000 }) {
            return NotFound();
        }
        Suche = gesucht ? TempData.Peek(Merker) as string : null;
        Gesucht = Suche is not null;
        Status = !Gesucht && status is { } s && Enum.IsDefined(s) ? s : null;
        Dringlichkeit = dringlichkeit is { } d && Enum.IsDefined(d) ? d : null;
        Alle = (alle && Status is null) || Gesucht;
        Kunden = kunden.Liste();
        Betreuer = anmeldung.Liste();
        Kategorien = kategorien.Liste();
        Kategorie = kategorie is { } was && Kategorien.Any(k => k.Id == was) ? was : null;
        Zustaendig = zustaendig is { } wer && (wer == Niemand || Betreuer.Any(b => b.Id == wer)) ? wer : null;
        (Von, Bis) = (Tag(von), Tag(bis));
        Hinweis = geaendert switch { null => null, 0 => "Nichts geändert: Wähl erst Meldungen aus.", 1 => "1 Meldung geändert.", var n => $"{n} Meldungen geändert." };
        // Eine Woche aus dem Graphen geht vor. Sonst gilt von/bis, jede Seite für sich.
        (DateTime, DateTime)? zeitraum = Woche is { } tag ? (ansicht.Tagesbeginn(tag), ansicht.Tagesbeginn(tag.AddDays(7)))
            : Von is null && Bis is null ? null
            : (Von is { } ab ? ansicht.Tagesbeginn(ab) : DateTime.MinValue, Bis is { } ende ? ansicht.Tagesbeginn(ende.AddDays(1)) : DateTime.MaxValue.AddDays(-1));
        Liste = meldungen.Liste(!Alle && Status is not MeldungsStatus.Erledigt, kunde, Suche, zeitraum,
            dringlichkeit: Dringlichkeit, status: Status, zustaendig: Zustaendig, ohneZustaendigen: Zustaendig == Niemand, kategorie: Kategorie);
        return Page();

        static DateOnly? Tag(string? text) => string.IsNullOrEmpty(text) ? null : Zeiten.TagLesen(text) is { Year: > 2000 and < 9000 } t ? t : null;
    }

    /// <summary>Die gezeigte Liste für Excel. Mit dem Text der Meldungen: Die Datei gehört deshalb nicht in fremde Hände.</summary>
    public IActionResult OnGetCsv(bool alle, long? kunde, bool gesucht, string? woche, MeldungsStatus? status, Dringlichkeit? dringlichkeit, long? zustaendig, string? von, string? bis, long? kategorie) {
        if (OnGet(alle, kunde, gesucht, woche, status, dringlichkeit, zustaendig, von, bis, kategorie: kategorie) is NotFoundResult nichts) {
            return nichts;
        }
        static string Feld(string? text) => text is null ? "" : Zeiten.Feld(text.ReplaceLineEndings(" "));
        var csv = new System.Text.StringBuilder("Eingegangen;Kunde;Computer;Benutzer;Dringlichkeit;Stand;Stand seit;Zuständig;Kategorie;Minuten;Text;Notiz\r\n");
        foreach (var z in Liste) {
            var m = z.Meldung;
            csv.AppendJoin(';', Zeit(m.EingegangenUm), Feld(m.Kunde), Feld(z.Rechner), Feld(z.Benutzer), Feld(Ansicht.Dringlichkeitstext(m.Dringlichkeit)), Feld(m.Status switch { MeldungsStatus.Angekommen => "Neu", MeldungsStatus.Gesehen => "In Arbeit", MeldungsStatus.Rueckruf => "Rückruf", _ => "Erledigt" }),
                Zeit(m.StatusUm), Feld(z.Zustaendig), Feld(z.Kategorie), z.Minuten, Feld(m.Text), Feld(z.Notiz)).Append("\r\n");
        }
        return File([.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(csv.ToString())], "text/csv", "meldungen.csv");

        string Zeit(DateTime utc) => ansicht.Ortszeit(utc).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Dieselbe Aktion für mehrere Meldungen: erledigen, übernehmen lassen oder wieder freigeben.</summary>
    /// <param name="betreuer">Wem sie zugewiesen werden. <see cref="Niemand"/> nimmt sie allen.</param>
    /// <param name="kategorie">In welche Kategorie sie kommen. <see cref="Niemand"/> nimmt sie heraus.</param>
    public IActionResult OnPostSammel(Guid[] wahl, string? aktion, long? betreuer, string? zurueck, long? kategorie = null) {
        var geaendert = 0;
        foreach (var id in wahl.Distinct().Take(Meldungen.JeAntwort)) {
            switch (aktion) {
                case "erledigen":
                    try {
                        meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc, User.Betreuer());
                        geaendert++;
                    } catch (ApiFehler) {
                        // Schon erledigt oder inzwischen gelöscht.
                    }
                    break;
                case "zuweisen" when betreuer is { } wer && meldungen.ZustaendigSetzen(id, wer == Niemand ? null : wer):
                    geaendert++;
                    break;
                case "einordnen" when kategorie is { } was && meldungen.KategorieSetzen(id, was == Niemand ? null : was):
                    geaendert++;
                    break;
            }
        }
        if (geaendert > 0 && aktion != "einordnen") { // Einordnen ist tägliche Arbeit und steht nicht im Protokoll.
            aenderungen.Von(User, aktion == "erledigen" ? "Meldungen gesammelt erledigt" : "Meldungen gesammelt zugewiesen",
                aktion == "erledigen" ? $"{geaendert} Meldungen" : $"{geaendert} Meldungen an {(betreuer == Niemand ? "niemanden" : anmeldung.Lesen(betreuer ?? 0)?.Name)}");
        }
        var wohin = Url.IsLocalUrl(zurueck) && zurueck.StartsWith("/meldungen", StringComparison.Ordinal) ? zurueck : "/meldungen";
        return LocalRedirect(wohin + (wohin.Contains('?', StringComparison.Ordinal) ? "&" : "?") + $"geaendert={geaendert}");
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
