using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>
/// Öffnet die SQLite-Datei und legt das Schema an. Zeiten stehen als Unix-Millisekunden in UTC.
/// Neue Schemafassungen kommen als weiterer Eintrag ans Ende von <see cref="Schritte"/>; bestehende
/// Einträge bleiben unverändert.
/// </summary>
public sealed class Datenbank {
    /// <summary>Die Fassung des Aufbaus, die dieser Dienst erwartet.</summary>
    internal static int Fassung => Schritte.Length;

    private static readonly string[] Schritte = [
        """
        CREATE TABLE kunden (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            code_hash TEXT NOT NULL UNIQUE,
            code_gueltig_bis INTEGER NOT NULL
        );
        CREATE TABLE arbeitsplaetze (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id),
            rechner TEXT NOT NULL,
            benutzer TEXT NOT NULL,
            schluessel_hash TEXT NOT NULL UNIQUE,
            angelegt_um INTEGER NOT NULL,
            zuletzt_um INTEGER NOT NULL,
            gesperrt INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX arbeitsplaetze_kunde ON arbeitsplaetze(kunde_id);
        CREATE TABLE empfaenger (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            schluessel_hash TEXT NOT NULL UNIQUE,
            zuletzt_um INTEGER,
            gesperrt INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE meldungen (
            id TEXT PRIMARY KEY,
            arbeitsplatz_id INTEGER NOT NULL REFERENCES arbeitsplaetze(id),
            geschrieben_um INTEGER NOT NULL,
            eingegangen_um INTEGER NOT NULL,
            dringlichkeit TEXT NOT NULL,
            text TEXT NOT NULL,
            rueckruf TEXT,
            diagnose TEXT,
            abgleichnummer TEXT NOT NULL,
            status TEXT NOT NULL,
            status_um INTEGER NOT NULL,
            bestaetigt_per TEXT,
            rueckruf_um INTEGER,
            hinweis TEXT,
            stand INTEGER NOT NULL UNIQUE
        );
        CREATE INDEX meldungen_arbeitsplatz ON meldungen(arbeitsplatz_id);
        CREATE TABLE screenshots (
            meldung_id TEXT PRIMARY KEY REFERENCES meldungen(id) ON DELETE CASCADE,
            typ TEXT NOT NULL,
            daten BLOB NOT NULL
        );
        CREATE TABLE verlauf (
            id INTEGER PRIMARY KEY,
            meldung_id TEXT NOT NULL REFERENCES meldungen(id) ON DELETE CASCADE,
            um INTEGER NOT NULL,
            status TEXT NOT NULL,
            per TEXT
        );
        CREATE INDEX verlauf_meldung ON verlauf(meldung_id);
        CREATE INDEX verlauf_um ON verlauf(um);
        CREATE TABLE zaehler (stand INTEGER NOT NULL);
        INSERT INTO zaehler VALUES (0);
        """,
        """
        CREATE TABLE betreuer (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            kennwort_hash TEXT NOT NULL,
            totp_geheimnis BLOB NOT NULL,
            totp_schritt INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE sitzungen (
            schluessel_hash TEXT PRIMARY KEY,
            betreuer_id INTEGER NOT NULL REFERENCES betreuer(id) ON DELETE CASCADE,
            gueltig_bis INTEGER NOT NULL
        );
        """,
        """
        ALTER TABLE kunden ADD COLUMN ansage TEXT;
        ALTER TABLE kunden ADD COLUMN nachts INTEGER NOT NULL DEFAULT 0;
        CREATE TABLE alarme (
            meldung_id TEXT PRIMARY KEY REFERENCES meldungen(id) ON DELETE CASCADE,
            seit INTEGER NOT NULL,
            anrufe INTEGER NOT NULL,
            letzter_um INTEGER,
            mail_um INTEGER
        );
        CREATE TABLE merker (name TEXT PRIMARY KEY, wert TEXT NOT NULL);
        """,
        // Gelöschte Meldungen, nur Id und Stand: damit sie auch aus der Liste laufender Empfänger verschwinden.
        """
        CREATE TABLE entfernt (
            stand INTEGER PRIMARY KEY,
            meldung_id TEXT NOT NULL,
            um INTEGER NOT NULL
        );
        """,
        // Kundenakte und Zeiterfassung. Zeiten überleben ihre Meldung, denn abgerechnet wird oft erst später.
        """
        ALTER TABLE kunden ADD COLUMN ansprechpartner TEXT;
        ALTER TABLE kunden ADD COLUMN telefon TEXT;
        ALTER TABLE kunden ADD COLUMN notiz TEXT;
        ALTER TABLE meldungen ADD COLUMN notiz TEXT;
        CREATE TABLE zeiten (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            meldung_id TEXT REFERENCES meldungen(id) ON DELETE SET NULL,
            tag TEXT NOT NULL,
            minuten INTEGER NOT NULL,
            wofuer TEXT
        );
        CREATE INDEX zeiten_kunde ON zeiten(kunde_id);
        CREATE INDEX zeiten_meldung ON zeiten(meldung_id);
        CREATE INDEX zeiten_tag ON zeiten(tag);
        """,
        // Mitlaufende Uhr und Meldungen, die der Betreuer selbst anlegt. Die ohne Computer hängen an einem internen
        // Arbeitsplatz ohne Namen und Schlüssel, je Kunde höchstens einem.
        """
        ALTER TABLE arbeitsplaetze ADD COLUMN intern INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE meldungen ADD COLUMN herkunft TEXT;
        CREATE TABLE uhren (
            meldung_id TEXT PRIMARY KEY REFERENCES meldungen(id) ON DELETE CASCADE,
            seit INTEGER,
            summe INTEGER NOT NULL
        );
        """,
        // Textbausteine. Sie gehören zu keinem Kunden und bleiben deshalb, wenn einer gelöscht wird.
        """
        CREATE TABLE bausteine (
            id INTEGER PRIMARY KEY,
            art TEXT NOT NULL,
            titel TEXT NOT NULL,
            text TEXT NOT NULL,
            UNIQUE (art, titel)
        );
        """,
        // Termine. Verschwindet ihre Meldung, bleiben sie beim Kunden stehen.
        """
        CREATE TABLE termine (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            meldung_id TEXT REFERENCES meldungen(id) ON DELETE SET NULL,
            beginn INTEGER NOT NULL,
            minuten INTEGER NOT NULL,
            art TEXT NOT NULL,
            titel TEXT,
            notiz TEXT,
            mitgeteilt INTEGER NOT NULL DEFAULT 0,
            erledigt INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX termine_kunde ON termine(kunde_id);
        CREATE INDEX termine_meldung ON termine(meldung_id);
        CREATE INDEX termine_beginn ON termine(beginn);
        """,
        // Rückfragen und Antworten. angekommen_um: beim Client gespeichert oder vom Betreuer gelesen.
        """
        CREATE TABLE nachrichten (
            meldung_id TEXT NOT NULL REFERENCES meldungen(id) ON DELETE CASCADE,
            nr INTEGER NOT NULL,
            kennung TEXT NOT NULL,
            um INTEGER NOT NULL,
            vom_kunden INTEGER NOT NULL,
            text TEXT NOT NULL,
            angekommen_um INTEGER,
            PRIMARY KEY (meldung_id, nr),
            UNIQUE (meldung_id, kennung)
        );
        """,
        "ALTER TABLE meldungen ADD COLUMN mail TEXT",
        // Mehrere kurzlebige Kundencodes je Kunde. Beim Installieren wird einer gegen den dauerhaften Zugang des PCs getauscht,
        // mit dem sich dort auch später noch neue Benutzer anmelden. Die alten Spalten bleiben, weil SQLite eine
        // eindeutige Spalte nicht entfernen kann. Sie enthalten nur noch Zufall.
        """
        CREATE TABLE codes (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            anfang TEXT NOT NULL,
            hash TEXT NOT NULL UNIQUE,
            gueltig_bis INTEGER NOT NULL
        );
        CREATE INDEX codes_kunde ON codes(kunde_id);
        INSERT INTO codes (kunde_id, anfang, hash, gueltig_bis) SELECT id, '', code_hash, code_gueltig_bis FROM kunden;
        UPDATE kunden SET code_hash = lower(hex(randomblob(32))), code_gueltig_bis = 0;
        CREATE TABLE geraete (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            code_id INTEGER REFERENCES codes(id) ON DELETE SET NULL,
            rechner TEXT NOT NULL,
            schluessel_hash TEXT NOT NULL UNIQUE,
            angelegt_um INTEGER NOT NULL,
            zuletzt_um INTEGER NOT NULL,
            gesperrt INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX geraete_kunde ON geraete(kunde_id);
        CREATE INDEX geraete_code ON geraete(code_id);
        ALTER TABLE arbeitsplaetze ADD COLUMN geraet_id INTEGER REFERENCES geraete(id) ON DELETE SET NULL;
        CREATE INDEX arbeitsplaetze_geraet ON arbeitsplaetze(geraet_id);
        """,
        // Anschrift, E-Mail und weitere Ansprechpartner. Abgerechnete Zeiten sind gegen Ändern geschützt.
        """
        ALTER TABLE kunden ADD COLUMN mail TEXT;
        ALTER TABLE kunden ADD COLUMN anschrift TEXT;
        CREATE TABLE ansprechpartner (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            aufgabe TEXT,
            telefon TEXT,
            mail TEXT
        );
        CREATE INDEX ansprechpartner_kunde ON ansprechpartner(kunde_id);
        ALTER TABLE zeiten ADD COLUMN abgerechnet_um INTEGER;
        """,
        // Wiederkehrende Termine, Servicezeiten von der Webseite und Zeiten für workDiary. Nummern vergibt SQLite nach dem
        // Löschen neu, deshalb braucht jede Zeit nach außen eine eigene Kennung.
        """
        CREATE TABLE serien (
            id INTEGER PRIMARY KEY,
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            beginn TEXT NOT NULL,
            minuten INTEGER NOT NULL,
            art TEXT NOT NULL,
            titel TEXT,
            notiz TEXT,
            takt TEXT NOT NULL,
            verschieben INTEGER NOT NULL,
            bis TEXT,
            naechste INTEGER NOT NULL
        );
        CREATE INDEX serien_kunde ON serien(kunde_id);
        ALTER TABLE termine ADD COLUMN serie_id INTEGER REFERENCES serien(id) ON DELETE SET NULL;
        ALTER TABLE termine ADD COLUMN serie_nr INTEGER;
        CREATE UNIQUE INDEX termine_serie ON termine(serie_id, serie_nr);
        CREATE TABLE einstellungen (name TEXT PRIMARY KEY, wert TEXT NOT NULL);
        CREATE TABLE schliesszeiten (id INTEGER PRIMARY KEY, von TEXT NOT NULL, bis TEXT NOT NULL, name TEXT NOT NULL);
        ALTER TABLE kunden ADD COLUMN projekt TEXT;
        ALTER TABLE zeiten ADD COLUMN beginn TEXT;
        ALTER TABLE zeiten ADD COLUMN kennung TEXT;
        UPDATE zeiten SET kennung = lower(hex(randomblob(8)));
        """,
        // Welche Version von GetHelp der Benutzer zuletzt hatte. Bis 0.11 meldete der Client sie nicht.
        "ALTER TABLE arbeitsplaetze ADD COLUMN version TEXT",
        // Listen lasen bisher die ganze Tabelle samt Diagnosen. kurz ist der kleine Teil der Diagnose, den sie brauchen,
        // und verschwindet immer zusammen mit ihr.
        """
        ALTER TABLE meldungen ADD COLUMN kurz TEXT;
        CREATE INDEX meldungen_offen ON meldungen(status, status_um) WHERE status <> 'Erledigt';
        CREATE INDEX meldungen_eingang ON meldungen(eingegangen_um);
        CREATE INDEX meldungen_status_um ON meldungen(status_um);
        CREATE INDEX meldungen_diagnose ON meldungen(arbeitsplatz_id, eingegangen_um) WHERE diagnose IS NOT NULL;
        """,
        // Mehrere Betreuer: Jede Zeit, jeder Schritt im Verlauf, jeder Empfänger und jede Uhr gehört jemandem. Bisher lief
        // höchstens eine Uhr für alle, jetzt eine je Betreuer. Gibt es genau einen Betreuer, gehört ihm alles Bisherige.
        """
        ALTER TABLE betreuer ADD COLUMN mail TEXT;
        ALTER TABLE zeiten ADD COLUMN betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        ALTER TABLE verlauf ADD COLUMN betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        ALTER TABLE empfaenger ADD COLUMN betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        CREATE TABLE uhren_neu (
            meldung_id TEXT NOT NULL REFERENCES meldungen(id) ON DELETE CASCADE,
            betreuer_id INTEGER NOT NULL REFERENCES betreuer(id) ON DELETE CASCADE,
            seit INTEGER,
            summe INTEGER NOT NULL,
            PRIMARY KEY (meldung_id, betreuer_id)
        );
        INSERT INTO uhren_neu SELECT meldung_id, (SELECT MIN(id) FROM betreuer), seit, summe FROM uhren WHERE EXISTS (SELECT 1 FROM betreuer);
        DROP TABLE uhren;
        ALTER TABLE uhren_neu RENAME TO uhren;
        UPDATE zeiten SET betreuer_id = (SELECT MIN(id) FROM betreuer) WHERE (SELECT COUNT(*) FROM betreuer) = 1;
        UPDATE verlauf SET betreuer_id = (SELECT MIN(id) FROM betreuer) WHERE per = 'Pc' AND (SELECT COUNT(*) FROM betreuer) = 1;
        UPDATE empfaenger SET betreuer_id = (SELECT MIN(id) FROM betreuer) WHERE (SELECT COUNT(*) FROM betreuer) = 1;
        UPDATE betreuer SET mail = (SELECT wert FROM einstellungen WHERE name = 'workdiary_mail' AND wert <> '') WHERE (SELECT COUNT(*) FROM betreuer) = 1;
        """,
        // Anbindung fremder Programme, zuerst workDiary. Jede Änderung an einer Zeit bekommt einen Stand, und gelöschte Zeiten
        // merkt sich der Dienst: So übersieht ein Abruf "alles seit Stand N" nichts. Der Zähler ist ein eigener, damit eine
        // geänderte Zeit nicht wie eine neue Meldung aussieht.
        """
        CREATE TABLE anbindungen (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            schluessel_hash TEXT NOT NULL UNIQUE,
            zuletzt_um INTEGER,
            gesperrt INTEGER NOT NULL DEFAULT 0
        );
        ALTER TABLE zaehler ADD COLUMN zeiten INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE zeiten ADD COLUMN stand INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE zeiten ADD COLUMN uebernommen_um INTEGER;
        UPDATE zeiten SET stand = id;
        UPDATE zaehler SET zeiten = COALESCE((SELECT MAX(stand) FROM zeiten), 0);
        CREATE INDEX zeiten_stand ON zeiten(stand);
        CREATE INDEX zeiten_kennung ON zeiten(kennung);
        CREATE TABLE zeiten_entfernt (stand INTEGER PRIMARY KEY, kennung TEXT NOT NULL, um INTEGER NOT NULL);
        ALTER TABLE kunden ADD COLUMN fremd_id TEXT;
        CREATE UNIQUE INDEX kunden_fremd ON kunden(fremd_id) WHERE fremd_id IS NOT NULL;
        """,
        // Termine gehören einem Betreuer und bekommen wie die Zeiten Kennung, Stand und Löschhinweise. Das erledigen hier
        // Auslöser in der Datenbank: Reihen ändern und löschen viele Termine auf einmal, und jeder braucht seinen eigenen Stand.
        // Termine aus angebundenen Programmen stehen für sich, denn ändern darf sie nur, wer sie angelegt hat.
        """
        ALTER TABLE termine ADD COLUMN betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        ALTER TABLE serien ADD COLUMN betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        UPDATE termine SET betreuer_id = (SELECT MIN(id) FROM betreuer) WHERE (SELECT COUNT(*) FROM betreuer) = 1;
        UPDATE serien SET betreuer_id = (SELECT MIN(id) FROM betreuer) WHERE (SELECT COUNT(*) FROM betreuer) = 1;
        ALTER TABLE zaehler ADD COLUMN termine INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE termine ADD COLUMN stand INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE termine ADD COLUMN kennung TEXT;
        UPDATE termine SET stand = id, kennung = lower(hex(randomblob(8)));
        UPDATE zaehler SET termine = COALESCE((SELECT MAX(stand) FROM termine), 0);
        CREATE INDEX termine_stand ON termine(stand);
        CREATE TABLE termine_entfernt (stand INTEGER PRIMARY KEY, kennung TEXT NOT NULL, um INTEGER NOT NULL);
        CREATE TRIGGER termine_neu AFTER INSERT ON termine BEGIN
            UPDATE zaehler SET termine = termine + 1;
            UPDATE termine SET stand = (SELECT termine FROM zaehler), kennung = lower(hex(randomblob(8))) WHERE id = NEW.id;
        END;
        CREATE TRIGGER termine_anders AFTER UPDATE ON termine WHEN NEW.stand = OLD.stand BEGIN
            UPDATE zaehler SET termine = termine + 1;
            UPDATE termine SET stand = (SELECT termine FROM zaehler) WHERE id = NEW.id;
        END;
        CREATE TRIGGER termine_weg AFTER DELETE ON termine BEGIN
            UPDATE zaehler SET termine = termine + 1;
            INSERT INTO termine_entfernt (stand, kennung, um) SELECT termine, OLD.kennung, CAST(strftime('%s', 'now') AS INTEGER) * 1000 FROM zaehler;
        END;
        CREATE TABLE fremdtermine (
            id INTEGER PRIMARY KEY,
            anbindung_id INTEGER NOT NULL REFERENCES anbindungen(id) ON DELETE CASCADE,
            fremd_id TEXT NOT NULL,
            betreuer_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL,
            kunde_id INTEGER REFERENCES kunden(id) ON DELETE SET NULL,
            beginn INTEGER NOT NULL,
            minuten INTEGER NOT NULL,
            titel TEXT,
            adresse TEXT,
            UNIQUE (anbindung_id, fremd_id)
        );
        CREATE INDEX fremdtermine_beginn ON fremdtermine(beginn);
        """,
        // Verwaltung: wer für eine Meldung zuständig ist, wann sich ein Betreuer zuletzt angemeldet hat, Angaben zum PC, die
        // nicht von ihm selbst kommen, und ein Protokoll dessen, was Betreuer sperren, löschen, umhängen und einstellen.
        // Das Inventar hängt am Namen des PCs beim Kunden: So gilt es für alle seine Benutzer, auch für die aus der Zeit vor den PC-Schlüsseln.
        """
        ALTER TABLE betreuer ADD COLUMN angemeldet_um INTEGER;
        ALTER TABLE meldungen ADD COLUMN zustaendig_id INTEGER REFERENCES betreuer(id) ON DELETE SET NULL;
        CREATE INDEX meldungen_zustaendig ON meldungen(zustaendig_id) WHERE zustaendig_id IS NOT NULL;
        CREATE TABLE inventar (
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            rechner TEXT NOT NULL COLLATE NOCASE,
            standort TEXT,
            seriennummer TEXT,
            garantie_bis TEXT,
            notiz TEXT,
            PRIMARY KEY (kunde_id, rechner)
        );
        CREATE TABLE aenderungen (
            id INTEGER PRIMARY KEY,
            um INTEGER NOT NULL,
            betreuer TEXT,
            was TEXT NOT NULL,
            ziel TEXT
        );
        CREATE INDEX aenderungen_um ON aenderungen(um);
        """,
        // Rollen, Wiederherstellungscodes, Stilllegen, Gerätetausch, Kategorien und zusammengeführte Meldungen, Benutzer als
        // Ansprechpartner, Versionen von Empfängern und Anbindungen. Wer schon Betreuer ist, bleibt Verwalter.
        // Benutzer und getauschte PCs hängen wie das Inventar am Namen beim Kunden.
        """
        ALTER TABLE betreuer ADD COLUMN verwalter INTEGER NOT NULL DEFAULT 1;
        CREATE TABLE notcodes (
            betreuer_id INTEGER NOT NULL REFERENCES betreuer(id) ON DELETE CASCADE,
            hash TEXT NOT NULL,
            PRIMARY KEY (betreuer_id, hash)
        );
        ALTER TABLE kunden ADD COLUMN stillgelegt_um INTEGER;
        ALTER TABLE arbeitsplaetze ADD COLUMN stillgelegt_um INTEGER;
        ALTER TABLE geraete ADD COLUMN stillgelegt_um INTEGER;
        CREATE TABLE geraetetausch (
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            alt TEXT NOT NULL COLLATE NOCASE,
            neu TEXT NOT NULL COLLATE NOCASE,
            um INTEGER NOT NULL,
            PRIMARY KEY (kunde_id, alt)
        );
        CREATE TABLE kategorien (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
        ALTER TABLE meldungen ADD COLUMN kategorie_id INTEGER REFERENCES kategorien(id) ON DELETE SET NULL;
        ALTER TABLE meldungen ADD COLUMN gehoert_zu TEXT;
        CREATE TABLE benutzerpersonen (
            kunde_id INTEGER NOT NULL REFERENCES kunden(id) ON DELETE CASCADE,
            benutzer TEXT NOT NULL COLLATE NOCASE,
            person_id INTEGER NOT NULL REFERENCES ansprechpartner(id) ON DELETE CASCADE,
            PRIMARY KEY (kunde_id, benutzer)
        );
        ALTER TABLE empfaenger ADD COLUMN version TEXT;
        ALTER TABLE anbindungen ADD COLUMN programm TEXT;
        """,
    ];

