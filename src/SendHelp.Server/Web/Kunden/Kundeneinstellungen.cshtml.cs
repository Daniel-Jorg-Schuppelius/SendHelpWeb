using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Was man selten braucht: Kundencode, Anruf, Zugänge und Löschen.</summary>
public sealed class KundeneinstellungenModel(
    Kunden kunden, Kundencodes kundencodes, Geraete geraete, Arbeitsplaetze arbeitsplaetze, Meldungen meldungen, Termine termine) : PageModel {
    public Kunde Kunde { get; private set; } = null!;
    public Kundenkopf Kopf { get; private set; } = null!;
    public IReadOnlyList<Computer> Computer { get; private set; } = [];
    public IReadOnlyList<GeraetZeile> Pcs { get; private set; } = [];
    public IReadOnlyList<CodeZeile> Codes { get; private set; } = [];
    /// <summary>Wohin sich ein PC umhängen lässt.</summary>
    public IReadOnlyList<Kunde> Andere { get; private set; } = [];
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    public IActionResult OnGet(long id) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        (Kunde, Computer, Pcs, Codes) = (kunde, kunden.Computer(id), geraete.ZumKunden(id), kundencodes.Gueltige(id));
        Andere = [.. kunden.Liste().Where(k => k.Id != id)];
        Kopf = Kundenkopf.Bauen(kunde, Kundenkopf.Einstellungen, kunden, meldungen, termine);
        return Page();
    }

    public IActionResult OnPostCode(long id, string dauer = Kundencodes.Standard) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        try {
            Neu = Einmalig.Kundencode(kunde.Name, kundencodes.Anlegen(kunde.Name, dauer), dauer);
        } catch (ApiFehler e) {
            Fehler = e.Message;
        }
        return OnGet(id);
    }

    public IActionResult OnPostCodeBeenden(long id, long code) {
        kundencodes.Beenden(id, code);
        return Zurueck(id, "codes");
    }

    public IActionResult OnPostPcSperren(long id, long pc, bool sperren) {
        geraete.Sperren(id, pc, sperren);
        return Zurueck(id, "pcs");
    }

    public IActionResult OnPostAlarm(long id, string? ansage, bool nachts) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        if (ansage?.Length > Grenzen.Name) {
            Fehler = "Die Ansage ist zu lang.";
            return OnGet(id);
        }
        kunden.AnsageSetzen(kunde.Name, string.IsNullOrWhiteSpace(ansage) ? null : ansage.Trim());
        kunden.NachtsSetzen(kunde.Name, nachts);
        return Zurueck(id, "alarm");
    }

    public IActionResult OnPostSperren(long id, long platz, bool sperren) {
        if (kunden.Computer(id).Exists(c => c.Id == platz)) {
            arbeitsplaetze.Sperren(platz, sperren);
        }
        return Zurueck(id, "computer");
    }

    /// <summary>Ein PC wurde mit dem Code des falschen Kunden eingerichtet. Er wandert mit Benutzern und Meldungen.</summary>
    public IActionResult OnPostPcUmhaengen(long id, long pc, long ziel) {
        if (geraete.Lesen(pc) is not { } g || g.KundeId != id || !geraete.Umhaengen(pc, ziel)) {
            return MitFehler(id, "Diesen PC oder Kunden gibt es nicht mehr.");
        }
        return Zurueck(id, "pcs");
    }

    /// <summary>Dasselbe für Benutzer, die sich früher ohne eigenen PC-Zugang angemeldet haben.</summary>
    public IActionResult OnPostUmhaengen(long id, long[] platz, long ziel) {
        var eigene = kunden.Computer(id).Where(c => c.GeraetId is null).Select(c => c.Id).ToHashSet();
        if (platz.Length == 0 || !platz.All(eigene.Contains) || kunden.Lesen(ziel) is null) {
            return MitFehler(id, "Diesen Computer oder Kunden gibt es nicht mehr.");
        }
        foreach (var p in platz) {
            arbeitsplaetze.Umhaengen(p, ziel);
        }
        return Zurueck(id, "pcs");
    }

    public IActionResult OnPostProjekt(long id, string? projekt) {
        if (projekt?.Length > KundenGrenzen.Projekt) {
            return MitFehler(id, "Das Projekt ist zu lang.");
        }
        kunden.ProjektSetzen(id, projekt);
        return Zurueck(id, "anbindung");
    }

    public IActionResult OnPostLoesen(long id) {
        kunden.FremdLoesen(id);
        return Zurueck(id, "anbindung");
    }

    private IActionResult MitFehler(long id, string fehler) {
        Fehler = fehler;
        return OnGet(id);
    }

    private RedirectToPageResult Zurueck(long id, string stelle) => RedirectToPage("/Kunden/Kundeneinstellungen", null, new { id }, stelle);
}
