using SendHelp.Server.Alarm;

namespace SendHelp.Server;

/// <summary>Befehle auf der Kommandozeile. Fast alles davon kann auch die Webübersicht. Schlüssel erscheinen nur einmal.</summary>
public static class Verwaltung {
    private const string Hilfe = """
        sendhelp-server                            Dienst starten
        sendhelp-server kunde-anlegen <Name>       Kunde anlegen, zeigt den ersten Kundencode
        sendhelp-server code-anlegen <Name> [1h|1d|1w|4w]  Weiterer Kundencode, gilt eine Stunde, einen Tag, eine oder vier Wochen
        sendhelp-server kunde-nachts <Name> ja|nein    Dringendes ruft auch außerhalb der Servicezeiten an
        sendhelp-server kunde-ansage <Name> [Text]     Anderer Name für Anruf und E-Mail, etwa "4711"
        sendhelp-server kunde-loeschen <Name> [ja]     Zeigt, was wegfällt. Mit "ja" löscht es den Kunden endgültig
        sendhelp-server testanruf                  Ruft jetzt an und zeigt das Ergebnis
        sendhelp-server testmail                   Schickt jetzt eine E-Mail
        sendhelp-server empfaenger-anlegen <Name>  Empfänger anlegen, zeigt den Schlüssel
        sendhelp-server empfaenger-sperren <Name>
        sendhelp-server anbindung-anlegen <Name>   Anderes Programm anbinden, etwa workDiary: zeigt den Schlüssel
        sendhelp-server betreuer-anlegen <Name>    Zugang zur Webübersicht anlegen
        sendhelp-server betreuer-zuruecksetzen <Name>  Neues Kennwort und neuer Einmalcode
        sendhelp-server arbeitsplaetze             Angemeldete Arbeitsplätze auflisten
        sendhelp-server arbeitsplatz-sperren <Nr>
        sendhelp-server arbeitsplatz-loeschen <Nr> [ja]  Wie kunde-loeschen, für einen Arbeitsplatz
        sendhelp-server sichern <Ordner> [Anzahl]  Geprüfte Kopie der Datenbank in den Ordner, behält die neuesten 14 oder so viele wie genannt
        sendhelp-server wiederherstellen <Datei> [ja]  Prüft eine Sicherung. Mit "ja" ersetzt sie die Datenbank, der Dienst muss dazu angehalten sein
        """;

