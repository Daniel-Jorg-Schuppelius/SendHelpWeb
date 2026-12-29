using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Alarm;

/// <param name="Seit">Eingang oder Wiederöffnen. Mit jedem Wiederöffnen beginnt die Zählung neu.</param>
/// <param name="Ansage">Wie der Kunde am Telefon und in der E-Mail heißt.</param>
public sealed record OffeneMeldung(
    Guid Id, string Ansage, bool Nachts, Dringlichkeit Dringlichkeit, DateTime Seit, int Anrufe, DateTime? LetzterAnruf, bool Gemailt);

public sealed record Alarmergebnis(bool Geklappt, DateTime Um, string Text);

/// <summary>Merkt sich Anrufe und E-Mails, damit ein Neustart des Dienstes nichts wiederholt.</summary>
public sealed class Alarmspeicher(Datenbank datenbank) {
    public List<OffeneMeldung> Offene() {
        using var db = datenbank.Oeffnen();
        // "<> 'Erledigt'" sagt dasselbe noch einmal, aber erst damit nimmt SQLite den Index über das Offene. Die Abfrage läuft alle zwei Sekunden.
        return db.Zeilen("""
            SELECT m.id, COALESCE(k.ansage, k.name) AS ansage, k.nachts, m.dringlichkeit, m.status_um,
                   COALESCE(l.anrufe, 0) AS anrufe, l.letzter_um, l.mail_um
            FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id
            LEFT JOIN alarme l ON l.meldung_id = m.id AND l.seit = m.status_um
            WHERE m.status = 'Angekommen' AND m.status <> 'Erledigt' ORDER BY m.status_um
            """,
            z => new OffeneMeldung(Guid.Parse(z.Text("id")), z.Text("ansage"), z.GetInt64(2) != 0, Enum.Parse<Dringlichkeit>(z.Text("dringlichkeit")),
                z.Zeit("status_um"), z.GetInt32(5), z.ZeitOderNull("letzter_um"), z.ZeitOderNull("mail_um") is not null));
    }

    public void AnrufMerken(IEnumerable<OffeneMeldung> meldungen, DateTime um) => Merken(meldungen, um, null);

    public void MailMerken(IEnumerable<OffeneMeldung> meldungen, DateTime um) => Merken(meldungen, null, um);

    private void Merken(IEnumerable<OffeneMeldung> meldungen, DateTime? anruf, DateTime? mail) {
        using var db = datenbank.Oeffnen();
        using var tx = db.BeginTransaction();
        foreach (var m in meldungen) {
            db.Ausfuehren("""
                INSERT INTO alarme (meldung_id, seit, anrufe, letzter_um, mail_um)
                SELECT $id, $seit, $mehr, $anruf, $mail WHERE EXISTS (SELECT 1 FROM meldungen WHERE id = $id) -- inzwischen gelöscht?
                ON CONFLICT (meldung_id) DO UPDATE SET
                    anrufe = CASE WHEN seit = excluded.seit THEN anrufe ELSE 0 END + excluded.anrufe,
                    letzter_um = COALESCE(excluded.letzter_um, CASE WHEN seit = excluded.seit THEN letzter_um END),
                    mail_um = COALESCE(excluded.mail_um, CASE WHEN seit = excluded.seit THEN mail_um END),
                    seit = excluded.seit
                """, ("$id", m.Id.ToString()), ("$seit", m.Seit.Millisekunden()), ("$mehr", anruf is null ? 0 : 1),
                ("$anruf", anruf?.Millisekunden()), ("$mail", mail?.Millisekunden()));
        }
        tx.Commit();
    }

    public bool EmpfaengerVerbunden(DateTime seit) {
        using var db = datenbank.Oeffnen();
        return db.Wert<long>("SELECT COUNT(*) FROM empfaenger WHERE gesperrt = 0 AND zuletzt_um > $seit", ("$seit", seit.Millisekunden())) > 0;
    }

    /// <summary>Für die Verwaltung: ob der letzte Anruf und die letzte E-Mail geklappt haben.</summary>
    public void ErgebnisMerken(string art, bool geklappt, string text, DateTime um) =>
        MerkerSetzen("ergebnis-" + art, $"{(geklappt ? 1 : 0)}|{um.Millisekunden()}|{text}");

    public Alarmergebnis? Ergebnis(string art) {
        using var db = datenbank.Oeffnen();
        return db.Wert<string>("SELECT wert FROM merker WHERE name = $name", ("$name", "ergebnis-" + art))?.Split('|', 3) is [var ok, var um, var text]
            ? new Alarmergebnis(ok == "1", DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(um, System.Globalization.CultureInfo.InvariantCulture)).UtcDateTime, text)
            : null;
    }

    /// <summary>Den Test führt die Alarmierung aus, denn ein zweiter Anruf neben einem echten ginge schief.</summary>
    public void TestWuenschen(string art, DateTime um) =>
        MerkerSetzen("wunsch-" + art, um.Millisekunden().ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <returns>Falsch auch bei einem alten Wunsch: Nach einem Neustart soll nicht plötzlich das Telefon klingeln.</returns>
    public bool TestAbholen(string art, DateTime jetzt) {
        using var db = datenbank.Oeffnen();
        var name = ("$name", (object?)("wunsch-" + art));
        if (db.Wert<string>("SELECT wert FROM merker WHERE name = $name", name) is not { } wert) {
            return false;
        }
        db.Ausfuehren("DELETE FROM merker WHERE name = $name", name);
        return long.Parse(wert, System.Globalization.CultureInfo.InvariantCulture) > (jetzt - TimeSpan.FromMinutes(5)).Millisekunden();
    }

    private void MerkerSetzen(string name, string wert) {
        using var db = datenbank.Oeffnen();
        db.Ausfuehren("INSERT INTO merker (name, wert) VALUES ($name, $wert) ON CONFLICT (name) DO UPDATE SET wert = excluded.wert",
            ("$name", name), ("$wert", wert));
    }

    /// <returns>Falsch, wenn der Testanruf an diesem Tag schon war.</returns>
    public bool TestanrufBeginnen(DateOnly tag) {
        using var db = datenbank.Oeffnen();
        return db.Ausfuehren("""
            INSERT INTO merker (name, wert) VALUES ('testanruf', $tag)
            ON CONFLICT (name) DO UPDATE SET wert = excluded.wert WHERE wert <> excluded.wert
            """, ("$tag", tag.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))) == 1;
    }
}
