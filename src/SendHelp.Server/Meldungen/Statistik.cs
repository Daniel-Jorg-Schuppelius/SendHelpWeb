using System.Globalization;

namespace SendHelp.Server;

/// <param name="Beschreibung">Ausführlicher Name für Tooltip und Vorleser.</param>
/// <param name="Wert">Null, wenn es für diesen Abschnitt nichts zu messen gab.</param>
/// <param name="Dringend">Teil des Werts, der farbig abgesetzt wird.</param>
/// <param name="Ziel">Eigene Seite mit den Einzelheiten.</param>
public sealed record Punkt(string Name, string Beschreibung, int? Wert, int Dringend = 0, string? Ziel = null);

/// <param name="Reaktion">Mittlere Minuten bis zur ersten Reaktion, nur aus der Servicezeit und ohne selbst Angelegtes.</param>
public sealed record Monatswerte(int Meldungen, int? Reaktion, int Minuten);

/// <param name="Vormonat">Nur bis zum selben Tag, sonst sähe jeder Monatsanfang schlecht aus.</param>
/// <param name="VormonatBis">Letzter Tag, der im Vormonat zählt.</param>
/// <param name="Reaktion">Mittlere Minuten bis zur ersten Reaktion je Woche. Null, wenn es nichts zu messen gab.</param>
/// <param name="JeStunde">Wann am Tag die Meldungen kommen.</param>
/// <param name="MeisteZeit">Kunde mit der meisten erfassten Zeit in diesem Monat.</param>
public sealed record Auswertung(
    IReadOnlyList<Punkt> Meldungen, IReadOnlyList<Punkt> JeKunde, IReadOnlyList<Punkt> Minuten, IReadOnlyList<Punkt> Reaktion, IReadOnlyList<Punkt> JeStunde,
    Monatswerte Monat, Monatswerte Vormonat, DateOnly VormonatBis, Punkt? MeisteZeit);

/// <summary>Zahlen für die Graphen, bei jedem Aufruf aus den vorhandenen Meldungen gerechnet. Gelöschtes fehlt darin.</summary>
public sealed class Statistik(Datenbank datenbank, Servicezeiten zeiten, TimeProvider uhr) {
    public const int Wochen = 12;
    private const int Monate = 6;
    private const int KundenEinzeln = 6;
    private const int Morgens = 7, Abends = 18; // Diese Stunden stehen immer da, andere nur, wenn etwas kam.

    private static readonly string[] Monatsnamen = ["Jan", "Feb", "Mär", "Apr", "Mai", "Jun", "Jul", "Aug", "Sep", "Okt", "Nov", "Dez"];

