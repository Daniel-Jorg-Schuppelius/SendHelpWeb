# SendHelp: Konzept

Stand: 29.12.2026. Die Programme heißen GetHelp (Kunde), SendHelp (Betreuer) und SendHelpWeb (Dienst mit Webübersicht).

Ein Kunde meldet ein Problem mit wenigen Klicks vom PC aus. Die Meldung erscheint samt Diagnose sofort
am PC des Betreuers. Bei dringenden Fällen klingelt zusätzlich sein Telefon, wenn er am PC nicht
reagiert. Der Kunde sieht, wann die Meldung gelesen wurde und wann der Rückruf kommt.

## 1. Umfang

**Version 1**

- Meldung mit Text, Dringlichkeit, Diagnose und auf Wunsch Screenshot
- Empfänger-Programm für den PC des Betreuers, dazu eine Webübersicht
- SIP-Anruf bei „Ich kann nicht arbeiten“
- Rückmeldung an den Kunden: gesehen, Rückruf, erledigt
- Verhalten ohne Internet

**Nicht in Version 1**

- Automatische Meldungen (auffällige Festplatte, wenig Speicher): Version 2
- Handy-App und Push-Dienste: bewusst nicht vorgesehen
- Ticketsystem, Fernwartung, mehrere Betreuer
- Freier Chat ohne Meldung und Dateianhänge außer dem Screenshot

## 2. Ablauf

### Meldung senden

1. Der Kunde klickt auf das Symbol im Infobereich oder drückt eine Tastenkombination.
2. Er schreibt einen Satz und wählt die Dringlichkeit: **Ich kann nicht arbeiten**, **Stört** oder **Frage**.
   Seine Rückrufnummer und die E-Mail-Adresse für eine Antwort sind vom letzten Mal vorausgefüllt.
3. Unter „Was wird gesendet?“ sieht er alle Diagnosedaten und kann sie einzeln abwählen.
4. Ein Screenshot ist aus, bis er ihn einschaltet. Er sieht das Bild vor dem Senden und kann Stellen
   schwärzen. Die Schwärzung wird vor dem Senden fest ins Bild gerechnet.
5. Nach dem Senden erscheint eine vierstellige **Abgleichnummer**. Der Betreuer nennt sie
   am Telefon. So erkennt der Kunde falsche Support-Anrufe.

### Status

| Status | Auslöser | Text beim Kunden |
|---|---|---|
| wartet | Keine Verbindung zum Server | „Noch nicht gesendet. Bitte anrufen: …“ |
| angekommen | Server hat gespeichert | „Angekommen, noch nicht gelesen.“ |
| gesehen | Betreuer wählt „Gesehen“ am PC oder drückt die 1 am Telefon | Am PC: „Gelesen um 10:42 Uhr.“ Am Telefon: „Telefonisch informiert um 10:42 Uhr.“ |
| Rückruf | Betreuer wählt eine Zeit | „Rückruf gegen 10:55 Uhr.“ |
| erledigt | Betreuer schließt ab | „Erledigt.“ mit dem Knopf „Problem besteht noch“ |

„Angekommen“ heißt nie „gelesen“. Der Kunde muss sehen, ob ein Mensch die Meldung kennt.
„Problem besteht noch“ öffnet dieselbe Meldung wieder und alarmiert den Betreuer erneut.

### Rückfragen

1. Der Betreuer fragt in der Webübersicht oder im Chat von SendHelp nach. Eine neue Meldung gilt damit als gesehen, ein zugesagter Rückruf bleibt.
2. Der Client holt die Frage beim nächsten Abruf (alle zehn Sekunden), öffnet ein kleines Fenster mit der Frage und meldet, dass er
   sie gespeichert hat. Das Fenster übernimmt die Tastatur nicht und erscheint nach einem Neustart erneut, solange die Antwort fehlt.
3. Der Kunde antwortet dort oder auf der Seite „Meine Meldung“. Von sich aus schreiben kann er dort nicht, dafür gibt es neue Meldungen.
4. Die Antwort steht im Leitstand oben und löst dort und beim Empfänger einen kurzen Ton aus, aber keinen Anruf und keine E-Mail.

Nachrichten sind reiner Text mit höchstens 1000 Zeichen, höchstens 100 je Meldung und 40 Antworten je Arbeitsplatz in zehn Minuten. Nach „Erledigt“ geht es nur mit
„Problem besteht noch“ weiter.

