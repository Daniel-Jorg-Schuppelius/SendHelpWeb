namespace SendHelp.Server;

public sealed record BetreuerZugang(string Kennwort, string Geheimnis);

/// <param name="Mail">Unter dieser Adresse führt workDiary den Betreuer.</param>
public sealed record Betreuerkonto(long Id, string Name, string? Mail) {
    /// <summary>Darf in die Verwaltung und Kunden löschen.</summary>
    public bool Verwalter { get; init; }
}

/// <summary>Ein Betreuer in der Verwaltung, mit dem, was man vor dem Zurücksetzen oder Löschen wissen will.</summary>
/// <param name="Sitzungen">Wie oft er gerade angemeldet ist.</param>
/// <param name="Empfaenger">Die Empfänger, die für ihn zählen.</param>
public sealed record Betreuerstand(long Id, string Name, string? Mail, DateTime? AngemeldetUm, int Sitzungen, string? Empfaenger) {
    public bool Verwalter { get; init; }

    /// <summary>Wie viele Wiederherstellungscodes er noch hat.</summary>
    public int Notcodes { get; init; }
}

/// <summary>
/// Anmeldung an der Webübersicht: vom Dienst erzeugtes Kennwort und Einmalcode. Sitzungen stehen in der
/// Datenbank, damit sie sich beenden lassen und einen Neustart überstehen.
/// </summary>
public sealed class Anmeldung(Datenbank datenbank, TimeProvider uhr) {
    public static readonly TimeSpan Sitzungsdauer = TimeSpan.FromHours(12);