    public static int Ausfuehren(string[] args, IServiceProvider dienste, TextWriter ausgabe) {
        var kunden = dienste.GetRequiredService<Kunden>();
        var kundencodes = dienste.GetRequiredService<Kundencodes>();
        var arbeitsplaetze = dienste.GetRequiredService<Arbeitsplaetze>();
        var empfaenger = dienste.GetRequiredService<Empfaengerzugaenge>();
        var anbindungen = dienste.GetRequiredService<Anbindungen>();
        var loeschung = dienste.GetRequiredService<Zugangsloeschung>();
        var anmeldung = dienste.GetRequiredService<Anmeldung>();
        try {
            switch (args) {
                case ["kunde-anlegen", var name] when Brauchbar(name):
                    CodeZeigen(kundencodes.KundeAnlegen(name.Trim()), Kundencodes.Standard, ausgabe);
                    return 0;
                case ["code-anlegen", var name]:
                    CodeZeigen(kundencodes.Anlegen(name.Trim()), Kundencodes.Standard, ausgabe);
                    return 0;
                case ["code-anlegen", var name, var dauer]:
                    CodeZeigen(kundencodes.Anlegen(name.Trim(), dauer), dauer, ausgabe);
                    return 0;
                case ["kunde-nachts", var name, "ja" or "nein"]:
                    return Geaendert(kunden.NachtsSetzen(name.Trim(), args[2] == "ja"), "Gespeichert.", ausgabe);
                case ["kunde-ansage", var name]:
                    return Geaendert(kunden.AnsageSetzen(name.Trim(), null), "Gespeichert.", ausgabe);
                case ["kunde-ansage", var name, var ansage] when Brauchbar(ansage):
                    return Geaendert(kunden.AnsageSetzen(name.Trim(), ansage.Trim()), "Gespeichert.", ausgabe);
                case ["kunde-loeschen", var name]:
                    return KundeZeigen(name.Trim(), loeschung.KundeUmfang(name.Trim()), ausgabe);
                case ["kunde-loeschen", var name, "ja"]:
                    return Geloescht(loeschung.KundeLoeschen(name.Trim()) is not null, loeschung, ausgabe);
                case ["empfaenger-anlegen", var name] when Brauchbar(name):
                    ausgabe.WriteLine($"Schlüssel (wird nur jetzt angezeigt): {empfaenger.Anlegen(name.Trim())}");
                    return 0;
                case ["anbindung-anlegen", var name] when Brauchbar(name):
                    ausgabe.WriteLine($"Schlüssel (wird nur jetzt angezeigt): {anbindungen.Anlegen(name.Trim())}");
                    return 0;
                case ["empfaenger-sperren", var name]:
                    return Geaendert(empfaenger.Sperren(name.Trim()), "Gesperrt.", ausgabe);
                case ["betreuer-anlegen", var name] when Brauchbar(name):
                    ZugangZeigen(name.Trim(), anmeldung.Anlegen(name.Trim()), ausgabe);
                    return 0;
                case ["betreuer-zuruecksetzen", var name]:
                    ZugangZeigen(name.Trim(), anmeldung.Zuruecksetzen(name.Trim()), ausgabe);
                    return 0;
                case ["arbeitsplatz-sperren", var nr] when long.TryParse(nr, out var id):
                    return Geaendert(arbeitsplaetze.Sperren(id), "Gesperrt.", ausgabe);
                case ["arbeitsplatz-loeschen", var nr] when long.TryParse(nr, out var id):
                    return ArbeitsplatzZeigen(arbeitsplaetze.Liste().Find(a => a.Id == id), loeschung.ArbeitsplatzUmfang(id), ausgabe);
                case ["arbeitsplatz-loeschen", var nr, "ja"] when long.TryParse(nr, out var id):
                    return Geloescht(loeschung.ArbeitsplatzLoeschen(id), loeschung, ausgabe);
                case ["sichern", var ordner]:
                    return Sichern(ordner, SicherungenBehalten, dienste, ausgabe);
                case ["sichern", var ordner, var anzahl] when int.TryParse(anzahl, out var behalten) && behalten > 0:
                    return Sichern(ordner, behalten, dienste, ausgabe);
                case ["arbeitsplaetze"]:
                    foreach (var a in arbeitsplaetze.Liste()) {
                        ausgabe.WriteLine($"{a.Id,5}  {a.Kunde}  {a.Rechner}  {a.Benutzer}  " +
                            $"zuletzt {a.ZuletztUm.ToLocalTime():dd.MM.yyyy HH:mm}{(a.Gesperrt ? "  gesperrt" : "")}");
                    }
                    return 0;
                default:
                    ausgabe.WriteLine(Hilfe);
                    return 2;
            }
        } catch (ApiFehler e) {
            ausgabe.WriteLine(e.Message);
            return 1;
        }
    }

    /// <summary>Für die Einrichtung auf dem Server: prüft Telefon und E-Mail ohne eine Meldung.</summary>
    public static async Task<int> AlarmTesten(string befehl, ITelefon telefon, IMailversand mail, TextWriter ausgabe) {
        if (befehl == "testanruf" ? !telefon.Eingerichtet : !mail.Eingerichtet) {
            await ausgabe.WriteLineAsync("Das ist noch nicht eingerichtet.");
            return 1;
        }
        if (befehl == "testanruf") {
            var anruf = await telefon.Anrufen(Ansage.Test, CancellationToken.None);
            await ausgabe.WriteLineAsync($"{anruf.Ausgang} {anruf.Einzelheit}".Trim());
            return anruf.Ausgang == Anrufausgang.Stoerung ? 1 : 0;
        }
        try {
            await mail.Senden("SendHelp: Testmail", "Die E-Mail von SendHelp kommt an.", CancellationToken.None);
            await ausgabe.WriteLineAsync("Übergeben.");
            return 0;
        } catch (Exception e) when (e is System.Net.Mail.SmtpException or FormatException or OperationCanceledException) {
            await ausgabe.WriteLineAsync($"Gescheitert: {e.Message}");
            return 1;
        }
    }

    private const int SicherungenBehalten = 14;

