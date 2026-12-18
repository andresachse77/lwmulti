# Last War Multi: mehrere Accounts gleichzeitig unter Windows

![Last War Multi](docs/launcher.png)

Ein kleiner Launcher, der bis zu 6 Last-War-Accounts nebeneinander im normalen Windows-Client startet.

- **Account 1** ist dein normales Spiel unter deinem Windows-Konto.
- **Account 2, 3, 4 …** läuft jeweils als eigener lokaler Windows-Benutzer `LastWar2`, `LastWar3` usw.
  Jeder hat eine eigene Registry und ein eigenes `AppData`, also einen eigenen Login und Cache.
  Kein Account loggt einen anderen aus.

> Inoffizielles Hilfsprogramm, nicht mit FunFly oder den Machern von Last War verbunden.

## Installation

Voraussetzungen: Windows 10/11 und der offizielle Windows-Client von *Last War: Survival Game*, mindestens einmal normal gestartet.
Sonst wird nichts gebraucht, der C#-Compiler ist bei Windows dabei.

1. Repository herunterladen: *Code → Download ZIP* und entpacken, oder `git clone`.
   Am besten in einen festen Ordner, zum Beispiel `C:\Spiele\lwmulti`.
2. In diesem Ordner eine PowerShell öffnen und ausführen:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Build-LastWarMulti.ps1
   ```

   Das baut `LastWarMulti.exe` und legt den Startmenü-Eintrag an. Mit `-Desktop` kommt zusätzlich eine Desktop-Verknüpfung dazu.

## Starten und anheften

Im Startmenü heißt der Eintrag **Last War Multi**.
Mit Rechtsklick → *An Start anheften* oder *An Taskleiste anheften* legst du ihn ab.

## Bedienung

- **Starten** startet den jeweiligen Account. Mehrere Klicks hintereinander sind kein Problem, die Spiele starten nacheinander.
- **Alle starten** startet alle bereiten Accounts der Reihe nach.
- **– / +** stellt ein, wie viele Accounts angezeigt werden (1–6).
- **Klick auf den Namen (✎)** gibt dem Account einen Charakternamen.
  Das Spielfenster heißt dann zum Beispiel „Rex · Last War“, in der Titelleiste und in der Taskleiste.
  Der Launcher setzt den Titel bei jedem Spielstart neu, solange er offen ist (minimiert reicht).
  Damit die Namen direkt auf den Taskleisten-Schaltflächen stehen, stellst du unter *Einstellungen → Personalisierung → Taskleiste → Verhalten der Taskleiste* den Punkt *Taskleistenschaltflächen zusammenfassen* auf **Nie**.
  Sonst siehst du die Namen beim Darüberfahren mit der Maus.
- Der Punkt links zeigt den Status: grau = bereit, gelb = startet bzw. Launcher offen, grün = Spiel läuft.
- Es gibt keine Konsolenfenster mehr.

### Infobereich (Tray)

Der Launcher hat keine Schaltfläche in der Taskleiste, sondern ein Symbol im Infobereich unten rechts.

- **Schließen (X)** oder **Minimieren** versteckt das Fenster dort. Die Spiele laufen weiter, und die Fenstertitel werden weiter gesetzt.
- **Linksklick** auf das Symbol oder ein erneuter Start über das Startmenü holt das Fenster zurück.
- **Rechtsklick** öffnet das Menü mit allen Aktionen: Alle starten, einzelne Accounts starten, Fenster anordnen, zwischen normal und Event umschalten, Anordnung einstellen und **Beenden**.
- Mit `LastWarMulti.exe --tray` startet der Launcher direkt versteckt, zum Beispiel aus dem Autostart.

### Fenster anordnen

Der Bildschirm wird in Spalten aufgeteilt, und jedes Spiel bekommt seine Spalte.
Standard sind 3 Spalten: links frei für den Browser, Account 1 in der Mitte, Account 2 rechts.

- Beim Starten setzt der Launcher das Spielfenster automatisch an seinen Platz.
- **Fenster anordnen** rückt alle laufenden Spiele wieder an ihren Platz, zum Beispiel nachdem du sie verschoben hast.
- **▥ 3 Spalten / 2 Spalten** schaltet zwischen der normalen Anordnung und dem **Event-Modus** um und ordnet sofort neu an.
  Im Event-Modus (gelber Knopf) gibt es standardmäßig 2 Spalten ohne Browser-Platz: Account 1 links, Account 2 rechts, jedes Spiel wird also breiter.
  Beide Modi haben eine eigene Anordnung. *Anordnung einstellen …* ändert immer die des gerade aktiven Modus.
- **Anordnung einstellen …** legt fest, wie viele Spalten es gibt, welcher Account in welcher Spalte liegt und welcher Monitor genutzt wird.
  Liegen mehrere Accounts in derselben Spalte, werden sie übereinander gestapelt.
  Mit *nicht anordnen* bleibt ein Fenster, wo es ist.
- Angeordnete Spiele bekommen keine runden Ecken und keinen Rand und überlappen sich um 3 Pixel, damit kein Desktop durchscheint.
  Die Überlappung stellst du in `LastWarMulti.ini` mit `Overlap=` ein (0–20 Pixel).

![Anordnung](docs/anordnung.png)

### Einen neuen Account einrichten (einmalig je Account)

1. Bei *Account 3* (usw.) auf **Einrichten** klicken und die Administrator-Abfrage bestätigen.
2. Im Konsolenfenster ein Passwort für den Windows-Benutzer `LastWar3` vergeben.
3. Auf **Starten** klicken. Windows fragt beim ersten Mal noch einmal nach diesem Passwort und merkt es sich danach.
4. Im neuen Spielfenster mit dem jeweiligen Last-War-Account anmelden. Das ist nur beim ersten Mal nötig.

Optional blendest du die Zusatzbenutzer auf dem Windows-Anmeldebildschirm aus.
Dafür in einer Administrator-PowerShell im Programmordner für jeden Benutzer einmal ausführen:

```powershell
.\Setup-Account.ps1 -UserName LastWar3 -HideFromLogin
```

## Wie es funktioniert

- Last War erlaubt normalerweise nur eine Instanz, gesperrt durch das Unity-Mutex `…LastWar-exe-SingleInstanceMutex-Default`.
  Vor jedem Start schließt der Launcher nur dieses eine Handle im gerade laufenden Spiel.
  Bei Spielen anderer Accounts tut er das über deren Windows-Benutzer.
  Spieldateien werden nicht verändert.
- Für Account 2+ kopiert der Launcher zuerst die Spielinhalte (Tabellen, Skripte, Bilder) in das eigene Profil des Benutzers.
  Login- und Gerätedaten wie `config.db` oder `SystemUUID.enc` werden nicht kopiert.
  Danach startet der offizielle Last-War-Launcher als dieser Benutzer.
  Protokolle liegen in `logs\LastWarN-start.log`.

## Probleme

| Symptom | Lösung |
|---|---|
| Meldung „keinen Zugriff mehr auf den Spielordner“ (z. B. nach einem Update) | Mit *Ja* bestätigen. Das Setup läuft erneut, Benutzer und Login bleiben erhalten. |
| „Windows konnte nicht als LastWarN starten“ | Passwort falsch oder geändert. Noch einmal auf Starten klicken und das Passwort neu eingeben. |
| Ein Spiel startet nicht | Kurz warten, beim ersten Start eines Accounts dauert der Datenabgleich etwas. Sonst `logs\` ansehen. |

## Dateien

| Datei | Zweck |
|---|---|
| `LastWarMulti.exe` | Der Launcher |
| `LastWarMulti.ini` | Einstellungen (Anzahl, Namen, Spalten und Plätze für normal und Event) |
| `Setup-Account.ps1` | Legt einen Account-Benutzer an und setzt die Ordnerrechte (wird vom Launcher aufgerufen) |
| `Build-LastWarMulti.ps1` | Baut die `.exe` aus `src\LastWarMulti.cs` neu und legt den Startmenü-Eintrag an (`-Desktop` legt zusätzlich eine Desktop-Verknüpfung an) |

## Entfernen

In einer Administrator-PowerShell, für jeden Zusatz-Account (hier `LastWar2`):

```powershell
Remove-LocalUser LastWar2
```

```powershell
icacls "$env:LOCALAPPDATA\FunFly\Last War-Survival Game" /remove "$env:COMPUTERNAME\LastWar2"
```

```powershell
icacls "$env:USERPROFILE\AppData\LocalLow\FunFly\Last War-Survival Game" /remove "$env:COMPUTERNAME\LastWar2"
```

Den Profilordner `C:\Users\LastWar2` löschst du über *Systemeigenschaften → Benutzerprofile*.
Den gespeicherten Login entfernst du in der *Anmeldeinformationsverwaltung*.

## Hinweise

- **Nutzungsbedingungen:** Mehrere Accounts oder Clients gleichzeitig können je nach Nutzungsbedingungen des Spiels verboten sein und im schlimmsten Fall zu einer Sperre führen. Die Nutzung erfolgt auf eigenes Risiko.
- Es wird keine Anti-Cheat-Software umgangen, nichts an den Spieldateien gepatcht und kein Gameplay automatisiert.
- Alle Accounts teilen sich Grafikkarte und Arbeitsspeicher. Eine Instanz braucht etwa 2 GB RAM.