    /// <summary>So viele Wiederherstellungscodes gibt es auf einmal.</summary>
    public const int NotcodeZahl = 8;

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <param name="verwalter">Der Befehl auf dem Server legt Verwalter an: Sonst käme nach dem Einrichten niemand in die Verwaltung.</param>
    public BetreuerZugang Anlegen(string name, bool verwalter = true) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE name = $name", ("$name", name)) > 0) {
            throw ApiFehler.Konflikt($"Den Betreuer \"{name}\" gibt es schon.");
        }
        // Das Kennwort ist zufällig und hat 100 Bit, deshalb genügt derselbe Hash wie beim Kundencode.
        var (kennwort, geheimnis) = (Schluessel.NeuerKundencode(), Totp.NeuesGeheimnis());
        db.Ausfuehren("INSERT INTO betreuer (name, kennwort_hash, totp_geheimnis, verwalter) VALUES ($name, $hash, $totp, $verwalter)",
            ("$name", name), ("$hash", Schluessel.HashKundencode(kennwort)), ("$totp", geheimnis), ("$verwalter", verwalter ? 1 : 0));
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
        // Wer den Zugang zurücksetzt, traut dem Bisherigen nicht mehr. Das gilt auch für die Codes in der Schublade.
        db.Ausfuehren("DELETE FROM notcodes WHERE betreuer_id = (SELECT id FROM betreuer WHERE name = $name)", ("$name", name));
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
        if (treffer.Count == 0) {
            return null;
        }
        var schritt = Totp.Pruefen(treffer[0].Geheimnis, code, uhr.GetUtcNow(), treffer[0].Schritt) ?? treffer[0].Schritt;
        if (schritt == treffer[0].Schritt) {
            if (!NotcodeEinloesen(db, treffer[0].Id, code)) {
                return null;
            }
            db.Ausfuehren("INSERT INTO aenderungen (um, betreuer, was) VALUES ($um, $wer, 'Mit Wiederherstellungscode angemeldet')", ("$um", Jetzt.Millisekunden()), ("$wer", name.Trim()));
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
    /// <param name="auchNotcode">Ob statt des Einmalcodes ein Wiederherstellungscode gilt. Nur dort, wo man ohne Handy hinkommen muss.</param>
    public bool CodePruefen(string name, string code, bool auchNotcode = false) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var treffer = db.Zeilen("SELECT id, totp_geheimnis, totp_schritt FROM betreuer WHERE name = $name",
            z => (Id: z.GetInt64(0), Geheimnis: z.GetFieldValue<byte[]>(1), Schritt: z.GetInt64(2)), ("$name", name));
        if (treffer.Count == 0) {
            return false;
        }
        if (Totp.Pruefen(treffer[0].Geheimnis, code, uhr.GetUtcNow(), treffer[0].Schritt) is { } schritt) {
            db.Ausfuehren("UPDATE betreuer SET totp_schritt = $schritt WHERE name = $name", ("$schritt", schritt), ("$name", name));
        } else if (!auchNotcode || !NotcodeEinloesen(db, treffer[0].Id, code)) {
            return false;
        }
        tx.Commit();
        return true;
    }

    /// <summary>Jeder Wiederherstellungscode gilt genau einmal. Er hat 100 Bit wie das Kennwort, deshalb genügt derselbe Hash.</summary>
    private static bool NotcodeEinloesen(Microsoft.Data.Sqlite.SqliteConnection db, long betreuer, string code) =>
        code.Length > 10 && db.Ausfuehren("DELETE FROM notcodes WHERE betreuer_id = $id AND hash = $hash", ("$id", betreuer), ("$hash", Schluessel.HashKundencode(code))) == 1;

    /// <summary>
    /// Neue Wiederherstellungscodes für ein verlorenes Handy. Die bisherigen gelten nicht mehr. Jeder ersetzt beim Anmelden
    /// einmal den Einmalcode; das Kennwort braucht es weiterhin.
    /// </summary>
    public List<string> NotcodesErzeugen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        db.Ausfuehren("DELETE FROM notcodes WHERE betreuer_id = $id", ("$id", id));
        var codes = Enumerable.Range(0, NotcodeZahl).Select(_ => Schluessel.NeuerKundencode()).ToList();
        foreach (var code in codes) {
            db.Ausfuehren("INSERT INTO notcodes (betreuer_id, hash) SELECT id, $hash FROM betreuer WHERE id = $id", ("$id", id), ("$hash", Schluessel.HashKundencode(code)));
        }
        tx.Commit();
        return codes;
    }

    /// <summary>Ein neues Geheimnis für die Authenticator-App, etwa auf einem neuen Handy. Das Kennwort bleibt, alle anderen Sitzungen enden.</summary>
    /// <returns>Das Geheimnis als Text, oder null, wenn es den Betreuer nicht gibt.</returns>
    public string? GeheimnisErneuern(long id, string? sitzung) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geheimnis = Totp.NeuesGeheimnis();
        if (db.Ausfuehren("UPDATE betreuer SET totp_geheimnis = $totp, totp_schritt = 0 WHERE id = $id", ("$id", id), ("$totp", geheimnis)) != 1) {
            return null;
        }
        AndereBeenden(db, id, sitzung);
        tx.Commit();
        return Totp.AlsText(geheimnis);
    }

    /// <summary>Macht einen Betreuer zum Verwalter oder nimmt ihm die Rolle.</summary>
    /// <returns>Falsch, wenn es ihn nicht gibt oder danach kein Verwalter mehr übrig wäre.</returns>
    public bool VerwalterSetzen(long id, bool verwalter) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("""
            UPDATE betreuer SET verwalter = $neu WHERE id = $id AND ($neu = 1 OR EXISTS (SELECT 1 FROM betreuer WHERE verwalter = 1 AND id <> $id))
            """, ("$id", id), ("$neu", verwalter ? 1 : 0)) == 1;
    }

    /// <returns>Der Betreuer, wenn die Sitzung noch gilt.</returns>
    public Betreuerkonto? BetreuerZu(string sitzung) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT b.id, b.name, b.mail, b.verwalter FROM sitzungen s JOIN betreuer b ON b.id = s.betreuer_id
            WHERE s.schluessel_hash = $hash AND s.gueltig_bis > $jetzt
            """, KontoLesen, ("$hash", Schluessel.Hash(sitzung)), ("$jetzt", Jetzt.Millisekunden())).FirstOrDefault();
    }

    public List<Betreuerkonto> Liste() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT id, name, mail, verwalter FROM betreuer ORDER BY name COLLATE NOCASE", KontoLesen);
    }

    public List<Betreuerstand> Uebersicht() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT b.id, b.name, b.mail, b.angemeldet_um,
                   (SELECT COUNT(*) FROM sitzungen s WHERE s.betreuer_id = b.id AND s.gueltig_bis > $jetzt),
                   (SELECT group_concat(e.name, ', ') FROM empfaenger e WHERE e.betreuer_id = b.id) AS empfaenger,
                   b.verwalter, (SELECT COUNT(*) FROM notcodes n WHERE n.betreuer_id = b.id)
            FROM betreuer b ORDER BY b.name COLLATE NOCASE
            """, z => new Betreuerstand(z.GetInt64(0), z.GetString(1), z.TextOderNull("mail"), z.ZeitOderNull("angemeldet_um"), z.GetInt32(4), z.TextOderNull("empfaenger")) {
                Verwalter = z.GetInt64(6) != 0, Notcodes = z.GetInt32(7),
            },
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
        return db.Zeilen("SELECT id, name, mail, verwalter FROM betreuer WHERE id = $id", KontoLesen, ("$id", id)).FirstOrDefault();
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
    /// <returns>Falsch, wenn es ihn nicht gibt oder er der letzte Verwalter ist: Ohne ihn käme niemand mehr in die Verwaltung.</returns>
    public bool Loeschen(long id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM betreuer WHERE id = $id AND EXISTS (SELECT 1 FROM betreuer WHERE verwalter = 1 AND id <> $id)", ("$id", id)) == 0) {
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

    private static Betreuerkonto KontoLesen(Microsoft.Data.Sqlite.SqliteDataReader z) => new(z.GetInt64(0), z.GetString(1), z.TextOderNull("mail")) { Verwalter = z.GetInt64(3) != 0 };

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