    private readonly string _verbindung;

    public string Pfad { get; }

    public Datenbank(string pfad) {
        Pfad = Path.GetFullPath(pfad);
        Directory.CreateDirectory(Path.GetDirectoryName(Pfad)!);
        // Fremdschlüssel prüft SQLite nur, wenn es jede Verbindung verlangt.
        _verbindung = new SqliteConnectionStringBuilder { DataSource = pfad, ForeignKeys = true }.ToString();
        Aktualisieren();
    }

    public SqliteConnection Oeffnen() {
        var verbindung = new SqliteConnection(_verbindung);
        verbindung.Open();
        // Gelöschtes mit Nullen überschreiben. Sonst stünde es weiter lesbar in der Datei, bis der Platz neu belegt wird.
        verbindung.Ausfuehren("PRAGMA secure_delete = ON");
        return verbindung;
    }

    /// <summary>
    /// Schreibt eine in sich stimmige Kopie in eine neue Datei, auch während der Dienst läuft, und prüft sie. Die Kopie
    /// enthält alles, auch die Geheimnisse der Betreuer und die Kennwörter für Anruf und E-Mail.
    /// </summary>
    /// <exception cref="IOException">Die Datei gibt es schon, oder die Kopie ist beschädigt.</exception>
    public void SichernNach(string datei) {
        if (File.Exists(datei)) {
            throw new IOException($"Die Datei {datei} gibt es schon.");
        }
        try {
            using (var db = Oeffnen()) {
                db.Ausfuehren("VACUUM INTO $datei", ("$datei", datei));
            }
            // Ohne Vorrat an Verbindungen: Sonst bliebe die Kopie geöffnet und ließe sich unter Windows nicht verschieben oder löschen.
            using var kopie = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = datei, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            kopie.Open();
            if (kopie.Wert<string>("PRAGMA integrity_check") != "ok") {
                throw new IOException("Die Kopie der Datenbank ist beschädigt.");
            }
        } catch (Exception e) when (e is SqliteException or IOException) {
            File.Delete(datei);
            throw e as IOException ?? new IOException(e.Message, e);
        }
    }