### Beim Betreuer

| Dringlichkeit | Am PC | Ohne Reaktion |
|---|---|---|
| Ich kann nicht arbeiten | Fenster im Vordergrund, Ton bis zur Reaktion | Anruf nach 60 Sekunden, erneut nach 5 und 10 Minuten, danach E-Mail |
| Stört | Hinweis mit kurzem Ton | Erinnerung nach 60 Minuten, danach E-Mail |
| Frage | Eintrag in der Liste, Zahl am Symbol | keine |

Ist der Empfänger nicht verbunden, etwa weil der PC aus ist, geht es ohne Wartezeit weiter: Dringende
Meldungen lösen sofort den Anruf aus, alle anderen eine E-Mail.

Außerhalb der Servicezeiten steht schon im Meldefenster, wann wieder jemand liest. Ob dringende
Meldungen dann trotzdem einen Anruf auslösen, wird je Kunde eingestellt. Feiertage und Urlaub zählen als außerhalb.

### Der Anruf

1. Der Server ruft die hinterlegte Nummer des Betreuers an, Handy oder Festnetz.
2. Eine Ansage nennt nur Kunde und Dringlichkeit: „Dringende Meldung von Kunde Muster.“
3. **1** setzt „Gesehen“, **2** setzt „Rückruf in 10 Minuten“, **3** wiederholt die Ansage.
4. **Nur ein Tastendruck zählt als Reaktion.** Geht die Mailbox ran, gilt der Anruf als unbeantwortet
   und wird wiederholt.
5. Mehrere dringende Meldungen werden in einem Anruf zusammengefasst. Die 1 gilt dann für alle
   angesagten Meldungen.

Unterwegs lassen sich die Details im Browser des Handys über die Webübersicht lesen, ohne App.

### Ohne Internet

- Das Programm zeigt sofort Telefonnummer, Rechnername und eine Kurzdiagnose zum Vorlesen:
  Netzwerkkabel oder WLAN, IP-Adresse, Gateway erreichbar, Namensauflösung, Server erreichbar.
- Die Meldung bleibt verschlüsselt auf dem PC und wird bis zu 24 Stunden lang nachgesendet. Sie trägt
  dann den Hinweis „verspätet, geschrieben um …“. Der Kunde kann sie vorher löschen.

## 3. Diagnosedaten

| Wird gesendet | Wird nicht gesendet |
|---|---|
| AnyDesk-ID und Alias aller Clients auf dem PC, TeamViewer-ID | Kennwörter beider Programme und deren Hashwerte |
| Rechnername, Windows-Benutzername, Domäne | Passwörter, Zwischenablage |
| Hersteller, Modell, Seriennummer, BIOS, Prozessor, Grafik | |
| Windows-Version, letzter und ausstehender Neustart, Virenschutz | Dateinamen, Dokumente |
| Freier Speicher je Laufwerk, RAM, Prozessorlast, Datenträger | Fenstertitel, Browserverlauf |
| Netzwerk: Adapter, IP, Gateway, DNS, VPN ja/nein | Name des WLANs |
| Fehler der letzten 24 Stunden: Quelle, Nummer, Zeit, Anzahl | Text der Ereignisse, weil er Pfade und Namen enthalten kann |
| Drucker: Name und Status | Namen von Druckaufträgen |

**Fernwartung:** Auf einem PC können ein normaler und ein angepasster Client mit verschiedenen IDs laufen.
Alle werden genannt. Die ID allein erlaubt keinen Zugriff, die Verbindung muss wie bisher bestätigt
werden oder ein Kennwort haben.

**Dieser Computer:** Dieselben Daten zeigt der Client auch ohne Meldung auf einer eigenen Seite, zum
Vorlesen, Kopieren oder Speichern. Dabei wird nichts gesendet.

Alles muss ohne Administratorrechte lesbar sein. Was sich nicht lesen lässt, wird als „nicht
ermittelt“ gemeldet und nie als „in Ordnung“. Die Sammlung hat 5 Sekunden Zeit, die Meldung wartet
nicht länger darauf.

## 4. Aufbau

