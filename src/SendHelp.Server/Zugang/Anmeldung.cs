namespace SendHelp.Server;

public sealed record BetreuerZugang(string Kennwort, string Geheimnis);

/// <param name="Mail">Unter dieser Adresse führt workDiary den Betreuer.</param>
public sealed record Betreuerkonto(long Id, string Name, string? Mail);

/// <summary>Ein Betreuer in der Verwaltung, mit dem, was man vor dem Zurücksetzen oder Löschen wissen will.</summary>
/// <param name="Sitzungen">Wie oft er gerade angemeldet ist.</param>
/// <param name="Empfaenger">Die Empfänger, die für ihn zählen.</param>
public sealed record Betreuerstand(long Id, string Name, string? Mail, DateTime? AngemeldetUm, int Sitzungen, string? Empfaenger);

/// <summary>
/// Anmeldung an der Webübersicht: vom Dienst erzeugtes Kennwort und Einmalcode. Sitzungen stehen in der
/// Datenbank, damit sie sich beenden lassen und einen Neustart überstehen.
/// </summary>
public sealed class Anmeldung(Datenbank datenbank, TimeProvider uhr) {
    public static readonly TimeSpan Sitzungsdauer = TimeSpan.FromHours(12);

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    public BetreuerZugang Anlegen(string name) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Den Betreuer \"{name}\" gibt es schon.");
        }
        // Das Kennwort ist zufällig und hat 100 Bit, deshalb genügt derselbe Hash wie beim Kundencode.
        var (kennwort, geheimnis) = (Schluessel.NeuerKundencode(), Totp.NeuesGeheimnis());
        db.Ausfuehren("INSERT INTO betreuer (name, kennwort_hash, totp_geheimnis) VALUES ($name, $hash, $totp)",
            ("$name", name), ("$hash", Schluessel.HashKundencode(kennwort)), ("$totp", geheimnis));
        tx.Commit();
        return new BetreuerZugang(kennwort, Totp.AlsText(geheimnis));
    }

    /// <summary>Neues Kennwort und neues Geheimnis; alle Sitzungen enden. Für ein verlorenes Handy.</summary>
    public BetreuerZugang Zuruecksetzen(string name) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var (kennwort, geheimnis) = (Schluessel.NeuerKundencode(), Totp.NeuesGeheimnis());
        if (db.Ausfuehren("UPDATE betreuer SET kennwort_hash = $hash, totp_geheimnis = $totp, totp_schritt = 0 WHERE name = $name",
                ("$name", name), ("$hash", Schluessel.HashKundencode(kennwort)), ("$totp", geheimnis)) != 1) {
            throw ApiFehler.Ungueltig($"Den Betreuer \"{name}\" gibt es nicht.");
        }
        db.Ausfuehren("DELETE FROM sitzungen WHERE betreuer_id = (SELECT id FROM betreuer WHERE name = $name)", ("$name", name));
        tx.Commit();
        return new BetreuerZugang(kennwort, Totp.AlsText(geheimnis));
    }

    /// <returns>Der Sitzungsschlüssel für das Cookie oder null. Was falsch war, erfährt niemand.</returns>
    public string? Anmelden(string name, string kennwort, string code) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var treffer = db.Zeilen(
            "SELECT id, totp_geheimnis, totp_schritt FROM betreuer WHERE name = $name AND kennwort_hash = $hash",
            z => (Id: z.GetInt64(0), Geheimnis: z.GetFieldValue<byte[]>(1), Schritt: z.GetInt64(2)),
            ("$name", name.Trim()), ("$hash", Schluessel.HashKundencode(kennwort)));
        if (treffer.Count == 0 || Totp.Pruefen(treffer[0].Geheimnis, code, uhr.GetUtcNow(), treffer[0].Schritt) is not { } schritt) {
            return null;
        }
        db.Ausfuehren("UPDATE betreuer SET totp_schritt = $schritt, angemeldet_um = $jetzt WHERE id = $id", ("$schritt", schritt), ("$id", treffer[0].Id), ("$jetzt", Jetzt.Millisekunden()));
        db.Ausfuehren("DELETE FROM sitzungen WHERE gueltig_bis <= $jetzt", ("$jetzt", Jetzt.Millisekunden()));
        var sitzung = Schluessel.Neu();
        db.Ausfuehren("INSERT INTO sitzungen (schluessel_hash, betreuer_id, gueltig_bis) VALUES ($hash, $id, $bis)",
            ("$hash", Schluessel.Hash(sitzung)), ("$id", treffer[0].Id), ("$bis", (Jetzt + Sitzungsdauer).Millisekunden()));
        tx.Commit();
        return sitzung;
    }

    /// <summary>Ein frischer Einmalcode vor Endgültigem: Ein offen stehender Browser allein soll nichts löschen können.</summary>
    public bool CodePruefen(string name, string code) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var treffer = db.Zeilen("SELECT totp_geheimnis, totp_schritt FROM betreuer WHERE name = $name",
            z => (Geheimnis: z.GetFieldValue<byte[]>(0), Schritt: z.GetInt64(1)), ("$name", name));
        if (treffer.Count == 0 || Totp.Pruefen(treffer[0].Geheimnis, code, uhr.GetUtcNow(), treffer[0].Schritt) is not { } schritt) {
            return false;
        }
        db.Ausfuehren("UPDATE betreuer SET totp_schritt = $schritt WHERE name = $name", ("$schritt", schritt), ("$name", name));
        tx.Commit();
        return true;
    }

    /// <returns>Der Betreuer, wenn die Sitzung noch gilt.</returns>
    public Betreuerkonto? BetreuerZu(string sitzung) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT b.id, b.name, b.mail FROM sitzungen s JOIN betreuer b ON b.id = s.betreuer_id
            WHERE s.schluessel_hash = $hash AND s.gueltig_bis > $jetzt
            """, KontoLesen, ("$hash", Schluessel.Hash(sitzung)), ("$jetzt", Jetzt.Millisekunden())).FirstOrDefault();
    }

    public List<Betreuerkonto> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, mail FROM betreuer ORDER BY name COLLATE NOCASE", KontoLesen);
    }

    public List<Betreuerstand> Uebersicht() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT b.id, b.name, b.mail, b.angemeldet_um,
                   (SELECT COUNT(*) FROM sitzungen s WHERE s.betreuer_id = b.id AND s.gueltig_bis > $jetzt),
                   (SELECT group_concat(e.name, ', ') FROM empfaenger e WHERE e.betreuer_id = b.id) AS empfaenger
            FROM betreuer b ORDER BY b.name COLLATE NOCASE
            """, z => new Betreuerstand(z.GetInt64(0), z.GetString(1), z.TextOderNull("mail"), z.ZeitOderNull("angemeldet_um"), z.GetInt32(4), z.TextOderNull("empfaenger")),
            ("$jetzt", Jetzt.Millisekunden()));
    }

    /// <summary>
    /// Ein neues Kennwort für den Betreuer selbst. Es ist wieder zufällig: Ein selbst gewähltes hielte dem schnellen Hash nicht stand.
    /// Das Geheimnis der Authenticator-App bleibt, alle anderen Sitzungen enden.
    /// </summary>
    /// <param name="sitzung">Die Sitzung, in der er es verlangt. Sie bleibt.</param>
    public string? KennwortErneuern(long id, string? sitzung) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var kennwort = Schluessel.NeuerKundencode();
        if (db.Ausfuehren("UPDATE betreuer SET kennwort_hash = $hash WHERE id = $id", ("$id", id), ("$hash", Schluessel.HashKundencode(kennwort))) != 1) {
            return null;
        }
        AndereBeenden(db, id, sitzung);
        tx.Commit();
        return kennwort;
    }

    /// <summary>Meldet den Betreuer überall ab, außer in dieser Sitzung.</summary>
    /// <returns>Wie viele Sitzungen endeten.</returns>
    public int AndereSitzungenBeenden(long id, string? sitzung) {
        using var db = datenbank.Oeffnen();
        return AndereBeenden(db, id, sitzung);
    }

    private static int AndereBeenden(Microsoft.Data.Sqlite.SqliteConnection db, long id, string? sitzung) =>
        db.Ausfuehren("DELETE FROM sitzungen WHERE betreuer_id = $id AND schluessel_hash <> $hash", ("$id", id), ("$hash", sitzung is null ? "" : Schluessel.Hash(sitzung)));

    public Betreuerkonto? Lesen(long id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, mail FROM betreuer WHERE id = $id", KontoLesen, ("$id", id)).FirstOrDefault();
    }

    /// <summary>Name und E-Mail-Adresse ändern. Sitzungen bleiben, das Kennwort auch.</summary>
    /// <returns>Was nicht stimmt, oder null, wenn gespeichert ist.</returns>
    public string? Aendern(long id, string? name, string? mail) {
        (name, mail) = (name?.Trim() ?? "", mail?.Trim() ?? "");
        if (name.Length is 0 or > Vertrag.Grenzen.Name) {
            return "Bitte einen Namen angeben.";
        }
        if (mail.Length > 0 && !Vertrag.Mailadresse.Gueltig(mail)) {
            return "Die E-Mail-Adresse stimmt nicht.";
        }
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE name = $name AND id <> $id", ("$name", name), ("$id", id)) > 0) {
            return $"Den Betreuer „{name}“ gibt es schon.";
        }
        var geaendert = db.Ausfuehren("UPDATE betreuer SET name = $name, mail = $mail WHERE id = $id AND (name <> $name OR mail IS NOT $mail)",
            ("$id", id), ("$name", name), ("$mail", mail.Length > 0 ? mail : null));
        if (geaendert == 1) {
            Nachziehen(db, id);
        } else {
            geaendert = (int)db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE id = $id", ("$id", id));
        }
        tx.Commit();
        return geaendert == 1 ? null : "Diesen Betreuer gibt es nicht mehr.";
    }

    /// <summary>
    /// Löscht den Zugang. Sitzungen und laufende Uhren des Betreuers verschwinden mit; seine Zeiten, Termine und Schritte
    /// im Verlauf bleiben, stehen aber bei niemandem mehr.
    /// </summary>
    /// <returns>Falsch, wenn es ihn nicht gibt oder er der letzte ist: Ohne Betreuer käme niemand mehr in die Webübersicht.</returns>
    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE id = $id AND (SELECT COUNT(*) FROM betreuer) > 1", ("$id", id)) == 0) {
            return false;
        }
        Zeiten.Anstossen(db, "betreuer_id = $wer", ("$wer", id)); // Termine bekommen ihren Stand vom Auslöser, wenn der Betreuer herausfällt.
        db.Ausfuehren("DELETE FROM betreuer WHERE id = $id", ("$id", id));
        tx.Commit();
        return true;
    }

    /// <summary>Zeiten und Termine tragen Name und Adresse ihres Betreuers mit, siehe <see cref="Kunden"/>.</summary>
    private static void Nachziehen(Microsoft.Data.Sqlite.SqliteConnection db, long betreuer) {
        Zeiten.Anstossen(db, "betreuer_id = $wer", ("$wer", betreuer));
        Termine.Anstossen(db, "betreuer_id = $wer", ("$wer", betreuer));
    }

    /// <param name="mail">Null oder leer nimmt die Adresse wieder heraus.</param>
    public bool MailSetzen(long id, string? mail) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var gesetzt = db.Ausfuehren("UPDATE betreuer SET mail = $mail WHERE id = $id", ("$id", id), ("$mail", string.IsNullOrWhiteSpace(mail) ? null : mail.Trim())) == 1;
        if (gesetzt) {
            Nachziehen(db, id);
        }
        tx.Commit();
        return gesetzt;
    }

    private static Betreuerkonto KontoLesen(Microsoft.Data.Sqlite.SqliteDataReader z) => new(z.GetInt64(0), z.GetString(1), z.TextOderNull("mail"));

    /// <summary>Meldet den Betreuer überall ab.</summary>
    public void SitzungenBeenden(string name) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM sitzungen WHERE betreuer_id = (SELECT id FROM betreuer WHERE name = $name)", ("$name", name));
    }

    public void Abmelden(string sitzung) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("DELETE FROM sitzungen WHERE schluessel_hash = $hash", ("$hash", Schluessel.Hash(sitzung)));
    }
}
