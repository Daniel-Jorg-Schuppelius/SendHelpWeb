using Microsoft.Data.Sqlite;

namespace SendHelp.Server;

/// <summary>
/// Holt eine Sicherung zurück, für Server ohne das Sicherungsskript, etwa unter Windows. Läuft, bevor der Dienst seine
/// Datenbank öffnet: Gerade wenn die beschädigt ist, muss das Zurückholen noch gehen.
/// </summary>
public static class Wiederherstellung {
    public static int Ausfuehren(string[] args, string ziel, TextWriter ausgabe) {
        if (args is not (["wiederherstellen", _] or ["wiederherstellen", _, "ja"])) {
            ausgabe.WriteLine("sendhelp-server wiederherstellen <Datei> [ja]  Zeigt, was die Sicherung enthält. Mit \"ja\" ersetzt sie die Datenbank");
            return 2;
        }
        var quelle = Path.GetFullPath(args[1]);
        ziel = Path.GetFullPath(ziel);
        if (!File.Exists(quelle)) {
            ausgabe.WriteLine($"Die Datei {quelle} gibt es nicht.");
            return 1;
        }
        if (string.Equals(quelle, ziel, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) {
            ausgabe.WriteLine("Das ist die Datenbank selbst, keine Sicherung.");
            return 1;
        }
        long betreuer, kunden, meldungen, fassung;
        try {
            // Ohne Vorrat an Verbindungen, damit die Sicherung danach nicht geöffnet bleibt.
            using var kopie = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = quelle, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            kopie.Open();
            if (kopie.Wert<string>("PRAGMA integrity_check") != "ok") {
                ausgabe.WriteLine("Die Sicherung ist beschädigt.");
                return 1;
            }
            (fassung, betreuer, kunden, meldungen) = (kopie.Wert<long>("PRAGMA user_version"), kopie.Wert<long>("SELECT COUNT(*) FROM betreuer"),
                kopie.Wert<long>("SELECT COUNT(*) FROM kunden"), kopie.Wert<long>("SELECT COUNT(*) FROM meldungen"));
        } catch (SqliteException) {
            ausgabe.WriteLine("Die Datei ist keine Datenbank von SendHelp.");
            return 1;
        }
        if (fassung > Datenbank.Fassung) {
            ausgabe.WriteLine("Die Sicherung stammt von einer neueren Version des Dienstes. Bitte erst den Dienst aktualisieren.");
            return 1;
        }
        var inhalt = $"{kunden} Kunden, {meldungen} Meldungen, {betreuer} Betreuer, zuletzt geändert {File.GetLastWriteTime(quelle):dd.MM.yyyy HH:mm}";
        var vorher = ziel + ".vorher";
        if (args.Length == 2) {
            ausgabe.WriteLine($"Die Sicherung ist in Ordnung: {inhalt}.");
            ausgabe.WriteLine($"Noch nichts geändert. Erst den Dienst anhalten, dann: wiederherstellen \"{quelle}\" ja");
            ausgabe.WriteLine($"Die jetzige Datenbank bleibt dabei als {vorher} liegen.");
            return 0;
        }
        try {
            foreach (var alt in new[] { vorher, vorher + "-wal", vorher + "-shm", ziel + "-shm" }) {
                File.Delete(alt);
            }
            // Auch die Begleitdatei: In ihr stehen die letzten Änderungen, ohne sie wäre die aufgehobene Datenbank unvollständig.
            foreach (var (von, nach) in new[] { (ziel, vorher), (ziel + "-wal", vorher + "-wal") }) {
                if (File.Exists(von)) {
                    File.Move(von, nach);
                }
            }
            File.Copy(quelle, ziel);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            ausgabe.WriteLine($"Die Datenbank ließ sich nicht ersetzen: {e.Message}");
            ausgabe.WriteLine("Läuft der Dienst noch? Er muss angehalten sein. Fehlt die Datenbank jetzt, liegt sie als .vorher daneben.");
            return 1;
        }
        _ = new Datenbank(ziel); // Bringt eine ältere Sicherung auf den heutigen Aufbau.
        SqliteConnection.ClearAllPools();
        ausgabe.WriteLine($"Zurückgeholt: {inhalt}.");
        ausgabe.WriteLine($"Die vorherige Datenbank liegt als {vorher} daneben und enthält weiter alles. Lösch sie, sobald feststeht, dass die Sicherung die richtige war.");
        return 0;
    }
}
