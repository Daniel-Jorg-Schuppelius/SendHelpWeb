using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Was man selten braucht: Kundencode, Anruf, Zugänge und Löschen.</summary>
public sealed class KundeneinstellungenModel(
    Kunden kunden, Kundencodes kundencodes, Geraete geraete, Arbeitsplaetze arbeitsplaetze, Meldungen meldungen, Termine termine, Inventar inventar, Aenderungen aenderungen, Ansicht ansicht) : PageModel {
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
        (Kunde, Computer, Pcs, Codes) = (kunde, kunden.Computer(id), [.. geraete.ZumKunden(id).Where(g => !g.Stillgelegt)], kundencodes.Gueltige(id));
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
            aenderungen.Von(User, "Kundencode erzeugt", $"{kunde.Name}, gilt {Kundencodes.Dauertext(dauer)}");
        } catch (ApiFehler e) {
            Fehler = e.Message;
        }
        return OnGet(id);
    }

    /// <summary>Der Kunde wird nicht mehr betreut, soll aber mit allem Bisherigen stehen bleiben. Oder er kommt zurück.</summary>
    public IActionResult OnPostStilllegen(long id, bool stilllegen) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        if (kunden.Stilllegen(id, stilllegen ? ansicht.Jetzt.UtcDateTime : null)) {
            aenderungen.Von(User, stilllegen ? "Kunde stillgelegt" : "Kunde wieder aktiviert", kunde.Name);
        }
        return Zurueck(id, "stilllegen");
    }

    public IActionResult OnPostCodeBeenden(long id, long code) {
        kundencodes.Beenden(id, code);
        return Zurueck(id, "codes");
    }

    public IActionResult OnPostPcSperren(long id, long pc, bool sperren) {
        if (geraete.Lesen(pc) is { } g && geraete.Sperren(id, pc, sperren)) {
            aenderungen.Von(User, sperren ? "PC gesperrt" : "PC freigegeben", $"{g.Rechner} ({kunden.Lesen(id)?.Name})");
        }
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
        if (kunden.Computer(id).Find(c => c.Id == platz) is { } c) {
            arbeitsplaetze.Sperren(platz, sperren);
            aenderungen.Von(User, sperren ? "Benutzer gesperrt" : "Benutzer freigegeben", $"{c.Benutzer} an {c.Rechner} ({kunden.Lesen(id)?.Name})");
        }
        return Zurueck(id, "computer");
    }

    /// <summary>Ein PC wurde mit dem Code des falschen Kunden eingerichtet. Er wandert mit Benutzern und Meldungen.</summary>
    public IActionResult OnPostPcUmhaengen(long id, long pc, long ziel) {
        if (geraete.Lesen(pc) is not { } g || g.KundeId != id || !geraete.Umhaengen(pc, ziel)) {
            return MitFehler(id, "Diesen PC oder Kunden gibt es nicht mehr.");
        }
        inventar.Umziehen(id, g.Rechner, ziel);
        aenderungen.Von(User, "PC umgehängt", $"{g.Rechner}: von {kunden.Lesen(id)?.Name} zu {kunden.Lesen(ziel)?.Name}");
        return Zurueck(id, "pcs");
    }

    /// <summary>Dasselbe für Benutzer, die sich früher ohne eigenen PC-Zugang angemeldet haben.</summary>
    public IActionResult OnPostUmhaengen(long id, long[] platz, long ziel) {
        var eigene = kunden.Computer(id).Where(c => c.GeraetId is null).Select(c => c.Id).ToHashSet();
        if (platz.Length == 0 || !platz.All(eigene.Contains) || kunden.Lesen(ziel) is null) {
            return MitFehler(id, "Diesen Computer oder Kunden gibt es nicht mehr.");
        }
        var rechner = kunden.Computer(id).Where(c => platz.Contains(c.Id)).Select(c => c.Rechner).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in platz) {
            arbeitsplaetze.Umhaengen(p, ziel);
        }
        foreach (var r in rechner) {
            inventar.Umziehen(id, r, ziel);
            aenderungen.Von(User, "PC umgehängt", $"{r}: von {kunden.Lesen(id)?.Name} zu {kunden.Lesen(ziel)?.Name}");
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
        if (kunden.FremdLoesen(id)) {
            aenderungen.Von(User, "Verknüpfung mit angebundenem Programm gelöst", kunden.Lesen(id)?.Name);
        }
        return Zurueck(id, "anbindung");
    }

    private IActionResult MitFehler(long id, string fehler) {
        Fehler = fehler;
        return OnGet(id);
    }

    private RedirectToPageResult Zurueck(long id, string stelle) => RedirectToPage("/Kunden/Kundeneinstellungen", null, new { id }, stelle);
}
