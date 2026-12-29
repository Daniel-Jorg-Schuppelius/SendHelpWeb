namespace SendHelp.Server.Vertrag;

// Datenklassen der Schnittstelle /api/v1/anbindung, für fremde Programme wie das Plugin in workDiary. SendHelp und GetHelp
// benutzen sie nicht, deshalb gibt es davon keine zweite Fassung in netSendHelpClasses. Auch hier gilt: Felder nur ergänzen.

/// <param name="Mail">Unter dieser Adresse führt das andere Programm den Betreuer.</param>
public sealed record AnbindungBetreuer(long Id, string Name, string? Mail);

/// <summary>Ein weiterer Ansprechpartner eines Kunden, neben dem in den Stammdaten.</summary>
/// <param name="Aufgabe">Wofür er zuständig ist. Fehlt sie in einer Eingabe, bleibt die bisherige desselben Namens.</param>
public sealed record AnbindungPerson(string? Name, string? Aufgabe, string? Telefon, string? Mail);

/// <param name="FremdId">Kennung des Kunden im anderen Programm. Null, solange er dort niemandem zugeordnet ist.</param>
/// <param name="Projekt">Nummer oder Name des Projekts im anderen Programm, zu dem die Zeiten dieses Kunden gehören.</param>
public sealed record AnbindungKunde(
    long Id, string Name, string? FremdId, string? Ansprechpartner, string? Telefon, string? Mail, string? Anschrift, string? Projekt) {
    /// <summary>Weitere Ansprechpartner, nach Namen geordnet.</summary>
    public IReadOnlyList<AnbindungPerson> Personen { get; init; } = [];
}

/// <summary>Stammdaten, wie das andere Programm sie führt. Was fehlt, wird geleert; nur die Notiz bleibt, sie gehört SendHelp.</summary>
public sealed record AnbindungKundeEingabe(
    string? Name, string? FremdId, string? Ansprechpartner, string? Telefon, string? Mail, string? Anschrift, string? Projekt) {
    /// <summary>Weitere Ansprechpartner. Die Liste ersetzt die bisherigen; ohne Angabe bleiben sie, wie sie sind.</summary>
    public IReadOnlyList<AnbindungPerson>? Personen { get; init; }
}

/// <param name="Kennung">Bleibt für immer dieselbe, auch wenn die Zeit geändert wird.</param>
/// <param name="Stand">Steigt mit jeder Änderung. Den höchsten gesehenen gibt der nächste Abruf als "seit" zurück.</param>
/// <param name="Geloescht">Die Zeit gibt es nicht mehr. Alle weiteren Felder sind dann leer.</param>
/// <param name="Tag">Kalendertag beim Betreuer.</param>
/// <param name="Beginn">Uhrzeit beim Betreuer, "HH:mm". Null, wenn nur die Dauer feststeht.</param>
/// <param name="MeldungId">Nur ein Verweis. Der Text der Meldung verlässt SendHelp nicht.</param>
/// <param name="UebernommenUm">Wann das andere Programm die Zeit zuerst als übernommen gemeldet hat.</param>
public sealed record AnbindungZeit(
    string Kennung, long Stand, bool Geloescht, long? KundeId = null, string? Kunde = null, string? KundeFremdId = null, string? Projekt = null,
    long? BetreuerId = null, string? Betreuer = null, string? BetreuerMail = null, DateOnly? Tag = null, string? Beginn = null, int Minuten = 0,
    string? Wofuer = null, Guid? MeldungId = null, DateTime? AbgerechnetUm = null, DateTime? UebernommenUm = null);

/// <param name="Stand">Bis hierher ist alles geliefert.</param>
/// <param name="Weitere">Es gibt mehr, als in eine Antwort passt: gleich noch einmal mit diesem Stand fragen.</param>
public sealed record AnbindungZeiten(long Stand, bool Weitere, IReadOnlyList<AnbindungZeit> Zeiten);

public sealed record AnbindungUebernommen(IReadOnlyList<string>? Kennungen);

/// <param name="Uebernommen">Wie viele der genannten Zeiten es gibt.</param>
public sealed record AnbindungUebernommenAntwort(int Uebernommen);

/// <summary>Ein Verweis auf eine Meldung: wer, wann, wie dringend und wie weit. Text, Notiz, Diagnose und Gespräch bleiben in SendHelp.</summary>
/// <param name="Geloescht">Die Meldung gibt es nicht mehr. Alle weiteren Felder sind dann leer.</param>
/// <param name="SelbstNotiert">Vom Betreuer angelegt, etwa nach einem Anruf.</param>
/// <param name="Adresse">Öffnet die Meldung in der Webübersicht.</param>
public sealed record AnbindungMeldung(
    Guid Id, long Stand, bool Geloescht, long? KundeId = null, string? Kunde = null, string? KundeFremdId = null, DateTime? EingegangenUm = null,
    Dringlichkeit? Dringlichkeit = null, MeldungsStatus? Status = null, DateTime? StatusUm = null, bool SelbstNotiert = false, string? Adresse = null);

public sealed record AnbindungMeldungen(long Stand, bool Weitere, IReadOnlyList<AnbindungMeldung> Meldungen);

/// <summary>Ein Termin aus SendHelp. Ändern lässt er sich nur dort.</summary>
/// <param name="Geloescht">Abgesagt oder gelöscht. Alle weiteren Felder sind dann leer.</param>
/// <param name="Art">vorOrt, fernwartung oder telefon.</param>
/// <param name="Titel">Schreibt der Betreuer. Der Text der Meldung steht nie darin.</param>
/// <param name="Wiederkehrend">Gehört zu einer Reihe. Jeder Termin der Reihe kommt einzeln.</param>
/// <param name="Adresse">Öffnet den Termin in der Webübersicht.</param>
public sealed record AnbindungTermin(
    string Kennung, long Stand, bool Geloescht, long? KundeId = null, string? Kunde = null, string? KundeFremdId = null,
    long? BetreuerId = null, string? Betreuer = null, string? BetreuerMail = null, DateTime? Beginn = null, int Minuten = 0, Terminart? Art = null,
    string? Titel = null, string? Notiz = null, bool Erledigt = false, bool Wiederkehrend = false, Guid? MeldungId = null, string? Adresse = null);

public sealed record AnbindungTermine(long Stand, bool Weitere, IReadOnlyList<AnbindungTermin> Termine);

/// <summary>Ein Termin, den das andere Programm führt. SendHelp zeigt ihn an und warnt vor Überschneidungen.</summary>
/// <param name="BetreuerId">Wessen Termin es ist. Ohne Angabe gilt er für alle.</param>
/// <param name="Adresse">Öffnet ihn im anderen Programm, mit https://.</param>
public sealed record AnbindungFremdtermin(long? BetreuerId, long? KundeId, DateTimeOffset? Beginn, int Minuten, string? Titel, string? Adresse) {
    /// <summary>In Antworten die Kennung aus der Adresse des Aufrufs.</summary>
    public string? FremdId { get; init; }
}
