using System.Buffers.Binary;
using SendHelp.Server.Alarm;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace SendHelp.Server.Tests;

public sealed class AlarmTests : IDisposable {
    private sealed class Testtelefon : ITelefon {
        public bool Eingerichtet { get; set; } = true;
        public List<string> Ansagen { get; } = [];
        public Func<CancellationToken, Task<Anruf>> Verhalten { get; set; } = _ => Task.FromResult(new Anruf(Anrufausgang.OhneAntwort));
        public Anrufausgang Ausgang { set => Verhalten = _ => Task.FromResult(new Anruf(value, "Test")); }

        public List<int> Versuche { get; } = [];

        public Task<Anruf> Anrufen(string ansage, CancellationToken abbruch, int versuch = 0) {
            Ansagen.Add(ansage);
            Versuche.Add(versuch);
            return Verhalten(abbruch);
        }
    }

    private sealed class Testpost : IMailversand {
        public bool Eingerichtet { get; set; } = true;
        public bool Kaputt { get; set; }
        public List<(string Betreff, string Text)> Mails { get; } = [];

        public Task Senden(string betreff, string text, CancellationToken abbruch) {
            Mails.Add((betreff, text));
            return Kaputt ? throw new System.Net.Mail.SmtpException("Test") : Task.CompletedTask;
        }
    }

    private readonly Testdienst _dienst = new();
    private readonly Testtelefon _telefon = new();
    private readonly Testpost _post = new();
    private readonly Anrufeinstellungen _einstellungen = new();
    private readonly Alarmierung _alarm;
    private readonly HttpClient _empfaenger;

    public AlarmTests() {
        _dienst.Einstellungen["Adresse"] = "https://hilfe.example.org/";
        _alarm = NeueAlarmierung();
        _empfaenger = _dienst.Empfaenger();
    }

    public void Dispose() {
        _alarm.Dispose();
        _dienst.Dispose();
    }

    private Alarmierung NeueAlarmierung() {
        var d = _dienst.Services;
        return new Alarmierung(d.GetRequiredService<Alarmspeicher>(), d.GetRequiredService<Meldungen>(), d.GetRequiredService<Servicezeiten>(),
            _telefon, _post, _einstellungen, d.GetRequiredService<Ansicht>(), d.GetRequiredService<IConfiguration>(), _dienst.Uhr,
            NullLogger<Alarmierung>.Instance, d.GetRequiredService<Datenbank>(), d.GetRequiredService<Lebenszeichen>()) { Pruefabstand = TimeSpan.FromMilliseconds(20) };
    }

    private async Task Nach(TimeSpan dauer, bool verbunden = true) {
        _dienst.Uhr.Jetzt += dauer;
        if (verbunden) {
            await _empfaenger.Liste();
        }
        await _alarm.Pruefen();
    }

    [Fact]
    public async Task BeiMehrerenNummernIstBeiJedemVersuchDieNaechsteDran() {
        await Melden();
        await Nach(Sek(61));
        await Nach(Min(5));
        await Nach(Min(5));
        Assert.Equal(Enumerable.Range(0, 3), _telefon.Versuche);

        var zwei = new Anrufeinstellungen { SipServer = "sip.example.org", Benutzer = "sendhelp", Kennwort = "geheim", Nummer = "+4930111, +49170222" };
        Assert.Null(zwei.Fehler());
        Assert.Equal(["+4930111", "+49170222", "+4930111"], Enumerable.Range(0, 3).Select(zwei.NummerBeim));
        Assert.NotNull(new Anrufeinstellungen { SipServer = "sip.example.org", Benutzer = "sendhelp", Kennwort = "geheim", Nummer = "+4930111, /dial 110" }.Fehler());
    }

    private static TimeSpan Sek(int s) => TimeSpan.FromSeconds(s);
    private static TimeSpan Min(int m) => TimeSpan.FromMinutes(m);

