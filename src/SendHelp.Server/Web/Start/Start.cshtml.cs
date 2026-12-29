using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <param name="Knopf">Beschriftung für den nächsten sinnvollen Schritt.</param>
/// <param name="Telefon">Gesetzt, wenn dieser Schritt ein Anruf ist.</param>
public sealed record Aufgabe(Listenzeile Zeile, string Knopf, string? Telefon);

/// <param name="Stand">Marke daneben, leer bei allem, was einfach noch kommt.</param>
public sealed record Tagespunkt(DateTime Um, string Was, string Kunde, string? Worum, string? Art, string Stand, string Ziel);

/// <summary>Die Startseite: was jetzt dran ist, was heute noch kommt und ob alles läuft.</summary>
public sealed class StartModel(
    Meldungen meldungen, Termine termine, Fremdtermine fremde, Kunden kunden, Zeiten zeiten, Statistik statistik, Betrieb betrieb, Servicezeiten service, Ansicht ansicht) : PageModel {
    public const int AufgabenHoechstens = 6;
    private const int ComputerHoechstens = 4;

    public IReadOnlyList<Listenzeile> Offene { get; private set; } = [];
    public IReadOnlyList<Aufgabe> Aufgaben { get; private set; } = [];
    public IReadOnlyList<Tagespunkt> Tag { get; private set; } = [];
    public Termin? NaechsterTermin { get; private set; }
    public IReadOnlyList<Computerzeile> Computer { get; private set; } = [];
    public IReadOnlyList<Betriebspunkt> Dienste { get; private set; } = [];
    public Auswertung Zahlen { get; private set; } = null!;
    public int NichtAbgerechnet { get; private set; }
    public int KundenOffen { get; private set; }

    public int Neue => Offene.Count(z => z.Meldung.Status == MeldungsStatus.Angekommen);
    public IReadOnlyList<Listenzeile> Dringende => [.. Offene.Where(z => z.Meldung.Dringlichkeit == Dringlichkeit.Arbeitsunfaehig)];
    public int Rueckrufe { get; private set; }
    public int Ueberfaellige { get; private set; }

    /// <summary>Ein Satz zur Lage, das Wichtigste zuerst.</summary>
    public string Lage { get; private set; } = "";
    public string Service { get; private set; } = "";

    public void OnGet() {
        var (von, bis) = (ansicht.Tagesbeginn(ansicht.Heute), ansicht.Tagesbeginn(ansicht.Heute.AddDays(1)));
        Offene = meldungen.Liste(nurOffene: true);
        Aufgaben = [.. Offene.Take(AufgabenHoechstens).Select(AufgabeZu)];
        var rueckrufe = Offene.Where(z => z.Meldung is { Status: MeldungsStatus.Rueckruf, RueckrufUm: { } um } && um < bis).ToList();
        (Rueckrufe, Ueberfaellige) = (rueckrufe.Count, rueckrufe.Count(z => ansicht.Ueberfaellig(z.Meldung)));

        // Der eigene Tag: Termine anderer Betreuer stehen in der Wochenansicht.
        var ich = User.Betreuer();
        var anstehend = termine.Anstehend(bis, ich);
        var heute = termine.Zwischen(von, bis).Where(t => t.BetreuerId is null || t.BetreuerId == ich).UnionBy(anstehend.Where(t => t.Beginn < bis), t => t.Id);
        var andere = fremde.Zwischen(von, bis).Where(f => f.BetreuerId is null || f.BetreuerId == ich)
            .Select(f => new Tagespunkt(f.Beginn, f.Quelle, f.Kunde ?? "", f.Titel, null, "", f.Adresse ?? "/termine"));
        Tag = [.. heute.Select(TerminZu).Concat(rueckrufe.Select(RueckrufZu)).Concat(andere).OrderBy(p => p.Um)];
        NaechsterTermin = anstehend.Find(t => t.Beginn >= bis);

        Computer = [.. kunden.Computeruebersicht().Where(c => c.Daten.Auffaellig.Count > 0).Take(ComputerHoechstens)];
        Dienste = betrieb.Pruefen();
        Zahlen = statistik.Rechnen();
        var offen = zeiten.NichtAbgerechnet();
        (NichtAbgerechnet, KundenOffen) = (offen.Sum(z => z.Minuten), offen.DistinctBy(z => z.KundeId).Count());
        (Lage, Service) = (LageText(), ServiceText());
    }

    private static Aufgabe AufgabeZu(Listenzeile z) {
        var m = z.Meldung;
        return m.AntwortUm is not null ? new(z, "Antworten", null)
            : m.Status == MeldungsStatus.Angekommen ? new(z, "Übernehmen", null)
            : m.Status == MeldungsStatus.Rueckruf && (Ansicht.Telefonlink(m.Rueckruf) ?? Ansicht.Telefonlink(z.KundeTelefon)) is { } nummer ? new(z, "Anrufen", nummer)
            : new(z, "Öffnen", null);
    }

    private Tagespunkt TerminZu(Termin t) {
        var (art, text) = ansicht.Terminstand(t);
        var bis = (int)Math.Ceiling((t.Beginn - ansicht.Jetzt.UtcDateTime).TotalMinutes);
        var (farbe, stand) = t.Erledigt ? ("gut", "Erledigt") : art == "warnung" ? ("stoert", text) : bis <= 90 ? ("neu", $"in {bis} Min.") : (null, "");
        return new Tagespunkt(t.Beginn, Ansicht.Terminarttext(t.Art), t.Kunde, t.Worum, farbe, stand, $"/termin/{t.Id}");
    }

    private Tagespunkt RueckrufZu(Listenzeile z) {
        var spaet = ansicht.Ueberfaellig(z.Meldung);
        return new Tagespunkt(z.Meldung.RueckrufUm!.Value, "Rückruf", z.Meldung.Kunde, z.Meldung.Text, spaet ? "arbeitsunfaehig" : null, spaet ? "Überfällig" : "", $"/meldung/{z.Meldung.Id}");
    }

    private string LageText() {
        var antworten = Offene.Count(z => z.Meldung.AntwortUm is not null);
        List<string> teile = [];
        void Dazu(int wieviele, string eines, string mehrere) {
            if (wieviele > 0) {
                teile.Add(wieviele == 1 ? eines : $"{wieviele} {mehrere}");
            }
        }
        Dazu(Dringende.Count, "ein Kunde kann nicht arbeiten", "Meldungen von Kunden, die nicht arbeiten können");
        Dazu(Ueberfaellige, "ein Rückruf ist überfällig", "Rückrufe sind überfällig");
        Dazu(antworten, "eine Antwort ist da", "Antworten sind da");
        if (teile.Count == 0) {
            Dazu(Neue, "eine neue Meldung wartet", "neue Meldungen warten");
        }
        var satz = teile.Count switch {
            0 => Offene.Count == 0 ? "nichts ist offen" : "nichts ist dringend",
            1 => teile[0],
            _ => $"{string.Join(", ", teile.SkipLast(1))} und {teile[^1]}",
        };
        return $"{char.ToUpperInvariant(satz[0])}{satz[1..]}.";
    }

    private string ServiceText() {
        var info = service.Auskunft(ansicht.Jetzt.UtcDateTime);
        return info.Besetzt ? $"Servicezeit bis {Zeiten.Uhrtext(info.Bis)} Uhr"
            : info.WiederBesetztUm is { } wieder ? $"Nächste Servicezeit: {ansicht.Terminzeit(wieder)}" : "Keine Servicezeit eingestellt";
    }
}
