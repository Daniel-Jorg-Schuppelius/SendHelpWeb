using System.Net;
using SendHelp.Server.Web;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Wiederkehrende Termine. Die Testuhr steht auf Montag, dem 11.01.2027, 10:00 Uhr Ortszeit.</summary>
public sealed class SerienTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private List<Termin> Alle() => Dienst<Termine>().ZumKunden(1);

    private string[] Zeiten(int wieviele) => [.. Alle().Take(wieviele).Select(t => Dienst<Servicezeiten>().Ortszeit(t.Beginn).ToString("dd.MM. HH:mm", null))];

    private async Task Vorbereiten() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
    }

    private static (string, string)[] Felder(string beginn, string takt, params (string, string)[] weitere) =>
        [("beginn", beginn), ("minuten", "60"), ("art", "VorOrt"), ("titel", "Wartung"), ("takt", takt), .. weitere];

    private Task<HttpResponseMessage> Anlegen(string beginn, string takt, params (string, string)[] weitere) =>
        Absenden(_browser, "/termin", "/termin", [("kunde", "1"), .. Felder(beginn, takt, weitere)]);

    private Task<HttpResponseMessage> Aendern(long id, string beginn, string takt, params (string, string)[] weitere) =>
        Absenden(_browser, $"/termin/{id}", $"/termin/{id}", Felder(beginn, takt, weitere));

    [Theory]
    [InlineData("2027-01-13T09:00", "Woche", "13.01. 09:00", "20.01. 09:00", "27.01. 09:00")]
    [InlineData("2027-01-13T09:00", "ZweiWochen", "13.01. 09:00", "27.01. 09:00", "10.02. 09:00")]
    [InlineData("2027-01-31T09:00", "Monat", "31.01. 09:00", "28.02. 09:00", "31.03. 09:00")] // Nach dem Februar wieder der 31.
    [InlineData("2027-01-12T09:00", "MonatWochentag", "12.01. 09:00", "09.02. 09:00", "09.03. 09:00")] // Der zweite Dienstag
    [InlineData("2027-01-29T09:00", "MonatWochentag", "29.01. 09:00", "26.02. 09:00", "26.03. 09:00")] // Der fünfte ist der letzte Freitag.
    [InlineData("2027-01-13T09:00", "Quartal", "13.01. 09:00", "13.04. 09:00", "13.07. 09:00")]
    [InlineData("2027-01-13T09:00", "Halbjahr", "13.01. 09:00", "13.07. 09:00", "13.01. 09:00")]
    [InlineData("2027-01-13T09:00", "Jahr", "13.01. 09:00", "13.01. 09:00", null)]
    public async Task RhythmusStimmtUndBehaeltDieUhrzeitUeberDieZeitumstellung(string beginn, string takt, string erster, string zweiter, string? dritter) {
        await Vorbereiten();
        await Anlegen(beginn, takt);
        Assert.Equal(new[] { erster, zweiter, dritter }.Where(z => z is not null), Zeiten(3));
        var ort = Dienst<Servicezeiten>();
        Assert.All(Alle(), t => Assert.Equal(new TimeSpan(9, 0, 0), ort.Ortszeit(t.Beginn).TimeOfDay));
        Assert.All(Alle(), t => Assert.InRange(t.Beginn, _dienst.Uhr.Jetzt.UtcDateTime, _dienst.Uhr.Jetzt.UtcDateTime.AddDays(401)));
    }

    [Fact]
    public async Task FreieTageVerschiebenNurAufWunsch() {
        await Vorbereiten();
        Assert.Null(Dienst<Servicespeicher>().Speichern(Dienst<Servicezeiten>().Tage, new(8, 0), new(17, 0), null, Bundesland.Brandenburg));
        // Karfreitag ist der 26.03., danach kommt erst der Dienstag nach Ostern.
        await Anlegen("2027-02-26T09:00", "Monat", ("verschieben", "true"));
        Assert.Equal(["26.02. 09:00", "30.03. 09:00", "26.04. 09:00"], Zeiten(3));
        Dienst<Serien>().AbHierAbsagen(Alle()[0].Id);
        Assert.Empty(Alle());
        await Anlegen("2027-02-26T09:00", "Monat");
        Assert.Equal(["26.02. 09:00", "26.03. 09:00"], Zeiten(2));
    }

    [Fact]
    public async Task ImUrlaubFaelltAusWasNichtMehrVorDenNaechstenPasst() {
        await Vorbereiten();
        Assert.Null(Dienst<Servicespeicher>().SchliesszeitSpeichern(new(2027, 1, 18), new(2027, 2, 5), "Urlaub"));
        await Anlegen("2027-01-13T09:00", "Woche", ("verschieben", "true"));
        // 20. und 27.01. fallen aus, der vom 03.02. rückt auf den ersten Tag danach.
        Assert.Equal(["13.01. 09:00", "08.02. 09:00", "10.02. 09:00"], Zeiten(3));
    }

    [Fact]
    public async Task EinzelnerWirdGeaendertOderAbgesagtUndDerRestBleibt() {
        await Vorbereiten();
        await Anlegen("2027-01-13T09:00", "Woche");
        var alle = Alle();
        await Aendern(alle[1].Id, "2027-01-21T11:00", "Woche", ("folgende", "false"));
        await Absenden(_browser, $"/termin/{alle[2].Id}", $"/termin/{alle[2].Id}?handler=Loeschen");
        Assert.Equal(["13.01. 09:00", "21.01. 11:00", "03.02. 09:00"], Zeiten(3));
        Dienst<Serien>().Fortschreiben();
        Assert.Equal(alle.Count - 1, Alle().Count); // Abgesagtes kommt nicht wieder.

        // Den Rhythmus ändert man nicht versehentlich nur für einen.
        var antwort = await Aendern(alle[3].Id, "2027-02-03T09:00", "Monat", ("folgende", "false"));
        Assert.Contains("nur, wenn die Änderung für diesen und alle folgenden gilt", WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AlleFolgendenBekommenDieNeueUhrzeitUndAbgesagteBleibenAbgesagt() {
        await Vorbereiten();
        await Anlegen("2027-01-31T09:00", "Monat");
        var alle = Alle();
        Dienst<Termine>().Loeschen(alle[3].Id); // 30.04.
        await Aendern(alle[1].Id, "2027-02-28T13:30", "Monat", ("folgende", "true"), ("titel2", "x"));
        Assert.Equal(["31.01. 09:00", "28.02. 13:30", "31.03. 13:30", "31.05. 13:30"], Zeiten(4));
        Assert.Equal(alle.Count - 1, Alle().Count);
    }

    [Fact]
    public async Task NeuerTagOderRhythmusErsetztNurDieFolgenden() {
        await Vorbereiten();
        await Anlegen("2027-01-13T09:00", "Woche");
        await Aendern(Alle()[2].Id, "2027-01-28T09:00", "ZweiWochen", ("folgende", "true"));
        Assert.Equal(["13.01. 09:00", "20.01. 09:00", "28.01. 09:00", "11.02. 09:00", "25.02. 09:00"], Zeiten(5));
        Dienst<Serien>().Fortschreiben();
        Assert.Equal("28.01. 09:00", Zeiten(3)[2]); // Die alte Reihe ist zu Ende.
        await Aendern(Alle()[3].Id, "2027-02-11T09:00", "", ("folgende", "true")); // Keine Wiederholung mehr.
        Assert.Equal(4, Alle().Count);
    }

    [Fact]
    public async Task EndeLaesstSichVorziehenUndWiederVerlaengern() {
        await Vorbereiten();
        await Anlegen("2027-01-13T09:00", "Woche", ("bis", "2027-02-10"));
        Assert.Equal(5, Alle().Count);
        var erster = Alle()[0].Id;
        await Aendern(erster, "2027-01-13T09:00", "Woche", ("bis", "2027-01-27"), ("folgende", "true"));
        Assert.Equal(3, Alle().Count);
        await Aendern(erster, "2027-01-13T09:00", "Woche", ("bis", "2027-02-17"), ("folgende", "true"));
        Assert.Equal(["13.01. 09:00", "20.01. 09:00", "27.01. 09:00", "03.02. 09:00", "10.02. 09:00", "17.02. 09:00"], Zeiten(9));
        var antwort = await Aendern(erster, "2027-01-13T09:00", "Woche", ("bis", "2027-01-12"), ("folgende", "true"));
        Assert.Contains("Der letzte Tag muss nach dem Beginn liegen.", WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AbHierAbsagenLaesstFruehereStehenUndDieReiheVerschwindetSpaeter() {
        await Vorbereiten();
        await Anlegen("2027-01-13T09:00", "Woche");
        var dritter = Alle()[2].Id;
        await Absenden(_browser, $"/termin/{dritter}", $"/termin/{dritter}?handler=Loeschen", ("folgende", "true"));
        Assert.Equal(["13.01. 09:00", "20.01. 09:00"], Zeiten(9));
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(400);
        Dienst<Serien>().Fortschreiben();
        Loeschen();
        Assert.Empty(Alle());
        Assert.Null(Dienst<Serien>().Lesen(1));
    }

    private void Loeschen() {
        using var loeschung = new Loeschung(Dienst<Datenbank>(), Dienst<Loeschfristen>(), Dienst<Zugriffsprotokoll>(), _dienst.Uhr,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Loeschung>.Instance);
        loeschung.Loeschen();
    }

    [Fact]
    public async Task ReiheLaeuftJahrelangWeiter() {
        await Vorbereiten();
        await Anlegen("2027-01-13T09:00", "Jahr");
        Assert.Equal(2, Alle().Count);
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(365);
        Dienst<Serien>().Fortschreiben();
        Dienst<Serien>().Fortschreiben();
        Loeschen();
        Assert.Equal([2027, 2028, 2029], Alle().Select(t => t.Beginn.Year));
    }

    [Fact]
    public async Task UeberschneidungenDerWiederholungenWerdenVorherGenannt() {
        await Vorbereiten();
        Assert.Null(Dienst<Servicespeicher>().SchliesszeitSpeichern(new(2027, 1, 13), null, "Fortbildung"));
        Dienst<Termine>().Speichern(null, 1, null, new DateTime(2027, 1, 27, 8, 30, 0, DateTimeKind.Utc), 60, Terminart.Telefon, null, null);
        var seite = WebUtility.HtmlDecode(await (await Anlegen("2027-01-13T09:00", "Woche")).Content.ReadAsStringAsync());
        Assert.Contains("Am 13.01.2027 ist frei: Fortbildung.", seite, StringComparison.Ordinal);
        Assert.Contains("Eine Wiederholung überschneidet sich mit anderen Terminen, zuerst Mi. 27.01. 09:30, Muster.", seite, StringComparison.Ordinal);
        Assert.Single(Alle());
        await Anlegen("2027-01-13T09:00", "Woche", ("trotzdem", "2027-01-13T09:00+60+Woche++False+False"));
        Assert.True(Alle().Count > 50);
    }

    [Fact]
    public async Task AkteZeigtNurDenNaechstenUndDieSeiteDenRhythmus() {
        await Vorbereiten();
        await Anlegen("2027-01-12T09:00", "MonatWochentag");
        var akte = await Text("/kunden/1");
        Assert.Contains("Morgen 09:00", akte, StringComparison.Ordinal);
        Assert.DoesNotContain("09.02. 09:00", akte, StringComparison.Ordinal);
        var seite = await Text("/termin/1");
        Assert.Contains("Jeden 2. Dienstag im Monat.", seite, StringComparison.Ordinal);
        Assert.Contains("Di. 09.02. 09:00", seite, StringComparison.Ordinal);
        Assert.Contains("wiederkehrend", await Text("/termine"), StringComparison.Ordinal);
        var datei = await _browser.GetStringAsync("/termin/1.ics?reihe=true");
        Assert.Equal(Alle().Count, datei.Split("BEGIN:VEVENT").Length - 1);
        Assert.Equal(1, (await _browser.GetStringAsync("/termin/1.ics")).Split("BEGIN:VEVENT").Length - 1);
        Assert.NotNull(_dienst.Zugangsloeschung.KundeLoeschen("Muster"));
        Assert.Null(Dienst<Serien>().Lesen(1));
    }
}
