# SendHelpWeb

Der Server zu [GetHelp](https://github.com/Daniel-Jorg-Schuppelius/GetHelp) und [SendHelp](https://github.com/Daniel-Jorg-Schuppelius/SendHelp): Schnittstelle, Webübersicht und
Anruf auf dem eigenen Linux-Server.

Kunden melden Störungen mit GetHelp vom PC aus, der Betreuer sieht sie sofort in SendHelp oder im Browser. Reagiert am PC niemand,
ruft der Dienst an. Wie alles zusammenhängt, steht im [Konzept](KONZEPT.md).

| Ordner | Inhalt |
|---|---|
| `src/SendHelp.Server` | Dienst: Schnittstelle `/api/v1`, Webübersicht (`Web`), SQLite-Datenbank, Verwaltungsbefehle |
| `src/SendHelp.Server/<Thema>` | Regeln und Datenbankzugriffe nach Themen: `Alarm`, `Betrieb`, `Kunden`, `Meldungen`, `Termine`, `Zeiten`, `Zugang` |
| `src/SendHelp.Server/Vertrag` | Datenklassen der Schnittstelle |
| `src/SendHelp.Server/Web/<Thema>` | Die Seiten dazu, jede mit ihrer Logik daneben (`Kunde.cshtml`, `Kunde.cshtml.cs`). Gemeinsames liegt direkt in `Web` |
| `stil` | Quelle des Stylesheets |
| `betrieb` | systemd-Dienst, Einstellungen und Apache-Zeilen für den Server |
| `tests` | Dienst und Webübersicht |

Dienst und Dateien heißen auf dem Server weiter `sendhelp`.

## Starten

Gebraucht wird das .NET-10-SDK.

```powershell
dotnet test
dotnet run --project src/SendHelp.Server
```

Der Dienst lauscht auf `http://127.0.0.1:8095` und ist nur vom eigenen Rechner erreichbar. `/health`
antwortet ohne Anmeldung: `{"status":"ok"}`, solange die Datenbank antwortet und die Alarmierung ihre Runden dreht, sonst 503 mit
`{"status":"gestoert"}`. Das ist die Adresse für eine Überwachung von außen.

## Schnittstelle ändern

SendHelp und GetHelp haben eine eigene Fassung der Datenklassen in
[netSendHelpClasses](https://github.com/Daniel-Jorg-Schuppelius/netSendHelpClasses). Neue Felder gehören deshalb in beide Repositories. Bei den Kunden laufen auch ältere Programme: Felder nur ergänzen und nie umbenennen. Die Tests von SendHelp und GetHelp
sprechen mit dem echten Dienst aus diesem Repository und fallen auf, wenn beide nicht mehr zusammenpassen.

## Aussehen der Weboberfläche ändern

`uebersicht.css` entsteht mit Tailwind CSS aus `stil/stil.css`, `chart.js` ist eine Kopie von Chart.js. Beide liegen fertig im
Repository, zum Bauen braucht es also kein Node.js. Nach einer Änderung an `stil/stil.css` oder an den Klassen einer Seite:

```powershell
npm --prefix stil ci
npm --prefix stil run bauen
```

## Release

Ein Tag wie `v0.17.0` testet und baut auf GitHub und legt einen Entwurf für das Release an, mit
`sendhelp-server-<Version>-linux-x64.tar.gz` und `sendhelp-server-<Version>-win-x64.zip` für IIS. Das Tag bestimmt die Version. Schlägt ein Test fehl, entsteht kein Entwurf.
Unter Actions lässt sich der Ablauf auch von Hand starten, dann entsteht kein Release. Der Ablauf (`.github/workflows/release.yml`) hat zwei
Teile: Der erste testet und baut und darf im Repository nur lesen, erst der zweite legt den Entwurf an. Fremde Bausteine sind auf einen
festen Stand (SHA) genagelt. Auf dem eigenen PC baut `./bauen.ps1` das Paket für Linux nach `ausgabe`,
mit `-Windows` das für IIS.

Die Versionen von SendHelp, SendHelpWeb und GetHelp zählen unabhängig voneinander.

Jeder Pull Request und jeder Stand von `main` wird auf GitHub getestet (`.github/workflows/ci.yml`), unter Linux und unter Windows.

## Verwalten

```powershell
dotnet run --project src/SendHelp.Server -- kunde-anlegen "Muster GmbH"
dotnet run --project src/SendHelp.Server -- empfaenger-anlegen "Büro"
dotnet run --project src/SendHelp.Server -- betreuer-anlegen "Daniel"
dotnet run --project src/SendHelp.Server -- arbeitsplaetze
```

Weitere Befehle: `code-anlegen "Muster GmbH" 1h|1d|1w|4w`, `arbeitsplatz-sperren`, `empfaenger-sperren`, `betreuer-zuruecksetzen`,
`anbindung-anlegen "workDiary"`, `kunde-nachts`, `kunde-ansage`, `testanruf`, `testmail`, `sichern <Ordner> [Anzahl]`,
`wiederherstellen <Datei> [ja]`. Ohne Befehl oder mit einem unbekannten zeigt das Programm die ganze Liste.
Kundencode, Schlüssel und Kennwort werden nur einmal angezeigt; gespeichert ist nur der Hashwert.

Endgültig löschen, etwa am Vertragsende. Ohne `ja` zeigen beide Befehle nur, was wegfällt:

```powershell
dotnet run --project src/SendHelp.Server -- kunde-loeschen "Muster GmbH" ja    # mit allen Arbeitsplätzen und Meldungen
dotnet run --project src/SendHelp.Server -- arbeitsplatz-loeschen 12 ja
```

Die Schlüssel gelten danach sofort nicht mehr, laufende Empfänger nehmen die Meldungen aus der Liste. Wer später
eine ältere Sicherung zurückspielt, muss das Löschen wiederholen.

## Webübersicht

Sie liegt auf der Startseite des Dienstes. `betreuer-anlegen` zeigt ein Kennwort und ein Geheimnis für eine
Authenticator-App. Beides ist zum Anmelden nötig. Das Geheimnis liegt lesbar in der Datenbank, weil der Dienst
die Einmalcodes damit nachrechnet. Eine Sitzung endet nach 12 Stunden, `betreuer-zuruecksetzen` beendet alle
sofort. Nach zehn Fehlversuchen ist die Adresse für 15 Minuten gesperrt. Wer angemeldet fünfmal in 15 Minuten einen falschen
Einmalcode zur Bestätigung eingibt, wird überall abgemeldet.

Den ersten Betreuer legt der Befehl an, alle weiteren die Seite „Betreuer“ in der Verwaltung. Sie zeigt Kennwort
und Geheimnis ebenfalls nur einmal.

Es gibt zwei Rollen. Verwalter öffnen die Verwaltung und löschen Kunden, Empfänger, Anbindungen und Betreuer. Alle anderen
Betreuer arbeiten mit Meldungen, Kunden, Computern, Terminen, Zeiten und Textbausteinen. Der Befehl legt Verwalter an, die Seite
„Betreuer“ lässt die Wahl. Wer seinen Zugang schon vor den Rollen hatte, ist Verwalter. Den letzten Verwalter kann niemand herabstufen oder löschen.

Unter „Mein Zugang“ erzeugt jeder acht Wiederherstellungscodes für den Tag, an dem das Handy fehlt. Ein Code ersetzt beim Anmelden
einmal den Einmalcode, das Kennwort braucht es weiterhin. Danach lässt sich dort die Authenticator-App neu einrichten. Gespeichert
sind nur die Hashwerte. Zum Löschen und für die anderen bestätigten Schritte gilt ein Wiederherstellungscode nicht.

| Bereich | Inhalt |
|---|---|
| Übersicht | Startseite: was gerade drängt, die nächsten Aufgaben mit passendem Knopf, der heutige Tag, auffällige Computer, Meldungen je Woche und Stand der Dienste |
| Leitstand | Links alles Offene oder alles von heute, das Dringende zuerst. Daneben die gewählte Meldung mit Chat, Verlauf und Notiz, Computer, Kunde und Bildschirmfoto auf Reitern, rechts das Wichtigste zum Computer, Uhr, frühere Lösungen und nächster Termin |
| Neue Meldung | Anrufe, Mails und Gespräche selbst notieren, mit oder ohne Computer |
| Meldung ändern | Über „Ändern“ in der Meldung: Dringlichkeit korrigieren, den Text von selbst Notiertem ändern und es an einen anderen Kunden oder Computer hängen, Kategorie wählen, eine doppelt gemeldete Sache in einer anderen Meldung aufgehen lassen, eine einzelne Meldung löschen |
| Meldungen | Im Leitstand unter „Alle“: Suche über Text, Notiz, Hinweis, Nachrichten, Kunde, Computer und Benutzer, Filter nach Kunde, Dringlichkeit, Stand, zuständigem Betreuer, Kategorie und Zeitraum, einzelne Woche per Klick im Graphen, mehrere ankreuzen und zusammen erledigen, einem Betreuer zuweisen oder einer Kategorie zuordnen, Liste als CSV für Excel |
| Termine | Woche mit Terminen und zugesagten Rückrufen, einmalig oder wiederkehrend, anlegen, ändern, absagen, Zeit übernehmen, Datei für Outlook |
| Kunden | Anlegen, Kundenakte mit Reitern für Meldungen, Computer, Benutzer, Zeiten, Termine, Kontakte und Einstellungen. Unter „Benutzer“ steht jeder Windows-Benutzer einmal mit seinen PCs, lässt sich an allen zugleich sperren und mit einem Ansprechpartner aus „Kontakte“ verknüpfen. Stillgelegte Kunden stehen auf einem eigenen Reiter |
| Einstellungen eines Kunden | Kundencodes für eine Stunde, einen Tag, eine Woche oder vier Wochen, PCs und ihre Benutzer sperren, löschen oder zu einem anderen Kunden hängen, Name im Anruf, Anruf nachts, Projekt und Verknüpfung mit dem angebundenen Programm, Kunden stilllegen, Kunden löschen (nur Verwalter) |
| Computer | Alle PCs aller Kunden: volle Laufwerke, ausstehende Neustarts, gesperrte und solche, die sich 14 Tage nicht gemeldet haben; Suche, Filter nach Kunde, mehrere ankreuzen und zusammen sperren, freigeben, stilllegen oder umhängen, stillgelegte auf eigenem Reiter, Liste als CSV für Excel |
| Seite eines Computers | Über den Namen eines PCs: Zustand aus der letzten Diagnose, Standort, Seriennummer, Ende der Garantie und Notiz, seine Benutzer mit Ansprechpartner, Sperren, Stilllegen, Ersetzen durch einen neuen PC, Umhängen zu einem anderen Kunden und die Meldungen von diesem PC |
| Zeiten | Je Monat und Kunde oder alles noch nicht Abgerechnete, ändern samt Kunde und Betreuer, als abgerechnet markieren, auch als CSV für Excel oder als Datei für workDiary |
| Auswertung | Meldungen je Woche und Kunde, Zeit je Monat, Vergleich mit dem Vormonat |
| Suchen (Strg+K) | Kunden, Ansprechpartner, Telefonnummern in jeder Schreibweise, Computer und Meldungen |
| Textbausteine | Antworten an Kunden und Lösungen für die Notiz, in der Meldung mit einem Klick einzufügen; zu erreichen über Verwaltung und Meldung |
| Servicezeiten | Tage, Uhrzeiten, Feiertage nach Bundesland, Urlaub, Hinweis für Kunden; zu erreichen über Verwaltung |
| Zugriffe | Adressen, die den Dienst aufgerufen haben, mit Zugang, falschen Anmeldungen und einzelnen Anfragen samt angemeldetem Betreuer; zu erreichen über Verwaltung |
| Kategorien | Worum es in Meldungen geht, etwa Drucker oder E-Mail: anlegen, umbenennen, löschen; zu erreichen über Verwaltung |
| Betreuer | Zugänge anlegen, Verwalter ernennen oder zurückstufen, Name und E-Mail-Adresse ändern, Zugang zurücksetzen, überall abmelden, löschen; zeigt letzte Anmeldung, offene Sitzungen und zugeordnete Empfänger; zu erreichen über Verwaltung |
| Mein Zugang | Im Menü oben rechts: eigene E-Mail-Adresse, überall sonst abmelden, neues Kennwort erzeugen, Wiederherstellungscodes, Authenticator-App neu einrichten |
| Einstellungen | Anruf, E-Mail, Löschfristen, Grenzwerte und Adresse der Webübersicht; zu erreichen über Verwaltung |
| Empfänger | SendHelp auf den PCs der Betreuer: einrichten, umbenennen, sperren, Schlüssel erneuern, einem Betreuer zuordnen, löschen; zeigt die Version, sobald SendHelp sie nennt; zu erreichen über Verwaltung |
| Anbindungen | Angebundene Programme: anlegen, umbenennen, sperren, Schlüssel erneuern, löschen; zeigt, womit sich das Programm meldet; zu erreichen über Verwaltung |
| Protokoll | Wer was wann in der Verwaltung geändert hat, mit Suche; zu erreichen über Verwaltung |
| Verwaltung | Startseite mit Reitern zu allen Seiten der Verwaltung: Stand von Anruf, E-Mail und Sicherung, Testanruf, Testmail, Bestand in Zahlen, die letzten Änderungen, Sicherung herunterladen |

- Löschen, das Einrichten eines Empfängers, neue Schlüssel, jede Änderung unter „Einstellungen“, das Herunterladen der Sicherung, das Anlegen und Zurücksetzen eines Betreuers, das Ändern seiner Rolle, neue Wiederherstellungscodes sowie ein neues eigenes Kennwort verlangen einen frischen Einmalcode. Der von der Anmeldung gilt nicht noch einmal.
- Standort, Seriennummer, Garantie und Notiz eines PCs trägt der Betreuer ein. Sie hängen am Namen des PCs beim Kunden, wandern beim Umhängen mit und verschwinden mit dem PC.
- Stilllegen ist für Kunden und PCs, die nicht mehr betreut werden, deren Geschichte aber bleiben soll: Sie verschwinden aus Listen, Auswahl und Suche und können nichts mehr melden, auch nicht mit einem gültigen Kundencode. Gelöscht wird nichts, es lässt sich jederzeit zurücknehmen, und die Löschfristen laufen weiter.
- „Ersetzen“ auf der Seite eines PCs gibt seine Geschichte an einen neuen PC desselben Kunden: Meldungen wandern zum gleichnamigen Benutzer, Standort und Notiz dorthin, wo beim neuen noch nichts steht. Seriennummer und Garantie bleiben beim alten Gerät. Der alte PC wird stillgelegt, beide zeigen den Tausch mit Datum. Benutzer, die sich am neuen PC noch nie angemeldet haben, stehen dort mit ihren Meldungen, bis sie es tun.
- Eine doppelt gemeldete Sache geht über „Ändern“ in einer anderen offenen Meldung desselben Kunden auf: Zeiten, Termine und Uhr wandern mit, der Text steht danach in der Notiz der anderen, die Meldung selbst ist erledigt und verweist auf sie. Rückgängig machen lässt sich das nicht.
- Ein Ansprechpartner hinter einem Windows-Benutzer steht mit Name und Telefon in dessen Meldungen und an dessen Computern.
- Zuständig für eine Meldung wird, wer sie als Erster in Arbeit nimmt oder selbst notiert. Ändern lässt sich das über „Ändern“ in der Meldung oder für mehrere zugleich in der Liste. Gesammeltes Erledigen schreibt weder Zeit noch Notiz.
- Das Protokoll hält Änderungen in der Verwaltung, Sperren, Umhängen und Löschen fest, mit Betreuer, Zeit und dem Namen dessen, was geändert wurde, auch wenn es gelöscht ist. Meldungstexte stehen nicht darin. Einträge verschwinden nach einem Jahr.
- Angaben zu Computern stammen aus der letzten Meldung mit Diagnose und verschwinden mit ihr.
- Die Reaktionszeit ist der Median und zählt nur Meldungen, die in der Servicezeit eingingen.
- Der Vormonat zählt im Vergleich nur bis zum selben Tag.
- Erfasste Zeiten bleiben drei Jahre (`Loeschfristen:Zeit`), auch wenn die Meldung schon gelöscht ist. Mit dem Kunden verschwinden sie.
- Abgerechnete Zeiten lassen sich nicht ändern oder entfernen, bis „abgerechnet“ zurückgenommen ist.
- Hat ein Kunde noch nicht abgerechnete Zeiten, verlangt das Löschen auf der Webseite ein eigenes Häkchen.
- Eine erledigte Meldung lässt sich mit „Wieder öffnen“ zurückholen, ein abgehakter Termin mit „Doch nicht erledigt“. Das
  Bildschirmfoto ist dann schon gelöscht.
- „Erledigt“ bleibt in der Meldung immer sichtbar und klappt Notiz, Hinweis an den Kunden und Minuten auf. „Nur speichern“ legt die
  Notiz ab, ohne abzuschließen, sie steht dann im Verlauf. Blau ist nur der nächste sinnvolle Schritt.
- „Nachricht an den Kunden“ in der Meldung schickt ihm eine Rückfrage, er antwortet im Fenster seiner Meldung. Das braucht den Client
  ab 0.5.0. Ältere zeigen die Frage nicht an, dann steht sie im Leitstand weiter als „noch nicht beim Kunden“.
- Ab Client 0.6.0 geht bei einer Rückfrage unten rechts ein kleines Fenster mit Frage und Antwortfeld auf, ohne die Tastatur zu
  übernehmen, und nach einem Neustart noch einmal, solange die Antwort fehlt. „Ganze Meldung öffnen“ zeigt den Verlauf.
- „Beim Kunden angekommen“ heißt: auf seinem PC gespeichert und angezeigt, nicht gelesen. Der Kunde kann erst nach einer Rückfrage
  schreiben, und nur, solange die Meldung offen ist. Eine Antwort löst Ton und Hinweis aus, keinen Anruf und keine E-Mail.
- Termine von heute stehen auf der Übersicht. Im Leitstand und an der Glocke erscheinen sie, wenn sie gleich beginnen, eine Viertelstunde vorher mit Ton. Vergangene bleiben eine Woche stehen, bis sie abgehakt sind.
- Auf Wunsch liest der Kunde den Termin als Hinweis in seiner Meldung. Damit gilt sie als gesehen und ein zugesagter Rückruf
  als eingelöst. Auch eine Absage steht dann dort. „Worum geht es“ und die Notiz sieht er nie.
- Termine bleiben ein Jahr (`Loeschfristen:Termin`). In die Datei für Outlook kommen Kunde, Titel und Notiz, nie der Meldungstext.
- Wiederkehrende Termine legt der Dienst 400 Tage im Voraus an. Am 31. beginnende fallen in kurzen Monaten auf den letzten Tag.
  Liegt einer auf einem freien Tag, rückt er auf Wunsch auf den nächsten Arbeitstag, und fällt aus, wenn der nächste der Reihe
  dann schon dran wäre. Spätere Änderungen an Servicezeiten und Urlaub verschieben bereits angelegte Termine nicht.
- „Diesen und alle folgenden“ ändert auch später einzeln Angepasste. Einzeln Abgesagte bleiben abgesagt, solange Tag und Rhythmus gleich bleiben.
- Die Datei für workDiary passt zum Import „Projektzeiten“. Jede Zeit trägt eine feste Kennung, zweimal eingelesen entsteht nichts
  doppelt. Fehlt eine Uhrzeit, schlägt der Dienst den nächsten freien Platz ab Beginn der Servicezeit vor und trägt ihn beim
  Herunterladen ein. Als abgerechnet gelten die Zeiten erst nach „Als abgerechnet markieren“.
  Jede Zeile trägt die E-Mail-Adresse ihres Betreuers aus der Verwaltung. Wo keiner steht oder seine Adresse fehlt, gilt die Adresse dessen, der die Datei holt.
- Der Suchbegriff steht verschlüsselt in einem Cookie und nicht in der Adresse, damit er nicht im Protokoll des Webservers landet.
- Ein PC, der mit dem Code des falschen Kunden eingerichtet wurde, lässt sich in dessen Einstellungen umhängen. Er wandert mit Benutzern,
  Meldungen, deren Terminen und den noch nicht abgerechneten Zeiten; GetHelp bleibt darauf angemeldet. Abgerechnete Zeiten bleiben beim alten Kunden.
  Der Name eines PCs kommt von ihm selbst und lässt sich hier nicht ändern.
- Eine Meldung, die ein Kunde mit GetHelp geschickt hat, bleibt an ihrem Computer, denn sein Programm fragt unter dessen Schlüssel nach dem Stand.
- Den Stand der Sicherung liest der Dienst am Zeitstempel von `letzte-sicherung` neben der Datenbank ab. Das Skript
  `betrieb/sendhelp-tresor` setzt ihn nach jeder geprüften Sicherung, der Befehl `sichern` ebenso.
- „Sicherung herunterladen“ liefert die ganze Datenbank als geprüfte Kopie, unverschlüsselt und mit den Geheimnissen der Betreuer.
  Sie ersetzt die regelmäßige Sicherung nicht und setzt deren Zeitstempel nicht.
- Neue Meldungen erscheinen ohne Neuladen und mit Ton. Dafür liegt immer eine Anfrage an `/live` bis zu 25 Sekunden beim
  Dienst. Den Ton erlaubt der Browser erst nach dem ersten Klick auf der Seite.
- Bei jedem Betreuer läuft höchstens eine Uhr. „Anrufen“ und die Fernwartung in der Meldung starten sie, „Erledigt“ trägt ihre Minuten ein, auch
  vom Empfänger aus. „Nur speichern“ lässt sie weiterlaufen, außer die Minuten wurden von Hand geändert.
- Zeiten, Uhr und Verlauf gehören dem Betreuer, der angemeldet ist. Arbeiten zwei an derselben Meldung, hat jeder seine Uhr, und
  beim Erledigen bekommt jeder seine Zeit. Was an einem Empfänger geschieht, zählt für den Betreuer, dem er in der Verwaltung
  zugeordnet ist. Wer es war, steht in Verlauf und Zeitlisten nur dabei, wenn es jemand anderes war. Am Telefon bestätigt niemand.
- Ein Termin gehört dem Betreuer, der ihn anlegt. Ab zwei Betreuern lässt sich im Formular ein anderer wählen. Erinnert und vor
  Überschneidungen gewarnt wird jeder nur bei seinen eigenen und bei Terminen ohne Betreuer. Die Wochenansicht zeigt alle.
- Selbst notierte Meldungen lösen keinen Anruf aus, der Kunde sieht sie nicht, und sie zählen nicht zur Reaktionszeit.
- Unter „Einfügen“ über der Notiz stehen auch Notizen erledigter Meldungen mit ähnlichem Problem, von allen Kunden. Verglichen werden
  die Wörter des Meldungstextes. Sie verschwinden mit der jeweiligen Meldung.
- Textbausteine gehören zu keinem Kunden und bleiben, wenn einer gelöscht wird. Kundennamen und Kennwörter gehören nicht hinein.
- Der Browser führt nur Skripte von diesem Server aus, fremde sperrt die Richtlinie (CSP). Außer Live-Ansicht, Ton, Strg+K, dem
  Einfügen von Textbausteinen und den Diagrammen geht alles auch ohne Skript. Unter jedem Diagramm stehen die Zahlen als Tabelle.

## Anbindung an andere Programme

Fremde Programme wie das Plugin in [workDiary](https://github.com/Daniel-Jorg-Schuppelius/workDiary) holen selbst ab. Der Dienst baut
nie eine Verbindung nach außen auf. Jede Anbindung bekommt in der Verwaltung unter „Anbindungen“ einen eigenen Schlüssel, der sich
sperren und löschen lässt. Er gilt nur unter `/api/v1/anbindung` und kommt wie bei den anderen Zugängen als `Authorization: Bearer …`.

| Aufruf | Zweck |
|---|---|
| `GET /betreuer` | Nummer, Name und E-Mail-Adresse jedes Betreuers, zum Zuordnen der Benutzer |
| `GET /kunden` | Alle Kunden mit Stammdaten, `fremdId`, `projekt` und weiteren Ansprechpartnern (`personen`) |
| `POST /kunden` | Kunden anlegen, den es im anderen Programm schon gibt. Einen Kundencode bekommt er in der Webübersicht |
| `PUT /kunden/{id}` | Stammdaten, `fremdId` und `projekt` setzen. Was fehlt, wird geleert; nur die Notiz bleibt |
| `GET /zeiten?seit={stand}` | Alle Zeiten, die sich seit dem Stand geändert haben, höchstens 500 je Antwort |
| `POST /zeiten/uebernommen` | `{"kennungen": ["…"]}`: Diese Zeiten hat das andere Programm. In der Liste steht dann „Übernommen“ |
| `GET /meldungen?seit={stand}` | Verweise auf Meldungen: Kunde, Eingang, Dringlichkeit, Stand und Adresse in der Webübersicht |
| `GET /termine?seit={stand}` | Termine aus SendHelp, die sich seit dem Stand geändert haben, mit Kunde, Betreuer, Titel und Notiz |
| `GET /fremdtermine` | Was diese Anbindung selbst gebracht hat, zum Abgleichen |
| `PUT /fremdtermine/{kennung}` | Termin des anderen Programms anlegen oder ersetzen: `betreuerId`, `kundeId`, `beginn`, `minuten`, `titel`, `adresse` |
| `DELETE /fremdtermine/{kennung}` | Ihn wieder wegnehmen |

Antwort auf `GET /zeiten`, die zweite Zeit wurde gelöscht:

```json
{
  "stand": 3,
  "weitere": false,
  "zeiten": [
    { "kennung": "0ffe6bc4a1f143e6", "stand": 1, "geloescht": false, "kundeId": 1, "kunde": "Muster GmbH", "kundeFremdId": "wd-17",
      "projekt": "P-0042", "betreuerId": 1, "betreuer": "Daniel", "betreuerMail": "daniel@example.org", "tag": "2027-01-07",
      "beginn": "08:00", "minuten": 30, "wofuer": "Drucker", "meldungId": "4a47f401-f3ed-4c18-9ab7-7eb4823a912a",
      "abgerechnetUm": null, "uebernommenUm": null },
    { "kennung": "26d5741ac8d566c6", "stand": 3, "geloescht": true }
  ]
}
```

Bei gelöschten Einträgen stehen die übrigen Felder mit `null` da. Zeiten sind in UTC (`2027-01-11T09:00:00Z`), `tag` und `beginn`
gelten beim Betreuer. Dringlichkeit und Status stehen wie in der übrigen Schnittstelle klein geschrieben, etwa `stoert` und `angekommen`.

- **Abholen:** Der erste Abruf nennt keinen Stand und bekommt alles. Jede Antwort trägt `stand`; der nächste Abruf gibt ihn als `seit`
  zurück. Bei `"weitere": true` gleich noch einmal fragen. Zeiten und Meldungen zählen ihren Stand getrennt.
- **Zeiten:** `kennung` bleibt für immer dieselbe. Eine geänderte Zeit kommt mit neuem `stand` wieder, eine gelöschte ein Jahr lang
  mit `"geloescht": true` und sonst leer. „Übernommen“ sperrt nichts, anders als „abgerechnet“. Zeiten, die mit ihrem Kunden oder
  nach drei Jahren verschwinden, kommen nicht als gelöscht: Was abgerechnet ist, soll im anderen Programm bleiben.
- **Kunden:** Ist `fremdId` gesetzt, führt das andere Programm die Stammdaten. Die Kundenakte zeigt das an. Änderungen dort
  überschreibt der nächste Abgleich. Nennt eine Eingabe `personen`, ersetzt die Liste die weiteren Ansprechpartner; ohne sie bleiben
  sie, wie sie sind. Die Aufgabe eines Ansprechpartners pflegt man in SendHelp: Fehlt sie in der Eingabe, bleibt die bisherige
  desselben Namens.
- **Meldungen:** Text, Notiz, Diagnose, Gespräch und Bild gibt es über diese Schnittstelle nicht, denn außerhalb gelten die
  Löschfristen nicht. Gelöschte Meldungen kommen 30 Tage lang als gelöscht. In `adresse` steht die Einstellung `Adresse` davor.
- **Termine:** Jeder Termin gehört dem Programm, in dem er angelegt wurde, und lässt sich nur dort ändern. So gibt es nie zwei
  Fassungen. Termine aus SendHelp holt das andere Programm ab; jeder einer Reihe kommt einzeln. Abgesagte kommen ein Jahr lang als
  gelöscht, auch die eines gelöschten Kunden. Was nach seiner Frist verschwindet, kommt nicht als gelöscht. Seine eigenen Termine
  bringt das andere Programm selbst: Sie stehen in der Wochenansicht und im eigenen Tag, führen mit `adresse` dorthin zurück und
  warnen beim Anlegen vor Überschneidungen. Ohne `betreuerId` gelten sie für alle. Mit der Anbindung verschwinden sie.

## Einstellungen des Dienstes

Sie stehen in `src/SendHelp.Server/appsettings.json`: Adresse, Pfad der Datenbank, Grenzwerte und
Servicezeiten. Ein relativer Pfad zählt ab dem Ordner des Programms. Die Servicezeiten
von dort gelten nur, bis auf der Webseite unter Verwaltung zum ersten Mal andere gespeichert werden. Feiertage zählen erst, wenn dort ein
Bundesland gewählt ist. Örtliche, etwa das Augsburger Friedensfest, trägt man als freien Tag ein. An freien Tagen ruft Dringendes nur bei
Kunden mit „Anruf nachts“ an.

Anruf, E-Mail, Löschfristen, Grenzwerte und Adresse lassen sich auch auf der Webseite unter Verwaltung, „Einstellungen“ ändern. Was dort
einmal gespeichert ist, steht in der Datenbank, gilt sofort und geht der Datei und `einstellungen.env` vor, auch das Kennwort für SIP und
Mailserver. Ein geänderter Grenzwert gilt ab der nächsten Anfrage. Nur in der Datei stehen der Pfad der Datenbank, `Urls`, `VertrauteProxys`, die Zeitzone und das Programm für die Ansage
(`Anruf__Piper`, `Anruf__Stimme`): Sonst könnte jeder mit Zugang zur Webseite ein beliebiges Programm starten lassen. Die Seite zeigt diese Werte zum Nachlesen.
Das Sicherungsskript liest `Mail__An` weiter aus `einstellungen.env`.

## Anruf und E-Mail

Reagiert am PC niemand, ruft der Dienst bei „Ich kann nicht arbeiten“ nach 60 Sekunden an, danach noch zweimal im
Abstand von fünf Minuten, und schreibt dann eine E-Mail. Ist kein Empfänger verbunden, geht es sofort los.

| Taste | Wirkung |
|---|---|
| 1 | Gesehen |
| 2 | Rückruf in zehn Minuten |
| 3 | Ansage wiederholen |

`Anruf__Nummer` nimmt mehrere Nummern, mit Komma getrennt. Dann klingelt beim ersten Versuch die erste, beim zweiten die zweite und so
fort; der Testanruf geht an die erste. `Mail__An` nimmt ebenso mehrere Adressen. Einen Plan, wer wann Bereitschaft hat, gibt es nicht.
Für einen Mailserver mit Anmeldung gibt es `Mail__Benutzer`, `Mail__Kennwort` und `Mail__Verschluesselt=true` (STARTTLS, meist Port 587).
Mit Anmeldung verschickt der Dienst nur verschlüsselt, außer an einen Mailserver auf demselben Rechner: Sonst ginge das Kennwort lesbar
durchs Netz.

Ohne Taste gilt der Anruf als unbeantwortet, auch wenn die Mailbox abnimmt. „Stört“ ergibt nach 75 Minuten eine
E-Mail. Ohne verbundenen Empfänger schreiben „Stört“ und „Frage“ sofort. Außerhalb der Servicezeiten schreibt auch
Dringendes nur eine E-Mail, außer nach `kunde-nachts <Name> ja`.

Gebraucht werden zwei Pakete aus Debian: `baresip-core` und `libttspico-utils` (aus `non-free`). Die Werte stehen in
`einstellungen.env`. Ohne sie bleibt der Teil aus.

Natürlicher klingt die Ansage mit [Piper](https://github.com/OHF-Voice/piper1-gpl) (GPL 3), das ebenfalls nur auf dem Server läuft. `Anruf__Piper`
nennt das Programm, `Anruf__Stimme` die Stimme, etwa `de_DE-thorsten-medium.onnx` aus den
[Piper-Stimmen](https://huggingface.co/rhasspy/piper-voices). Scheitert Piper oder braucht es länger als 15 Sekunden, spricht pico2wave. SendHelp startet Piper mit
`ORT_DISABLE_TELEMETRY=1`, weil die Bibliothek onnxruntime sonst Nutzungsdaten an Microsoft meldet. Wer Piper von Hand startet, setzt das selbst.

```bash
verwalten testanruf                    # ruft sofort an und zeigt das Ergebnis
verwalten testmail
verwalten kunde-ansage "Steuerbüro X" 4711  # Nummer statt Name in Ansage und E-Mail
```

Jeden Montag um 9:30 Uhr kommt ein Testanruf. Bleibt er ohne Taste, folgt eine E-Mail. `Anruf__Testtag=` schaltet
ihn ab.

Ist die letzte Sicherung älter als 34 Stunden, schreibt der Dienst einmal am Tag eine E-Mail. Wo noch nie gesichert wurde, bleibt
sie aus; die Verwaltung zeigt den Stand.

## Unter Windows mit IIS

Der Dienst läuft auch unter Windows, mit zwei Einschränkungen: Er ruft dort nicht an, weil baresip und die Sprachausgabe Programme für
Linux sind (die E-Mail alarmiert), und der verschlüsselte Bereich samt Sicherung aus `betrieb` gibt es nur für Linux.

1. IIS mit der Funktion „Anwendungsinitialisierung“ und das ASP.NET Core Hosting Bundle für .NET 10 installieren.
2. `sendhelp-server-<Version>-win-x64.zip` aus dem [Release](https://github.com/Daniel-Jorg-Schuppelius/SendHelpWeb/releases) auspacken, etwa nach `C:\SendHelp`.
   Nicht in ein Benutzerprofil oder nach `C:\inetpub\wwwroot`.
3. Als Administrator: `C:\SendHelp\betrieb\iis-einrichten.ps1 -Programm C:\SendHelp\programm -Rechnername hilfe.example.org -Fingerabdruck <Zertifikat>`
4. Den ersten Betreuer anlegen: `C:\SendHelp\programm\sendhelp-server.exe betreuer-anlegen "Daniel"`

Das Skript legt Pool und Website an und sorgt für drei Dinge, an denen es sonst scheitert:

- **Der Pool läuft dauerhaft** (`AlwaysRunning`, kein Leerlauf-Ende, kein tägliches Recycling, Preload). Alarmierung, Löschfristen und
  Terminreihen arbeiten im Hintergrund. Ein Pool, der nach 20 Minuten ohne Besucher endet, schriebe nachts keine E-Mail.
- **Die Daten liegen außerhalb des Programms**, in `C:\ProgramData\SendHelp`, lesbar nur für den Pool und Administratoren. Den Pfad nennt
  `appsettings.Production.json` im Programmordner. Die Datei gehört nicht zum Paket und bleibt bei einem Update liegen.
- **WebDAV ist für die Website abgeschaltet** (`web.config`), weil es sonst `PUT` und `DELETE` der Anbindung abfängt.

Den Programmordner dürfen danach nur noch der Pool (lesen und ausführen), Administratoren und SYSTEM öffnen; geerbte Rechte, etwa für
„Benutzer“, entfernt das Skript. Die Verwaltungsbefehle brauchen deshalb eine Eingabeaufforderung als Administrator. Warnungen und
Fehler des Dienstes stehen in der Ereignisanzeige unter „Anwendung“, die Zugriffe in `C:\ProgramData\SendHelp\protokoll`.

Sichern als geplante Aufgabe: `sendhelp-server.exe sichern D:\Sicherung\SendHelp` schreibt eine geprüfte Kopie der Datenbank, behält die
neuesten 14 und setzt den Zeitstempel, den die Verwaltung unter „Sicherung“ zeigt. Die Kopie ist nicht verschlüsselt: Der Ordner gehört
auf ein Laufwerk mit BitLocker. Für ein Update sichern, den Pool anhalten, `programm` ersetzen und den Pool wieder starten.

Eine Sicherung zurückholen, auch die aus „Sicherung herunterladen“:

```powershell
sendhelp-server.exe wiederherstellen D:\Sicherung\SendHelp\<Datei>       # prüft nur und zeigt, was sie enthält
Stop-WebAppPool SendHelp
sendhelp-server.exe wiederherstellen D:\Sicherung\SendHelp\<Datei> ja
Start-WebAppPool SendHelp
```

Die bisherige Datenbank bleibt als `.vorher` daneben liegen. Eine Sicherung aus einer neueren Version des Dienstes nimmt der Befehl nicht an.

## Auf dem Server

Vorlagen für einen Debian-Server liegen in `betrieb`. Sie gehen von `/srv/sendhelp` und einem Benutzer `sendhelp` aus, beides ist anzupassen.
In dem Ordner liegen `programm`, `daten`, `einstellungen.env` (Vorlage: `einstellungen.env.beispiel`) und `verwalten`. .NET bringt das
Programm selbst mit; Updates von .NET kommen deshalb nur mit einem neuen Paket auf den Server.

Das Paket `sendhelp-server-<Version>-linux-x64.tar.gz` steht bei jedem [Release](https://github.com/Daniel-Jorg-Schuppelius/SendHelpWeb/releases).
Es enthält `programm` und die Vorlagen aus `betrieb`.

```bash
systemctl status sendhelp
journalctl -u sendhelp
runuser -u sendhelp -- /srv/sendhelp/verwalten betreuer-anlegen "Daniel"
```

Eine neue Version erweitert die Datenbank beim ersten Start. Ältere Programme öffnen sie danach nicht mehr, deshalb gehört vor jedes Update
eine Sicherung:

```bash
systemctl start sendhelp-sicherung
systemctl stop sendhelp
mv /srv/sendhelp/programm /srv/sendhelp/programm.alt
mkdir /tmp/sendhelp-neu
tar -xzf sendhelp-server-<Version>-linux-x64.tar.gz -C /tmp/sendhelp-neu     # enthält programm und betrieb
mv /tmp/sendhelp-neu/programm /srv/sendhelp/programm
systemctl start sendhelp
curl -s http://127.0.0.1:8095/health
```

Läuft alles, kann `programm.alt` weg.

### Verschlüsselter Bereich

`daten` und `einstellungen.env` liegen in `tresor.img`, einem mit LUKS verschlüsselten Bereich von zum Beispiel 20 GB. Die Datei
liegt dann in `daten`, dort sichert das Skript sie auch. Dienst und `verwalten` lesen `/srv/sendhelp/einstellungen.env`; das muss
ein Verweis sein, den man beim Einrichten einmal anlegt: `ln -s daten/einstellungen.env /srv/sendhelp/einstellungen.env`. Der Server
öffnet ihn beim Start selbst (`sendhelp-tresor.service`). Der Schlüssel hat zwei Hälften:
eine in `/etc/sendhelp` auf dem Server, die andere auf der Synology. Ist die Synology nicht erreichbar, wartet der
Dienst auf sie.

```bash
sendhelp-tresor auslagern nas.example.org:/volume1/sendhelp   # Hälfte auf die Synology bringen
sendhelp-tresor notschluessel                                   # Ersatz zum Ausdrucken
```

Geht eine Hälfte verloren und gibt es keinen Notschlüssel auf Papier, sind Daten **und** Sicherungen weg.

### Sicherung

Jede Nacht um 23:30 Uhr (`sendhelp-sicherung.timer`) gehen Datenbank und Einstellungen verschlüsselt auf die Synology,
in `/volume1/sendhelp/sicherung`. Jede Sicherung wird zurückgelesen und verglichen, Stände älter als 14 Tage
verschwinden danach. Scheitert eine, kommt eine E-Mail an `Mail__An`.

```bash
systemctl start sendhelp-sicherung          # jetzt sichern
sendhelp-tresor sicherungen
sendhelp-tresor wiederherstellen <Name>     # nur die Datenbank; die vorherige bleibt 14 Tage daneben liegen
```

Ist der Server verloren, reicht auf jedem Linux der Notschlüssel (gpg fragt danach, mit den Bindestrichen eingeben):

```bash
gpg -d sendhelp-<Datum>.tar.gpg | tar -x
```

### Löschfristen

| Was | Wann |
|---|---|
| Bildschirmfoto | sofort beim Erledigen, spätestens 90 Tage nach dem Eingang |
| Diagnose | 30 Tage nach „erledigt“, spätestens 90 Tage nach dem Eingang |
| Meldung mit Verlauf | 365 Tage nach dem letzten Statuswechsel, auch wenn sie noch offen ist |
| Zugriffsprotokoll mit IP-Adressen | spätestens nach 30 Tagen, nie in den Sicherungen |
| Arbeitsplatz (Rechner- und Benutzername) | 365 Tage nach der letzten Verbindung, sobald es keine Meldung mehr von ihm gibt. Ein von Hand gesperrter bleibt, damit die Sperre hält |

Der Dienst löscht stündlich und überschreibt das Gelöschte in der Datei. Die Fristen stehen unter `Loeschfristen` in
den Einstellungen und lassen sich auf der Webseite ändern. Eine kürzere Frist wirkt beim nächsten Lauf auf alles, was älter ist. Ein so gelöschter Arbeitsplatz meldet sich nicht selbst neu an: deinstallieren und mit neuem
Kundencode installieren. Kunden verschwinden nur von Hand, mit `kunde-loeschen` oder in ihren Einstellungen auf der Webseite. In den
Sicherungen bleibt Gelöschtes noch bis zu 14 Tage länger.

### Zugriffsprotokoll

Der Dienst schreibt jede Anfrage mit Zeit, IP-Adresse des Besuchers, Methode, Pfad und Ergebnis nach
`daten/protokoll/zugriff-<Tag>.log`. War ein Betreuer angemeldet, steht sein Name dahinter. Angaben nach dem Fragezeichen fehlen absichtlich. Hinter einem Proxy steht dort nur dann
die echte Adresse, wenn er in `VertrauteProxys` eingetragen ist. Die Frist steht unter `Loeschfristen:Zugriff`. Ab 100 MB am
Tag schreibt der Dienst nicht weiter und warnt im Journal. Ansehen lässt es sich auf der Webseite unter Verwaltung, „Zugriffe“.
Sie zeigt nur an und löscht nichts.

```bash
grep -h ' 203.0.113.7 ' daten/protokoll/*.log                # Was hat diese Adresse gemacht?
grep -hE ' (POST|PUT|DELETE) .* Daniel$' daten/protokoll/*.log  # Was hat dieser Betreuer geändert?
grep -hiE ' POST /anmelden (200|429)$' daten/protokoll/*.log   # Fehlgeschlagene Anmeldungen, bei Erfolg steht dort 302
```

## Vor dem Betrieb

- Davor gehört ein Reverse-Proxy mit HTTPS. Er muss `X-Forwarded-For` und `X-Forwarded-Proto` setzen und Anfragen
  bis 10 MB durchlassen. Steht er auf einem anderen Rechner, gehört seine Adresse in `VertrauteProxys`, sonst
  zählen alle Besucher als einer.

## Lizenz

[Apache 2.0](LICENSE)