    /// <summary>Das Sicherungsskript setzt nach jeder geprüften Sicherung den Zeitstempel dieser Datei. Die Verwaltung zeigt ihn an.</summary>
    public string Sicherungsmarke => Path.Combine(Path.GetDirectoryName(Pfad)!, "letzte-sicherung");

    /// <summary>Gelöschtes steht zunächst noch im WAL. Erst das Zurückschreiben und Kürzen entfernt es.</summary>
    /// <returns>Falsch, wenn gerade jemand liest. Der Dienst holt es dann beim stündlichen Löschen nach.</returns>
    public bool WalLeeren() {
        using var db = Oeffnen();
        return db.Zeilen("PRAGMA wal_checkpoint(TRUNCATE)", z => z.GetInt32(0))[0] == 0;
    }

    private void Aktualisieren() {
        using var db = Oeffnen();
        // Mit WAL blockieren die häufigen Abfragen das Speichern einer Meldung nicht.
        db.Ausfuehren("PRAGMA journal_mode = WAL");
        using var tx = db.BeginTransaction();
        var fassung = (int)db.Wert<long>("PRAGMA user_version");
        if (fassung > Schritte.Length) {
            throw new InvalidOperationException("Die Datenbank stammt von einer neueren Version des Dienstes.");
        }
        foreach (var schritt in Schritte.Skip(fassung)) {
            db.Ausfuehren(schritt);
        }
        if (fassung < Schritte.Length) {
            // Bestände aus der Zeit vor der Spalte. In SQL geht das nicht, denn die Diagnose ist fremdes JSON.
            foreach (var (id, diagnose) in db.Zeilen("SELECT id, diagnose FROM meldungen WHERE diagnose IS NOT NULL AND kurz IS NULL", z => (z.GetString(0), z.GetString(1)))) {
                db.Ausfuehren("UPDATE meldungen SET kurz = $kurz WHERE id = $id", ("$id", id), ("$kurz", Fernwartung.Kurz(diagnose)));
            }
        }
        db.Ausfuehren($"PRAGMA user_version = {Schritte.Length}");
        tx.Commit();
    }
}

