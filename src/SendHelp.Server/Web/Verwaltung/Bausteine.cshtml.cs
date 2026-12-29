using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Antworten und Lösungen zum Einfügen.</summary>
public sealed class BausteineModel(Bausteine bausteine, Meldungen meldungen) : PageModel {
    private static readonly (string Titel, string Text)[] Vorschlaege = [
        ("Gesehen", "Ich habe Ihre Meldung gesehen und melde mich so bald wie möglich."),
        ("AnyDesk öffnen", "Bitte öffnen Sie AnyDesk und lassen Sie den Computer eingeschaltet. Ich verbinde mich gleich."),
        ("Neu starten", "Bitte speichern Sie Ihre Arbeit und starten Sie den Computer einmal neu. Melden Sie sich, falls es danach noch nicht geht."),
        ("Behoben", "Das Problem ist behoben. Falls es wieder auftritt, melden Sie sich einfach noch einmal."),
        ("Termin vor Ort", "Das lässt sich nicht aus der Ferne lösen. Ich rufe Sie an, um einen Termin vor Ort abzustimmen."),
    ];

    public IReadOnlyList<Baustein> Liste { get; private set; } = [];
    public string? Fehler { get; private set; }
    public Bausteinart Art { get; private set; } = Bausteinart.Antwort;
    public string? Titel { get; private set; }
    public string? Text { get; private set; }

    /// <param name="aus">Meldung, deren Notiz als Vorlage dient. Gespeichert wird erst nach dem Durchsehen.</param>
    public void OnGet(Guid? aus) {
        if (aus is { } id && meldungen.Einzelheiten(id) is { Notiz: { } notiz } e) {
            var titel = e.Meldung.Text.ReplaceLineEndings(" ").Trim();
            (Art, Titel, Text) = (Bausteinart.Loesung, titel.Length > Bausteine.TitelZeichen ? titel[..Bausteine.TitelZeichen] : titel, notiz);
        }
        Liste = bausteine.Liste();
    }

    public IActionResult OnPostSpeichern(long? id, Bausteinart? art, string? titel, string? text) {
        if ((Fehler = bausteine.Speichern(id, art ?? (Bausteinart)(-1), titel, text)) is null) {
            return RedirectToPage();
        }
        OnGet(null);
        // Auch eine misslungene Änderung steht dann im Formular für einen neuen, damit nichts Getipptes verloren geht.
        (Art, Titel, Text) = (art ?? Bausteinart.Antwort, titel, text);
        return Page();
    }

    public IActionResult OnPostLoeschen(long id) {
        bausteine.Loeschen(id);
        return RedirectToPage();
    }

    public IActionResult OnPostVorschlaege() {
        foreach (var (titel, text) in Vorschlaege) {
            bausteine.Speichern(null, Bausteinart.Antwort, titel, text); // Gleichnamige bleiben, wie sie sind.
        }
        return RedirectToPage();
    }
}
