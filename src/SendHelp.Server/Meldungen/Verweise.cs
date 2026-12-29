using SendHelp.Server.Vertrag;

namespace SendHelp.Server;

// Was ein angebundenes Programm von den Meldungen erfährt: dass es sie gibt und wie weit sie sind, nicht was darin steht.
public sealed partial class Meldungen {
    /// <summary>
    /// Verweise auf alles, was sich seit einem Stand geändert hat, das Älteste zuerst. Gelöschte Meldungen kommen als
    /// gelöscht, solange der Dienst sich das merkt (30 Tage).
    /// </summary>
    /// <param name="adresse">Unter der die Webübersicht erreichbar ist. Ohne sie beginnt der Verweis beim Pfad.</param>
    public AnbindungMeldungen Verweise(long seit, string? adresse, int hoechstens = 500) {
        var anfang = (adresse ?? "").TrimEnd('/');
        using var db = datenbank.Oeffnen();
        // Zähler und Zeilen müssen zusammenpassen, sonst ginge eine Meldung dazwischen verloren.
        using var tx = db.BeginTransaction(deferred: true);
        var stand = db.Wert<long>("SELECT stand FROM zaehler");
        // CROSS JOIN: bei den Meldungen anfangen und dem Index über den Stand folgen.
        var zeilen = db.Zeilen($"""
            SELECT m.id, m.stand, m.eingegangen_um, m.dringlichkeit, m.status, m.status_um, m.herkunft, k.id AS kunde_id, k.name AS kunde, k.fremd_id
            FROM meldungen m CROSS JOIN arbeitsplaetze a ON a.id = m.arbeitsplatz_id CROSS JOIN kunden k ON k.id = a.kunde_id
            WHERE m.stand > $seit ORDER BY m.stand LIMIT {hoechstens + 1}
            """,
            z => new AnbindungMeldung(Guid.Parse(z.GetString(0)), z.GetInt64(1), false, z.GetInt64(7), z.GetString(8), z.TextOderNull("fremd_id"),
                z.Zeit("eingegangen_um"), Enum.Parse<Dringlichkeit>(z.Text("dringlichkeit")), Enum.Parse<MeldungsStatus>(z.Text("status")), z.Zeit("status_um"),
                !z.IsDBNull(6), $"{anfang}/meldung/{z.GetString(0)}"), ("$seit", seit));
        zeilen.AddRange(db.Zeilen($"SELECT stand, meldung_id FROM entfernt WHERE stand > $seit ORDER BY stand LIMIT {hoechstens + 1}",
            z => new AnbindungMeldung(Guid.Parse(z.GetString(1)), z.GetInt64(0), true), ("$seit", seit)));
        zeilen = [.. zeilen.OrderBy(z => z.Stand).Take(hoechstens + 1)];
        var weitere = zeilen.Count > hoechstens;
        if (weitere) {
            zeilen.RemoveAt(hoechstens);
            stand = zeilen[^1].Stand;
        }
        return new AnbindungMeldungen(stand, weitere, zeilen);
    }
}
