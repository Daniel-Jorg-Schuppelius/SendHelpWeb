using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Web;

/// <param name="Art">Farbe wie bei den Marken, null ohne.</param>
public sealed record Hinweis(string? Art, string Titel, string Text, string Ziel);

/// <summary>Was Seitenleiste und Kopfzeile auf jeder Seite zeigen.</summary>
/// <param name="Marke">Stand der Daten beim Bauen. Was danach noch hereinkommt, holt das Skript gleich nach.</param>
/// <param name="Neue">Kennungen von allem, was den Ton auslöst, wenn es dazukommt.</param>
public sealed record Rahmen(string Marke, int Offene, int AuffaelligeComputer, string Neue, Uhrstand? Uhr, IReadOnlyList<Hinweis> Hinweise);

public sealed class Rahmenbau(Live live, Meldungen meldungen, Uhren uhren, Termine termine, Kunden kunden, Betrieb betrieb, Ansicht ansicht) {
    // Erinnert wird nur an die eigenen Termine und an die, bei denen kein Betreuer steht.
    /// <param name="betreuer">Wer die Seite ansieht. Die Leiste zeigt seine laufende Uhr.</param>
    /// <param name="verwalter">Nur Verwalter kommen in die Verwaltung. Die anderen sehen die Störung des Dienstes auf der Startseite.</param>
    public Rahmen Bauen(long betreuer, bool verwalter) {
        var marke = live.Marke(); // Zuerst, siehe oben.
        var kurz = meldungen.OffeneKurz();
        var neue = kurz.Where(o => o.Neu).Select(o => $"{o.Id:N}{(o.Dringend ? "!" : "")}")
            .Concat(kurz.Where(o => o.Antwort > 0).Select(o => $"antwort{o.Id:N}.{o.Antwort}"))
            .Concat(termine.Gleich(betreuer).Select(t => $"termin{t}"));
        return new Rahmen(marke, kurz.Count, kunden.AuffaelligeComputer(), string.Join(' ', neue), uhren.Laufende(betreuer), Hinweise(betreuer, verwalter));
    }

    /// <summary>Alles, worauf gerade jemand wartet, und was am Dienst selbst nicht stimmt. Ohne den Text der Meldung, der steht im Leitstand.</summary>
    private List<Hinweis> Hinweise(long betreuer, bool verwalter) => [
        .. meldungen.Liste(nurOffene: true).Where(z => z.Meldung.AntwortUm is not null || z.Meldung.Status == MeldungsStatus.Angekommen || ansicht.Ueberfaellig(z.Meldung))
            .Select(z => new Hinweis(ansicht.Marken(z)[0].Art, z.Meldung.Kunde, ansicht.Zeile(z).Text, $"/meldung/{z.Meldung.Id}")),
        .. termine.Anstehend(ansicht.Tagesbeginn(ansicht.Heute.AddDays(1)), betreuer).Select(t => (Termin: t, Stand: ansicht.Terminstand(t))).Where(t => t.Stand.Art is not null)
            .Select(t => new Hinweis("stoert", t.Termin.Kunde, $"Termin {ansicht.Uhr(t.Termin.Beginn)}: {t.Stand.Text}", $"/termin/{t.Termin.Id}")),
        .. betrieb.Pruefen().Where(p => p.Gut == false).Select(p => new Hinweis("stoert", p.Name, p.Text + (p.Um is { } um ? $", {ansicht.Zeit(um)}" : ""), verwalter ? "/verwaltung" : "/")),
    ];
}
