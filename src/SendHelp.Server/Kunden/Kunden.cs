using System.Text.RegularExpressions;
using SendHelp.Server.Vertrag;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Ansage">Name für Anruf und E-Mail, wenn es nicht der des Kunden sein soll.</param>
/// <param name="ZuletztUm">Letzte Verbindung irgendeines Computers.</param>
public sealed record Kunde(
    long Id, string Name, string? Ansage, bool Nachts, string? Ansprechpartner, string? Telefon, string? Notiz,
    int Computer, int Offene, DateTime? ZuletztUm, string? Mail, string? Anschrift) {
    /// <summary>Kennung im angebundenen Programm, etwa workDiary. Ist sie gesetzt, kommen die Stammdaten von dort.</summary>
    public string? FremdId { get; init; }

    /// <summary>Projekt im angebundenen Programm, zu dem die Zeiten gehören.</summary>
    public string? Projekt { get; init; }

    /// <summary>Seit wann der Kunde ruht: aus Listen und Suche verschwunden, seine PCs können nichts melden. Null, solange er betreut wird.</summary>
    public DateTime? StillgelegtUm { get; init; }
}

/// <summary>Was der Betreuer über einen Kunden einträgt.</summary>
public sealed record Stammdaten(string? Name, string? Ansprechpartner, string? Telefon, string? Mail, string? Anschrift, string? Notiz);

/// <summary>Weitere Ansprechpartner neben dem in den Stammdaten.</summary>
public sealed record Kontaktperson(long Id, string Name, string? Aufgabe, string? Telefon, string? Mail);

/// <param name="Frei">Prozent.</param>
public sealed record Laufwerk(string Name, int Frei) {
    public bool Knapp => Frei < 10;
}

/// <param name="ZuletztUm">Letztes Lebenszeichen, vom Benutzer oder vom PC selbst.</param>
/// <param name="GeraetId">Der PC, an dem der Benutzer angemeldet ist. Null bei Zugängen aus der Zeit vor den PC-Schlüsseln.</param>
/// <param name="Stand">Von wann die Angaben stammen. Null, wenn es keine Meldung mit Diagnose mehr gibt.</param>
/// <param name="Version">Von GetHelp. Null bis 0.11.</param>
/// <param name="Auffaellig">Was einen Blick wert ist, etwa eine fast volle Platte.</param>
public sealed record Computer(
    long Id, string Rechner, string Benutzer, DateTime AngelegtUm, DateTime ZuletztUm, bool Gesperrt,
    DateTime? Stand, string? Windows, IReadOnlyList<string> Auffaellig, IReadOnlyList<Laufwerk> Laufwerke, IReadOnlyList<Fernziel> Zugaenge, long? GeraetId, Version? Version) {
    /// <summary>Der ganze PC ist gesperrt, nicht nur dieser Benutzer.</summary>
    public bool PcGesperrt { get; init; }

    /// <summary>Der PC ist stillgelegt, etwa weil er ersetzt wurde. Er kann nichts melden und fehlt in den Listen.</summary>
    public bool Stillgelegt { get; init; }

    /// <summary>Der ganze Kunde ist stillgelegt.</summary>
    public bool KundeStillgelegt { get; init; }
}

/// <summary>Ein PC in der Übersicht über alle Kunden, mit allen seinen Benutzern in einer Zeile.</summary>
/// <param name="Version">Die höchste seiner Benutzer: Wer seit dem Update nicht da war, meldet noch die alte.</param>
/// <param name="Daten">Der Benutzer mit den neuesten Angaben.</param>
public sealed record Computerzeile(long KundeId, string Kunde, string Rechner, string Benutzer, DateTime ZuletztUm, bool Gesperrt, Version? Version, Computer Daten) {
    /// <summary>Einer seiner Benutzer, als Adresse für die Seite des PCs.</summary>
    public long PlatzId { get; init; }
    public IReadOnlyList<long> Plaetze { get; init; } = [];

    /// <summary>Der PC oder sein Kunde ist stillgelegt.</summary>
    public bool Stillgelegt { get; init; }
}

/// <summary>Ein PC mit allen seinen Benutzern, für seine eigene Seite.</summary>
/// <param name="Daten">Der Benutzer mit den neuesten Angaben.</param>
public sealed record Pc(long KundeId, string Kunde, string Rechner, IReadOnlyList<Computer> Benutzer, Computer Daten) {
    public bool Gesperrt => Benutzer.All(b => b.Gesperrt || b.PcGesperrt);
    public DateTime ZuletztUm => Benutzer.Max(b => b.ZuletztUm);
    public Version? Version => Benutzer.Max(b => b.Version);
    public bool Stillgelegt => Benutzer.All(b => b.Stillgelegt);
}

