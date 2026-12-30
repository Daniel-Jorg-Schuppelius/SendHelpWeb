using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class KundeModel(Kunden kunden, Meldungen meldungen, Zeiten zeiten, Termine termine, Statistik statistik, Ansicht ansicht, Arbeitsplaetze arbeitsplaetze, Aenderungen aenderungen) : PageModel {
    /// <summary>So viele stehen auf der Übersicht, mehr auf dem Blatt "Meldungen".</summary>
    public const int Letzte = 6;

    public Kunde Kunde { get; private set; } = null!;
    public Kundenkopf Kopf { get; private set; } = null!;
    public string Reiter => Kopf.Reiter;
    public IReadOnlyList<Computer> Computer { get; private set; } = [];
    public IReadOnlyList<Listenzeile> Verlauf { get; private set; } = [];
    public IReadOnlyList<Zeiteintrag> Zeiten { get; private set; } = [];
    public IReadOnlyList<Zeiteintrag> ZeitenVormonat { get; private set; } = [];
    public IReadOnlyList<Termin> Termine { get; private set; } = [];
    public IReadOnlyList<Kontaktperson> Personen { get; private set; } = [];
    public IReadOnlyList<Punkt> JeWoche { get; private set; } = [];
    public int NichtAbgerechnet { get; private set; }
    public DateOnly? NichtAbgerechnetSeit { get; private set; }
    public int Ueberfaellige { get; private set; }

    /// <summary>Je Computer die Zeile mit den neuesten Angaben und allen Benutzern.</summary>
    public IReadOnlyList<IGrouping<string, Computer>> Pcs => [.. Computer.GroupBy(c => c.Rechner, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Was abgewiesen wurde, damit nichts Getipptes verloren geht.</summary>
    public Stammdaten? Eingabe { get; private set; }
    public Kontaktperson? PersonEingabe { get; private set; }
    public string? Fehler { get; private set; }

    public IActionResult OnGet(long id, string? reiter = null) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        Kunde = kunde;
        Kopf = Kundenkopf.Bauen(kunde, reiter is "meldungen" or "computer" or "benutzer" or "zeiten" or "termine" or "kontakte" ? reiter : Kundenkopf.Uebersicht, kunden, meldungen, termine);
        Computer = kunden.Computer(id);
        // Offenes steht immer oben, auch wenn es schon länger liegt.
        Verlauf = [.. meldungen.Liste(nurOffene: true, id), .. meldungen.Liste(nurOffene: false, id).Where(z => z.Meldung.Status == MeldungsStatus.Erledigt)];
        Ueberfaellige = Verlauf.Count(z => ansicht.Ueberfaellig(z.Meldung));
        Zeiten = zeiten.Monat(ansicht.Heute, id);
        Termine = termine.ZumKunden(id, erledigte: 10, jeReihe: true);
        Personen = kunden.Personen(id);
        JeWoche = statistik.JeWoche(id);
        var offen = zeiten.NichtAbgerechnet(id);
        (NichtAbgerechnet, NichtAbgerechnetSeit) = (offen.Sum(z => z.Minuten), offen.Count == 0 ? null : offen.Min(z => z.Tag));
        ZeitenVormonat = zeiten.Monat(ansicht.Heute.AddMonths(-1), id);
        return Page();
    }

    /// <summary>Für das Blatt "Benutzer": wie viele Meldungen jeder Benutzer an jedem PC geschickt hat.</summary>
    public Dictionary<long, int> Meldungszahl => _meldungszahl ??= kunden.MeldungenJePlatz(Kunde.Id);
    private Dictionary<long, int>? _meldungszahl;

    /// <summary>Für das Blatt "Benutzer": welcher Ansprechpartner hinter welchem Windows-Benutzer steckt.</summary>
    public Dictionary<string, Kontaktperson> Benutzerpersonen => _benutzerpersonen ??= kunden.Benutzerpersonen(Kunde.Id);
    private Dictionary<string, Kontaktperson>? _benutzerpersonen;

    /// <param name="person">Null löst die Zuordnung.</param>
    public IActionResult OnPostBenutzerPerson(long id, string? benutzer, long? person) {
        if (kunden.Lesen(id) is null || string.IsNullOrEmpty(benutzer) || !kunden.Computer(id, mitStillgelegten: true).Exists(c => string.Equals(c.Benutzer, benutzer, StringComparison.OrdinalIgnoreCase))) {
            return NotFound();
        }
        kunden.BenutzerZuordnen(id, benutzer, person);
        return RedirectToPage(new { id, reiter = "benutzer" });
    }

    /// <summary>Sperrt einen Menschen an allen PCs des Kunden, etwa wenn er das Unternehmen verlässt.</summary>
    public IActionResult OnPostBenutzerSperren(long id, string? benutzer, bool sperren) {
        if (kunden.Lesen(id) is not { } kunde) {
            return NotFound();
        }
        var plaetze = kunden.Computer(id).Where(c => string.Equals(c.Benutzer, benutzer, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var p in plaetze) {
            arbeitsplaetze.Sperren(p.Id, sperren);
        }
        if (plaetze.Count > 0) {
            aenderungen.Von(User, sperren ? "Benutzer gesperrt" : "Benutzer freigegeben", $"{plaetze[0].Benutzer} an {string.Join(", ", plaetze.Select(p => p.Rechner))} ({kunde.Name})");
        }
        return RedirectToPage(new { id, reiter = "benutzer" });
    }

    public IActionResult OnPostKontakt(long id, Stammdaten daten) {
        if (kunden.Lesen(id) is null) {
            return NotFound();
        }
        if (kunden.StammdatenSpeichern(id, daten) is { } fehler) {
            Eingabe = daten;
            return MitFehler(id, fehler, "kontakte");
        }
        return Zurueck(id, "kontakte");
    }

    /// <param name="person">Null legt jemanden neu an.</param>
    public IActionResult OnPostPerson(long id, long? person, string? name, string? aufgabe, string? telefon, string? mail) {
        if (kunden.Lesen(id) is null) {
            return NotFound();
        }
        if (kunden.PersonSpeichern(id, person, name, aufgabe, telefon, mail) is { } fehler) {
            PersonEingabe = new Kontaktperson(person ?? 0, name ?? "", aufgabe, telefon, mail);
            return MitFehler(id, fehler, "kontakte");
        }
        return Zurueck(id, "kontakte");
    }

    public IActionResult OnPostPersonLoeschen(long id, long person) {
        kunden.PersonLoeschen(id, person);
        return Zurueck(id, "kontakte");
    }

    public IActionResult OnPostZeit(long id, string? tag, int? minuten, string? wofuer, string? beginn) {
        if (ansicht.ZeitPruefen(tag, minuten, wofuer, beginn: beginn) is { } fehler) {
            return MitFehler(id, fehler, "zeiten");
        }
        if (kunden.Lesen(id) is null) {
            return NotFound();
        }
        zeiten.Eintragen(id, null, Server.Zeiten.TagLesen(tag)!.Value, minuten!.Value, wofuer, Server.Zeiten.UhrLesen(beginn), User.Betreuer());
        return Zurueck(id, "zeiten");
    }

    private IActionResult MitFehler(long id, string fehler, string reiter) {
        Fehler = fehler;
        return OnGet(id, reiter);
    }

    private RedirectToPageResult Zurueck(long id, string reiter) => RedirectToPage("/Kunden/Kunde", null, new { id, reiter });
}