    public Auswertung Rechnen() {
        var heute = DateOnly.FromDateTime(zeiten.Ortszeit(uhr.GetUtcNow().UtcDateTime));
        var beginn = Beginn(heute);
        var monat = new DateOnly(heute.Year, heute.Month, 1).AddMonths(1 - Monate);

        using var db = datenbank.Oeffnen();
        // Etwas großzügiger geholt und dann in Ortszeit einsortiert.
        var meldungen = db.Zeilen("""
            SELECT k.id, k.name AS kunde, m.dringlichkeit = 'Arbeitsunfaehig' AS dringend, m.eingegangen_um, (SELECT MIN(um) FROM verlauf v WHERE v.meldung_id = m.id AND v.status <> 'Angekommen' AND m.herkunft IS NULL) AS reaktion_um
            FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id JOIN kunden k ON k.id = a.kunde_id WHERE m.eingegangen_um >= $ab
            """, z => (KundeId: z.GetInt64(0), Kunde: z.Text("kunde"), Dringend: z.GetInt64(2) != 0, Um: z.Zeit("eingegangen_um"), Reaktion: z.ZeitOderNull("reaktion_um")),
            ("$ab", beginn.AddDays(-1).ToDateTime(TimeOnly.MinValue).Millisekunden()))
            .Select(m => (m.KundeId, m.Kunde, m.Dringend, m.Um, m.Reaktion, Ort: zeiten.Ortszeit(m.Um), Tag: DateOnly.FromDateTime(zeiten.Ortszeit(m.Um)))).Where(m => m.Tag >= beginn).ToList();

        // Was nachts oder am Wochenende kommt, wartet zu Recht und würde die Zahl nur verfälschen.
        int? Mittlere(DateOnly von, DateOnly bis) => Median(meldungen.Where(m => m.Tag >= von && m.Tag <= bis && m.Reaktion is not null && zeiten.BesetztSeit(m.Um) is not null)
            .Select(m => (m.Reaktion!.Value - m.Um).TotalMinutes));
        var jeWoche = JeWoche(beginn, [.. meldungen.Select(m => (m.Tag, m.Dringend))], "");
        var reaktion = Enumerable.Range(0, Wochen).Select(w => beginn.AddDays(7 * w)).Select(tag => Woche(tag) with { Wert = Mittlere(tag, tag.AddDays(6)) });
        var stunden = meldungen.CountBy(m => m.Ort.Hour).ToDictionary();
        var (ab, bisStunde) = (stunden.Keys.Append(Morgens).Min(), stunden.Keys.Append(Abends).Max());
        var jeStunde = Enumerable.Range(ab, bisStunde - ab + 1).Select(h => new Punkt($"{h}", $"{h} bis {h + 1} Uhr", stunden.GetValueOrDefault(h)));

        var kunden = meldungen.GroupBy(m => (m.KundeId, m.Kunde))
            .Select(g => new Punkt(g.Key.Kunde, g.Key.Kunde, g.Count(), g.Count(m => m.Dringend), $"/kunden/{g.Key.KundeId}"))
            .OrderByDescending(p => p.Wert).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (kunden.Count > KundenEinzeln + 1) {
            var rest = kunden[KundenEinzeln..];
            kunden = [.. kunden[..KundenEinzeln], new Punkt("Weitere", $"{rest.Count} weitere Kunden", rest.Sum(p => p.Wert), rest.Sum(p => p.Dringend))];
        }

        var minuten = db.Zeilen("SELECT substr(tag, 1, 7), SUM(minuten) FROM zeiten WHERE tag >= $ab GROUP BY 1",
            z => (Monat: z.GetString(0), Summe: z.GetInt32(1)), ("$ab", Zeiten.Tagestext(monat))).ToDictionary(z => z.Monat, z => z.Summe);
        var jeMonat = Enumerable.Range(0, Monate).Select(monat.AddMonths).Select(m => new Punkt(Monatsnamen[m.Month - 1],
            $"{Monatsnamen[m.Month - 1]} {m.Year}", minuten.GetValueOrDefault(Zeiten.Tagestext(m)[..7])));

        var erster = new DateOnly(heute.Year, heute.Month, 1);
        Monatswerte Werte(DateOnly von, DateOnly bis) {
            var darin = meldungen.Where(m => m.Tag >= von && m.Tag <= bis).ToList();
            return new Monatswerte(darin.Count, Mittlere(von, bis),
                (int)db.Wert<long>("SELECT COALESCE(SUM(minuten), 0) FROM zeiten WHERE tag >= $von AND tag <= $bis",
                    ("$von", Zeiten.Tagestext(von)), ("$bis", Zeiten.Tagestext(bis))));
        }
        var vormonatBis = heute.AddMonths(-1); // Am 31. ist das der letzte Tag des kürzeren Vormonats.
        var meiste = db.Zeilen("""
            SELECT k.id, k.name, SUM(z.minuten) FROM zeiten z JOIN kunden k ON k.id = z.kunde_id
            WHERE z.tag >= $ab GROUP BY k.id ORDER BY 3 DESC, k.name COLLATE NOCASE LIMIT 1
            """, z => new Punkt(z.GetString(1), z.GetString(1), z.GetInt32(2), 0, $"/kunden/{z.GetInt64(0)}"), ("$ab", Zeiten.Tagestext(erster))).FirstOrDefault();

        return new Auswertung(jeWoche, kunden, [.. jeMonat], [.. reaktion], [.. jeStunde], Werte(erster, heute), Werte(erster.AddMonths(-1), vormonatBis), vormonatBis, meiste);
    }

    /// <summary>Die Meldungen eines Kunden je Woche, für seine Akte.</summary>
    public IReadOnlyList<Punkt> JeWoche(long kunde) {
        var beginn = Beginn(DateOnly.FromDateTime(zeiten.Ortszeit(uhr.GetUtcNow().UtcDateTime)));
        using var db = datenbank.Oeffnen();
        return JeWoche(beginn, db.Zeilen("""
            SELECT m.eingegangen_um, m.dringlichkeit = 'Arbeitsunfaehig' FROM meldungen m JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id
            WHERE a.kunde_id = $kunde AND m.eingegangen_um >= $ab
            """, z => (DateOnly.FromDateTime(zeiten.Ortszeit(z.Zeit("eingegangen_um"))), z.GetInt64(1) != 0),
            ("$kunde", kunde), ("$ab", beginn.AddDays(-1).ToDateTime(TimeOnly.MinValue).Millisekunden())), $"&kunde={kunde}");
    }

    private static List<Punkt> JeWoche(DateOnly beginn, List<(DateOnly Tag, bool Dringend)> meldungen, string auswahl) => [.. Enumerable.Range(0, Wochen)
        .Select(w => beginn.AddDays(7 * w)).Select(tag => {
            var darin = meldungen.Where(m => m.Tag >= tag && m.Tag < tag.AddDays(7)).ToList();
            return Woche(tag) with { Wert = darin.Count, Dringend = darin.Count(m => m.Dringend), Ziel = $"/meldungen?alle=true&woche={Zeiten.Tagestext(tag)}{auswahl}" };
        })];

    private static Punkt Woche(DateOnly montag) {
        var kw = ISOWeek.GetWeekOfYear(montag.ToDateTime(TimeOnly.MinValue)).ToString(CultureInfo.InvariantCulture);
        return new Punkt(kw, $"KW {kw} ab {montag.ToString("dd.MM.", CultureInfo.InvariantCulture)}", null);
    }

    private static DateOnly Beginn(DateOnly heute) => heute.AddDays(-((int)heute.DayOfWeek + 6) % 7 - 7 * (Wochen - 1));

    internal static int? Median(IEnumerable<double> werte) {
        var liste = werte.Order().ToList();
        return liste.Count == 0 ? null : (int)Math.Round((liste[(liste.Count - 1) / 2] + liste[liste.Count / 2]) / 2, MidpointRounding.AwayFromZero);
    }
}
