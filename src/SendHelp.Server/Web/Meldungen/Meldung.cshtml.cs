using System.Globalization;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class MeldungModel(Meldungen meldungen, Zeiten zeiten, Uhren uhren, Leitstand leitstand, Ansicht ansicht) : PageModel {
    public Leitstandansicht Stand { get; private set; } = null!;

    public IActionResult OnGet(Guid id, string? liste, string? reiter) => Zeigen(id, e => e, liste, reiter);

    /// <summary>Notiz, Zeit und auf Wunsch der Status in einem Schritt. Erst wird alles geprüft, dann gespeichert.</summary>
    /// <param name="ausUhr">Was die Uhr beim Absenden anzeigte. Steht in Minuten dasselbe, hat niemand etwas eingetippt.</param>
    public IActionResult OnPostAbschliessen(Guid id, string? notiz, string? minuten, string? ausUhr, string? hinweis, bool erledigt) {
        if (meldungen.Einzelheiten(id) is not { } e) {
            return NotFound();
        }
        int? dauer = int.TryParse(minuten, NumberStyles.None, CultureInfo.InvariantCulture, out var zahl) ? zahl : null;
        var fehler = notiz?.Length > KundenGrenzen.Notiz ? "Die Notiz ist zu lang."
            : hinweis?.Length > Grenzen.Hinweis ? "Der Hinweis ist zu lang."
            : !string.IsNullOrWhiteSpace(minuten) && dauer is not (>= 1 and <= Zeiten.MinutenHoechstens) ? "Bitte 1 bis 1440 Minuten angeben."
            : null;
        if (fehler is not null) {
            return Zeigen(id, x => x with { Fehler = fehler, Notiz = notiz, Minuten = dauer, Schlusshinweis = hinweis, BeimAbschluss = true });
        }
        var ich = User.Betreuer();
        if (erledigt) {
            try {
                meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, hinweis, Weg.Pc, ich);
            } catch (ApiFehler) {
                return NotFound(); // Gerade gelöscht.
            }
        }
        meldungen.NotizSetzen(id, notiz);
        if (!erledigt && dauer is not null && minuten == ausUhr) {
            // Nur die Notiz gespeichert, die Arbeit geht weiter: Die Uhr behält ihre Zeit.
        } else if (dauer is { } m) {
            zeiten.Eintragen(e.KundeId, id, ansicht.Heute, m, null, uhren.Beginn(id, ich), ich);
            uhren.Verwerfen(id, ich);
        } else if (erledigt && !string.IsNullOrEmpty(ausUhr)) {
            uhren.Verwerfen(id, ich); // Das Feld war gefüllt und wurde absichtlich geleert.
        }
        if (erledigt) {
            // Die eigene Uhr, falls sie erst nach dem Laden der Seite loslief, und die der anderen Betreuer an dieser Meldung.
            uhren.Abrechnen(id, e.KundeId);
        }
        return erledigt && e.Meldung.Status != MeldungsStatus.Erledigt
            ? RedirectToPage("/Meldungen/Index") // Weiter mit dem, was als Nächstes dran ist.
            : RedirectToPage("/Meldungen/Meldung", new { id });
    }

    public IActionResult OnPostRueckfrage(Guid id, Guid kennung, string? text) {
        var fehler = string.IsNullOrWhiteSpace(text) ? "Bitte eine Nachricht schreiben." : text.Length > Grenzen.Nachricht ? "Die Nachricht ist zu lang." : null;
        try {
            if (fehler is null) {
                meldungen.Nachfragen(id, kennung == Guid.Empty ? Guid.NewGuid() : kennung, text!, User.Betreuer());
                return RedirectToPage("/Meldungen/Meldung", null, new { id });
            }
        } catch (ApiFehler e) when (e.Status != StatusCodes.Status404NotFound) {
            fehler = e.Message;
        } catch (ApiFehler) {
            return NotFound();
        }
        return Zeigen(id, x => x with { Fehler = fehler, Rueckfrage = text ?? "" });
    }

    /// <summary>Nimmt eine erledigte Meldung wieder auf, etwa nach einem Fehlklick.</summary>
    public IActionResult OnPostWiederOeffnen(Guid id) =>
        meldungen.WiederAufnehmen(id, User.Betreuer()) || meldungen.Einzelheiten(id) is not null ? RedirectToPage("/Meldungen/Meldung", new { id }) : NotFound();

    public IActionResult OnPostUhr(Guid id, bool starten) {
        if (starten) {
            uhren.Starten(id, User.Betreuer());
        } else {
            uhren.Anhalten(id, User.Betreuer());
        }
        return RedirectToPage("/Meldungen/Meldung", null, new { id });
    }

    public IActionResult OnPostZeit(Guid id, string? tag, int? minuten, string? wofuer, string? beginn) {
        if (meldungen.Einzelheiten(id) is not { } e) {
            return NotFound();
        }
        if (ansicht.ZeitPruefen(tag, minuten, wofuer, beginn: beginn) is { } fehler) {
            return Zeigen(id, x => x with { Fehler = fehler });
        }
        zeiten.Eintragen(e.KundeId, id, Zeiten.TagLesen(tag)!.Value, minuten!.Value, wofuer, Zeiten.UhrLesen(beginn), User.Betreuer());
        return RedirectToPage("/Meldungen/Meldung", null, new { id }, "zeit");
    }

    public IActionResult OnPostZeitLoeschen(Guid id, long zeit) {
        if (zeiten.ZurMeldung(id).Exists(z => z.Id == zeit)) {
            zeiten.Loeschen(zeit);
        }
        return RedirectToPage("/Meldungen/Meldung", null, new { id }, "zeit");
    }

    public IActionResult OnPost(Guid id, MeldungsStatus? status, string? rueckrufUm, string? hinweis, string? wann) {
        var schnell = ansicht.Schnellzusage(wann);
        status = schnell is null ? status : MeldungsStatus.Rueckruf;
        try {
            var aenderung = new StatusAenderung(status, status == MeldungsStatus.Rueckruf ? schnell ?? ansicht.AusEingabe(rueckrufUm) : null, hinweis);
            Endpunkte.Pruefen(aenderung, ansicht.Jetzt);
            meldungen.StatusSetzen(id, aenderung.Status!.Value, aenderung.RueckrufUm?.UtcDateTime, hinweis, Weg.Pc, User.Betreuer());
            if (status == MeldungsStatus.Erledigt && meldungen.Einzelheiten(id) is { } fertig) {
                uhren.Abrechnen(id, fertig.KundeId);
            }
            return RedirectToPage("/Meldungen/Meldung", new { id }); // Neu laden soll nichts noch einmal senden.
        } catch (ApiFehler e) when (e.Status != StatusCodes.Status404NotFound) {
            var fehler = status == MeldungsStatus.Rueckruf && e.Status == StatusCodes.Status400BadRequest
                ? "Die Rückrufzeit muss in den nächsten 14 Tagen liegen." : e.Message;
            return Zeigen(id, x => x with { Fehler = fehler, Hinweis = hinweis });
        } catch (ApiFehler) {
            return NotFound();
        }
    }

    private IActionResult Zeigen(Guid id, Func<Einzelansicht, Einzelansicht> eingaben, string? liste = null, string? reiter = null) {
        if (leitstand.Bauen(User.Betreuer(), id, liste, reiter) is not { Einzeln: { } einzeln } gefunden) {
            return NotFound();
        }
        Stand = gefunden with { Einzeln = eingaben(einzeln) };
        return Page();
    }
}
