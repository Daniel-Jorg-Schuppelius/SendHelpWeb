using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Alle PCs aller Kunden, damit Auffälliges nicht erst mit der nächsten Meldung auffällt.</summary>
public sealed class ComputerModel(Kunden kunden, Inventar inventar, Pcaktionen aktionen, Ansicht ansicht) : PageModel {
    /// <summary>So lange darf ein PC still sein, etwa über einen Urlaub.</summary>
    public const int StillTage = 14;

    /// <summary>So früh vor ihrem Ende steht die Garantie in der Liste.</summary>
    public const int GarantieTage = 60;

    private Dictionary<(long Kunde, string Rechner), Inventarangaben> _inventar = [];

    public string? Art { get; private set; }
    public long? Kunde { get; private set; }
    public string? Suche { get; private set; }
    public string? Hinweis { get; private set; }
    public bool Gefiltert => Kunde is not null || Suche is not null;
    public int Alle { get; private set; }
    public int Auffaellige { get; private set; }
    public int Stille { get; private set; }
    public int Veraltete { get; private set; }
    public int Gesperrte { get; private set; }
    public int Stillgelegte { get; private set; }
    public Version? Neueste { get; private set; }
    public IReadOnlyList<Kunde> Kunden { get; private set; } = [];
    public IReadOnlyList<Computerzeile> Liste { get; private set; } = [];

    public bool Still(Computerzeile c) => !c.Gesperrt && !c.Stillgelegt && ansicht.Jetzt.UtcDateTime - c.ZuletztUm > TimeSpan.FromDays(StillTage);

    public bool Veraltet(Computerzeile c) => !c.Gesperrt && !c.Stillgelegt && Neueste is not null && (c.Version is null || c.Version < Neueste);

    public Inventarangaben? Inventar(Computerzeile c) => _inventar.GetValueOrDefault((c.KundeId, c.Rechner.ToUpperInvariant()));

    public DateOnly? GarantieEndet(Inventarangaben? a) =>
        a?.GarantieBis is { } text && DateOnly.TryParseExact(text, "yyyy-MM-dd", out var tag) && tag <= ansicht.Heute.AddDays(GarantieTage) ? tag : null;

    public void OnGet(string? art, long? kunde, string? suche, int? geaendert = null) {
        Art = art is "auffaellig" or "still" or "veraltet" or "gesperrt" or "stillgelegt" ? art : null;
        Suche = string.IsNullOrWhiteSpace(suche) ? null : suche.Trim();
        Kunden = kunden.Liste(mitStillgelegten: Art == "stillgelegt");
        Kunde = kunde is { } id && Kunden.Any(k => k.Id == id) ? id : null;
        Hinweis = geaendert switch { null => null, 0 => "Nichts geändert: Wähl erst Computer aus.", 1 => "1 Computer geändert.", var n => $"{n} Computer geändert." };
        _inventar = inventar.Alle();
        Neueste = kunden.NeuesteVersion();
        // Die Zahlen an den Reitern gelten für Kunde und Suche, damit sie zur Liste darunter passen.
        var passende = kunden.Computeruebersicht().Where(c => (Kunde is null || c.KundeId == Kunde) && (Suche is null || Passt(c))).ToList();
        // Stillgelegtes steht nur auf seinem eigenen Reiter: Sonst stünde jeder ersetzte PC ewig unter "Lange nicht gesehen".
        var alle = passende.Where(c => !c.Stillgelegt).ToList();
        (Alle, Auffaellige, Stille, Veraltete, Gesperrte, Stillgelegte) = (alle.Count, alle.Count(c => c.Daten.Auffaellig.Count > 0), alle.Count(Still), alle.Count(Veraltet), alle.Count(c => c.Gesperrt), passende.Count - alle.Count);
        Liste = Art == "stillgelegt" ? [.. passende.Where(c => c.Stillgelegt)]
            : [.. alle.Where(c => Art switch { "auffaellig" => c.Daten.Auffaellig.Count > 0, "still" => Still(c), "veraltet" => Veraltet(c), "gesperrt" => c.Gesperrt, _ => true })];
    }

    private bool Passt(Computerzeile c) {
        var inv = Inventar(c);
        return SendHelp.Server.Kunden.Passt(string.Join('\n', c.Rechner, c.Benutzer, c.Kunde, inv?.Standort, inv?.Seriennummer, inv?.Notiz), Suche!);
    }

    /// <summary>Die gezeigte Liste für Excel: mit Semikolon und BOM, wie die Zeiten.</summary>
    public IActionResult OnGetCsv(string? art, long? kunde, string? suche) {
        OnGet(art, kunde, suche);
        static string Feld(string? text) => text is null ? "" : Zeiten.Feld(text.ReplaceLineEndings(" "));
        var csv = new StringBuilder("Kunde;Computer;Benutzer;Gesperrt;Windows;GetHelp;Zuletzt verbunden;Hinweise;Standort;Seriennummer;Garantie bis;Notiz\r\n");
        foreach (var c in Liste) {
            var inv = Inventar(c);
            csv.AppendJoin(';', Feld(c.Kunde), Feld(c.Rechner), Feld(c.Benutzer), c.Gesperrt ? "ja" : "nein", Feld(c.Daten.Windows), Feld(c.Version?.ToString()),
                ansicht.Ortszeit(c.ZuletztUm).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), Feld(string.Join(", ", c.Daten.Auffaellig)),
                Feld(inv?.Standort), Feld(inv?.Seriennummer), inv?.GarantieBis, Feld(inv?.Notiz)).Append("\r\n");
        }
        return File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())], "text/csv", "computer.csv");
    }

    /// <summary>Dieselbe Aktion für mehrere PCs, etwa alle eines Standorts sperren oder nach einer falschen Einrichtung umhängen.</summary>
    public IActionResult OnPostSammel(long[] wahl, string? aktion, long? ziel, string? zurueck) {
        var geaendert = 0;
        foreach (var pc in wahl.Distinct().Take(500).Select(kunden.Pc).OfType<Pc>().DistinctBy(pc => (pc.KundeId, pc.Rechner.ToUpperInvariant()))) {
            switch (aktion) {
                case "sperren" or "freigeben":
                    aktionen.Sperren(User, pc, aktion == "sperren");
                    geaendert++;
                    break;
                case "stilllegen" or "aktivieren":
                    aktionen.Stilllegen(User, pc, aktion == "stilllegen");
                    geaendert++;
                    break;
                case "umhaengen" when ziel is { } neu && aktionen.Umhaengen(User, pc, neu):
                    geaendert++;
                    break;
            }
        }
        var wohin = Url.IsLocalUrl(zurueck) && zurueck.StartsWith("/computer", StringComparison.Ordinal) ? zurueck : "/computer";
        return LocalRedirect(wohin + (wohin.Contains('?', StringComparison.Ordinal) ? "&" : "?") + $"geaendert={geaendert}");
    }
}
