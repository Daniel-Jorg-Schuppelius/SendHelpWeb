using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Eine Seite für alles Endgültige: zeigt, was wegfällt, und verlangt den Einmalcode.</summary>
public sealed class LoeschenModel(
    Kunden kunden, Geraete geraete, Arbeitsplaetze arbeitsplaetze, Empfaengerzugaenge empfaenger, Anbindungen anbindungen, Anmeldung anmeldung, Zugangsloeschung loeschung, Bestaetigung bestaetigung, Zeiten zeiten, Aenderungen aenderungen) : PageModel {
    public string Titel { get; private set; } = "";
    public string Name { get; private set; } = "";
    public IReadOnlyList<string> Folgen { get; private set; } = [];
    public string Zurueck { get; private set; } = "";
    public string? Fehler { get; private set; }

    /// <summary>Was eigens angehakt werden muss, weil es sich nicht wiederbeschaffen lässt. Null, wenn nichts davon betroffen ist.</summary>
    public string? Ausdruecklich { get; private set; }

    /// <summary>Kunden, Betreuer, Empfänger und Anbindungen löscht nur ein Verwalter. PCs und Benutzer räumt jeder Betreuer auf.</summary>
    private bool Erlaubt(string art) => art is "computer" or "pc" || User.Verwalter();

    public IActionResult OnGet(string art, long id) => !Erlaubt(art) ? Forbid() : Laden(art, id) ? Page() : NotFound();

    /// <param name="name">Was auf der Seite stand. Nummern vergibt die Datenbank nach dem Löschen neu.</param>
    public IActionResult OnPost(string art, long id, string? name, string? code, bool ausdruecklich) {
        if (!Erlaubt(art)) {
            return Forbid();
        }
        if (!Laden(art, id) || name != Name) {
            return NotFound();
        }
        if (Ausdruecklich is not null && !ausdruecklich) {
            Fehler = "Bitte erst bestätigen, dass die nicht abgerechneten Zeiten mit gelöscht werden.";
            return Page();
        }
        if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is not null) {
            return Page();
        }
        switch (art) {
            case "kunde":
                loeschung.KundeLoeschen(Name);
                break;
            case "computer":
                loeschung.ArbeitsplatzLoeschen(id);
                break;
            case "pc":
                loeschung.GeraetLoeschen(id);
                break;
            case "anbindung":
                anbindungen.Loeschen(id);
                break;
            case "betreuer":
                anmeldung.Loeschen(id);
                break;
            default:
                empfaenger.Loeschen(id);
                break;
        }
        aenderungen.Von(User, Titel.Replace("löschen", "gelöscht", StringComparison.Ordinal), Name);
        loeschung.ResteEntfernen(); // Klappt es gerade nicht, holt es der Dienst innerhalb einer Stunde nach.
        return LocalRedirect(art == "kunde" ? "/kunden" : Zurueck);
    }

    private bool Laden(string art, long id) {
        switch (art) {
            case "kunde" when kunden.Lesen(id) is { } k: {
                var u = loeschung.KundeUmfang(k.Name)!;
                (Titel, Name, Zurueck) = ("Kunden löschen", k.Name, $"/kunden/{id}");
                Folgen = [$"Computer: {u.Arbeitsplaetze}. Sie können sofort nichts mehr melden.", $"Meldungen: {u.Meldungen}, davon {u.Offene} offen",
                    $"Erfasste Zeit: {Zeiten.Dauer(u.Minuten)} Lade die Listen vorher herunter, wenn du sie noch brauchst.", $"Termine: {u.Termine}", "Kontakt, Notizen und Kundencode",
                    "Ein angebundenes Programm erfährt nichts davon und behält, was es schon abgeholt hat."];
                if (zeiten.NichtAbgerechnet(id) is { Count: > 0 } offene) {
                    Ausdruecklich = $"Auch die {Zeiten.Dauer(offene.Sum(z => z.Minuten))} löschen, die noch nicht abgerechnet sind ({offene.Count} {(offene.Count == 1 ? "Eintrag" : "Einträge")}"
                        + (offene.Count(z => z.UebernommenUm is null) is > 0 and var nie ? $", davon {nie} von keinem Programm übernommen)" : ")");
                }
                return true;
            }
            case "computer" when arbeitsplaetze.Liste().Find(a => a.Id == id) is { } a: {
                var u = loeschung.ArbeitsplatzUmfang(id);
                (Titel, Name) = ("Computer löschen", $"{a.Rechner}, {a.Benutzer} ({a.Kunde})");
                Zurueck = kunden.Liste(mitStillgelegten: true).Find(k => k.Name == a.Kunde) is { } k ? $"/kunden/{k.Id}" : "/kunden";
                Folgen = [$"Meldungen: {u.Meldungen}, davon {u.Offene} offen", "Der Zugang gilt sofort nicht mehr.", "Erfasste Zeiten bleiben beim Kunden."];
                return true;
            }
            case "pc" when geraete.Lesen(id) is { } g && kunden.Lesen(g.KundeId) is { } k: {
                var u = loeschung.GeraetUmfang(id);
                (Titel, Name, Zurueck) = ("PC löschen", $"{g.Rechner} ({k.Name})", $"/kunden/{k.Id}/einstellungen");
                Folgen = [$"Benutzer: {u.Arbeitsplaetze}. Niemand kann von diesem PC noch etwas melden.", $"Meldungen: {u.Meldungen}, davon {u.Offene} offen",
                    "Zum Wiederanmelden muss GetHelp dort mit einem neuen Kundencode installiert werden.", "Erfasste Zeiten bleiben beim Kunden."];
                return true;
            }
            case "empfaenger" when empfaenger.Liste().Find(e => e.Id == id) is { } e:
                (Titel, Name, Zurueck) = ("Empfänger löschen", e.Name, "/empfaenger");
                Folgen = ["Der Schlüssel gilt sofort nicht mehr.", "Meldungen kommen an diesem PC nicht mehr an."];
                return true;
            // Sich selbst löscht niemand: Sonst wäre der letzte Zugang mit einem Klick weg.
            case "betreuer" when id != User.Betreuer() && anmeldung.Lesen(id) is { } b:
                (Titel, Name, Zurueck) = ("Betreuer löschen", b.Name, "/betreuer");
                Folgen = ["Er kann sich sofort nicht mehr anmelden, laufende Sitzungen enden.", "Seine laufenden Uhren verschwinden.",
                    "Seine Zeiten, Termine und Schritte im Verlauf bleiben, stehen aber bei niemandem mehr.", "Empfänger, die für ihn zählten, sind niemandem mehr zugeordnet."];
                return true;
            case "anbindung" when anbindungen.Liste().Find(a => a.Id == id) is { } a:
                (Titel, Name, Zurueck) = ("Anbindung löschen", a.Name, "/anbindungen");
                Folgen = ["Der Schlüssel gilt sofort nicht mehr.", "Was das andere Programm schon abgeholt hat, bleibt dort."];
                return true;
            default:
                return false;
        }
    }
}
