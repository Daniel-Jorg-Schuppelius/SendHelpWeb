using System.Text.Json;
using SendHelp.Server.Vertrag;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <param name="Betreuer">Wer es war, soweit bekannt. Am Telefon und bei Schritten des Kunden niemand.</param>
public sealed record VerlaufZeile(DateTime Um, MeldungsStatus Status, Weg? Per, string? Betreuer = null);

public sealed record MeldungEinzelheiten(
    BetreuerMeldung Meldung, string Rechner, string Benutzer, Diagnose? Diagnose, IReadOnlyList<VerlaufZeile> Verlauf,
    int Anrufe, DateTime? LetzterAnruf, DateTime? MailUm, long KundeId, string? Notiz, Herkunft? Herkunft, long PlatzId) {
    public long? KategorieId { get; init; }
    public string? Kategorie { get; init; }

    /// <summary>Die Meldung, in der diese aufgegangen ist.</summary>
    public Guid? GehoertZu { get; init; }
}

/// <summary>Woher eine Meldung kam, die der Betreuer selbst angelegt hat. Der Kunde sieht sie nicht.</summary>
public enum Herkunft { Telefon, Mail, Persoenlich }

/// <summary>Was die Leiste auf jeder Seite wissen muss.</summary>
/// <param name="Antwort">Nummer der letzten ungelesenen Antwort des Kunden, sonst 0.</param>
public sealed record OffeneKurz(Guid Id, bool Neu, bool Dringend, int Antwort);

/// <summary>Eine Meldung in den Listen der Webübersicht, mit allem, was man vor dem Öffnen wissen will.</summary>
/// <param name="KundeTelefon">Aus der Kundenakte, falls in der Meldung keine Rückrufnummer steht.</param>
/// <param name="Rechner">Leer, wenn der Betreuer die Meldung ohne Computer angelegt hat.</param>
/// <param name="Minuten">Erfasste Zeit zu dieser Meldung.</param>
/// <param name="Gefragt">Die letzte Nachricht ist eine Rückfrage, der Kunde ist dran.</param>
public sealed record Listenzeile(
    BetreuerMeldung Meldung, long KundeId, string? KundeTelefon, string Rechner, string Benutzer, IReadOnlyList<string> Auffaellig, string? Notiz, int Minuten, Herkunft? Herkunft, bool Gefragt) {
    /// <summary>Der Betreuer, der sich um die Meldung kümmert. Null, solange sie niemand übernommen hat.</summary>
    public long? ZustaendigId { get; init; }
    public string? Zustaendig { get; init; }
    public long? KategorieId { get; init; }
    public string? Kategorie { get; init; }

    /// <summary>Die Meldung, in der diese aufgegangen ist.</summary>
    public Guid? GehoertZu { get; init; }
}

/// <summary>Speichert Meldungen und wacht über die Reihenfolge der Status.</summary>
public sealed partial class Meldungen(Datenbank datenbank, TimeProvider uhr, Grenzwerte grenzen) {
    public const int JeAntwort = 200;
    private static readonly TimeSpan AlarmFenster = TimeSpan.FromMinutes(10);

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <returns>Die Auskunft und ob die Meldung neu ist. Eine schon bekannte Id legt nichts an.</returns>
    public (MeldungAuskunft Auskunft, bool Neu) Anlegen(Arbeitsplatz platz, NeueMeldung meldung) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var id = meldung.Id.ToString();
        var besitzer = db.Wert<long>("SELECT arbeitsplatz_id FROM meldungen WHERE id = $id", ("$id", id));
        if (besitzer == platz.Id) {
            return (AuskunftZu(db, platz, id), false);
        }
        if (besitzer != 0) {
            throw ApiFehler.Konflikt("Diese Id ist schon vergeben.");
        }
        AlarmeBegrenzen(db, platz);

