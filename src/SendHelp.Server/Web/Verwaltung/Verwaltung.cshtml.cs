using SendHelp.Server.Alarm;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

public sealed class VerwaltungModel(
    Empfaengerzugaenge empfaenger, Anbindungen anbindungen, Anmeldung anmeldung, Betrieb betrieb, Alarmspeicher speicher, Bestaetigung bestaetigung, ITelefon telefon, IMailversand mail) : PageModel {
    public IReadOnlyList<EmpfaengerZeile> Empfaenger { get; private set; } = [];
    public IReadOnlyList<Betreuerkonto> Betreuer { get; private set; } = [];
    public IReadOnlyList<AnbindungZeile> Anbindungen { get; private set; } = [];
    public IReadOnlyList<Betriebspunkt> Punkte { get; private set; } = [];
    public bool AnrufMoeglich => telefon.Eingerichtet;
    public bool MailMoeglich => mail.Eingerichtet;
    public string? Getestet { get; private set; }
    public Einmalig? Neu { get; private set; }
    public string? Fehler { get; private set; }

    public bool Verbunden(EmpfaengerZeile e) => betrieb.Verbunden(e);

    public void OnGet(string? getestet) {
        Getestet = getestet;
        Empfaenger = empfaenger.Liste();
        Betreuer = anmeldung.Liste();
        Anbindungen = anbindungen.Liste();
        Punkte = betrieb.Pruefen();
    }

    public IActionResult OnPostEmpfaenger(string? name, string? code) {
        name = name?.Trim() ?? "";
        // Ein Empfänger liest dauerhaft alle Meldungen mit, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (empfaenger.Liste().Exists(e => e.Name == name)) {
            Fehler = $"Den Empfänger „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", empfaenger.Anlegen(name, User.Betreuer()), "Er wird nur jetzt angezeigt. Trag ihn im Empfänger-Programm ein.");
        }
        OnGet(null);
        return Page();
    }

    public IActionResult OnPostSperren(string? name, bool sperren) {
        empfaenger.Sperren(name ?? "", sperren);
        return RedirectToPage();
    }

    public IActionResult OnPostAnbindung(string? name, string? code) {
        name = name?.Trim() ?? "";
        // Eine Anbindung liest dauerhaft Zeiten und Kunden und ändert Stammdaten, auch nach dem Ende der Sitzung.
        if (name.Length is 0 or > Grenzen.Name) {
            Fehler = "Bitte einen Namen angeben.";
        } else if (anbindungen.Liste().Exists(a => a.Name == name)) {
            Fehler = $"Die Anbindung „{name}“ gibt es schon.";
        } else if ((Fehler = bestaetigung.Fehler(HttpContext, code)) is null) {
            Neu = new Einmalig($"Schlüssel für {name}", anbindungen.Anlegen(name), "Er wird nur jetzt angezeigt. Trag ihn im anderen Programm ein, etwa im Plugin von workDiary.");
        }
        OnGet(null);
        return Page();
    }

    public IActionResult OnPostAnbindungSperren(long id, bool sperren) {
        anbindungen.Sperren(id, sperren);
        return RedirectToPage();
    }

    /// <summary>Für wen zählt, was an diesem Empfänger erledigt wird.</summary>
    public IActionResult OnPostZuordnen(long id, long? betreuer) {
        empfaenger.Zuordnen(id, betreuer);
        return RedirectToPage();
    }

    public IActionResult OnPostMail(long id, string? mail) {
        mail = mail?.Trim() ?? "";
        if (mail.Length > 0 && !Mailadresse.Gueltig(mail)) {
            Fehler = "Die E-Mail-Adresse stimmt nicht.";
            OnGet(null);
            return Page();
        }
        anmeldung.MailSetzen(id, mail);
        return RedirectToPage();
    }

    public IActionResult OnPostTesten(string? art) {
        if (art is not ("anruf" or "mail")) {
            return BadRequest();
        }
        speicher.TestWuenschen(art, betrieb.Jetzt);
        return RedirectToPage(new { getestet = art });
    }
}
