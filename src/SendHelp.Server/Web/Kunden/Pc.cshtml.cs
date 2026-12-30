using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>
/// Alles zu einem PC an einer Stelle: Zustand, Benutzer, Meldungen und was der Betreuer selbst dazu festhält.
/// Die Adresse nennt einen seiner Benutzer; gemeint ist immer der ganze PC.
/// </summary>
public sealed class PcModel(Kunden kunden, Meldungen meldungen, Arbeitsplaetze arbeitsplaetze, Inventar inventar, Geraetetausch tausch, Pcaktionen aktionen, Aenderungen aenderungen, Ansicht ansicht) : PageModel {
    public const int MeldungenHoechstens = 30;

    public Pc Pc { get; private set; } = null!;
    public Inventarangaben Angaben { get; private set; } = null!;
    public IReadOnlyList<Listenzeile> Meldungen { get; private set; } = [];
    public Dictionary<long, int> Meldungszahl { get; private set; } = [];
    public IReadOnlyList<Kunde> Andere { get; private set; } = [];
    /// <summary>Die anderen PCs desselben Kunden, die diesen ablösen können: je PC ein Benutzer als Adresse.</summary>
    public IReadOnlyList<Computer> Nachfolger { get; private set; } = [];
    public IReadOnlyList<Tauschvermerk> Tausch { get; private set; } = [];
    public Dictionary<string, Kontaktperson> Personen { get; private set; } = [];
    /// <summary>Die Zugänge des PCs selbst. Leer bei PCs aus der Zeit davor.</summary>
    public IReadOnlyList<long> Geraete { get; private set; } = [];
    public bool Still { get; private set; }
    public bool Veraltet { get; private set; }
    public bool Gespeichert { get; private set; }
    public string? Fehler { get; private set; }

    public IActionResult OnGet(long platz, bool gespeichert = false) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        Pc = pc;
        Gespeichert = gespeichert;
        Angaben ??= inventar.Lesen(pc.KundeId, pc.Rechner);
        Meldungen = meldungen.VomComputer(pc.KundeId, pc.Rechner, MeldungenHoechstens);
        Meldungszahl = kunden.MeldungenJePlatz(pc.KundeId);
        Andere = [.. kunden.Liste().Where(k => k.Id != pc.KundeId)];
        Nachfolger = [.. kunden.Computer(pc.KundeId).Where(c => !string.Equals(c.Rechner, pc.Rechner, StringComparison.OrdinalIgnoreCase)).DistinctBy(c => c.Rechner, StringComparer.OrdinalIgnoreCase)];
        Tausch = tausch.Vermerke(pc.KundeId, pc.Rechner);
        Personen = kunden.Benutzerpersonen(pc.KundeId);
        Geraete = [.. pc.Benutzer.Select(b => b.GeraetId).OfType<long>().Distinct()];
        Still = !pc.Gesperrt && !pc.Stillgelegt && ansicht.Jetzt.UtcDateTime - pc.ZuletztUm > TimeSpan.FromDays(ComputerModel.StillTage);
        Veraltet = !pc.Gesperrt && !pc.Stillgelegt && kunden.NeuesteVersion() is { } neueste && (pc.Version is null || pc.Version < neueste);
        return Page();
    }

    public IActionResult OnPostInventar(long platz, string? standort, string? seriennummer, string? garantieBis, string? notiz) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        var angaben = new Inventarangaben(standort, seriennummer, garantieBis, notiz);
        if ((Fehler = inventar.Speichern(pc.KundeId, pc.Rechner, angaben)) is null) {
            return RedirectToPage(null, null, new { platz, gespeichert = true }, "inventar");
        }
        Angaben = angaben; // Damit nichts Getipptes verloren geht.
        return OnGet(platz);
    }

    public IActionResult OnPostSperren(long platz, long benutzer, bool sperren) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        if (pc.Benutzer.FirstOrDefault(b => b.Id == benutzer) is { } b) {
            arbeitsplaetze.Sperren(b.Id, sperren);
            aenderungen.Von(User, sperren ? "Benutzer gesperrt" : "Benutzer freigegeben", $"{b.Benutzer} an {pc.Rechner} ({pc.Kunde})");
        }
        return RedirectToPage(null, null, new { platz }, "benutzer");
    }

    public IActionResult OnPostPcSperren(long platz, bool sperren) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        aktionen.Sperren(User, pc, sperren);
        return RedirectToPage(null, null, new { platz }, "zugang");
    }

    public IActionResult OnPostStilllegen(long platz, bool stilllegen) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        aktionen.Stilllegen(User, pc, stilllegen);
        return RedirectToPage(null, null, new { platz }, "zugang");
    }

    /// <param name="neu">Ein Benutzer am PC, der diesen ablöst.</param>
    public IActionResult OnPostErsetzen(long platz, long neu) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        if (kunden.Pc(neu) is not { } nachfolger || !aktionen.Ersetzen(User, pc, nachfolger)) {
            Fehler = "Diesen Computer gibt es beim Kunden nicht mehr.";
            return OnGet(platz);
        }
        // Zur Seite des neuen PCs: Der alte besteht womöglich gar nicht mehr.
        return RedirectToPage(new { platz = neu });
    }

    public IActionResult OnPostUmhaengen(long platz, long ziel) {
        if (kunden.Pc(platz) is not { } pc) {
            return NotFound();
        }
        if (!aktionen.Umhaengen(User, pc, ziel)) {
            Fehler = "Diesen Kunden gibt es nicht mehr.";
            return OnGet(platz);
        }
        return RedirectToPage(new { platz });
    }
}