```
Kunden-PC                       Eigener Server                          Betreuer
GetHelp   --HTTPS-->  Dienst + Datenbank  <----HTTPS-----------  Empfänger am PC
             <--Status--        |
                                +-- Webübersicht  <---------------  Browser
                                +-- baresip ---> SIP-Anbieter --->  Telefon
```

| Teil | Entscheidung | Grund |
|---|---|---|
| Client | .NET 10, WinForms, eine Exe plus Installer | Wie DataSend, die Oberfläche lässt sich übernehmen |
| Dienst | ASP.NET Core auf Linux mit systemd | Gleiche Sprache wie der Client. Die Datenklassen führt jede Seite selbst, die Tests der Programme laufen gegen den echten Dienst |
| Datenbank | SQLite | Reicht für diese Menge, die Sicherung ist eine Datei |
| Empfänger | Eigenes kleines Windows-Programm, gemeinsame Oberfläche mit dem Client | Kunden erhalten keine Betreuer-Funktionen |
| Anruf | baresip auf dem Server, läuft nur während eines Anrufs | Paket aus Debian 13, das Asterisk nicht mehr enthält; kein Steueranschluss, den andere Webs auf dem Server erreichen |
| Ansage | Vor jedem Anruf auf dem Server gesprochen (Piper, ersatzweise pico2wave) | Kein Sprachdienst im Internet, kein Warten beim Anruf |
| Abfrage durch den Client | alle 10 Sekunden, nur solange eine Meldung offen ist | Geht durch jede Firewall, keine Dauerverbindung |
| Abfrage durch den Empfänger | alle 5 Sekunden, gilt nach 30 Sekunden Stille als getrennt | Der Server weiß, ob er sofort anrufen muss |

Der Empfänger zeigt seinen Verbindungszustand dauerhaft an und warnt mit Ton, wenn der Server länger
als eine Minute nicht erreichbar ist.

**SIP-Konto:** Es kann ein eigenes Konto beim Telefonanbieter sein oder eine Nebenstelle der
vorhandenen Anlage, sofern der Server sie erreicht, etwa per VPN. Fällt bei der zweiten Lösung der
Anschluss im Büro aus, fällt auch der Anruf aus. Deshalb ist das eigene Konto der Vorschlag. Je nach
Tarif kosten Anrufe aufs Handy Gebühren.

**Standort:** Der Dienst läuft auf dem vorhandenen Linux-Server beim Betreuer. Er muss dafür von außen
per HTTPS erreichbar sein, mit eigener Domain und Zertifikat. Fällt dort Strom oder Internet aus,
kommen weder Meldungen an noch gehen Anrufe hinaus. Die Kunden sehen dann die Telefonnummer, der
Betreuer erfährt es unterwegs nur durch eine Überwachung von außen.

### Übernahme aus vorhandenen Projekten

| Baustein | Quelle | Anpassung |
|---|---|---|
| Verschlüsselte Ablage (`SecureSettings`) | DataSend | keine, bindet schon an den Windows-Benutzer |
| Update mit Prüfung der Signatur (`UpdateInstaller`) | DataSend | bei GetHelp still als SYSTEM, ohne Signatur gar keins |
| Autostart ohne Administratorrechte (`AgentService`) | DataSend | nur der Autostart-Teil |
| Deutsch und Englisch (`Localization`) | DataSend | neue Texte |
| Festplatte, Speicher, Hardwarefehler (`HealthCheck`) | DataClean | Umzug von .NET Framework 4.8, erst Version 2; ein Teil braucht Administratorrechte |

## 5. Schnittstelle

Alles über HTTPS mit JSON, Zeiten in UTC. Der Pfad enthält die Version (`/api/v1`).

### Client

| Aufruf | Zweck |
|---|---|
| `POST /geraete` | Beim Installieren: Kundencode einreichen, dauerhaften Zugang für diesen PC erhalten |
| `GET /geraet` | Lebenszeichen eines PCs ohne angemeldeten Benutzer |
| `POST /registrierung` | Zugang des PCs oder Kundencode einreichen, Schlüssel für diesen Arbeitsplatz erhalten |
| `GET /info` | Servicezeiten, Hinweis des Betreuers |
| `POST /meldungen` | Meldung senden |
| `PUT /meldungen/{id}/screenshot` | Bild nachreichen, PNG oder JPEG, höchstens 10 MB, je Arbeitsplatz 20 in zehn Minuten und drei zugleich im ganzen Dienst, sonst `429` |
| `GET /meldungen/{id}?bekannt={nr}` | Status und Rückfragen abfragen, dabei die letzte schon gespeicherte Nachricht bestätigen |
| `POST /meldungen/{id}/nachrichten` | Auf eine Rückfrage antworten: `id` und `text` |
| `POST /meldungen/{id}/wieder-oeffnen` | „Problem besteht noch“ |

