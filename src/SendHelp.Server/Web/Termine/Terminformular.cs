namespace SendHelp.Server.Web;

/// <summary>Was im Terminformular steht, auf der eigenen Seite und im Menü einer Meldung.</summary>
/// <param name="Beginn">Wie im Zeitfeld des Browsers, in Ortszeit.</param>
/// <param name="Mitteilbar">Der Kunde kann es in seiner Meldung lesen.</param>
/// <param name="Trotzdem">Beginn und Dauer, für die der Betreuer die Überschneidung schon gesehen hat.</param>
public sealed record Terminformular(long? Id, long? KundeId, Guid? MeldungId, string Beginn, bool Mitteilbar) {
    public int Minuten { get; init; } = 60;
    public Terminart Art { get; init; } = Terminart.VorOrt;
    public string? Titel { get; init; }
    public string? Notiz { get; init; }
    public bool Mitteilen { get; init; } = Mitteilbar;
    public string? Trotzdem { get; init; }

    /// <summary>Null ohne Wiederholung.</summary>
    public Takt? Takt { get; init; }
    public string? Bis { get; init; }
    public bool Verschieben { get; init; } = true;
    public bool InReihe { get; init; }
    public bool Folgende { get; init; }

    /// <summary>Wessen Termin es ist.</summary>
    public long? BetreuerId { get; init; }

    /// <summary>Zur Auswahl. Gezeigt wird sie erst ab zwei Betreuern.</summary>
    public IReadOnlyList<Betreuerkonto> Betreuer { get; init; } = [];

    /// <summary>Leer, wenn der Kunde feststeht.</summary>
    public IReadOnlyList<Kunde> Kunden { get; init; } = [];

    public static readonly int[] Dauern = [15, 30, 45, 60, 90, 120, 180, 240, 480];
}
