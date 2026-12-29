using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Web;

/// <summary>Eine Meldung mit allem, was in der Mitte und rechts im Leitstand steht.</summary>
/// <param name="Computer">Letzte bekannte Angaben zu dem Computer, auch aus anderen Meldungen.</param>
/// <param name="Zugaenge">Aus der Meldung, sonst vom letzten Mal.</param>
public sealed record Einzelansicht(
    MeldungEinzelheiten Einzelheiten, Kunde Kunde, Computer? Computer, IReadOnlyList<Fernziel> Zugaenge, IReadOnlyList<Laufwerk> Laufwerke,
    IReadOnlyList<Listenzeile> Fruehere, IReadOnlyList<Zeiteintrag> Zeiten, Uhrstand? Uhr) {
    /// <summary>Offene Termine des Kunden, auch ohne Bezug zu dieser Meldung.</summary>
    public IReadOnlyList<Termin> Termine { get; init; } = [];
    public required Terminformular NeuerTermin { get; init; }

    public IReadOnlyList<Gespraechszeile> Gespraech { get; init; } = [];

    /// <summary>Welche Blätter es gibt. Das erste liegt vorn, wenn nichts anderes gewünscht ist.</summary>
    public IReadOnlyList<Blatt> Blaetter => [
        .. Einzelheiten.Herkunft is null ? [new Blatt("chat", "Chat")] : Array.Empty<Blatt>(),
        new("verlauf", "Verlauf und Notiz"),
        .. HatComputer ? [new Blatt("computer", "Computer")] : Array.Empty<Blatt>(),
        new("kunde", "Kunde"),
        .. Einzelheiten.Meldung.HatScreenshot ? [new Blatt("foto", "Bildschirmfoto")] : Array.Empty<Blatt>(),
        new("ueberblick", "Überblick"), // Nur auf schmalen Anzeigen, sonst steht er rechts daneben.
    ];

    public bool HatComputer => Einzelheiten.Rechner.Length > 0;
    public string? Gewuenscht { get; init; }
    public string Reiter => Blaetter.FirstOrDefault(b => b.Name == Gewuenscht)?.Name ?? Blaetter[0].Name;
    public string Adresse(string reiter) => $"/meldung/{Einzelheiten.Meldung.Id}{(reiter == Blaetter[0].Name ? "" : $"?reiter={reiter}")}";

    /// <summary>Was in dieselbe Richtung ging und schon einmal gelöst wurde.</summary>
    public FruehereLoesung? SchonGeloest => Loesungen.Fruehere is [var erste, ..] ? erste : null;

    public string? Fehler { get; init; }

    public required Bausteinauswahl Antworten { get; init; }
    public required Bausteinauswahl Loesungen { get; init; }

    // Was in den Formularen stand, falls etwas nicht stimmte.
    public string? Hinweis { get; init; }
    public string? Rueckfrage { get; init; }
    public string? Notiz { get; init; } = Einzelheiten.Notiz;
    public string? Schlusshinweis { get; init; }
    public int? Minuten { get; init; }

    /// <summary>Der Fehler betrifft den Abschluss. Sein Menü steht dann gleich offen.</summary>
    public bool BeimAbschluss { get; init; }

    /// <summary>Ändert er sich, lädt eine offene Seite die Meldung neu. Uhr und Rückfragen gehören nicht dazu, sie haben ihren eigenen.</summary>
    public string Stand => $"{Einzelheiten.Meldung.Id:N}.{Einzelheiten.Meldung.StatusUm.Ticks}.{Einzelheiten.Meldung.Status}.{Einzelheiten.Meldung.HatScreenshot}.{Zeiten.Count}.{Einzelheiten.Anrufe}.{Gespraech.Count > 0}.{Termine.Sum(t => t.Id * 31 + t.Beginn.Ticks)}";
}

/// <summary>Ein Reiter über der Meldung.</summary>
public sealed record Blatt(string Name, string Titel);

/// <param name="Notiz">Id der Meldung, wenn sich ihre gespeicherte Notiz als Baustein übernehmen lässt.</param>
public sealed record Bausteinauswahl(Bausteinart Art, IReadOnlyList<Baustein> Eigene, IReadOnlyList<FruehereLoesung> Fruehere, Guid? Notiz);