/// <summary>Der Ansprechpartner, der hinter einem Windows-Benutzer steckt.</summary>
public sealed record Benutzerperson(string Benutzer, Kontaktperson Person);

public static class KundenGrenzen {
    public const int Ansprechpartner = 200;
    public const int Telefon = 50;
    public const int Notiz = 4000;
    public const int Anschrift = 500;
    public const int Aufgabe = 100;
    public const int Personen = 30;
    public const int Projekt = 200;
}

/// <summary>Die Kundenakte. Alles darin schreibt der Betreuer, nur die Angaben zu den Computern kommen aus Meldungen.</summary>
public sealed partial class Kunden(Datenbank datenbank) {
    private const string Spalten = """
        SELECT k.id, k.name, k.ansage, k.nachts, k.ansprechpartner, k.telefon, k.notiz,
               (SELECT COUNT(*) FROM arbeitsplaetze a WHERE a.kunde_id = k.id AND a.intern = 0 AND a.stillgelegt_um IS NULL) AS computer,
               COALESCE(o.offene, 0) AS offene,
               (SELECT MAX(zuletzt_um) FROM arbeitsplaetze a WHERE a.kunde_id = k.id AND a.intern = 0) AS zuletzt_um,
               k.mail, k.anschrift, k.fremd_id, k.projekt, k.stillgelegt_um
        FROM kunden k LEFT JOIN
            -- Einmal für alle gezählt und von den wenigen offenen Meldungen aus. CROSS JOIN legt diese Reihenfolge fest,
            -- sonst ginge SQLite je Kunde durch alle seine Meldungen.
            (SELECT a.kunde_id, COUNT(*) AS offene FROM meldungen m CROSS JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id
             WHERE m.status <> 'Erledigt' GROUP BY a.kunde_id) o ON o.kunde_id = k.id
        """;

    private sealed record Gezaehlt(string Stand, int Zahl);

    private Gezaehlt? _auffaellige;

    [GeneratedRegex(@"\((?<frei>[0-9]{1,3})[\s\u00A0]?%\)\s*$")]
    private static partial Regex FreiInProzent();

    [GeneratedRegex(@"\(läuft seit ([^)]+)\)")]
    private static partial Regex LaeuftSeit();