internal static class SqliteErweiterungen {
    public static SqliteCommand Befehl(this SqliteConnection db, string sql, params (string Name, object? Wert)[] werte) {
        var befehl = db.CreateCommand();
#pragma warning disable CA2100 // Alle SQL-Texte sind fest im Code, Werte kommen nur als Parameter hinein.
        befehl.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, wert) in werte) {
            befehl.Parameters.AddWithValue(name, wert ?? DBNull.Value);
        }
        return befehl;
    }

    public static int Ausfuehren(this SqliteConnection db, string sql, params (string Name, object? Wert)[] werte) {
        using var befehl = db.Befehl(sql, werte);
        return befehl.ExecuteNonQuery();
    }

    public static T? Wert<T>(this SqliteConnection db, string sql, params (string Name, object? Wert)[] werte) {
        using var befehl = db.Befehl(sql, werte);
        return befehl.ExecuteScalar() is T wert ? wert : default;
    }

    public static List<T> Zeilen<T>(
        this SqliteConnection db, string sql, Func<SqliteDataReader, T> lesen, params (string Name, object? Wert)[] werte) {
        using var befehl = db.Befehl(sql, werte);
        using var zeilen = befehl.ExecuteReader();
        var ergebnis = new List<T>();
        while (zeilen.Read()) {
            ergebnis.Add(lesen(zeilen));
        }
        return ergebnis;
    }

    public static long Millisekunden(this DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();

    public static DateTime Zeit(this SqliteDataReader zeile, string spalte) =>
        DateTimeOffset.FromUnixTimeMilliseconds(zeile.GetInt64(zeile.GetOrdinal(spalte))).UtcDateTime;

    public static DateTime? ZeitOderNull(this SqliteDataReader zeile, string spalte) =>
        zeile.IsDBNull(zeile.GetOrdinal(spalte)) ? null : zeile.Zeit(spalte);

    public static string Text(this SqliteDataReader zeile, string spalte) => zeile.GetString(zeile.GetOrdinal(spalte));

    public static string? TextOderNull(this SqliteDataReader zeile, string spalte) =>
        zeile.IsDBNull(zeile.GetOrdinal(spalte)) ? null : zeile.Text(spalte);
}