Beispiel für eine Meldung:

```json
{
  "id": "vom Client erzeugte UUID",
  "geschriebenUm": "2027-01-11T09:41:00Z",
  "dringlichkeit": "arbeitsunfaehig",
  "text": "Outlook öffnet sich nicht mehr.",
  "rueckruf": "+49 331 0000000",
  "mail": "anna@example.org",
  "diagnose": {
    "gruppen": [
      { "schluessel": "fernwartung", "titel": "Fernwartung",
        "werte": [ { "name": "AnyDesk", "wert": "123 456 789" } ] }
    ]
  }
}
```

Antwort auf Meldung und Statusabfrage:

```json
{
  "status": "rueckruf",
  "abgleichnummer": "4821",
  "rueckrufUm": "2027-01-11T09:55:00Z",
  "hinweis": "Bitte den PC eingeschaltet lassen.",
  "nachrichten": [ { "nr": 1, "um": "2027-01-11T09:43:00Z", "vomKunden": false, "text": "Welcher Drucker?" } ]
}
```

- **Doppelt gesendet:** Dieselbe `id` legt keine zweite Meldung und keine zweite Nachricht an. Der Client darf also gefahrlos wiederholen.
- **Reihenfolge:** Erst die Meldung, dann das Bild. Ein abgebrochener Upload verzögert den Alarm nicht.
- **Fehler:** `400` Eingabe ungültig, `401` Schlüssel ungültig oder gesperrt, `404` unbekannt oder fremd,
  `409` passt nicht zum Stand der Meldung oder Id vergeben,
  `413` zu groß, `429` zu viele Anfragen. Bei `401` und bei Serverfehlern zeigt der Client die Telefonnummer.

### Betreuer

| Aufruf | Zweck |
|---|---|
| `GET /betreuer/meldungen?seit=…` | Neue und geänderte Meldungen, zugleich Lebenszeichen des Empfängers |
| `POST /betreuer/meldungen/{id}/status` | Gesehen, Rückruf mit Uhrzeit oder erledigt setzen |
| `POST /betreuer/meldungen/{id}/nachrichten` | Dem Kunden schreiben: `id` und `text` |
| `GET /betreuer/meldungen/{id}/computer` | Computer, Benutzer und technische Angaben, notfalls aus der letzten früheren Meldung |
| `GET /betreuer/meldungen/{id}/bild` | Bildschirmfoto |

Der Empfänger hat einen eigenen, sperrbaren Schlüssel. Er erhält nur, was für den
Rückruf nötig ist: Kunde, Dringlichkeit, Zeiten, Meldungstext, Telefonnummer, E-Mail-Adresse, Abgleichnummer, Status und die IDs von AnyDesk und TeamViewer. Die übrige Diagnose und der Screenshot öffnen sich in der Webübersicht nach Anmeldung. Dort stehen
auch der Verlauf je Kunde, die Kundenakte mit Anschrift, Ansprechpartnern, Notizen und Computern, die erfassten Zeiten und die Verwaltung.
In die Verwaltung kommen nur Verwalter, und nur sie löschen Kunden. Der Empfänger nennt seine Version im Kopf `User-Agent` als `SendHelp/x.y.z`, ein angebundenes Programm seinen Namen.

Der Dienst startet für jeden Anruf baresip und steuert es über dessen Standardeingabe. Der Tastendruck
kommt über die Ausgabe zurück. Wird eine Meldung am PC gelesen,
während das Telefon klingelt, bricht der Dienst den Anruf ab.

## 6. Sicherheit

**Grundsatz:** Der Client nimmt vom Server nur Status, Zeiten und kurzen Text an, nie Befehle,
Dateien oder Links. Hinweise erscheinen als reiner Text mit höchstens 300 Zeichen. Die Telefonnummer
wird bei der Installation hinterlegt und kommt nie vom Server, damit niemand sie austauschen kann.