    private async Task<(HttpClient Platz, Guid Id)> Melden(Dringlichkeit dringlichkeit = Dringlichkeit.Arbeitsunfaehig, string kunde = "Muster") {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen(kunde));
        var m = _dienst.Meldung(dringlichkeit, "Geheimer Text");
        (await platz.Melden(m)).EnsureSuccessStatusCode();
        return (platz, m.Id);
    }

    [Fact]
    public async Task RuftDreimalAnUndSchreibtDann() {
        var (_, id) = await Melden();
        await Nach(Sek(59));
        Assert.Empty(_telefon.Ansagen);
        await Nach(Sek(1));
        Assert.StartsWith("Dringende Meldung von Kunde Muster.", Assert.Single(_telefon.Ansagen), StringComparison.Ordinal);
        await Nach(Min(5) - Sek(1));
        Assert.Single(_telefon.Ansagen);
        await Nach(Sek(1));
        Assert.Equal(2, _telefon.Ansagen.Count);
        Assert.Empty(_post.Mails);
        await Nach(Min(5));
        Assert.Equal(3, _telefon.Ansagen.Count);
        var (betreff, text) = Assert.Single(_post.Mails);
        Assert.Equal("SendHelp: 1 Meldung ohne Antwort", betreff);
        Assert.Contains($"https://hilfe.example.org/meldung/{id}\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Geheimer Text", text + _telefon.Ansagen[0], StringComparison.Ordinal);
        await Nach(Min(60));
        Assert.Equal((3, 1), (_telefon.Ansagen.Count, _post.Mails.Count));
        var e = _dienst.Services.GetRequiredService<Meldungen>().Einzelheiten(id)!;
        Assert.Equal((3, true), (e.Anrufe, e.MailUm.HasValue));
    }

    [Fact]
    public async Task OhneEmpfaengerRuftEsSofortAn() {
        await Nach(Sek(31), verbunden: false); // Kurz nach dem Start gilt noch niemand als getrennt.
        await Melden();
        await Nach(Sek(2), verbunden: false);
        Assert.Single(_telefon.Ansagen);
    }

    [Fact]
    public async Task NachDemStartBekommtDerEmpfaengerZeit() {
        await Melden();
        await Nach(Sek(29), verbunden: false);
        Assert.Empty(_telefon.Ansagen);
        await Nach(Sek(2), verbunden: false);
        Assert.Single(_telefon.Ansagen);
    }

    [Theory]
    [InlineData(Anrufausgang.Gesehen, MeldungsStatus.Gesehen)]
    [InlineData(Anrufausgang.Rueckruf, MeldungsStatus.Rueckruf)]
    public async Task TasteGiltFuerAlleAngesagtenMeldungen(Anrufausgang taste, MeldungsStatus status) {
        var (a, idA) = await Melden();
        await Nach(Sek(50));
        var (b, idB) = await Melden(kunde: "Beispiel & Co <x>");
        _telefon.Ausgang = taste;
        await Nach(Sek(10));
        Assert.StartsWith("2 dringende Meldungen von Kunde Muster, Kunde Beispiel und Co x. ", Assert.Single(_telefon.Ansagen), StringComparison.Ordinal);
        foreach (var auskunft in new[] { await a.Auskunft(idA), await b.Auskunft(idB) }) {
            Assert.Equal((status, Weg.Telefon), (auskunft.Status, auskunft.BestaetigtPer));
            Assert.Equal(status == MeldungsStatus.Rueckruf ? _dienst.Uhr.Jetzt.UtcDateTime.AddMinutes(10) : null, auskunft.RueckrufUm);
        }
        await Nach(Min(30));
        Assert.Single(_telefon.Ansagen);
        Assert.Empty(_post.Mails);
    }

    [Fact]
    public async Task WaehrendDesAnrufsGeloeschtesStoertDieAnderenNicht() {
        var (_, weg) = await Melden(kunde: "Weg");
        var (platz, bleibt) = await Melden(kunde: "Bleibt");
        _telefon.Verhalten = _ => {
            _dienst.Zugangsloeschung.KundeLoeschen("Weg");
            return Task.FromResult(new Anruf(Anrufausgang.Gesehen));
        };
        await Nach(Min(1));
        Assert.Equal(MeldungsStatus.Gesehen, (await platz.Auskunft(bleibt)).Status);
        Assert.DoesNotContain((await _empfaenger.Liste()).Meldungen, m => m.Id == weg);
    }

    [Fact]
    public async Task ReaktionAmPcLegtAufUndGewinnt() {
        var (platz, id) = await Melden();
        var klingelt = new TaskCompletionSource();
        var aufgelegt = false;
        _telefon.Verhalten = async abbruch => {
            klingelt.SetResult();
            try {
                await Task.Delay(TimeSpan.FromSeconds(20), abbruch);
            } finally {
                aufgelegt = abbruch.IsCancellationRequested;
            }
            return new Anruf(Anrufausgang.Rueckruf);
        };
        var lauf = Nach(Sek(60));
        await klingelt.Task;
        (await _empfaenger.Setzen(id, MeldungsStatus.Gesehen)).EnsureSuccessStatusCode();
        await lauf.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(aufgelegt);
        var auskunft = await platz.Auskunft(id);
        Assert.Equal((MeldungsStatus.Gesehen, Weg.Pc), (auskunft.Status, auskunft.BestaetigtPer));

        // Taste und Klick im selben Augenblick: Der Klick bleibt.
        _dienst.Services.GetRequiredService<Meldungen>().AmTelefonBestaetigt([id], MeldungsStatus.Rueckruf, _dienst.Uhr.Jetzt.UtcDateTime);
        Assert.Equal(MeldungsStatus.Gesehen, (await platz.Auskunft(id)).Status);
    }

    [Fact]
    public async Task StoerungSchreibtSofort() {
        await Melden();
        _telefon.Ausgang = Anrufausgang.Stoerung;
        await Nach(Sek(60));
        Assert.StartsWith("Der Anruf hat nicht funktioniert: Test\n\nMuster, Kann nicht arbeiten, seit 10:00\n", Assert.Single(_post.Mails).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GescheiterteMailWirdWiederholt() {
        _telefon.Eingerichtet = false;
        _post.Kaputt = true;
        await Melden();
        await Nach(Sek(60));
        await Nach(Min(4));
        Assert.Single(_post.Mails);
        _post.Kaputt = false;
        await Nach(Min(1));
        await Nach(Min(10));
        Assert.Equal(2, _post.Mails.Count);
        Assert.Empty(_telefon.Ansagen);
    }

    [Fact]
    public async Task NachtsNurMitVertrag() {
        _dienst.Uhr.Jetzt = new DateTimeOffset(2027, 1, 11, 21, 0, 0, TimeSpan.Zero); // 22 Uhr in Berlin
        await Melden(kunde: "Ohne");
        await Nach(Sek(60));
        Assert.Empty(_telefon.Ansagen);
        Assert.Single(_post.Mails);

        await Melden(kunde: "Mit");
        Assert.True(_dienst.Kunden.NachtsSetzen("Mit", true));
        Assert.True(_dienst.Kunden.AnsageSetzen("Mit", "4711"));
        await Nach(Sek(60));
        Assert.StartsWith("Dringende Meldung von Kunde 4711.", Assert.Single(_telefon.Ansagen), StringComparison.Ordinal);

        // Morgens um acht zählt die Minute neu, dann ruft auch der Kunde ohne Vertrag an.
        _telefon.Ansagen.Clear();
        _telefon.Ausgang = Anrufausgang.Gesehen;
        _dienst.Kunden.NachtsSetzen("Mit", false);
        _dienst.Uhr.Jetzt = new DateTimeOffset(2027, 1, 12, 7, 0, 0, TimeSpan.Zero);
        await Nach(Sek(59));
        Assert.DoesNotContain(_telefon.Ansagen, a => a.StartsWith("Dringende Meldung von Kunde Ohne", StringComparison.Ordinal));
        await Nach(Sek(1));
        Assert.Contains("Kunde Ohne", Assert.Single(_telefon.Ansagen), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Dringlichkeit.Stoert, true, 75)]
    [InlineData(Dringlichkeit.Stoert, false, 1)]
    [InlineData(Dringlichkeit.Frage, false, 1)]
    [InlineData(Dringlichkeit.Frage, true, null)]
    public async Task AndereMeldungenSchreibenNur(Dringlichkeit dringlichkeit, bool verbunden, int? minuten) {
        await Melden(dringlichkeit);
        await Nach(Min((minuten ?? 300) - 1) + Sek(20), verbunden: true);
        Assert.Empty(_post.Mails);
        await Nach(Sek(40), verbunden);
        await Nach(Min(1), verbunden);
        Assert.Equal(minuten is null ? 0 : 1, _post.Mails.Count);
        Assert.Empty(_telefon.Ansagen);
    }

    [Fact]
    public async Task WiederOeffnenZaehltVonVornUndNeustartNicht() {
        var (platz, id) = await Melden();
        await Nach(Sek(60));
        using (var neu = NeueAlarmierung()) {
            await _empfaenger.Liste();
            await neu.Pruefen();
        }
        Assert.Single(_telefon.Ansagen);
        (await _empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        await Nach(Min(1));
        (await platz.PostAsync($"/api/v1/meldungen/{id}/wieder-oeffnen", null)).EnsureSuccessStatusCode();
        await Nach(Sek(59));
        Assert.Single(_telefon.Ansagen);
        for (var i = 0; i < 4; i++) {
            await Nach(Min(5));
        }
        Assert.Equal((4, 1), (_telefon.Ansagen.Count, _post.Mails.Count));
    }

    [Fact]
    public async Task TestAusDerVerwaltungLaeuftEinmalUndZeigtDasErgebnis() {
        var speicher = _dienst.Services.GetRequiredService<Alarmspeicher>();
        Assert.Null(speicher.Ergebnis("anruf"));
        speicher.TestWuenschen("anruf", _dienst.Uhr.Jetzt.UtcDateTime);
        speicher.TestWuenschen("mail", _dienst.Uhr.Jetzt.UtcDateTime);
        await Nach(Sek(2));
        await Nach(Sek(2));
        Assert.Equal(Ansage.Test, Assert.Single(_telefon.Ansagen));
        Assert.Equal("SendHelp: Testmail", Assert.Single(_post.Mails).Betreff);
        Assert.False(speicher.Ergebnis("anruf")!.Geklappt); // Niemand hat eine Taste gedrückt.
        Assert.True(speicher.Ergebnis("mail")!.Geklappt);

        _telefon.Ausgang = Anrufausgang.Gesehen;
        _post.Kaputt = true;
        speicher.TestWuenschen("anruf", _dienst.Uhr.Jetzt.UtcDateTime);
        speicher.TestWuenschen("mail", _dienst.Uhr.Jetzt.UtcDateTime);
        await Nach(Sek(2));
        Assert.True(speicher.Ergebnis("anruf")!.Geklappt);
        Assert.False(speicher.Ergebnis("mail")!.Geklappt);

        speicher.TestWuenschen("anruf", _dienst.Uhr.Jetzt.UtcDateTime);
        await Nach(Min(10)); // Der Dienst war aus: Jetzt soll es nicht mehr klingeln.
        Assert.Equal(2, _telefon.Ansagen.Count);
    }

    [Fact]
    public async Task UnbeantworteterAnrufIstKeinBetriebsfehlerEineStoerungSchon() {
        var speicher = _dienst.Services.GetRequiredService<Alarmspeicher>();
        await Melden();
        await Nach(Min(1));
        Assert.True(speicher.Ergebnis("anruf")!.Geklappt);
        _telefon.Ausgang = Anrufausgang.Stoerung;
        await Nach(Min(5));
        Assert.Equal((false, "Test"), (speicher.Ergebnis("anruf")!.Geklappt, speicher.Ergebnis("anruf")!.Text));
    }

    [Fact]
    public async Task TestanrufEinmalJeWoche() {
        (_einstellungen.Testtag, _einstellungen.Testzeit) = (DayOfWeek.Monday, new TimeOnly(10, 30));
        await Nach(Min(29));
        Assert.Empty(_telefon.Ansagen);
        await Nach(Min(1));
        await Nach(Min(1));
        Assert.Equal(Ansage.Test, Assert.Single(_telefon.Ansagen));
        Assert.Contains("ohne Tastendruck", Assert.Single(_post.Mails).Text, StringComparison.Ordinal);
        _telefon.Ausgang = Anrufausgang.Gesehen;
        await Nach(TimeSpan.FromDays(7));
        Assert.Equal((2, 1), (_telefon.Ansagen.Count, _post.Mails.Count));
    }

    [Theory]
    [InlineData("sip.example.org:5060", "a", "geheim", "+491701234567", true)]
    [InlineData("sip.example.org;transport=tcp", "a", "geheim", "0170", false)]
    [InlineData("sip.example.org", "a\nb", "geheim", "0170", false)]
    [InlineData("sip.example.org", "a", "ge;heim", "0170", false)]
    [InlineData("sip.example.org", "a", "geheim\n", "0170", false)]
    [InlineData("sip.example.org", "a", "geheim", "0170\n/dial 0900", false)]
    [InlineData("sip.example.org", "a", "geheim", "", false)]
    public void EinstellungenKoennenKeineBefehleEinschleusen(string server, string benutzer, string kennwort, string nummer, bool gut) =>
        Assert.Equal(gut, new Anrufeinstellungen { SipServer = server, Benutzer = benutzer, Kennwort = kennwort, Nummer = nummer }.Fehler() is null);

    [Fact]
    public void LeseWasBaresipSchreibt() {
        // Wörtlich aus baresip 1.1.0, wie es Debian 13 mitbringt.
        const string ausgabe = "All 1 useragent registered successfully! (500 ms)\n/d\r/di\ra@h: Call established: sip:b@h\n" +
            "[0:00:03] audio=0/0 (bit/s)    received in-band DTMF event: '2' (end=0)\n[0:00:03] audio=1/1 (bit/s)    received in-band DTMF event: '2' (end=1)\n" +
            "sip:b@h: session closed: Connection reset by peer\n\u001b[31mreg: sip:falsch@h (prio 0): 401 Unauthorized ()\n";
        Assert.Equal(["angemeldet=registered successfully", "steht=Call established", "taste=2", "ende=Connection reset by peer", "abgelehnt=401 Unauthorized ()"],
            Telefon.Ereignis().Matches(ausgabe).Select(m => m.Groups.Values.Skip(1).First(g => g.Success)).Select(g => $"{g.Name}={g.Value}"));
    }

    private static byte[] Wav(int rate, int hertz) {
        var wav = new byte[44 + 2 * rate];
        "RIFF"u8.CopyTo(wav);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), rate);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        for (var i = 0; i < rate; i++) {
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + 2 * i), (short)(10000 * Math.Sin(2 * Math.PI * hertz * i / rate)));
        }
        return wav;
    }

    private static int Spitze(byte[] wav, int abSekundenzehntel, int bisSekundenzehntel) => Enumerable
        .Range(abSekundenzehntel * 800, (bisSekundenzehntel - abSekundenzehntel) * 800)
        .Max(i => Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + 2 * i))));

    [Fact]
    public void AnsageHatDieRateDesTelefonnetzesUndPausen() {
        var neu = Ansage.MitPausen(Wav(16000, 1000), 3, 2); // Eine Sekunde Ton, dreimal.
        Assert.Equal((8000, 16000), (BinaryPrimitives.ReadInt32LittleEndian(neu.AsSpan(24)), BinaryPrimitives.ReadInt32LittleEndian(neu.AsSpan(28))));
        Assert.Equal(44 + 16000 * (1 + 3 * 3), neu.Length);
        Assert.Equal(neu.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(neu.AsSpan(40)));
        Assert.Equal((0, 0, 0), (Spitze(neu, 0, 10), Spitze(neu, 20, 40), Spitze(neu, 80, 100)));
        Assert.InRange(Spitze(neu, 11, 19), 9900, 10100);
        Assert.InRange(Spitze(neu, 71, 79), 9900, 10100);
        // Was das Telefonnetz nicht überträgt, darf nicht als falscher Ton zurückkommen.
        Assert.InRange(Spitze(Ansage.MitPausen(Wav(16000, 6000), 1, 1), 11, 19), 0, 20);
        Assert.Throws<InvalidDataException>(() => Ansage.MitPausen(Wav(11025, 1000), 1, 1));
    }

    [Fact]
    public void AnsageRechnetAuchDieRateVonPiperUm() {
        var neu = Ansage.MitPausen(Wav(22050, 1000), 1, 1);
        Assert.Equal((8000, 44 + 16000 * 3), (BinaryPrimitives.ReadInt32LittleEndian(neu.AsSpan(24)), neu.Length));
        Assert.InRange(Spitze(neu, 11, 19), 9900, 10100);
        // Tausend Hertz bleiben tausend Hertz: Nach jeder Periode von acht Proben steht derselbe Wert.
        for (var i = 8800; i < 15200; i++) {
            Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(neu.AsSpan(44 + 2 * i)) - BinaryPrimitives.ReadInt16LittleEndian(neu.AsSpan(44 + 2 * (i + 8))), -30, 30);
        }
        foreach (var hertz in new[] { 5000, 7000, 9000 }) {
            Assert.InRange(Spitze(Ansage.MitPausen(Wav(22050, hertz), 1, 1), 11, 19), 0, 20);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/gibt/es/nicht/piper")]
    [InlineData("dotnet")] // Startet, versteht die Angaben nicht und endet mit einem Fehler.
    public async Task OhneBrauchbaresPiperSprichtDieErsatzstimme(string piper) {
        var ordner = Directory.CreateTempSubdirectory("sendhelp-test-").FullName;
        try {
            Satz[] saetze = [new("Eins", Path.Combine(ordner, "a.wav"), 1, 1), new("Zwei", Path.Combine(ordner, "b.wav"), 1, 1)];
            await Ansage.Erzeugen(saetze, new Anrufeinstellungen { Piper = piper, Stimme = "x.onnx" }, NullLogger.Instance, CancellationToken.None,
                (s, abbruch) => File.WriteAllBytesAsync(s.Roh, Wav(16000, 1000), abbruch));
            Assert.All(saetze, s => Assert.Equal(44 + 16000 * 3, new FileInfo(s.Ziel).Length));
        } finally {
            Directory.Delete(ordner, recursive: true);
        }
    }

    [Fact]
    public async Task EinAbbruchBeimSprechenLoestKeineErsatzstimmeAus() {
        var ersatz = false;
        await Assert.ThrowsAnyAsync<Exception>(() => Ansage.Erzeugen([new("Eins", Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), 1, 1)],
            new Anrufeinstellungen { Piper = "/gibt/es/nicht/piper" }, NullLogger.Instance, new CancellationToken(true), (_, _) => {
                ersatz = true;
                return Task.CompletedTask;
            }));
        Assert.False(ersatz);
    }
}