/// <param name="Heute">Heute eingegangen oder erledigt.</param>
/// <param name="ZeigtHeute">Links stehen diese statt der offenen.</param>
/// <param name="Termine">Nur was gleich beginnt, läuft oder vergessen wurde. Der Rest des Tages steht in der Übersicht.</param>
/// <param name="Start">Nichts ausgewählt: Gezeigt wird, was als Nächstes dran ist.</param>
public sealed record Leitstandansicht(
    IReadOnlyList<Listenzeile> Offene, IReadOnlyList<Listenzeile> Heute, bool ZeigtHeute, IReadOnlyList<Termin> Termine, Einzelansicht? Einzeln, bool Start) {
    public IReadOnlyList<Listenzeile> Liste => ZeigtHeute ? Heute : Offene;
}

/// <summary>Trägt zusammen, was die drei Spalten zeigen.</summary>
public sealed class Leitstand(Meldungen meldungen, Kunden kunden, Zeiten zeiten, Uhren uhren, Bausteine bausteine, Termine termine, Ansicht ansicht) {
    /// <param name="betreuer">Wer die Seite ansieht. Gezeigt wird seine Uhr.</param>
    /// <param name="id">Null nimmt die erste offene Meldung.</param>
    /// <param name="liste">"heute" für alles von heute. Sonst die Liste, in der die Meldung steht.</param>
    /// <param name="reiter">Welches Blatt der Meldung vorn liegt.</param>
    /// <returns>Null, wenn es die gewünschte Meldung nicht gibt.</returns>
    public Leitstandansicht? Bauen(long betreuer, Guid? id, string? liste = null, string? reiter = null) {
        var (von, bis) = (ansicht.Tagesbeginn(ansicht.Heute), ansicht.Tagesbeginn(ansicht.Heute.AddDays(1)));
        var offene = meldungen.Liste(nurOffene: true);
        var heute = meldungen.Liste(nurOffene: false, zeitraum: (von, bis)).UnionBy(meldungen.ErledigtSeit(von, 50), z => z.Meldung.Id)
            .OrderByDescending(z => z.Meldung.EingegangenUm).ToList();
        var zeigtHeute = liste == "heute" || id is not null && !offene.Exists(z => z.Meldung.Id == id) && heute.Exists(z => z.Meldung.Id == id);
        var einzeln = (id ?? (zeigtHeute ? heute : offene).FirstOrDefault()?.Meldung.Id) is { } gewaehlt ? Einzeln(gewaehlt, reiter, betreuer) : null;
        return id is not null && einzeln is null ? null
            : new Leitstandansicht(offene, heute, zeigtHeute, [.. termine.Anstehend(bis, betreuer).Where(t => ansicht.Terminstand(t).Art is not null)], einzeln, id is null);
    }

    private Einzelansicht? Einzeln(Guid id, string? reiter, long betreuer) {
        if (meldungen.Einzelheiten(id) is not { } e || kunden.Lesen(e.KundeId) is not { } kunde) {
            return null;
        }
        var computer = kunden.Computer(e.KundeId).Find(c => c.Id == e.PlatzId);
        var laufwerke = Kunden.Laufwerke(e.Diagnose);
        var eigene = bausteine.Liste();
        return new Einzelansicht(e, kunde, computer, e.Meldung.Zugaenge() is { Count: > 0 } zugaenge ? zugaenge : computer?.Zugaenge ?? [],
            laufwerke.Count > 0 ? laufwerke : computer?.Laufwerke ?? [], meldungen.VomSelbenComputer(e, 6), zeiten.ZurMeldung(id), uhren.Stand(id, betreuer)) {
            Termine = termine.ZumKunden(e.KundeId, jeReihe: true),
            Gespraech = meldungen.Gespraech(id),
            Gewuenscht = reiter,
            NeuerTermin = new(null, e.KundeId, id, ansicht.Terminvorschlag(null), e is { Herkunft: null, Meldung.Status: not MeldungsStatus.Erledigt }),
            Antworten = new(Bausteinart.Antwort, [.. eigene.Where(b => b.Art == Bausteinart.Antwort)], [], null),
            Loesungen = new(Bausteinart.Loesung, [.. eigene.Where(b => b.Art == Bausteinart.Loesung)],
                bausteine.Aehnliche(id, e.Meldung.Text, e.Meldung.Kunde, 5), string.IsNullOrWhiteSpace(e.Notiz) ? null : id),
        };
    }
}
