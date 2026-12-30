using System.Text;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Alarm;

/// <summary>
/// Sorgt dafür, dass eine Meldung nicht liegen bleibt, wenn am PC niemand reagiert: Dringendes ruft an,
/// alles andere und jeder erfolglose Anruf endet in einer E-Mail.
/// </summary>
public sealed class Alarmierung(
    Alarmspeicher speicher, Meldungen meldungen, Servicezeiten zeiten, ITelefon telefon, IMailversand mail,
    Anrufeinstellungen einstellungen, Ansicht ansicht, IConfiguration konfiguration, TimeProvider uhr, ILogger<Alarmierung> log,
    Datenbank datenbank, Lebenszeichen puls) : BackgroundService {

    public const int AnrufeHoechstens = 3;
    public static readonly TimeSpan ErsterAnruf = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan NaechsterAnruf = TimeSpan.FromMinutes(5);

    /// <summary>Nach 60 Minuten erinnert der Empfänger am PC, eine Viertelstunde später kommt die E-Mail.</summary>
    public static readonly TimeSpan MailBeiStoert = TimeSpan.FromMinutes(75);
    public static readonly TimeSpan Getrennt = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MailPause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RueckrufIn = TimeSpan.FromMinutes(10);

    private readonly DateTime _start = uhr.GetUtcNow().UtcDateTime;
    private DateTime _mailWiederAb = DateTime.MinValue;
    private DateOnly _sicherungGemeldet;

    private DateTime Jetzt => uhr.GetUtcNow().UtcDateTime;

    /// <summary>So oft wird beim Klingeln geprüft, ob am PC inzwischen jemand reagiert hat.</summary>
    internal TimeSpan Pruefabstand { get; init; } = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        // Kein Ende an dieser Stelle: Beides lässt sich im laufenden Betrieb auf der Webseite einrichten.
        if (!telefon.Eingerichtet && !mail.Eingerichtet) {
            log.LogWarning("Weder Anruf noch E-Mail sind eingerichtet. Meldungen kommen nur am PC an");
        }
        if (telefon.Eingerichtet && einstellungen.Fehler() is { } fehler) {
            log.LogError("Anrufe sind nicht möglich: {Fehler}", fehler);
        }
        using var takt = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await takt.WaitForNextTickAsync(stoppingToken)) {
            try {
                await Pruefen(stoppingToken);
            } catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested) {
                log.LogError(e, "Die Alarmierung ist gescheitert und wird wiederholt");
            }
        }
    }

    internal async Task Pruefen(CancellationToken abbruch = default) {
        puls.Alarmrunde();
        await SicherungPruefen(abbruch);
        var stoerung = await Anrufen(abbruch);
        // Nur ein gestörter Anruf zieht die E-Mail für laufende Meldungen vor. Ein Testanruf, den bloß niemand bestätigt
        // hat, sagt nichts darüber, ob die Anrufe zu diesen Meldungen noch durchkommen.
        var (test, gestoert) = stoerung is null ? await Testanruf(abbruch) : (null, false);
        await Mailen(stoerung ?? test, stoerung is not null || gestoert, abbruch);
        if (speicher.TestAbholen("mail", Jetzt) && mail.Eingerichtet) {
            try {
                await mail.Senden("SendHelp: Testmail", "Die E-Mail von SendHelp kommt an.", abbruch);
                speicher.ErgebnisMerken("mail", true, "Testmail übergeben", Jetzt);
            } catch (Exception e) when (!abbruch.IsCancellationRequested) {
                speicher.ErgebnisMerken("mail", false, e.Message, Jetzt);
            }
        }
    }

    /// <summary>
    /// Einmal am Tag eine E-Mail, wenn die letzte geprüfte Sicherung zu alt ist. Sonst stünde das nur in der Verwaltung,
    /// und dort sieht es erst, wer nachschaut. Ohne je eine Sicherung gibt es nichts zu melden: Dann ist keine eingerichtet.
    /// </summary>
    private async Task SicherungPruefen(CancellationToken abbruch) {
        var heute = DateOnly.FromDateTime(zeiten.Ortszeit(Jetzt));
        if (!mail.Eingerichtet || _sicherungGemeldet == heute || Jetzt < _mailWiederAb) {
            return;
        }
        var marke = new FileInfo(datenbank.Sicherungsmarke);
        if (!marke.Exists || Jetzt - marke.LastWriteTimeUtc <= Betrieb.SicherungHoechstens) {
            return;
        }
        _sicherungGemeldet = heute;
        try {
            await mail.Senden("SendHelp: Sicherung überfällig",
                $"Die letzte geprüfte Sicherung ist von {ansicht.Zeit(marke.LastWriteTimeUtc)}. Seitdem hat keine mehr geklappt.\n", abbruch);
        } catch (Exception e) when (!abbruch.IsCancellationRequested) {
            log.LogError(e, "Die E-Mail zur überfälligen Sicherung ging nicht hinaus");
            speicher.ErgebnisMerken("mail", false, e.Message, Jetzt);
        }
    }

    /// <param name="ohneAntwort">Beim Testanruf ein Fehler, bei einer Meldung kam der Anruf dagegen durch.</param>
    private void AnrufErgebnis(Anruf anruf, bool ohneAntwort) => speicher.ErgebnisMerken("anruf",
        anruf.Ausgang != Anrufausgang.Stoerung && (ohneAntwort || anruf.Ausgang != Anrufausgang.OhneAntwort),
        anruf.Ausgang switch {
            Anrufausgang.Stoerung => anruf.Einzelheit ?? "unbekannter Fehler",
            Anrufausgang.OhneAntwort => $"Durchgestellt, aber ohne Tastendruck ({anruf.Einzelheit})",
            _ => "Angenommen und bestätigt",
        }, Jetzt);

    /// <returns>Was den Anruf verhindert hat, oder null.</returns>
    private async Task<string?> Anrufen(CancellationToken abbruch) {
        var getrennt = EmpfaengerGetrennt();
        var anrufbar = speicher.Offene().Where(m => AnrufErlaubt(m) && m.Anrufe < AnrufeHoechstens).ToList();
        if (!anrufbar.Exists(m => AnrufFaellig(m, getrennt))) {
            return null;
        }
        // Vorher merken: Stürzt der Dienst mitten im Anruf ab, soll er danach nicht endlos neu wählen.
        var versuch = anrufbar.Max(m => m.Anrufe);
        speicher.AnrufMerken(anrufbar, Jetzt);
        var ids = anrufbar.ConvertAll(m => m.Id);

        using var auflegen = CancellationTokenSource.CreateLinkedTokenSource(abbruch);
        using var fertig = new CancellationTokenSource();
        var wache = AuflegenWennErledigt(ids, auflegen, fertig.Token);
        Anruf anruf;
        try {
            anruf = await telefon.Anrufen(Ansage.Text(anrufbar.ConvertAll(m => m.Ansage)), auflegen.Token, versuch);
        } catch (OperationCanceledException) when (!abbruch.IsCancellationRequested) {
            log.LogInformation("Anruf beendet, weil am PC reagiert wurde");
            return null;
        } finally {
            await fertig.CancelAsync();
            await wache;
        }

        log.LogInformation("Anruf zu {Anzahl} Meldungen: {Ausgang} {Einzelheit}", ids.Count, anruf.Ausgang, anruf.Einzelheit);
        AnrufErgebnis(anruf, ohneAntwort: true);
        switch (anruf.Ausgang) {
            case Anrufausgang.Gesehen:
                meldungen.AmTelefonBestaetigt(ids, MeldungsStatus.Gesehen, null);
                break;
            case Anrufausgang.Rueckruf:
                meldungen.AmTelefonBestaetigt(ids, MeldungsStatus.Rueckruf, Jetzt + RueckrufIn);
                break;
        }
        return anruf.Ausgang == Anrufausgang.Stoerung ? anruf.Einzelheit ?? "unbekannter Fehler" : null;
    }

    private async Task AuflegenWennErledigt(List<Guid> ids, CancellationTokenSource auflegen, CancellationToken fertig) {
        try {
            while (true) {
                await Task.Delay(Pruefabstand, fertig);
                if (!speicher.Offene().Exists(m => ids.Contains(m.Id))) {
                    await auflegen.CancelAsync();
                    return;
                }
            }
        } catch (OperationCanceledException) {
            // Der Anruf ist zu Ende.
        }
    }

    /// <param name="vorziehen">Die Anrufe kommen nicht durch: Dringendes geht sofort per E-Mail hinaus.</param>
    private async Task Mailen(string? stoerung, bool vorziehen, CancellationToken abbruch) {
        if (!mail.Eingerichtet || Jetzt < _mailWiederAb) {
            return;
        }
        var getrennt = EmpfaengerGetrennt();
        var faellig = speicher.Offene().Where(m => !m.Gemailt && MailFaellig(m, getrennt, vorziehen)).ToList();
        if (faellig.Count == 0 && stoerung is null) {
            return;
        }
        var text = new StringBuilder();
        if (stoerung is not null) {
            text.Append("Der Anruf hat nicht funktioniert: ").Append(stoerung).Append("\n\n");
        }
        foreach (var m in faellig) {
            text.Append(m.Ansage).Append(", ").Append(Ansicht.Dringlichkeitstext(m.Dringlichkeit)).Append(", seit ").Append(ansicht.Zeit(m.Seit)).Append('\n');
            if (konfiguration["Adresse"] is { Length: > 0 } adresse) {
                text.Append(adresse.TrimEnd('/')).Append("/meldung/").Append(m.Id).Append('\n');
            }
            text.Append('\n');
        }
        try {
            await mail.Senden(faellig.Count switch {
                0 => "SendHelp: Anruf gestört",
                1 => "SendHelp: 1 Meldung ohne Antwort",
                var n => $"SendHelp: {n} Meldungen ohne Antwort",
            }, text.ToString(), abbruch);
            speicher.MailMerken(faellig, Jetzt);
            speicher.ErgebnisMerken("mail", true, "Übergeben", Jetzt);
        } catch (Exception e) when (!abbruch.IsCancellationRequested) {
            log.LogError(e, "Die E-Mail ging nicht hinaus, nächster Versuch in {Pause}", MailPause);
            _mailWiederAb = Jetzt + MailPause;
            speicher.ErgebnisMerken("mail", false, e.Message, Jetzt);
        }
    }

    /// <returns>Was schiefging. Auch ein Testanruf ohne Taste zählt, denn genau das soll er aufdecken.</returns>
    private async Task<(string? Text, bool Gestoert)> Testanruf(CancellationToken abbruch) {
        var ort = zeiten.Ortszeit(Jetzt);
        var spaet = TimeOnly.FromDateTime(ort) - einstellungen.Testzeit;
        var gewuenscht = speicher.TestAbholen("anruf", Jetzt);
        if (!telefon.Eingerichtet || !gewuenscht && (einstellungen.Testtag != ort.DayOfWeek || spaet >= TimeSpan.FromHours(1) ||
            !speicher.TestanrufBeginnen(DateOnly.FromDateTime(ort)))) {
            return (null, false);
        }
        var anruf = await telefon.Anrufen(Ansage.Test, abbruch);
        log.LogInformation("Testanruf: {Ausgang} {Einzelheit}", anruf.Ausgang, anruf.Einzelheit);
        AnrufErgebnis(anruf, ohneAntwort: false);
        if (gewuenscht) {
            return (null, false); // Wer ihn selbst auslöst, liest das Ergebnis in der Verwaltung.
        }
        return anruf.Ausgang switch {
            Anrufausgang.Stoerung => (anruf.Einzelheit ?? "unbekannter Fehler", true),
            Anrufausgang.OhneAntwort => ($"Der wöchentliche Testanruf blieb ohne Tastendruck ({anruf.Einzelheit}).", false),
            _ => (null, false),
        };
    }

    /// <summary>Kurz nach dem Start hatte noch kein Empfänger Gelegenheit, sich zu melden.</summary>
    private bool EmpfaengerGetrennt() => Jetzt - _start > Getrennt && !speicher.EmpfaengerVerbunden(Jetzt - Getrennt);

    private bool AnrufErlaubt(OffeneMeldung m) => telefon.Eingerichtet && m.Dringlichkeit == Dringlichkeit.Arbeitsunfaehig &&
        (m.Nachts || zeiten.BesetztSeit(Jetzt) is not null);

    private bool AnrufFaellig(OffeneMeldung m, bool getrennt) => m.LetzterAnruf is { } letzter
        ? Jetzt - letzter >= NaechsterAnruf
        : getrennt || Jetzt - Beginn(m) >= ErsterAnruf;

    /// <summary>Was nachts kam und nicht anrufen durfte, bekommt morgens am PC dieselbe Minute wie jede andere Meldung.</summary>
    private DateTime Beginn(OffeneMeldung m) =>
        !m.Nachts && zeiten.BesetztSeit(Jetzt) is { } auf && auf > m.Seit ? auf : m.Seit;

    private bool MailFaellig(OffeneMeldung m, bool getrennt, bool stoerung) => m.Dringlichkeit switch {
        Dringlichkeit.Arbeitsunfaehig when AnrufErlaubt(m) => stoerung || m.Anrufe >= AnrufeHoechstens,
        Dringlichkeit.Arbeitsunfaehig => getrennt || Jetzt - m.Seit >= ErsterAnruf,
        Dringlichkeit.Stoert => getrennt || Jetzt - m.Seit >= MailBeiStoert,
        _ => getrennt,
    };
}