        var jetzt = Jetzt;
        // Eine falsch gehende Uhr beim Kunden soll keine Meldung aus der Zukunft erzeugen.
        var geschrieben = meldung.GeschriebenUm!.Value.UtcDateTime;
        geschrieben = geschrieben > jetzt ? jetzt : geschrieben;
        var diagnose = meldung.Diagnose is { ValueKind: JsonValueKind.Object } d ? d.GetRawText() : null;
        db.Ausfuehren("""
            INSERT INTO meldungen (id, arbeitsplatz_id, geschrieben_um, eingegangen_um, dringlichkeit, text, rueckruf, mail,
                                   diagnose, kurz, abgleichnummer, status, status_um, stand)
            VALUES ($id, $platz, $geschrieben, $jetzt, $dringlichkeit, $text, $rueckruf, $mail,
                    $diagnose, $kurz, $abgleich, $status, $jetzt, $stand)
            """,
            ("$id", id), ("$platz", platz.Id), ("$geschrieben", geschrieben.Millisekunden()), ("$jetzt", jetzt.Millisekunden()),
            ("$dringlichkeit", meldung.Dringlichkeit!.Value.ToString()), ("$text", meldung.Text!.Trim()),
            ("$rueckruf", string.IsNullOrWhiteSpace(meldung.Rueckruf) ? null : meldung.Rueckruf.Trim()),
            ("$mail", string.IsNullOrWhiteSpace(meldung.Mail) ? null : meldung.Mail.Trim()),
            ("$diagnose", diagnose), ("$kurz", Fernwartung.Kurz(diagnose)),
            ("$abgleich", Schluessel.NeueAbgleichnummer()), ("$status", nameof(MeldungsStatus.Angekommen)),
            ("$stand", NaechsterStand(db)));
        VerlaufSchreiben(db, id, MeldungsStatus.Angekommen, null);
        var auskunft = AuskunftZu(db, platz, id);
        tx.Commit();
        return (auskunft, true);
    }

    /// <summary>
    /// Ein Anruf oder eine Mail, vom Betreuer selbst notiert. Sie gilt sofort als gesehen und löst keinen Alarm aus.
    /// </summary>
    /// <param name="platz">Null, wenn es um keinen bestimmten Computer geht.</param>
    /// <returns>Null, wenn es Kunde oder Computer nicht gibt.</returns>
    public Guid? SelbstAnlegen(long kunde, long? platz, Herkunft herkunft, Dringlichkeit dringlichkeit, string text, string? rueckruf, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var jetzt = Jetzt.Millisekunden();
        if ((platz = PlatzZu(db, kunde, platz)) is null) {
            return null;
        }
        var id = Guid.NewGuid();
        db.Ausfuehren("""
            INSERT INTO meldungen (id, arbeitsplatz_id, geschrieben_um, eingegangen_um, dringlichkeit, text, rueckruf,
                                   abgleichnummer, status, status_um, bestaetigt_per, stand, herkunft)
            VALUES ($id, $platz, $jetzt, $jetzt, $dringlichkeit, $text, $rueckruf, '', $status, $jetzt, $per, $stand, $herkunft)
            """,
            ("$id", id.ToString()), ("$platz", platz), ("$jetzt", jetzt), ("$dringlichkeit", dringlichkeit.ToString()), ("$text", text.Trim()),
            ("$rueckruf", string.IsNullOrWhiteSpace(rueckruf) ? null : rueckruf.Trim()), ("$status", nameof(MeldungsStatus.Gesehen)),
            ("$per", nameof(Weg.Pc)), ("$stand", NaechsterStand(db)), ("$herkunft", herkunft.ToString()));
        // Nicht "Angekommen": Das zählte auf die Grenze, ab der Meldungen des Kunden abgewiesen werden.
        VerlaufSchreiben(db, id.ToString(), MeldungsStatus.Gesehen, Weg.Pc, betreuer);
        db.Ausfuehren("UPDATE meldungen SET zustaendig_id = $wer WHERE id = $id", ("$id", id.ToString()), ("$wer", betreuer));
        tx.Commit();
        return id;
    }

    /// <summary>Der Arbeitsplatz, an dem eine selbst notierte Meldung hängt: der gewählte Computer oder der unsichtbare Platz des Kunden.</summary>
    /// <returns>Null, wenn es Kunde oder Computer nicht gibt.</returns>
    private long? PlatzZu(SqliteConnection db, long kunde, long? platz) {
        if (platz is { } gewaehlt) {
            return db.Wert<long>("SELECT COUNT(*) FROM arbeitsplaetze WHERE id = $id AND kunde_id = $kunde AND intern = 0", ("$id", gewaehlt), ("$kunde", kunde)) == 0 ? null : gewaehlt;
        }
        if (db.Wert<long>("SELECT COUNT(*) FROM kunden WHERE id = $id", ("$id", kunde)) == 0) {
            return null;
        }
        return db.Zeilen("SELECT id FROM arbeitsplaetze WHERE kunde_id = $kunde AND intern = 1", z => (long?)z.GetInt64(0), ("$kunde", kunde)).FirstOrDefault()
            // Den Schlüssel dazu kennt niemand, und gesperrt ist der Platz auch.
            ?? db.Wert<long>("""
                INSERT INTO arbeitsplaetze (kunde_id, rechner, benutzer, schluessel_hash, angelegt_um, zuletzt_um, gesperrt, intern)
                VALUES ($kunde, '', '', $hash, $jetzt, $jetzt, 1, 1) RETURNING id
                """, ("$kunde", kunde), ("$hash", Schluessel.Hash(Schluessel.Neu())), ("$jetzt", Jetzt.Millisekunden()));
    }

    /// <summary>Korrigiert, wie dringend eine Meldung ist. Wird sie damit zur dringendsten, ruft der Dienst wie bei einer neuen an.</summary>
    /// <returns>Falsch, wenn es die Meldung nicht gibt.</returns>
    public bool DringlichkeitSetzen(Guid id, Dringlichkeit neu) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geaendert = db.Ausfuehren("UPDATE meldungen SET dringlichkeit = $neu, stand = $stand WHERE id = $id",
            ("$id", id.ToString()), ("$neu", neu.ToString()), ("$stand", NaechsterStand(db))) == 1;
        tx.Commit();
        return geaendert;
    }

    /// <summary>
    /// Der Betreuer nimmt eine erledigte Meldung wieder auf, etwa nach einem Fehlklick. Sie steht danach als gesehen da,
    /// ohne neuen Alarm, denn er weiß ja davon. Das Bildschirmfoto ist mit dem Erledigen gelöscht worden und bleibt weg.
    /// </summary>
    /// <returns>Falsch, wenn es die Meldung nicht gibt oder sie gar nicht erledigt ist.</returns>
    public bool WiederAufnehmen(Guid id, long? betreuer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM meldungen WHERE id = $id AND status = 'Erledigt'", ("$id", id.ToString())) == 0) {
            return false;
        }
        StatusSchreiben(db, id.ToString(), MeldungsStatus.Gesehen, Weg.Pc, null, null, betreuer);
        tx.Commit();
        return true;
    }

    /// <summary>Korrigiert den Text einer selbst notierten Meldung. Was ein Kunde geschrieben hat, bleibt, wie er es geschrieben hat.</summary>
    /// <returns>Falsch, wenn es die Meldung nicht gibt oder sie vom Kunden kam.</returns>
    public bool TextSetzen(Guid id, string text) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var geaendert = db.Ausfuehren("UPDATE meldungen SET text = $text, stand = $stand WHERE id = $id AND herkunft IS NOT NULL",
            ("$id", id.ToString()), ("$text", text.Trim()), ("$stand", NaechsterStand(db))) == 1;
        tx.Commit();
        return geaendert;
    }

    /// <summary>
    /// Hängt eine selbst notierte Meldung an einen anderen Kunden oder Computer, samt ihren Terminen und den noch nicht
    /// abgerechneten Zeiten. Was ein Kunde mit GetHelp geschickt hat, bleibt an seinem Computer: Sein Programm fragt
    /// unter dessen Schlüssel nach dem Stand.
    /// </summary>
    /// <param name="platz">Null, wenn es um keinen bestimmten Computer geht.</param>
    /// <returns>Falsch, wenn es Meldung, Kunde oder Computer nicht gibt oder die Meldung vom Kunden kam.</returns>
    public bool Umhaengen(Guid id, long kunde, long? platz) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (db.Wert<long>("SELECT COUNT(*) FROM meldungen WHERE id = $id AND herkunft IS NOT NULL", ("$id", id.ToString())) == 0 || PlatzZu(db, kunde, platz) is not { } ziel) {
            return false;
        }
        db.Ausfuehren("UPDATE meldungen SET arbeitsplatz_id = $platz, stand = $stand WHERE id = $id", ("$id", id.ToString()), ("$platz", ziel), ("$stand", NaechsterStand(db)));
        Termine.ZuKunde(db, kunde, "= $id", ("$id", id.ToString()));
        Zeiten.ZuKunde(db, kunde, "= $id", ("$id", id.ToString()));
        tx.Commit();
        return true;
    }

    /// <summary>Löscht eine einzelne Meldung endgültig, mit Gespräch, Bild und Verlauf. Erfasste Zeiten und Termine bleiben beim Kunden.</summary>
    /// <returns>Falsch, wenn es die Meldung nicht gibt.</returns>
    public bool Loeschen(Guid id) {
        bool geloescht;
        using (var db = datenbank.Oeffnen()) {
            using var tx = db.BeginTransaction();
            geloescht = Loeschung.MeldungenEntfernen(db, Jetzt, "id = $id", ("$id", id.ToString())) == 1;
            tx.Commit();
        }
        datenbank.WalLeeren(); // Sonst stünde der Text noch bis zu einer Stunde in der Begleitdatei.
        return geloescht;
    }

    /// <param name="bekannt">Nummer der letzten Nachricht, die der Client schon gespeichert hat.</param>
    public MeldungAuskunft Auskunft(Arbeitsplatz platz, Guid id, int bekannt = 0) {
        using var db = datenbank.Oeffnen();
        var auskunft = AuskunftZu(db, platz, id.ToString());
        // Erst nachsehen: Clients fragen alle zehn Sekunden, und Schreiben sperrt die Datenbank.
        if (bekannt > 0 && db.Wert<long>("SELECT COUNT(*) FROM nachrichten WHERE meldung_id = $id AND vom_kunden = 0 AND nr <= $bis AND angekommen_um IS NULL",
                ("$id", id.ToString()), ("$bis", bekannt)) > 0) {
            using var tx = db.BeginTransaction();
            FragenAngekommen(db, id, bekannt);
            NeuerStand(db, id);
            tx.Commit();
        }
        return auskunft;
    }

    /// <summary>"Problem besteht noch". Ist die Meldung ohnehin offen, bleibt alles, wie es ist.</summary>
    public MeldungAuskunft WiederOeffnen(Arbeitsplatz platz, Guid id) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (AuskunftZu(db, platz, id.ToString()).Status == MeldungsStatus.Erledigt) {
            AlarmeBegrenzen(db, platz);
            StatusSchreiben(db, id.ToString(), MeldungsStatus.Angekommen, null, null, null);
        }
        var auskunft = AuskunftZu(db, platz, id.ToString());
        tx.Commit();
        return auskunft;
    }

    public void ScreenshotSpeichern(Arbeitsplatz platz, Guid id, string typ, byte[] daten) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (AuskunftZu(db, platz, id.ToString()).Status == MeldungsStatus.Erledigt) {
            throw ApiFehler.Konflikt("Die Meldung ist schon erledigt.");
        }
        db.Ausfuehren("INSERT OR REPLACE INTO screenshots (meldung_id, typ, daten) VALUES ($id, $typ, $daten)",
            ("$id", id.ToString()), ("$typ", typ), ("$daten", daten));
        NeuerStand(db, id);
        tx.Commit();
    }

    /// <summary>
    /// Alles, was sich seit einem Stand geändert hat. Stand 0 liefert nur Offenes: Wer den Empfänger
    /// startet, will nicht alles Erledigte sehen. Gelöschte Meldungen kommen als erledigt, ohne jeden Inhalt.
    /// </summary>
    public BetreuerListe Seit(long seit) {
        using var db = datenbank.Oeffnen();
        // Zähler und Zeilen müssen zusammenpassen, sonst ginge eine Meldung dazwischen verloren.
        using var tx = db.BeginTransaction(deferred: true);
        var stand = db.Wert<long>("SELECT stand FROM zaehler");
        var zeilen = db.Zeilen($"""
            {BetreuerSpalten}
            WHERE m.stand > $seit{(seit > 0 ? "" : " AND m.status <> 'Erledigt'")}
            ORDER BY m.stand LIMIT {JeAntwort + 1}
            """,
            z => (Stand: z.GetInt64(z.GetOrdinal("stand")), Meldung: BetreuerMeldungLesen(z)), ("$seit", seit));
        if (seit > 0) {
            zeilen.AddRange(db.Zeilen($"SELECT stand, meldung_id, um FROM entfernt WHERE stand > $seit ORDER BY stand LIMIT {JeAntwort + 1}",
                z => (z.GetInt64(0), Entfernt(Guid.Parse(z.GetString(1)), z.Zeit("um"))), ("$seit", seit)));
            zeilen = [.. zeilen.OrderBy(z => z.Stand).Take(JeAntwort + 1)];
        }
        var weitere = zeilen.Count > JeAntwort;
        if (weitere) {
            zeilen.RemoveAt(JeAntwort);
            stand = zeilen[^1].Stand;
        }
        return new BetreuerListe(stand, weitere, [.. zeilen.Select(z => MitGespraech(db, z.Meldung))]);
    }

    /// <summary>
    /// Für die Webübersicht. Nur Offenes: neue Meldungen von Kunden, die nicht arbeiten können, Antworten und überfällige Rückrufe, dann übriges Unbeantwortetes, jeweils Dringendes und lange Wartendes zuerst.
    /// Sonst das zuletzt Eingegangene, auch Erledigtes.
    /// </summary>
    /// <param name="suche">Alle Wörter müssen vorkommen, irgendwo in Text, Notiz, Hinweis, Nachrichten, Kunde, Rechner oder Benutzer.</param>
    /// <param name="zeitraum">Eingegangen ab Von und vor Bis, in UTC.</param>
    public List<Listenzeile> Liste(bool nurOffene, long? kunde = null, string? suche = null, (DateTime Von, DateTime Bis)? zeitraum = null, int hoechstens = JeAntwort,
        Dringlichkeit? dringlichkeit = null, MeldungsStatus? status = null, long? zustaendig = null, bool ohneZustaendigen = false, long? kategorie = null) {
        using var db = datenbank.Oeffnen();
        // Das LIKE von SQLite kennt bei Umlauten keine Groß- und Kleinschreibung.
        db.CreateFunction("passt", (string text, string gesucht) => Kunden.Passt(text, gesucht));
        // Nur was wirklich gefragt ist, steht in der Abfrage. Mit "$kunde IS NULL OR ..." fände SQLite keinen Index.
        List<string> wo = [];
        void Wenn(bool gefragt, string bedingung) {
            if (gefragt) {
                wo.Add(bedingung);
            }
        }
        Wenn(nurOffene, "m.status <> 'Erledigt'");
        Wenn(kunde is not null, "k.id = $kunde");
        Wenn(!string.IsNullOrWhiteSpace(suche), """
            passt(concat_ws(char(10), m.text, m.notiz, m.hinweis, k.name, a.rechner, a.benutzer,
                (SELECT group_concat(text, char(10)) FROM nachrichten n WHERE n.meldung_id = m.id)), $suche)
            """);
        Wenn(dringlichkeit is not null, "m.dringlichkeit = $dringlichkeit");
        Wenn(status is not null, "m.status = $status");
        Wenn(zeitraum is not null, "m.eingegangen_um >= $von AND m.eingegangen_um < $bis");
        Wenn(ohneZustaendigen, "m.zustaendig_id IS NULL");
        Wenn(kategorie is not null, "m.kategorie_id = $kategorie");
        Wenn(zustaendig is not null && !ohneZustaendigen, "m.zustaendig_id = $zustaendig");
        const string dringendesZuerst = """
            CASE WHEN antwort_um IS NOT NULL THEN 0 WHEN m.status = 'Rueckruf' AND m.rueckruf_um < $jetzt THEN 0
                 WHEN m.status = 'Angekommen' THEN CASE m.dringlichkeit WHEN 'Arbeitsunfaehig' THEN 0 ELSE 1 END ELSE 2 END,
            CASE m.dringlichkeit WHEN 'Arbeitsunfaehig' THEN 0 WHEN 'Stoert' THEN 1 ELSE 2 END,
            COALESCE(m.rueckruf_um, m.status_um)
            """;
        return db.Zeilen($"""
            {BetreuerSpalten}
            {(wo.Count > 0 ? "WHERE " + string.Join(" AND ", wo) : "")}
            ORDER BY {(nurOffene ? dringendesZuerst : "m.eingegangen_um DESC")} LIMIT $n
            """, ListenzeileLesen, ("$kunde", kunde), ("$suche", suche),
            ("$von", zeitraum?.Von.Millisekunden()), ("$bis", zeitraum?.Bis.Millisekunden()), ("$jetzt", Jetzt.Millisekunden()), ("$n", hoechstens),
            ("$dringlichkeit", dringlichkeit?.ToString()), ("$status", status?.ToString()), ("$zustaendig", zustaendig), ("$kategorie", kategorie));
    }

    /// <summary>Was ein PC gemeldet hat, unter allen seinen Benutzern. Das Neueste zuerst.</summary>
    public List<Listenzeile> VomComputer(long kunde, string rechner, int hoechstens) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(BetreuerSpalten + " WHERE k.id = $kunde AND a.intern = 0 AND a.rechner = $rechner COLLATE NOCASE ORDER BY m.eingegangen_um DESC LIMIT $n",
            ListenzeileLesen, ("$kunde", kunde), ("$rechner", rechner), ("$n", hoechstens));
    }

    /// <summary>Wer sich um die Meldung kümmert. Der Kunde und die Empfänger erfahren davon nichts, deshalb ohne neuen Stand.</summary>
    /// <param name="betreuer">Null nimmt sie wieder allen.</param>
    /// <returns>Falsch, wenn es Meldung oder Betreuer nicht gibt.</returns>
    public bool ZustaendigSetzen(Guid id, long? betreuer) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE meldungen SET zustaendig_id = $wer WHERE id = $id AND ($wer IS NULL OR EXISTS (SELECT 1 FROM betreuer WHERE id = $wer))",
            ("$id", id.ToString()), ("$wer", betreuer)) == 1;
    }

    /// <summary>Ordnet die Meldung ein. Der Kunde und die Empfänger erfahren davon nichts.</summary>
    /// <param name="kategorie">Null nimmt die Kategorie wieder heraus.</param>
    /// <returns>Falsch, wenn es Meldung oder Kategorie nicht gibt.</returns>
    public bool KategorieSetzen(Guid id, long? kategorie) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE meldungen SET kategorie_id = $was WHERE id = $id AND ($was IS NULL OR EXISTS (SELECT 1 FROM kategorien WHERE id = $was))",
            ("$id", id.ToString()), ("$was", kategorie)) == 1;
    }

    /// <summary>
    /// Zwei Meldungen zur selben Sache: Die eine geht in der anderen auf. Ihre Zeiten, Termine und Uhren wandern mit, ihr Text
    /// steht danach in der Notiz der anderen. Sie selbst bleibt als erledigt stehen und verweist auf die andere, denn
    /// GetHelp fragt weiter nach ihrem Stand; der Kunde liest dort, dass sie zusammen bearbeitet wird.
    /// </summary>
    /// <param name="quelle">Die Meldung, die aufgeht.</param>
    /// <returns>Was dagegen spricht, oder null.</returns>
    public string? Zusammenfuehren(Guid quelle, Guid ziel, long? betreuer) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        (long Kunde, MeldungsStatus Status, string Text, string? Notiz, DateTime Um, string Rechner, string Benutzer, bool Aufgegangen)? Lesen(Guid id) =>
            db.Zeilen(BetreuerSpalten + " WHERE m.id = $id", z => ((long, MeldungsStatus, string, string?, DateTime, string, string, bool)?)(z.GetInt64(z.GetOrdinal("kunde_id")),
                Enum.Parse<MeldungsStatus>(z.Text("status")), z.Text("text"), z.TextOderNull("notiz"), z.Zeit("eingegangen_um"), z.Text("rechner"), z.Text("benutzer"),
                !z.IsDBNull(z.GetOrdinal("gehoert_zu"))), ("$id", id.ToString())).FirstOrDefault();
        if (Lesen(quelle) is not { } q || Lesen(ziel) is not { } z) {
            return "Eine der beiden Meldungen gibt es nicht mehr.";
        }
        if (quelle == ziel || q.Kunde != z.Kunde) {
            return "Zusammenführen geht nur mit einer anderen Meldung desselben Kunden.";
        }
        if (q.Aufgegangen || z.Aufgegangen) {
            return "Eine der beiden Meldungen ist schon in einer anderen aufgegangen.";
        }
        if (z.Status == MeldungsStatus.Erledigt) {
            return "Die andere Meldung ist schon erledigt.";
        }
        (string, object?)[] beide = [("$quelle", quelle.ToString()), ("$ziel", ziel.ToString()), ("$jetzt", Jetzt.Millisekunden())];
        db.Ausfuehren("UPDATE zeiten SET meldung_id = $ziel WHERE meldung_id = $quelle", beide);
        Zeiten.Anstossen(db, "meldung_id = $ziel", ("$ziel", ziel.ToString()));
        db.Ausfuehren("UPDATE termine SET meldung_id = $ziel WHERE meldung_id = $quelle", beide);
        // Läuft an der einen noch eine Uhr, steht ihre Zeit danach angehalten an der anderen.
        db.Ausfuehren("""
            INSERT INTO uhren (meldung_id, betreuer_id, seit, summe)
            SELECT $ziel, betreuer_id, NULL, summe + CASE WHEN seit IS NULL THEN 0 ELSE MAX(0, $jetzt - seit) END FROM uhren WHERE meldung_id = $quelle
            ON CONFLICT (meldung_id, betreuer_id) DO UPDATE SET summe = summe + excluded.summe
            """, beide);
        db.Ausfuehren("DELETE FROM uhren WHERE meldung_id = $quelle", beide);
        var woher = q.Rechner.Length > 0 ? $" ({q.Benutzer} an {q.Rechner})" : "";
        var notiz = string.Join("\n\n", new[] { z.Notiz, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Zusammengeführt mit der Meldung vom {q.Um:dd.MM.yyyy HH:mm} UTC{woher}:\n{q.Text}"), q.Notiz }
            .Where(t => !string.IsNullOrWhiteSpace(t)));
        db.Ausfuehren("UPDATE meldungen SET notiz = $notiz WHERE id = $ziel", ("$ziel", ziel.ToString()), ("$notiz", notiz.Length > KundenGrenzen.Notiz ? notiz[..KundenGrenzen.Notiz] : notiz));
        db.Ausfuehren("UPDATE meldungen SET gehoert_zu = $ziel WHERE id = $quelle", beide);
        if (q.Status != MeldungsStatus.Erledigt) {
            StatusSchreiben(db, quelle.ToString(), MeldungsStatus.Erledigt, Weg.Pc, null, "Wird zusammen mit einer anderen Meldung bearbeitet.", betreuer);
        }
        tx.Commit();
        return null;
    }

    public long? Zustaendig(Guid id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("SELECT zustaendig_id FROM meldungen WHERE id = $id", z => z.IsDBNull(0) ? (long?)null : z.GetInt64(0), ("$id", id.ToString())).FirstOrDefault();
    }

    public int Anzahl(long kunde) {
        using var db = datenbank.Oeffnen();
        return (int)db.Wert<long>("SELECT COUNT(*) FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id WHERE a.kunde_id = $kunde", ("$kunde", kunde));
    }

    public List<Listenzeile> ErledigtSeit(DateTime ab, int hoechstens) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(BetreuerSpalten + " WHERE m.status = 'Erledigt' AND m.status_um >= $ab ORDER BY m.status_um DESC LIMIT $n",
            ListenzeileLesen, ("$ab", ab.Millisekunden()), ("$n", hoechstens));
    }

    /// <summary>
    /// Was derselbe Computer sonst gemeldet hat, egal unter welchem Benutzer. Das Neueste zuerst. Geht es um keinen
    /// bestimmten Computer, dann alles von diesem Kunden.
    /// </summary>
    public List<Listenzeile> VomSelbenComputer(MeldungEinzelheiten meldung, int hoechstens) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen(BetreuerSpalten + " WHERE k.id = $kunde AND ($rechner = '' OR a.rechner = $rechner COLLATE NOCASE) AND m.id <> $id ORDER BY m.eingegangen_um DESC LIMIT $n",
            ListenzeileLesen, ("$kunde", meldung.KundeId), ("$rechner", meldung.Rechner), ("$id", meldung.Meldung.Id.ToString()), ("$n", hoechstens));
    }

    /// <summary>Eine Notiz nur für den Betreuer. Kunde und Empfänger bekommen sie nie.</summary>
    public bool NotizSetzen(Guid id, string? notiz) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("UPDATE meldungen SET notiz = $notiz WHERE id = $id",
            ("$id", id.ToString()), ("$notiz", string.IsNullOrWhiteSpace(notiz) ? null : notiz.Trim())) == 1;
    }

    public List<OffeneKurz> OffeneKurz() {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT id, status = 'Angekommen', dringlichkeit = 'Arbeitsunfaehig',
                   (SELECT COALESCE(MAX(nr), 0) FROM nachrichten n WHERE n.meldung_id = m.id AND n.vom_kunden = 1 AND n.angekommen_um IS NULL)
            FROM meldungen m WHERE status <> 'Erledigt'
            """,
            z => new OffeneKurz(Guid.Parse(z.GetString(0)), z.GetInt64(1) != 0, z.GetInt64(2) != 0, z.GetInt32(3)));
    }

    public MeldungEinzelheiten? Einzelheiten(Guid id) {
        using var db = datenbank.Oeffnen();
        var verlauf = db.Zeilen("SELECT v.um, v.status, v.per, b.name AS betreuer FROM verlauf v LEFT JOIN betreuer b ON b.id = v.betreuer_id WHERE v.meldung_id = $id ORDER BY v.id",
            z => new VerlaufZeile(z.Zeit("um"), Enum.Parse<MeldungsStatus>(z.Text("status")),
                z.TextOderNull("per") is { } per ? Enum.Parse<Weg>(per) : null, z.TextOderNull("betreuer")), ("$id", id.ToString()));
        var alarm = db.Zeilen("SELECT anrufe, letzter_um, mail_um FROM alarme WHERE meldung_id = $id",
            z => (Anrufe: z.GetInt32(0), Letzter: z.ZeitOderNull("letzter_um"), Mail: z.ZeitOderNull("mail_um")), ("$id", id.ToString())).FirstOrDefault();
        // Nur hier die ganze Diagnose. Die Spalten für die Listen enthalten bloß ihre Kurzfassung.
        var diagnose = Fernwartung.DiagnoseLesen(db.Wert<string>("SELECT diagnose FROM meldungen WHERE id = $id", ("$id", id.ToString())));
        return db.Zeilen(BetreuerSpalten + " WHERE m.id = $id",
            z => new MeldungEinzelheiten(BetreuerMeldungLesen(z), z.Text("rechner"), z.Text("benutzer"),
                diagnose, verlauf,
                alarm.Anrufe, alarm.Letzter, alarm.Mail, z.GetInt64(z.GetOrdinal("kunde_id")), z.TextOderNull("notiz"),
                HerkunftLesen(z), z.GetInt64(z.GetOrdinal("arbeitsplatz_id"))) {
                KategorieId = z.IsDBNull(z.GetOrdinal("kategorie_id")) ? null : z.GetInt64(z.GetOrdinal("kategorie_id")), Kategorie = z.TextOderNull("kategorie"),
                GehoertZu = z.TextOderNull("gehoert_zu") is { } zu ? Guid.Parse(zu) : null,
            }, ("$id", id.ToString())).FirstOrDefault();
    }

    public Computerangaben Computer(Guid id) {
        using var db = datenbank.Oeffnen();
        return db.Zeilen("""
            SELECT a.rechner, a.benutzer, d.eingegangen_um AS diagnose_um, d.diagnose FROM meldungen m
            JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id AND a.intern = 0
            LEFT JOIN meldungen d ON d.id = (SELECT id FROM meldungen x WHERE x.arbeitsplatz_id = m.arbeitsplatz_id AND x.diagnose IS NOT NULL
                AND x.eingegangen_um <= m.eingegangen_um ORDER BY x.id = m.id DESC, x.eingegangen_um DESC LIMIT 1)
            WHERE m.id = $id
            """, z => {
                var diagnose = Fernwartung.DiagnoseLesen(z.TextOderNull("diagnose"));
                return new Computerangaben(z.Text("rechner"), z.Text("benutzer"), diagnose is null ? null : z.ZeitOderNull("diagnose_um"),
                    Kunden.Auffaelliges(diagnose), diagnose?.Gruppen ?? []);
            }, ("$id", id.ToString())).FirstOrDefault() ?? throw ApiFehler.Unbekannt();
    }

    public (string Typ, byte[] Daten)? Bild(Guid id) {
        using var db = datenbank.Oeffnen();
        var bild = db.Zeilen("SELECT typ, daten FROM screenshots WHERE meldung_id = $id",
            z => (z.GetString(0), z.GetFieldValue<byte[]>(1)), ("$id", id.ToString()));
        return bild.Count > 0 ? bild[0] : null;
    }

    /// <param name="betreuer">Wer es war. Null am Telefon und bei einem Empfänger, der noch niemandem zugeordnet ist.</param>
    public BetreuerMeldung StatusSetzen(Guid id, MeldungsStatus neu, DateTime? rueckrufUm, string? hinweis, Weg per, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        var alt = BetreuerMeldungZu(db, id);
        var erlaubt = (alt.Status, neu) switch {
            (MeldungsStatus.Erledigt, _) => false,
            (_, MeldungsStatus.Rueckruf or MeldungsStatus.Erledigt) => true,
            (MeldungsStatus.Angekommen, MeldungsStatus.Gesehen) => true,
            // Am Telefon bestätigt, jetzt am PC gelesen: Das darf der Kunde erfahren.
            (MeldungsStatus.Gesehen, MeldungsStatus.Gesehen) => alt.BestaetigtPer == Weg.Telefon && per == Weg.Pc,
            _ => false,
        };
        if (erlaubt) {
            StatusSchreiben(db, id.ToString(), neu, per, rueckrufUm, hinweis, betreuer);
        } else if (neu == MeldungsStatus.Gesehen && alt is { AntwortUm: not null, Status: not MeldungsStatus.Erledigt }) {
            // Gemeint ist die Antwort des Kunden. Ein zugesagter Rückruf bleibt dabei stehen.
            AntwortenGelesen(db, id.ToString());
            NeuerStand(db, id);
        } else if (alt.Status != neu) {
            throw ApiFehler.Konflikt($"Die Meldung steht schon auf \"{alt.Status}\".");
        }
        var ergebnis = MitGespraech(db, BetreuerMeldungZu(db, id));
        tx.Commit();
        if (alt.HatScreenshot && !ergebnis.HatScreenshot) {
            datenbank.WalLeeren(); // Sonst stünde das gelöschte Bild noch bis zu einer Stunde in der Begleitdatei.
        }
        return ergebnis;
    }

    /// <summary>
    /// Zeigt dem Kunden einen Termin oder dessen Absage in seiner Meldung. Damit ist sie beantwortet und ein zugesagter
    /// Rückruf eingelöst. Erledigtes bleibt, wie es ist.
    /// </summary>
    public void TerminMitteilen(Guid id, string hinweis, long? betreuer = null) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        if (BetreuerMeldungZu(db, id).Status != MeldungsStatus.Erledigt) {
            StatusSchreiben(db, id.ToString(), MeldungsStatus.Gesehen, Weg.Pc, null, hinweis, betreuer);
        }
        tx.Commit();
    }

    /// <summary>Setzt nur, was noch unbeantwortet ist: Was am PC inzwischen zugesagt wurde, gilt mehr als die Taste.</summary>
    public void AmTelefonBestaetigt(IEnumerable<Guid> ids, MeldungsStatus status, DateTime? rueckrufUm) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        // Während des Anrufs kann eine Meldung auch gelöscht worden sein.
        foreach (var id in ids.Where(i => db.Wert<string>("SELECT status FROM meldungen WHERE id = $id", ("$id", i.ToString())) == nameof(MeldungsStatus.Angekommen))) {
            StatusSchreiben(db, id.ToString(), status, Weg.Telefon, rueckrufUm, null);
        }
        tx.Commit();
    }

    // Gezählt wird, was beim Betreuer Alarm auslöst: neue und wieder geöffnete Meldungen.
    private void AlarmeBegrenzen(SqliteConnection db, Arbeitsplatz platz) {
        const string zaehlen = """
            SELECT COUNT(*) FROM verlauf v JOIN meldungen m ON m.id = v.meldung_id
            JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id
            WHERE v.status = 'Angekommen' AND v.um > $ab AND
            """;
        var ab = ("$ab", (object?)(Jetzt - AlarmFenster).Millisekunden());
        if (db.Wert<long>(zaehlen + " a.id = $platz", ab, ("$platz", platz.Id)) >= grenzen.AlarmeJeArbeitsplatz ||
            db.Wert<long>(zaehlen + " a.kunde_id = $kunde", ab, ("$kunde", platz.KundeId)) >= grenzen.AlarmeJeKunde) {
            throw ApiFehler.ZuViele("Zu viele Meldungen in kurzer Zeit. Bitte anrufen.", (int)AlarmFenster.TotalSeconds);
        }
    }

    private void StatusSchreiben(
        SqliteConnection db, string id, MeldungsStatus status, Weg? per, DateTime? rueckrufUm, string? hinweis, long? betreuer = null) {
        db.Ausfuehren("""
            UPDATE meldungen SET status = $status, status_um = $jetzt, bestaetigt_per = $per,
                rueckruf_um = $rueckruf, hinweis = $hinweis, stand = $stand WHERE id = $id
            """,
            ("$id", id), ("$status", status.ToString()), ("$jetzt", Jetzt.Millisekunden()), ("$per", per?.ToString()),
            ("$rueckruf", rueckrufUm?.Millisekunden()), ("$hinweis", string.IsNullOrWhiteSpace(hinweis) ? null : hinweis.Trim()),
            ("$stand", NaechsterStand(db)));
        VerlaufSchreiben(db, id, status, per, betreuer);
        // Wer als Erster etwas tut, hat die Meldung. Am Telefon bestätigt niemand Bestimmtes.
        if (betreuer is not null) {
            db.Ausfuehren("UPDATE meldungen SET zustaendig_id = $wer WHERE id = $id AND zustaendig_id IS NULL", ("$id", id), ("$wer", betreuer));
        }
        // Das Bild hilft nur beim Beheben. Danach braucht es niemand mehr.
        if (status == MeldungsStatus.Erledigt) {
            db.Ausfuehren("DELETE FROM screenshots WHERE meldung_id = $id", ("$id", id));
        }
        // Am Telefon hört der Betreuer nur, dass es etwas gibt.
        if (per == Weg.Pc) {
            AntwortenGelesen(db, id);
        }
    }

    private void VerlaufSchreiben(SqliteConnection db, string id, MeldungsStatus status, Weg? per, long? betreuer = null) =>
        db.Ausfuehren("INSERT INTO verlauf (meldung_id, um, status, per, betreuer_id) VALUES ($id, $um, $status, $per, $wer)",
            ("$id", id), ("$um", Jetzt.Millisekunden()), ("$status", status.ToString()), ("$per", per?.ToString()), ("$wer", betreuer));

    private static long NaechsterStand(SqliteConnection db) =>
        db.Wert<long>("UPDATE zaehler SET stand = stand + 1 RETURNING stand");

    private static MeldungAuskunft AuskunftZu(SqliteConnection db, Arbeitsplatz platz, string id) =>
        // Ohne die Diagnose: Clients fragen alle zehn Sekunden.
        db.Zeilen("SELECT id, status, status_um, bestaetigt_per, abgleichnummer, rueckruf_um, hinweis FROM meldungen WHERE id = $id AND arbeitsplatz_id = $platz",
            z => new MeldungAuskunft(Guid.Parse(z.Text("id")), Enum.Parse<MeldungsStatus>(z.Text("status")), z.Zeit("status_um"),
                WegLesen(z), z.Text("abgleichnummer"), z.ZeitOderNull("rueckruf_um"), z.TextOderNull("hinweis")) {
                Nachrichten = db.Zeilen("SELECT * FROM nachrichten WHERE meldung_id = $id ORDER BY nr", NachrichtLesen, ("$id", id)) is { Count: > 0 } nachrichten ? nachrichten : null,
            },
            ("$id", id), ("$platz", platz.Id)).FirstOrDefault() ?? throw ApiFehler.Unbekannt();

    private const string BetreuerSpalten = """
        SELECT m.id, m.arbeitsplatz_id, m.geschrieben_um, m.eingegangen_um, m.dringlichkeit, m.text, m.rueckruf, m.mail, m.abgleichnummer,
               m.status, m.status_um, m.bestaetigt_per, m.rueckruf_um, m.hinweis, m.stand, m.notiz, m.herkunft, m.kurz AS diagnose,
               k.name AS kunde, k.id AS kunde_id, k.telefon AS kunde_telefon, a.rechner, a.benutzer, a.intern,
               EXISTS (SELECT 1 FROM screenshots s WHERE s.meldung_id = m.id) AS hat_screenshot,
               (SELECT COALESCE(SUM(minuten), 0) FROM zeiten z WHERE z.meldung_id = m.id) AS minuten,
               (SELECT group_concat(text, char(10) ORDER BY nr) FROM nachrichten n WHERE n.meldung_id = m.id AND n.vom_kunden = 1 AND n.angekommen_um IS NULL) AS antwort,
               (SELECT MAX(um) FROM nachrichten n WHERE n.meldung_id = m.id AND n.vom_kunden = 1 AND n.angekommen_um IS NULL) AS antwort_um,
               COALESCE((SELECT vom_kunden = 0 FROM nachrichten n WHERE n.meldung_id = m.id ORDER BY nr DESC LIMIT 1), 0) AS gefragt,
               m.zustaendig_id, (SELECT name FROM betreuer b WHERE b.id = m.zustaendig_id) AS zustaendig,
               m.kategorie_id, (SELECT name FROM kategorien c WHERE c.id = m.kategorie_id) AS kategorie, m.gehoert_zu
        FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id
        """;

    private static BetreuerMeldung BetreuerMeldungZu(SqliteConnection db, Guid id) =>
        db.Zeilen(BetreuerSpalten + " WHERE m.id = $id", BetreuerMeldungLesen, ("$id", id.ToString())).FirstOrDefault()
        ?? throw ApiFehler.Unbekannt();

    private static BetreuerMeldung BetreuerMeldungLesen(SqliteDataReader z) => BetreuerMeldungLesen(z, Fernwartung.DiagnoseLesen(z.TextOderNull("diagnose")));

    /// <param name="kurz">Die Kurzfassung der Diagnose aus derselben Zeile.</param>
    private static BetreuerMeldung BetreuerMeldungLesen(SqliteDataReader z, Diagnose? kurz) {
        var ziele = Fernwartung.Ziele(kurz).ToLookup(f => f.IstTeamViewer());
        return new(
            Guid.Parse(z.Text("id")), z.Text("kunde"), Enum.Parse<Dringlichkeit>(z.Text("dringlichkeit")), z.Text("text"),
            z.TextOderNull("rueckruf"), z.Text("abgleichnummer"), z.Zeit("geschrieben_um"), z.Zeit("eingegangen_um"),
            z.GetInt64(z.GetOrdinal("hat_screenshot")) != 0, Enum.Parse<MeldungsStatus>(z.Text("status")), z.Zeit("status_um"),
            WegLesen(z), z.ZeitOderNull("rueckruf_um"), z.TextOderNull("hinweis"),
            [.. ziele[false]]) {
            TeamViewer = [.. ziele[true]], Antwort = z.TextOderNull("antwort"), AntwortUm = z.ZeitOderNull("antwort_um"), Rechner = z.GetInt64(z.GetOrdinal("intern")) != 0 ? null : z.Text("rechner"), Mail = z.TextOderNull("mail"),
        };
    }

    private static Listenzeile ListenzeileLesen(SqliteDataReader z) {
        var kurz = Fernwartung.DiagnoseLesen(z.TextOderNull("diagnose"));
        return new(BetreuerMeldungLesen(z, kurz), z.GetInt64(z.GetOrdinal("kunde_id")), z.TextOderNull("kunde_telefon"), z.Text("rechner"), z.Text("benutzer"),
            Kunden.Auffaelliges(kurz), z.TextOderNull("notiz"), z.GetInt32(z.GetOrdinal("minuten")), HerkunftLesen(z),
            z.GetInt64(z.GetOrdinal("gefragt")) != 0) {
            ZustaendigId = z.IsDBNull(z.GetOrdinal("zustaendig_id")) ? null : z.GetInt64(z.GetOrdinal("zustaendig_id")), Zustaendig = z.TextOderNull("zustaendig"),
            KategorieId = z.IsDBNull(z.GetOrdinal("kategorie_id")) ? null : z.GetInt64(z.GetOrdinal("kategorie_id")), Kategorie = z.TextOderNull("kategorie"),
            GehoertZu = z.TextOderNull("gehoert_zu") is { } zu ? Guid.Parse(zu) : null,
        };
    }

    private static BetreuerMeldung Entfernt(Guid id, DateTime um) =>
        new(id, "", Dringlichkeit.Frage, "", null, "", um, um, false, MeldungsStatus.Erledigt, um, null, null, null, []);

    private static Herkunft? HerkunftLesen(SqliteDataReader z) =>
        z.TextOderNull("herkunft") is { } herkunft ? Enum.Parse<Herkunft>(herkunft) : null;

    private static Weg? WegLesen(SqliteDataReader z) =>
        z.TextOderNull("bestaetigt_per") is { } per ? Enum.Parse<Weg>(per) : null;
}
