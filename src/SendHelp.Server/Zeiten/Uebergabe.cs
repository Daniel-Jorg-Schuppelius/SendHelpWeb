using System.Globalization;
using System.Text;

namespace SendHelp.Server;

/// <param name="Vorschlag">Die Uhrzeit hat niemand eingetragen, sie ist nur ein freier Platz an diesem Tag.</param>
/// <param name="Projekt">Nummer oder Name in workDiary. Ohne Angabe der Name des Kunden.</param>
public sealed record Uebergabezeile(Zeiteintrag Zeit, TimeOnly Beginn, bool Vorschlag, string Projekt) {
    public TimeOnly Ende => Beginn.AddMinutes(Zeit.Minuten);
}

/// <summary>
/// Bereitet Zeiten für den Import "Projektzeiten" in workDiary auf. Der verlangt Beginn und Ende und erkennt an der
/// Fremd-ID, was er schon hat: Dieselbe Datei zweimal einzulesen, legt nichts doppelt an.
/// </summary>
public sealed class Uebergabe(Zeiten zeiten, Kunden kunden, Servicezeiten service, Ablage ablage) {
    private const string Mailname = "workdiary_mail";

    /// <summary>Daran erkennt workDiary, wessen Zeiten es sind.</summary>
    public string? Mail {
        get => ablage.Lesen(Mailname) is { Length: > 0 } mail ? mail : null;
        set => ablage.Setzen(Mailname, value ?? "");
    }

    public List<Uebergabezeile> Planen(IReadOnlyCollection<Zeiteintrag> liste) {
        var projekte = kunden.Projekte();
        var zeilen = new List<Uebergabezeile>();
        foreach (var tag in liste.GroupBy(z => z.Tag).OrderBy(t => t.Key)) {
            // Belegt ist auch, was an diesem Tag schon übergeben wurde.
            var belegt = zeiten.AmTag(tag.Key).Where(z => z.Beginn is not null).Select(z => (Von: Minute(z.Beginn!.Value), Bis: Minute(z.Beginn.Value) + z.Minuten)).ToList();
            foreach (var z in tag.OrderBy(z => z.Id)) {
                var beginn = z.Beginn;
                if (beginn is null) {
                    var frei = Luecke(belegt, Minute(service.Von), z.Minuten);
                    belegt.Add((frei, frei + z.Minuten));
                    beginn = new TimeOnly(frei / 60, frei % 60);
                }
                zeilen.Add(new Uebergabezeile(z, beginn.Value, z.Beginn is null, projekte.GetValueOrDefault(z.KundeId) ?? z.Kunde));
            }
        }
        return [.. zeilen.OrderBy(z => z.Zeit.Tag).ThenBy(z => z.Beginn)];
    }

    private static int Minute(TimeOnly t) => t.Hour * 60 + t.Minute;

    /// <summary>Der erste freie Platz ab Beginn der Servicezeit, sonst der erste am ganzen Tag. Ist alles voll, bleibt nur eine Überschneidung.</summary>
    private static int Luecke(List<(int Von, int Bis)> belegt, int ab, int minuten) {
        foreach (var anfang in new[] { ab, 0 }) {
            var stelle = anfang;
            foreach (var (von, bis) in belegt.Order()) {
                if (stelle + minuten <= von) {
                    break;
                }
                stelle = Math.Max(stelle, bis);
            }
            if (stelle + minuten <= 24 * 60) {
                return stelle;
            }
        }
        return Math.Max(0, Math.Min(ab, 24 * 60 - minuten)) % (24 * 60);
    }

    /// <summary>
    /// Legt vorgeschlagene Uhrzeiten fest, damit dieselbe Zeit in jeder weiteren Datei gleich steht, und schreibt die Datei.
    /// </summary>
    public byte[] Datei(IReadOnlyCollection<Zeiteintrag> liste) {
        var zeilen = Planen(liste);
        zeiten.BeginnFestlegen(zeilen.Where(z => z.Vorschlag).Select(z => (z.Zeit.Id, z.Beginn)));
        var text = new StringBuilder("user_email;date;start_time;end_time;project;description;external_id\r\n");
        foreach (var z in zeilen) {
            text.AppendJoin(';', Feld(Mail ?? ""), Zeiten.Tagestext(z.Zeit.Tag), Uhr(z.Beginn), Uhr(z.Ende), Feld(z.Projekt), Feld(z.Zeit.Wofuer ?? ""), $"sendhelp-{z.Zeit.Kennung}").Append("\r\n");
        }
        return Encoding.UTF8.GetBytes(text.ToString()); // Ohne BOM, sonst hieße die erste Spalte anders.
    }

    private static string Uhr(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Kein Schutz vor Formeln wie in der Datei für Excel: Der Apostroph stünde sonst in workDiary.</summary>
    private static string Feld(string text) => $"\"{text.ReplaceLineEndings(" ").Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