### Anmeldung der Arbeitsplätze

1. Der Betreuer erzeugt für den Kunden einen Kundencode, der eine Stunde, einen Tag, eine Woche oder vier Wochen gilt. Je Kunde können
   mehrere nebeneinander gelten. Der Installer tauscht ihn gegen einen dauerhaften Zugang für diesen PC.
2. Der Zugang des PCs kann nur Benutzer anmelden, auch lange nach Ablauf des Codes. Beim ersten Start erhält jeder Windows-Benutzer je Gerät einen eigenen Zufallsschlüssel (256 Bit).
   Das funktioniert auch auf Terminalservern.
3. Der Client legt ihn über DPAPI verschlüsselt ab, der Server speichert nur den Hashwert.
4. Der Kundencode kann nur PCs und Arbeitsplätze anmelden, sonst nichts. Er läuft ab und lässt sich vorher beenden.
   Eingerichtete PCs stehen beim Kunden und lassen sich mit allen Benutzern sperren, stilllegen oder löschen.
   Ein stillgelegter Kunde oder PC verhält sich gegenüber GetHelp wie ein gesperrter, bleibt aber mit seiner Geschichte erhalten.

### Risiken

| Risiko | Maßnahme | Was bleibt |
|---|---|---|
| Server wird übernommen | Keine Befehle an Clients, Updates kommen nicht vom Server | Meldungen und Bilder innerhalb der Löschfrist lesbar, falsche Hinweistexte möglich |
| Gefälschtes Update | Gleiche Signatur wie das laufende Programm, passender Programmname und genau die angekündigte Version. Der Schlüssel liegt nur auf dem PC des Betreuers | Der Signaturschlüssel muss gut geschützt sein |
| Schlüssel oder PC gestohlen | Benutzer und PC einzeln sperrbar, sieht nur eigene Meldungen | Falsche Meldungen bis zur Sperre |
| Kundencode bekannt | Ablauf nach höchstens einer Woche, Begrenzung, Anzeige neuer Arbeitsplätze | Störmeldungen im Namen dieses Kunden |
| Flut von Meldungen | Grenzen je Arbeitsplatz und Kunde, Anrufe werden zusammengefasst | Dringende Meldungen könnten untergehen, daher ist die Telefonnummer immer sichtbar |
| Schadcode im Meldungstext | Ausgabe immer als Text, Bilder werden neu kodiert | gering |
| Zugang des Betreuers | Zufälliges Kennwort und Einmalcode aus einer Authenticator-App, Sperre nach Fehlversuchen | Verlorenes Gerät: Sitzungen beenden, Schlüssel sperren |
| Missbrauch des SIP-Kontos | Zielnummer nur in der Serverkonfiguration, keine eingehenden Anrufe, SIP nur zum Anbieter offen, Ausland und Sondernummern beim Anbieter gesperrt, Kostenlimit | Kosten bis zum Limit |
| Jemand anderes nimmt ab | Ansage ohne Einzelheiten, Tasten setzen nur den Status | Meldung gilt fälschlich als gesehen; der Empfänger zeigt „per Telefon bestätigt“ |
| Anruf kommt nicht durch | Wiederholung, danach E-Mail, wöchentlicher Testanruf, Warnung bei verlorener SIP-Anmeldung | Kein Netz am Handy: nur die E-Mail bleibt |
| Ganzer Server fällt aus | Empfänger warnt am PC, Client zeigt die Telefonnummer | Unterwegs hilft nur eine Überwachung von außen |

### Datenschutz

Technische Vorgaben:

- Löschung: Screenshots sofort beim Erledigen, Diagnose 30 Tage danach, Meldung ohne Diagnose nach 12 Monaten.
  Spätestens 90 Tage nach dem Eingang werden Screenshot und Diagnose gelöscht, auch bei offenen Meldungen. Eine
  offene Meldung verschwindet 12 Monate nach dem letzten Statuswechsel.
- Ein Arbeitsplatz wird 12 Monate nach der letzten Verbindung gelöscht, wenn es keine Meldung mehr von ihm gibt.
  Für einen PC gilt dieselbe Frist, sobald kein Arbeitsplatz mehr daran hängt.
  Kunden, PCs und einzelne Arbeitsplätze lassen sich jederzeit mit allen Meldungen löschen.