    /// <param name="mitStillgelegten">Sonst nur, wer betreut wird: So stehen ruhende Kunden in keiner Auswahl.</param>
    public List<Kunde> Liste(bool mitStillgelegten = false) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + (mitStillgelegten ? "" : " WHERE k.stillgelegt_um IS NULL") + " ORDER BY k.name COLLATE NOCASE", KundeLesen);
    }

    /// <summary>
    /// Legt einen Kunden still oder nimmt ihn wieder auf. Stillgelegt verschwindet er aus Listen und Suche, seine PCs können
    /// nichts melden und kein Kundencode gilt. Alles Bisherige bleibt, bis die üblichen Fristen es löschen.
    /// </summary>
    public bool Stilllegen(long id, DateTime? seit) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE kunden SET stillgelegt_um = $um WHERE id = $id AND (stillgelegt_um IS NULL) = ($um IS NOT NULL)", ("$id", id), ("$um", seit?.Millisekunden())) == 1;
    }

    public Kunde? Lesen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Spalten + " WHERE k.id = $id", KundeLesen, ("$id", id)).FirstOrDefault();
    }

    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? StammdatenSpeichern(long id, Stammdaten s) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var fehler = StammdatenSpeichern(db, id, s);
        if (fehler is null) {
            tx.Commit();
        }
        return fehler;
    }

    private static string? StammdatenSpeichern(SqliteConnection db, long id, Stammdaten s) {
        if (Leer(s.Name) is not { Length: <= Grenzen.Name } name) {
            return "Bitte einen Namen angeben.";
        }
        if (s.Ansprechpartner?.Length > KundenGrenzen.Ansprechpartner || s.Telefon?.Length > KundenGrenzen.Telefon || s.Mail?.Length > Grenzen.Mail
            || s.Anschrift?.Length > KundenGrenzen.Anschrift || s.Notiz?.Length > KundenGrenzen.Notiz) {
            return "Ein Eintrag ist zu lang.";
        }
        if (Leer(s.Mail) is { } adresse && !Mailadresse.Gueltig(adresse)) {
            return "Die E-Mail-Adresse stimmt nicht.";
        }
        if (db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE name = $name AND id <> $id", ("$name", name), ("$id", id)) > 0) {
            return $"Den Kunden „{name}“ gibt es schon.";
        }
        var umbenannt = db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE id = $id AND name <> $name", ("$id", id), ("$name", name)) > 0;
        db.Ausfuehren("""
            UPDATE kunden SET name = $name, ansprechpartner = $wer, telefon = $telefon, mail = $mail, anschrift = $anschrift, notiz = $notiz WHERE id = $id
            """, ("$id", id), ("$name", name), ("$wer", Leer(s.Ansprechpartner)), ("$telefon", Leer(s.Telefon)), ("$mail", Leer(s.Mail)),
            ("$anschrift", Leer(s.Anschrift)), ("$notiz", Leer(s.Notiz)));
        if (umbenannt) {
            Nachziehen(db, id);
        }
        return null;
    }

    /// <summary>
    /// Ein angebundenes Programm führt die Stammdaten und schreibt sie hierher. Was es nicht nennt, wird geleert; die Notiz
    /// bleibt, sie gehört SendHelp.
    /// </summary>
    /// <param name="personen">Weitere Ansprechpartner; die Liste ersetzt die bisherigen. Null lässt sie, wie sie sind.</param>
    public void VonAussenSpeichern(long id, Stammdaten s, string? fremdId, string? projekt, IReadOnlyList<Kontaktperson>? personen = null) {
        using var db = datenbank.Oeffnen();
        // Alles oder nichts: Scheitert ein Schritt, stünden sonst etwa neue Stammdaten neben den alten Ansprechpartnern.
        using var tx = db.BeginTransaction();
        VonAussenSpeichern(db, id, s, fremdId, projekt, personen);
        tx.Commit();
    }

    private static void VonAussenSpeichern(SqliteConnection db, long id, Stammdaten s, string? fremdId, string? projekt, IReadOnlyList<Kontaktperson>? personen) {
        (fremdId, projekt) = (Leer(fremdId), Leer(projekt));
        var bisher = db.Zeilen("SELECT notiz, fremd_id, projekt FROM kunden WHERE id = $id",
            z => (Notiz: z.TextOderNull("notiz"), Fremd: z.TextOderNull("fremd_id"), Projekt: z.TextOderNull("projekt")), ("$id", id));
        if (bisher.Count == 0) {
            throw new ApiFehler(StatusCodes.Status404NotFound, "Diesen Kunden gibt es nicht.");
        }
        // Vor dem ersten Schreiben geprüft, damit nicht die Stammdaten stehen und die Ansprechpartner fehlen.
        if (personen is not null && PersonenFehler(personen) is { } falsch) {
            throw ApiFehler.Ungueltig(falsch);
        }
        if (fremdId?.Length > Anbindungsendpunkte.FremdIdZeichen || projekt?.Length > KundenGrenzen.Projekt) {
            throw ApiFehler.Ungueltig("Ein Eintrag ist zu lang.");
        }
        if (fremdId is not null && db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE fremd_id = $fremd AND id <> $id", ("$fremd", fremdId), ("$id", id)) > 0) {
            throw ApiFehler.Konflikt("Diese fremdId gehört schon zu einem anderen Kunden.");
        }
        if (StammdatenSpeichern(db, id, s with { Notiz = bisher[0].Notiz }) is { } fehler) {
            throw fehler.Contains("gibt es schon", StringComparison.Ordinal) ? ApiFehler.Konflikt(fehler) : ApiFehler.Ungueltig(fehler);
        }
        db.Ausfuehren("UPDATE kunden SET fremd_id = $fremd, projekt = $projekt WHERE id = $id", ("$id", id), ("$fremd", fremdId), ("$projekt", projekt));
        if (bisher[0].Fremd != fremdId || bisher[0].Projekt != projekt) {
            Nachziehen(db, id);
        }
        if (personen is not null) {
            PersonenErsetzen(db, id, personen);
        }
    }

    /// <returns>Was an der Liste nicht stimmt, oder null.</returns>
    private static string? PersonenFehler(IReadOnlyList<Kontaktperson> personen) =>
        personen.Count > KundenGrenzen.Personen ? $"Mehr als {KundenGrenzen.Personen} Ansprechpartner je Kunde gehen nicht."
        : personen.Any(p => Leer(p.Name) is not { Length: <= KundenGrenzen.Ansprechpartner }) ? "Jeder Ansprechpartner braucht einen Namen."
        : personen.Any(p => p.Aufgabe?.Length > KundenGrenzen.Aufgabe || p.Telefon?.Length > KundenGrenzen.Telefon || p.Mail?.Length > Grenzen.Mail) ? "Ein Eintrag bei den Ansprechpartnern ist zu lang."
        : personen.Any(p => Leer(p.Mail) is { } adresse && !Mailadresse.Gueltig(adresse)) ? "Die E-Mail-Adresse eines Ansprechpartners stimmt nicht."
        : null;

    /// <summary>
    /// Setzt die Ansprechpartner, wie das führende Programm sie nennt. Die Aufgabe pflegt man hier: Nennt die Eingabe
    /// keine, bleibt die bisherige des Ansprechpartners mit demselben Namen.
    /// </summary>
    private static void PersonenErsetzen(SqliteConnection db, long kunde, IReadOnlyList<Kontaktperson> personen) {
        // Wer bleibt, behält seine Zeile: An ihr hängt, welcher Windows-Benutzer er ist.
        var bisher = db.Zeilen("SELECT id, name, aufgabe FROM ansprechpartner WHERE kunde_id = $kunde ORDER BY id",
            z => (Id: z.GetInt64(0), Name: z.GetString(1), Aufgabe: z.TextOderNull("aufgabe")), ("$kunde", kunde));
        var frei = bisher.ToList();
        foreach (var p in personen) {
            var name = Leer(p.Name)!;
            var alt = frei.FindIndex(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            (string, object?)[] werte = [("$kunde", kunde), ("$name", name), ("$aufgabe", Leer(p.Aufgabe) ?? (alt >= 0 ? frei[alt].Aufgabe : null)), ("$telefon", Leer(p.Telefon)), ("$mail", Leer(p.Mail))];
            if (alt >= 0) {
                db.Ausfuehren("UPDATE ansprechpartner SET name = $name, aufgabe = $aufgabe, telefon = $telefon, mail = $mail WHERE id = $id", [.. werte, ("$id", frei[alt].Id)]);
                frei.RemoveAt(alt);
            } else {
                db.Ausfuehren("INSERT INTO ansprechpartner (kunde_id, name, aufgabe, telefon, mail) VALUES ($kunde, $name, $aufgabe, $telefon, $mail)", werte);
            }
        }
        foreach (var weg in frei) {
            db.Ausfuehren("DELETE FROM ansprechpartner WHERE id = $id", ("$id", weg.Id));
        }
    }

    /// <summary>Welcher Ansprechpartner hinter welchem Windows-Benutzer steckt. Gilt an allen PCs des Kunden.</summary>
    /// <returns>Nach dem Namen des Benutzers, ohne Rücksicht auf Groß- und Kleinschreibung.</returns>
    public Dictionary<string, Kontaktperson> Benutzerpersonen(long kunde) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT b.benutzer, p.id, p.name, p.aufgabe, p.telefon, p.mail FROM benutzerpersonen b JOIN ansprechpartner p ON p.id = b.person_id
            WHERE b.kunde_id = $kunde AND p.kunde_id = $kunde
            """, z => (Benutzer: z.GetString(0), Person: new Kontaktperson(z.GetInt64(1), z.GetString(2), z.TextOderNull("aufgabe"), z.TextOderNull("telefon"), z.TextOderNull("mail"))), ("$kunde", kunde))
            .ToDictionary(b => b.Benutzer, b => b.Person, StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="person">Null löst die Zuordnung.</param>
    /// <returns>Falsch, wenn der Ansprechpartner nicht zu diesem Kunden gehört.</returns>
    public bool BenutzerZuordnen(long kunde, string benutzer, long? person) {
        using var db = datenbank.Oeffnen();
        if (person is null) {
            db.Ausfuehren("DELETE FROM benutzerpersonen WHERE kunde_id = $kunde AND benutzer = $benutzer", ("$kunde", kunde), ("$benutzer", benutzer));
            return true;
        }
        return db.Ausfuehren("""
            INSERT INTO benutzerpersonen (kunde_id, benutzer, person_id) SELECT $kunde, $benutzer, id FROM ansprechpartner WHERE id = $person AND kunde_id = $kunde
            ON CONFLICT (kunde_id, benutzer) DO UPDATE SET person_id = excluded.person_id
            """, ("$kunde", kunde), ("$benutzer", benutzer), ("$person", person)) == 1;
    }

    /// <summary>Die Ansprechpartner aller Kunden in einer Abfrage, für die Liste der Anbindung.</summary>
    public ILookup<long, Kontaktperson> AllePersonen() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT kunde_id, id, name, aufgabe, telefon, mail FROM ansprechpartner ORDER BY name COLLATE NOCASE, id",
            z => (Kunde: z.GetInt64(0), Person: new Kontaktperson(z.GetInt64(1), z.GetString(2), z.TextOderNull("aufgabe"), z.TextOderNull("telefon"), z.TextOderNull("mail"))))
            .ToLookup(p => p.Kunde, p => p.Person);
    }

    /// <summary>Ein Kunde, den es im angebundenen Programm schon gibt. Einen Kundencode bekommt er erst in der Webübersicht.</summary>
    /// <returns>Seine Nummer.</returns>
    public long VonAussenAnlegen(Stammdaten s, string? fremdId, string? projekt, IReadOnlyList<Kontaktperson>? personen = null) {
        if (Leer(s.Name) is not { Length: <= Grenzen.Name } name) {
            throw ApiFehler.Ungueltig("Bitte einen Namen angeben.");
        }
        using var db = datenbank.Oeffnen();
        // Eine Transaktion: Scheitert das Speichern, bleibt kein halb angelegter Kunde stehen.
        using var tx = db.BeginTransaction();
        // Derselbe Kunde noch einmal: Das andere Programm hat die erste Antwort nicht bekommen und wiederholt. Kein zweiter
        // Kunde, kein Fehler. Unter anderem Namen ist es dagegen ein Versehen und bleibt ein Konflikt.
        var id = Leer(fremdId) is { } fremd
            ? db.Zeilen("SELECT id FROM kunden WHERE fremd_id = $fremd AND name = $name", z => (long?)z.GetInt64(0), ("$fremd", fremd), ("$name", name)).FirstOrDefault() : null;
        if (id is null) {
            if (db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE name = $name", ("$name", name)) > 0) {
                throw ApiFehler.Konflikt($"Den Kunden \"{name}\" gibt es schon.");
            }
            // Die beiden alten Spalten für den Code enthalten nur noch Zufall, siehe Datenbank.cs.
            id = db.Wert<long>("INSERT INTO kunden (name, code_hash, code_gueltig_bis) VALUES ($name, lower(hex(randomblob(32))), 0) RETURNING id", ("$name", name));
        }
        VonAussenSpeichern(db, id.Value, s, fremdId, projekt, personen);
        tx.Commit();
        return id.Value;
    }

    /// <param name="ansage">Etwa eine Kundennummer statt des Namens, für Anruf und E-Mail. Null nimmt wieder den Namen.</param>
    public bool AnsageSetzen(string name, string? ansage) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE kunden SET ansage = $ansage WHERE name = $name", ("$name", name), ("$ansage", ansage)) == 1;
    }

    /// <summary>Ob dringende Meldungen auch außerhalb der Servicezeiten anrufen.</summary>
    public bool NachtsSetzen(string name, bool nachts) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE kunden SET nachts = $nachts WHERE name = $name", ("$name", name), ("$nachts", nachts ? 1 : 0)) == 1;
    }

    /// <summary>Projekte in workDiary, zu denen die Zeiten eines Kunden gehören. Kunden ohne Angabe fehlen.</summary>
    public Dictionary<long, string> Projekte() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, projekt FROM kunden WHERE projekt IS NOT NULL", z => (z.GetInt64(0), z.GetString(1))).ToDictionary();
    }

    /// <summary>
    /// Löst den Kunden vom angebundenen Programm. Seine Stammdaten gehören danach wieder SendHelp. Das andere Programm
    /// kann ihn erneut verknüpfen, solange er dort noch zugeordnet ist.
    /// </summary>
    public bool FremdLoesen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geloest = db.Ausfuehren("UPDATE kunden SET fremd_id = NULL WHERE id = $id AND fremd_id IS NOT NULL", ("$id", id)) == 1;
        if (geloest) {
            Nachziehen(db, id);
        }
        tx.Commit();
        return geloest;
    }

    public void ProjektSetzen(long id, string? projekt) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Ausfuehren("UPDATE kunden SET projekt = $projekt WHERE id = $id AND projekt IS NOT $projekt", ("$id", id), ("$projekt", Leer(projekt))) == 1) {
            Nachziehen(db, id);
        }
        tx.Commit();
    }

    /// <summary>
    /// Zeiten und Termine tragen Name, Projekt und Verknüpfung ihres Kunden mit. Ändert sich davon etwas, bekommen sie
    /// einen neuen Stand, sonst holte ein angebundenes Programm die Änderung nie ab.
    /// </summary>
    private static void Nachziehen(SqliteConnection db, long kunde) {
        Zeiten.Anstossen(db, "kunde_id = $kunde", ("$kunde", kunde));
        Termine.Anstossen(db, "kunde_id = $kunde", ("$kunde", kunde));
    }

    public List<Kontaktperson> Personen(long kunde) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, aufgabe, telefon, mail FROM ansprechpartner WHERE kunde_id = $kunde ORDER BY name COLLATE NOCASE, id",
            z => new Kontaktperson(z.GetInt64(0), z.GetString(1), z.TextOderNull("aufgabe"), z.TextOderNull("telefon"), z.TextOderNull("mail")), ("$kunde", kunde));
    }

    /// <param name="id">Null legt jemanden neu an.</param>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? PersonSpeichern(long kunde, long? id, string? name, string? aufgabe, string? telefon, string? mail) {
        if (Leer(name) is not { Length: <= KundenGrenzen.Ansprechpartner } wer) {
            return "Bitte einen Namen angeben.";
        }
        if (aufgabe?.Length > KundenGrenzen.Aufgabe || telefon?.Length > KundenGrenzen.Telefon || mail?.Length > Grenzen.Mail) {
            return "Ein Eintrag ist zu lang.";
        }
        if (Leer(mail) is { } adresse && !Mailadresse.Gueltig(adresse)) {
            return "Die E-Mail-Adresse stimmt nicht.";
        }
        using var db = datenbank.Oeffnen();
        (string, object?)[] werte = [("$kunde", kunde), ("$name", wer), ("$aufgabe", Leer(aufgabe)), ("$telefon", Leer(telefon)), ("$mail", Leer(mail))];
        if (id is { } da) {
            return db.Ausfuehren("UPDATE ansprechpartner SET name = $name, aufgabe = $aufgabe, telefon = $telefon, mail = $mail WHERE id = $id AND kunde_id = $kunde",
                [.. werte, ("$id", da)]) == 1 ? null : "Diesen Ansprechpartner gibt es nicht mehr.";
        }
        return db.Ausfuehren($"""
            INSERT INTO ansprechpartner (kunde_id, name, aufgabe, telefon, mail) SELECT $kunde, $name, $aufgabe, $telefon, $mail
            WHERE (SELECT COUNT(*) FROM ansprechpartner WHERE kunde_id = $kunde) < {KundenGrenzen.Personen}
            """, werte) == 1 ? null : $"Mehr als {KundenGrenzen.Personen} Ansprechpartner je Kunde gehen nicht.";
    }

    public bool PersonLoeschen(long kunde, long id) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("DELETE FROM ansprechpartner WHERE id = $id AND kunde_id = $kunde", ("$id", id), ("$kunde", kunde)) == 1;
    }

    /// <summary>Alle PCs aller Kunden, jeder nur einmal. Eine Abfrage für alle, denn die Leiste zählt damit auf jeder Seite.</summary>
    public List<Computerzeile> Computeruebersicht() {
        using var db = datenbank.Oeffnen();
        return [.. db.Zeilen(Computerspalten + " ORDER BY k.name COLLATE NOCASE, k.id, a.rechner COLLATE NOCASE, a.benutzer COLLATE NOCASE",
                z => (KundeId: z.GetInt64(10), Kunde: z.GetString(11), Computer: ComputerLesen(z)))
            .GroupBy(c => (c.KundeId, Rechner: c.Computer.Rechner.ToUpperInvariant()))
            .Select(pc => new Computerzeile(pc.Key.KundeId, pc.First().Kunde, pc.First().Computer.Rechner,
                string.Join(", ", pc.Select(c => c.Computer.Benutzer)), pc.Max(c => c.Computer.ZuletztUm), pc.All(c => c.Computer.Gesperrt || c.Computer.PcGesperrt), pc.Max(c => c.Computer.Version),
                pc.Select(c => c.Computer).OrderByDescending(c => c.Stand ?? DateTime.MinValue).First()) {
                    PlatzId = pc.First().Computer.Id, Plaetze = [.. pc.Select(c => c.Computer.Id)], Stillgelegt = pc.All(c => c.Computer.Stillgelegt || c.Computer.KundeStillgelegt),
                })];
    }

    /// <summary>Der PC, an dem dieser Benutzer angemeldet ist, mit allen anderen Benutzern desselben PCs.</summary>
    public Pc? Pc(long platz) {
        using var db = datenbank.Oeffnen();
        var alle = db.Zeilen(Computerspalten + """
             AND a.kunde_id = (SELECT kunde_id FROM arbeitsplaetze WHERE id = $platz AND intern = 0)
             AND a.rechner = (SELECT rechner FROM arbeitsplaetze WHERE id = $platz) COLLATE NOCASE
            ORDER BY a.benutzer COLLATE NOCASE
            """, z => (KundeId: z.GetInt64(10), Kunde: z.GetString(11), Computer: ComputerLesen(z)), ("$platz", platz));
        return alle.Count == 0 ? null : new Pc(alle[0].KundeId, alle[0].Kunde, alle[0].Computer.Rechner, [.. alle.Select(c => c.Computer)],
            alle.Select(c => c.Computer).OrderByDescending(c => c.Stand ?? DateTime.MinValue).First());
    }

    /// <summary>Wie viele Meldungen es von jedem Benutzer eines Kunden gibt.</summary>
    public Dictionary<long, int> MeldungenJePlatz(long kunde) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT a.id, COUNT(*) FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id WHERE a.kunde_id = $kunde AND a.intern = 0 GROUP BY a.id
            """, z => (z.GetInt64(0), z.GetInt32(1)), ("$kunde", kunde)).ToDictionary(z => z.Item1, z => z.Item2);
    }

    /// <summary>
    /// Für die Leiste auf jeder Seite. Neu gezählt wird nur, wenn eine Diagnose oder ein Arbeitsplatz dazukam oder verschwand.
    /// </summary>
    public int AuffaelligeComputer() {
        string stand;
        using (var db = datenbank.Oeffnen()) {
            stand = db.Wert<string>("""
                SELECT (SELECT COUNT(*) || '.' || COALESCE(MAX(eingegangen_um), 0) FROM meldungen WHERE diagnose IS NOT NULL)
                    || '.' || (SELECT COUNT(*) || '.' || COALESCE(MAX(id), 0) || '.' || COUNT(stillgelegt_um) FROM arbeitsplaetze)
                    || '.' || (SELECT COUNT(stillgelegt_um) FROM kunden)
                """)!;
        }
        if (_auffaellige is not { } bekannt || bekannt.Stand != stand) {
            _auffaellige = bekannt = new(stand, Computeruebersicht().Count(c => !c.Stillgelegt && c.Daten.Auffaellig.Count > 0));
        }
        return bekannt.Zahl;
    }

    /// <summary>
    /// Die höchste Version, die schon ein PC hat. Daran misst sich, was veraltet ist: Der Dienst fragt dafür nicht bei GitHub nach.
    /// </summary>
    public Version? NeuesteVersion() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT DISTINCT version FROM arbeitsplaetze WHERE version IS NOT NULL AND stillgelegt_um IS NULL", z => Version.Parse(z.GetString(0))).Max();
    }

    /// <summary>Die Angaben stammen aus der Kurzfassung der letzten Diagnose jedes Benutzers.</summary>
    private const string Computerspalten = """
        SELECT a.id, a.rechner, a.benutzer, a.angelegt_um, MAX(a.zuletzt_um, COALESCE(g.zuletzt_um, 0)) AS zuletzt_um, a.gesperrt,
               m.eingegangen_um AS stand, m.kurz AS diagnose, a.geraet_id, a.version, k.id AS kunde_id, k.name AS kunde, COALESCE(g.gesperrt, 0) AS pc_gesperrt,
               (a.stillgelegt_um IS NOT NULL OR g.stillgelegt_um IS NOT NULL) AS still, k.stillgelegt_um IS NOT NULL AS kunde_still
        FROM arbeitsplaetze a JOIN kunden k ON k.id = a.kunde_id LEFT JOIN geraete g ON g.id = a.geraet_id LEFT JOIN meldungen m ON m.id =
            (SELECT id FROM meldungen WHERE arbeitsplatz_id = a.id AND diagnose IS NOT NULL ORDER BY eingegangen_um DESC LIMIT 1)
        WHERE a.intern = 0
        """;

    /// <param name="mitStillgelegten">Sonst nur PCs, die noch im Einsatz sind.</param>
    public List<Computer> Computer(long kunde, bool mitStillgelegten = false) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(Computerspalten + " AND a.kunde_id = $kunde" + (mitStillgelegten ? "" : " AND a.stillgelegt_um IS NULL AND g.stillgelegt_um IS NULL")
            + " ORDER BY a.rechner COLLATE NOCASE, a.benutzer COLLATE NOCASE", ComputerLesen, ("$kunde", kunde));
    }

    private static Computer ComputerLesen(SqliteDataReader z) {
        var diagnose = Fernwartung.DiagnoseLesen(z.TextOderNull("diagnose"));
        return new Computer(z.GetInt64(0), z.Text("rechner"), z.Text("benutzer"), z.Zeit("angelegt_um"), z.Zeit("zuletzt_um"),
            z.GetInt64(5) != 0, z.ZeitOderNull("stand"), Werte(diagnose, DiagnoseSchluessel.Windows).FirstOrDefault(w => w.Name == "Ausgabe")?.Wert,
            Auffaelliges(diagnose), Laufwerke(diagnose), Fernwartung.Ziele(diagnose), z.IsDBNull(8) ? null : z.GetInt64(8),
            Version.TryParse(z.TextOderNull("version"), out var version) ? version : null) {
            PcGesperrt = z.GetInt64(z.GetOrdinal("pc_gesperrt")) != 0, Stillgelegt = z.GetInt64(z.GetOrdinal("still")) != 0, KundeStillgelegt = z.GetInt64(z.GetOrdinal("kunde_still")) != 0,
        };
    }

    /// <summary>Für die Suche: alle Stammdaten und Ansprechpartner, Telefonnummern in jeder Schreibweise.</summary>
    public List<Kunde> Suchen(string suche, int hoechstens) {
        var nummer = Nummer(suche);
        using var db = datenbank.Oeffnen();
        var personen = db.Zeilen("SELECT kunde_id, concat_ws(char(10), name, aufgabe, mail), telefon FROM ansprechpartner",
            z => (Kunde: z.GetInt64(0), Text: z.GetString(1), Telefon: z.TextOderNull("telefon"))).ToLookup(p => p.Kunde);
        return [.. Liste().Where(k => Passt(string.Join('\n', [k.Name, k.Ansprechpartner, k.Mail, k.Anschrift, k.Notiz, .. personen[k.Id].Select(p => p.Text)]), suche)
            || nummer.Length >= 4 && personen[k.Id].Select(p => p.Telefon).Append(k.Telefon).Any(t => Nummer(t).Contains(nummer, StringComparison.Ordinal))).Take(hoechstens)];
    }

    public List<(long KundeId, string Kunde, string Rechner, string Benutzer)> ComputerSuchen(string suche, int hoechstens) {
        using var db = datenbank.Oeffnen();
        return [.. db.Zeilen("""
            SELECT k.id, k.name, a.rechner, a.benutzer FROM arbeitsplaetze a JOIN kunden k ON k.id = a.kunde_id
            WHERE a.intern = 0 AND a.stillgelegt_um IS NULL AND k.stillgelegt_um IS NULL ORDER BY a.rechner COLLATE NOCASE, a.benutzer COLLATE NOCASE
            """, z => (z.GetInt64(0), z.GetString(1), z.GetString(2), z.GetString(3)))
            .Where(c => Passt($"{c.Item3}\n{c.Item4}", suche)).Take(hoechstens)];
    }

    /// <summary>Alle Wörter müssen vorkommen, egal wo und in welcher Schreibung.</summary>
    internal static bool Passt(string text, string suche) => suche.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(wort => text.Contains(wort, StringComparison.OrdinalIgnoreCase));

    /// <summary>Nur die Ziffern, ohne Landesvorwahl und führende Nullen. Leer, wenn Buchstaben dabei sind.</summary>
    private static string Nummer(string? text) {
        if (text is null || text.Any(char.IsLetter)) {
            return "";
        }
        var ziffern = string.Concat(text.Replace("(0)", "", StringComparison.Ordinal).Where(char.IsAsciiDigit));
        var ausland = text.TrimStart().StartsWith('+') || ziffern.StartsWith("00", StringComparison.Ordinal);
        ziffern = ziffern.TrimStart('0');
        return ausland && ziffern.StartsWith("49", StringComparison.Ordinal) ? ziffern[2..] : ziffern;
    }

    internal static IReadOnlyList<string> Auffaelliges(Diagnose? diagnose) => [
        .. Laufwerke(diagnose).Where(l => l.Knapp).Select(l => $"{l.Name.TrimEnd(':')}: nur {l.Frei} % frei"),
        .. Werte(diagnose, DiagnoseSchluessel.Windows).Where(w => w is { Name: "Neustart ausstehend", Wert: "ja" }).Select(_ => "Neustart steht aus"),
    ];

    internal static IReadOnlyList<Laufwerk> Laufwerke(Diagnose? diagnose) => [.. Werte(diagnose, DiagnoseSchluessel.Leistung)
        .Where(w => w.Name.StartsWith("Laufwerk ", StringComparison.Ordinal))
        .Select(w => (w.Name, Treffer: FreiInProzent().Match(w.Wert)))
        .Where(w => w.Treffer.Success)
        .Select(w => new Laufwerk(w.Name, Math.Min(100, int.Parse(w.Treffer.Groups["frei"].ValueSpan, System.Globalization.CultureInfo.InvariantCulture))))];

    /// <summary>Wie lange der PC schon läuft. Der Client hängt es in Klammern an den letzten Neustart.</summary>
    internal static string? Laufzeit(Diagnose? diagnose) => Werte(diagnose, DiagnoseSchluessel.Windows).FirstOrDefault(w => w.Name == "Letzter Neustart")?.Wert is { } wert
        && LaeuftSeit().Match(wert) is { Success: true } m ? m.Groups[1].Value : null;

    private static IEnumerable<DiagnoseWert> Werte(Diagnose? diagnose, string gruppe) =>
        (diagnose?.Gruppen ?? []).Where(g => g.Schluessel == gruppe).SelectMany(g => g.Werte);

    private static string? Leer(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static Kunde KundeLesen(SqliteDataReader z) => new(
        z.GetInt64(0), z.Text("name"), z.TextOderNull("ansage"), z.GetInt64(3) != 0,
        z.TextOderNull("ansprechpartner"), z.TextOderNull("telefon"), z.TextOderNull("notiz"), z.GetInt32(7), z.GetInt32(8), z.ZeitOderNull("zuletzt_um"),
        z.TextOderNull("mail"), z.TextOderNull("anschrift")) { FremdId = z.TextOderNull("fremd_id"), Projekt = z.TextOderNull("projekt"), StillgelegtUm = z.ZeitOderNull("stillgelegt_um") };
}
