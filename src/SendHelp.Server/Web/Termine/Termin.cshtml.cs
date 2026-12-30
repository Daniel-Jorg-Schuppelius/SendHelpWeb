using System.Globalization;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Einen Termin anlegen, ändern, absagen und abhaken.</summary>
public sealed class TerminModel(
    Termine termine, Fremdtermine fremde, Serien serien, Meldungen meldungen, Kunden kunden, Zeiten zeiten, Uhren uhren, Anmeldung anmeldung, Ansicht ansicht) : PageModel {
    public Terminformular Formular { get; private set; } = null!;
    public Termin? Termin { get; private set; }

    /// <summary>Die Reihe, zu der er gehört, und was in ihr noch kommt.</summary>
    public Serie? Serie { get; private set; }
    public IReadOnlyList<Termin> Weitere { get; private set; } = [];
    public string? Kunde { get; private set; }
    public string? Fehler { get; private set; }

    /// <summary>Vorschlag für die Zeiterfassung. Null, wenn die Meldung schon eigene Zeiten oder eine Uhr hat.</summary>
    public int? Minutenvorschlag { get; private set; }

    public IActionResult OnGet(long? id, long? kunde, Guid? meldung, string? tag) {
        if (id is not null) {
            return Bestehenden(id.Value) ? Page() : NotFound();
        }
        var e = meldung is { } m ? meldungen.Einzelheiten(m) : null;
        if (meldung is not null && e is null) {
            return NotFound();
        }
        Formular = new(null, e?.KundeId ?? kunde, meldung, ansicht.Terminvorschlag(Zeiten.TagLesen(tag)), Mitteilbar(e)) { BetreuerId = User.Betreuer() };
        return Fertig();
    }

    public IActionResult OnPost(
        long? id, long? kunde, Guid? meldung, string? beginn, int? minuten, Terminart? art, string? titel, string? notiz, bool mitteilen, string? trotzdem,
        Takt? takt, string? bis, bool verschieben, bool folgende, long? betreuer) {
        if (id is not null && !Bestehenden(id.Value)) {
            return NotFound();
        }
        var bisher = Termin;
        // Das kurze Formular in der Meldung fragt nicht, wer: Dann bleibt es beim bisherigen, und ein neuer gehört dem, der ihn anlegt.
        var wer = betreuer is { } b && anmeldung.Lesen(b) is not null ? b : bisher?.BetreuerId ?? User.Betreuer();
        var e = (bisher?.MeldungId ?? meldung) is { } m ? meldungen.Einzelheiten(m) : null;
        if (id is null && meldung is not null && e is null) {
            return NotFound();
        }
        var gewaehlt = bisher?.KundeId ?? e?.KundeId ?? kunde;
        Formular = new(id, gewaehlt, e?.Meldung.Id, beginn ?? "", Mitteilbar(e)) {
            Minuten = minuten ?? 0, Art = art is { } a && Enum.IsDefined(a) ? a : Terminart.VorOrt, Titel = titel, Notiz = notiz, Mitteilen = mitteilen,
            Takt = takt is { } w && Enum.IsDefined(w) ? w : null, Bis = bis, Verschieben = verschieben, InReihe = Serie is not null, Folgende = folgende,
            BetreuerId = wer,
        };
        takt = Formular.Takt;
        var ende = Zeiten.TagLesen(bis);
        folgende &= Serie is not null;
        var um = ansicht.AusEingabe(beginn)?.UtcDateTime;
        // Einen alten Termin darf man noch ergänzen, aber nichts Neues weit in die Vergangenheit legen.
        var erlaubt = um is { } u && (u == bisher?.Beginn || u > ansicht.Jetzt.UtcDateTime.AddDays(-1) && u < ansicht.Jetzt.UtcDateTime.AddYears(2));
        Fehler = gewaehlt is null || kunden.Lesen(gewaehlt.Value) is null ? "Bitte einen Kunden wählen."
            : !erlaubt ? "Bitte eine Zeit in den nächsten zwei Jahren angeben."
            : minuten is not (>= 5 and <= Termine.MinutenHoechstens) ? "Bitte eine Dauer wählen."
            : titel?.Length > Termine.TitelZeichen || notiz?.Length > KundenGrenzen.Notiz ? "Ein Eintrag ist zu lang."
            : takt is not null && !string.IsNullOrEmpty(bis) && (ende is null || ende < ansicht.Tag(um!.Value)) ? "Der letzte Tag muss nach dem Beginn liegen."
            : Serie is { } s && !folgende && (takt != s.Takt || ende != s.Bis || verschieben != s.Verschieben)
                ? "Die Wiederholung ändert sich nur, wenn die Änderung für diesen und alle folgenden gilt. Bitte unten auswählen."
            : null;
        var gewarnt = string.Create(CultureInfo.InvariantCulture, $"{beginn}+{minuten}{(takt is null ? "" : $"+{takt}+{bis}+{verschieben}+{folgende}")}");
        var reiheNeu = takt is not null && (Serie is null || folgende);
        if (Fehler is null && trotzdem != gewarnt && Bedenken(um!.Value, minuten!.Value, id, folgende ? Serie?.Id : null,
                reiheNeu ? serien.Vorschau(um.Value, takt!.Value, verschieben, ende) : [], bisher?.Beginn, wer) is { } bedenken) {
            Fehler = $"{bedenken} Zum Speichern bitte noch einmal bestätigen.";
            Formular = Formular with { Trotzdem = gewarnt };
        }
        if (Fehler is not null) {
            return Fertig();
        }
        if (termine.Speichern(id, gewaehlt!.Value, e?.Meldung.Id, um!.Value, minuten!.Value, Formular.Art, titel, notiz, wer) is not { } nummer) {
            return NotFound();
        }
        if (folgende) {
            serien.AbHierAendern(nummer, bisher!.Beginn, takt, verschieben, ende);
        } else if (reiheNeu) {
            serien.Beginnen(nummer, takt!.Value, verschieben, ende);
        }
        if (mitteilen && Formular.Mitteilbar) {
            meldungen.TerminMitteilen(e!.Meldung.Id, ansicht.Terminhinweis(um.Value, Formular.Art), User.Betreuer());
            termine.MitgeteiltSetzen(nummer);
        }
        return id is null && e is not null ? RedirectToPage("/Meldungen/Meldung", new { id = e.Meldung.Id }) : Woche(um.Value);
    }

    /// <param name="weitere">Alle folgenden Termine, wenn eine Reihe daraus wird.</param>
    /// <returns>Was man vor dem Speichern wissen sollte, oder null.</returns>
    /// <param name="wer">Geprüft wird nur, was bei diesem Betreuer liegt, hier und in angebundenen Programmen.</param>
    private string? Bedenken(DateTime um, int minuten, long? id, long? serie, List<DateTime> weitere, DateTime? bisher, long wer) {
        var saetze = new List<string>();
        if (termine.Ueberschneidungen(um, minuten, id, serie, wer) is [var schon, ..]) {
            saetze.Add($"Um diese Zeit liegt schon: {ansicht.Terminzeit(schon.Beginn)} bis {ansicht.Uhr(schon.Ende)}, {schon.Kunde}.");
        }
        if (fremde.Ueberschneidungen(um, minuten, wer) is [var fremd, ..]) {
            saetze.Add($"In {fremd.Quelle} liegt um diese Zeit schon: {ansicht.Terminzeit(fremd.Beginn)} bis {ansicht.Uhr(fremd.Ende)}{((fremd.Titel ?? fremd.Kunde) is { } was ? $", {was}" : "")}.");
        }
        if (um != bisher && ansicht.Frei(ansicht.Tag(um)) is { } frei) {
            saetze.Add($"Am {Ansicht.Datum(ansicht.Tag(um))} ist frei: {frei}.");
        }
        var spaeter = weitere.SelectMany(w => termine.Ueberschneidungen(w, minuten, id, serie, wer).Take(1)).ToList();
        if (spaeter.Count > 0) {
            saetze.Add($"{(spaeter.Count == 1 ? "Eine Wiederholung überschneidet" : $"{spaeter.Count} Wiederholungen überschneiden")} sich mit anderen Terminen, zuerst {ansicht.Terminzeit(spaeter[0].Beginn)}, {spaeter[0].Kunde}.");
        }
        return saetze.Count == 0 ? null : string.Join(' ', saetze);
    }

    public IActionResult OnPostOffen(long id) {
        if (!Bestehenden(id)) {
            return NotFound();
        }
        termine.WiederOffen(id);
        return RedirectToPage(new { id });
    }

    public IActionResult OnPostErledigt(long id, string? minuten) {
        if (!Bestehenden(id)) {
            return NotFound();
        }
        int? dauer = int.TryParse(minuten, NumberStyles.None, CultureInfo.InvariantCulture, out var zahl) ? zahl : null;
        if (!string.IsNullOrWhiteSpace(minuten) && dauer is not (>= 1 and <= Zeiten.MinutenHoechstens)) {
            Fehler = "Bitte 1 bis 1440 Minuten angeben.";
            return Page();
        }
        var t = Termin!;
        var wer = User.Betreuer();
        termine.Erledigen(id, dauer is not { } d ? null : db => {
            var tag = ansicht.Tag(t.Beginn);
            // Vorzeitig Abgehaktes fand nicht zur geplanten Zeit statt.
            var frueher = t.Beginn > ansicht.Jetzt.UtcDateTime;
            Zeiten.Eintragen(db, t.KundeId, t.MeldungId, tag > ansicht.Heute ? ansicht.Heute : tag, d, t.Titel, frueher ? null : ansicht.Uhrzeit(t.Beginn), wer);
        });
        return t.MeldungId is { } m ? RedirectToPage("/Meldungen/Meldung", new { id = m }) : Woche(t.Beginn);
    }

    public IActionResult OnPostLoeschen(long id, bool folgende) {
        if (!Bestehenden(id)) {
            return NotFound();
        }
        var t = Termin!;
        if (folgende) {
            serien.AbHierAbsagen(id);
        }
        termine.Loeschen(id);
        if (t is { Mitgeteilt: true, Mitteilbar: true, Erledigt: false, MeldungId: { } m }) {
            meldungen.TerminMitteilen(m, $"Der Termin am {ansicht.Terminlang(t.Beginn)} fällt aus.", User.Betreuer());
        }
        return Woche(t.Beginn);
    }

    private static bool Mitteilbar(MeldungEinzelheiten? e) => e is { Herkunft: null, Meldung.Status: not MeldungsStatus.Erledigt };

    private bool Bestehenden(long id) {
        if (termine.Lesen(id) is not { } t) {
            return false;
        }
        (Termin, Kunde) = (t, t.Kunde);
        if (t.SerieId is { } reihe) {
            Serie = serien.Lesen(reihe);
            Weitere = [.. termine.DerReihe(reihe).Where(w => w.Id != id && w.Beginn > t.Beginn)];
        }
        Formular = new(id, t.KundeId, t.MeldungId, ansicht.Eingabe(t.Beginn), t.Mitteilbar) {
            Minuten = t.Minuten, Art = t.Art, Titel = t.Titel, Notiz = t.Notiz, Mitteilen = t is { Mitteilbar: true, Mitgeteilt: true },
            Takt = Serie?.Takt, Bis = Serie?.Bis is { } bis ? Zeiten.Tagestext(bis) : null, Verschieben = Serie?.Verschieben ?? true, InReihe = Serie is not null,
            BetreuerId = t.BetreuerId,
        };
        Minutenvorschlag = t.MeldungId is { } m && (zeiten.ZurMeldung(m).Count > 0 || uhren.ZurMeldung(m).Count > 0) ? null : t.Minuten;
        return true;
    }

    private PageResult Fertig() {
        // Steht der Kunde durch die Meldung oder den Termin fest, gibt es nichts zu wählen.
        Kunde = Formular is { MeldungId: null, Id: null } ? null : kunden.Lesen(Formular.KundeId ?? 0)?.Name;
        Formular = Formular with { Kunden = Kunde is null ? kunden.Liste() : [], Betreuer = anmeldung.Liste() };
        return Page();
    }

    private RedirectToPageResult Woche(DateTime um) => RedirectToPage("/Termine/Termine", new { woche = Zeiten.Tagestext(Ansicht.Montag(ansicht.Tag(um))) });
}