- Anschrift, Ansprechpartner und Notizen je Kunde bleiben, bis der Betreuer sie oder den Kunden löscht. Notizen zu einer Meldung
  verschwinden mit ihr. Erfasste Zeiten bleiben drei Jahre und enthalten nie von selbst den Meldungstext.
  Rückfragen und Antworten verschwinden mit ihrer Meldung.
  Termine bleiben ein Jahr ab ihrem Beginn oder bis zum Löschen des Kunden.
- Die Deinstallation entfernt die Daten des Clients bei allen Benutzern des PCs.
- Sicherungen werden nach 14 Tagen gelöscht; so lange bleibt Gelöschtes dort noch erhalten. Der Datenbereich auf dem
  Server und die Sicherungen sind verschlüsselt.
- Der Dienst protokolliert je Anfrage Zeit, IP-Adresse, Methode, Pfad und Ergebnis, um Angriffe auch nachträglich zu
  erkennen. Das Protokoll wird spätestens nach 30 Tagen gelöscht und liegt nicht in den Sicherungen.
- Was Betreuer in der Verwaltung ändern, sperren, umhängen oder löschen, steht mit Betreuer, Zeit und Namen des Betroffenen im
  Änderungsprotokoll. Es wird nach einem Jahr gelöscht und nennt auch Gelöschtes weiter beim Namen, etwa einen Kunden.
- Standort, Seriennummer, Garantie und Notiz zu einem PC trägt der Betreuer ein; sie verschwinden mit dem PC.
- Meldungstext und Diagnose stehen nie in Protokollen, Ansagen oder E-Mails.
- Der Telefonanbieter überträgt bei einem Anruf den Namen des Kunden in der Ansage. Auf Wunsch wird
  stattdessen eine Kundennummer angesagt, bei Steuerbüros und Pflegediensten ist das die Vorgabe.
- Es werden nur Daten gesammelt, wenn jemand meldet. Eine laufende Überwachung gibt es in Version 1 nicht.
  Ein eingerichteter Client verbindet sich nur einmal am Tag, ohne Diagnosedaten, damit er nicht als aufgegeben gilt.

Vor dem ersten Kunden rechtlich klären: Auftragsverarbeitungsvertrag, Datenschutzhinweis und bei
Steuerbüros und Pflegediensten die Verschwiegenheit nach § 203 StGB. Das Konzept ersetzt keine Rechtsberatung.

## 7. Wann Version 1 fertig ist

- Zwischen „Senden“ und Alarm am PC des Betreuers liegen bei normaler Verbindung höchstens 10 Sekunden.
- Reagiert am PC niemand, startet der Anruf bei dringenden Meldungen nach 60 Sekunden. Ist der
  Empfänger getrennt, startet er binnen 10 Sekunden.
- Nimmt die Mailbox ab, gilt die Meldung nicht als gesehen, und der Anruf wird wiederholt.
- Der Kunde sieht „Gesehen“ spätestens 15 Sekunden nach Klick oder Tastendruck.
- Mit gezogenem Netzwerkkabel erscheint die Telefonnummer sofort. Nach dem Einstecken kommt genau eine Meldung an.
- Ein gesperrter Arbeitsplatz kann nichts mehr senden, ein fremder Schlüssel liest keine fremde Meldung.
- Die Installation läuft ohne Rückfragen und auch auf einem Terminalserver mit mehreren Benutzern.
- Abgewählte Diagnosedaten verlassen den PC nachweislich nicht.

## 8. Reihenfolge

1. Dienst mit Schnittstelle, Datenbank und Tests (fertig)
2. Client mit Meldung, Diagnosevorschau und Status (fertig, bisher nur Deutsch)
3. Empfänger und Webübersicht (fertig, Sperren von Arbeitsplätzen schon enthalten)
4. SIP-Anruf mit Ansage, Tasten und Wiederholung (fertig, auf dem Server eingerichtet und per Testanruf geprüft)
5. Offline-Fall, Löschfristen, verschlüsselter Datenbereich und Sicherung (fertig)
6. Installer, Signatur, Test auf eigenen PCs (fertig; signiert mit dem eigenen Zertifikat, Windows warnt noch)
7. Probebetrieb bei einem vertrauten Kunden

Nach Schritt 3 ist das Programm am Schreibtisch schon nutzbar.