    /// <summary>
    /// Für Server ohne das Sicherungsskript, etwa unter Windows als geplante Aufgabe. Die Kopie ist nicht verschlüsselt:
    /// Der Ordner gehört auf ein Laufwerk, das es ist.
    /// </summary>
    private static int Sichern(string ordner, int behalten, IServiceProvider dienste, TextWriter ausgabe) {
        var datenbank = dienste.GetRequiredService<Datenbank>();
        var jetzt = dienste.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        try {
            Directory.CreateDirectory(ordner);
            var datei = Path.Combine(ordner, $"sendhelp-{jetzt:yyyyMMdd-HHmmss}.db");
            datenbank.SichernNach(datei);
            File.WriteAllText(datenbank.Sicherungsmarke, "");
            File.SetLastWriteTimeUtc(datenbank.Sicherungsmarke, jetzt);
            // Der Name beginnt mit dem Zeitpunkt, also sind die letzten der Liste die neuesten.
            var alte = Directory.GetFiles(ordner, "sendhelp-????????-??????.db").Order(StringComparer.Ordinal).SkipLast(behalten).ToList();
            alte.ForEach(File.Delete);
            ausgabe.WriteLine($"Gesichert und geprüft: {datei}{(alte.Count > 0 ? $", {alte.Count} ältere entfernt" : "")}");
            return 0;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            ausgabe.WriteLine($"Die Sicherung ist gescheitert: {e.Message}");
            return 1;
        }
    }

    private static bool Brauchbar(string name) => name.Trim().Length is > 0 and <= Vertrag.Grenzen.Name;

    private static void CodeZeigen(string code, string dauer, TextWriter ausgabe) =>
        ausgabe.WriteLine($"Kundencode (wird nur jetzt angezeigt, gilt {Kundencodes.Dauertext(dauer)}): {code}");

    private static void ZugangZeigen(string name, BetreuerZugang zugang, TextWriter ausgabe) {
        ausgabe.WriteLine("Beides wird nur jetzt angezeigt.");
        ausgabe.WriteLine($"Kennwort: {zugang.Kennwort}");
        ausgabe.WriteLine($"Geheimnis für die Authenticator-App: {zugang.Geheimnis}");
        ausgabe.WriteLine($"Als Adresse: otpauth://totp/SendHelp:{Uri.EscapeDataString(name)}?secret={zugang.Geheimnis}&issuer=SendHelp");
    }

    private static int KundeZeigen(string name, Umfang? u, TextWriter ausgabe) {
        if (u is null) {
            return Geaendert(false, "", ausgabe);
        }
        ausgabe.WriteLine($"{name}: {u.Arbeitsplaetze} Arbeitsplätze, {u.Meldungen} Meldungen, davon {u.Offene} offen, {Zeiten.Dauer(u.Minuten)} erfasste Zeit.");
        ausgabe.WriteLine($"Noch nichts gelöscht. Endgültig löschen: kunde-loeschen \"{name}\" ja");
        return 0;
    }

    private static int ArbeitsplatzZeigen(ArbeitsplatzZeile? a, Umfang u, TextWriter ausgabe) {
        if (a is null) {
            return Geaendert(false, "", ausgabe);
        }
        ausgabe.WriteLine($"{a.Kunde}, {a.Rechner}, {a.Benutzer}: {u.Meldungen} Meldungen, davon {u.Offene} offen.");
        ausgabe.WriteLine($"Noch nichts gelöscht. Endgültig löschen: arbeitsplatz-loeschen {a.Id} ja");
        return 0;
    }

    private static int Geloescht(bool gefunden, Zugangsloeschung loeschung, TextWriter ausgabe) => Geaendert(gefunden, !gefunden || loeschung.ResteEntfernen()
        ? "Gelöscht. In den Sicherungen steht es noch bis zu 14 Tage."
        : "Gelöscht. Reste in der Datenbankdatei entfernt der Dienst innerhalb einer Stunde, in den Sicherungen stehen sie noch bis zu 14 Tage.", ausgabe);

    private static int Geaendert(bool gefunden, string erfolg, TextWriter ausgabe) {
        ausgabe.WriteLine(gefunden ? erfolg : "Nicht gefunden.");
        return gefunden ? 0 : 1;
    }
}
