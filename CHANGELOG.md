# Änderungsverlauf

Das Format folgt lose [Keep a Changelog](https://keepachangelog.com/de/1.1.0/),
die Versionsnummern [SemVer](https://semver.org/lang/de/).

## [2.4.0] – 2026-12-24

### Neu

* **Spracherkennung auf diesem Rechner** (`endpoint_type: "local"`). Ist kein Whisper-Dienst
  erreichbar – etwa unterwegs mit dem Laptop –, erkennt das Programm selbst, ohne Netz.
  `whisper.cpp` läuft dabei im eigenen Prozess (Whisper.net). Die Korrektur durch das
  Sprachmodell entfällt dort: unterwegs kommt der Rohtext, korrigiert wird wieder zu Hause.
  Besser roh als gar nichts.
* **Umschalten geschieht von selbst** (`local_fallback`). Findet die Dienstsuche aus 2.3
  nichts mehr, prüft das Programm die Erkennung hier mit einer Sekunde Stille und schaltet
  erst danach um – sonst fände man beim nächsten Diktat heraus, dass die Bibliothek gar
  nicht zum Rechner passt. Antwortet der Dienst wieder, geht es zurück ins Netz und das
  Modell wird aus dem Speicher geworfen. Die Konfiguration behält dabei den Heimweg:
  umgeschaltet wird nur zur Laufzeit.
* **Grafikkarte oder Prozessor, automatisch** (`local_backend`). Voreingestellt ist `auto`:
  erst Vulkan, dann der Prozessor. Vulkan bedient AMD, Intel und NVIDIA gleichermaßen –
  welche Karte verbaut ist, muss niemand wissen. CUDA ist bewusst nicht dabei: es kann nur
  NVIDIA und wöge ein Vielfaches. `vulkan` oder `cpu` erzwingen den Weg; eine Änderung
  wirkt erst nach einem Neustart, weil die Bibliothek je Lauf nur einmal gewählt wird.
* **Modelle holt das Tray-Menü** unter *Erkennung hier*. Sie liegen in
  `%LOCALAPPDATA%\VoicePTT\models` und überleben damit jede Aktualisierung. Zur Wahl stehen
  das große `large-v3-turbo-q5_0` (548 MB), das kleine `small-q5_1` (181 MB) und
  `base-q5_1` (56 MB). Ein abgebrochener Download hinterlässt keine unbrauchbare Datei.

### Gemessen

An 32 Sekunden deutscher Sprache, auf einer Radeon RX 9070 XT und einem Ryzen 7 9800X3D:

| Weg | Zeit | Wortfehler |
|---|---|---|
| Heimserver, `large-v3-turbo` voll (1549 MB) | – | 14,1 % |
| hier, `large-v3-turbo-q5_0` über Vulkan | **0,99 s** | **14,1 %** |
| hier, `large-v3-turbo-q5_0` auf dem Prozessor | 24,3 s | 14,1 % |
| hier, `small-q5_1` über Vulkan | 3,0 s | 15,5 % |
| hier, `small-q5_1` auf dem Prozessor | 5,1 s | 15,5 % |

Das quantisierte Modell macht Wort für Wort dieselben Fehler wie das volle auf dem
Heimserver – unterwegs also dieselbe Erkennung. Ohne Grafikkarte ist das große Modell
allerdings kaum schneller als das Sprechen selbst; dafür gibt es das kleine.

### Geändert

* Der Installer wächst von 48,6 MB auf **50,4 MB** – die Vulkan-Bibliothek ist roh
  38,7 MB groß, besteht aber fast nur aus Shader-Code und lässt sich entsprechend
  packen. Die Sprachmodelle sind nicht enthalten.
* Beim Veröffentlichen werden fremde Architekturen ausgesondert. Die Whisper-Pakete
  legen ihre Dateien an der Architekturauswahl vorbei ab: trotz `-r win-x64` landeten
  Linux-, ARM- und x86-Bibliotheken im Build und blähten ihn um über 120 MB auf.
* Die Whisper-Adresse darf bei `local` leer bleiben. Steht eine da, bleibt sie stehen –
  sie ist der Weg zurück.
* Im Diktat wird das Sprachmodell übersprungen, wenn es bei der letzten Prüfung nicht
  erreichbar war und gerade hier erkannt wird. Sonst würde vor jedem eingefügten Satz
  ein Zeitablauf abgewartet.

## [2.3.0] – 2026-12-23

### Neu

* **Direktbetrieb ohne Gateway** (`endpoint_type: "whispercpp"`). Das Programm spricht
  `whisper.cpp` unmittelbar über `POST /inference` an. Damit entfällt der Dienst dazwischen,
  der bisher gepflegt werden musste. Die bisherigen Betriebsarten `gateway` und `openai`
  bleiben unverändert erhalten – eine bestehende Installation ändert ihr Verhalten nicht.
* **Zeilenumbrüche werden zusammengezogen.** `whisper.cpp` trennt seine Abschnitte durch
  Umbrüche; unverändert eingefügt würde ein Diktat in einer Eingabemaske vorzeitig
  abgeschickt. Außerhalb des Gateways wird der Text deshalb einzeilig geliefert.
* **Dienstsuche** (`service_hosts`, `scan_from`, `scan_to`, `auto_discover`). Antwortet eine
  eingetragene Adresse nicht mehr – etwa weil nach einem Modellwechsel der Port gewandert ist –,
  sucht das Programm die Dienste selbst: erst ein Verbindungsversuch je Port, dann der
  Fingerabdruck. 202 Adressen dauern rund fünf Sekunden. Nur Rechnernamen werden eingetragen,
  keine Ports; gesucht wird im Hintergrund und nie vor einer Aufnahme.
* **Eindeutigkeit vor Eigenmächtigkeit.** Was läuft, bleibt unangetastet. Eingetragen wird nur,
  wenn genau ein Dienst gefunden wurde; bei mehreren entscheidet der Mensch über
  *Gefundene Dienste* im Tray-Menü.
* **Sprachausgabe wird nicht mehr für ein Sprachmodell gehalten.** Eine Modellliste allein
  beweist nichts – der Dienst führt seine Stimmen genauso auf. Gezählt wird nur, wer eine
  Anfrage über ein Token auch beantwortet.
* **Whisper-Modell wechseln** (`whisper_models`, `whisper_model`). Über das Tray-Menü wird per
  `POST /load` ein anderes Modell geladen, danach prüft eine Sekunde Stille, ob der Dienst noch
  antwortet. Tut er es nicht, wird das vorherige Modell zurückgeholt. Welches Modell läuft,
  schreibt das Programm selbst mit – `whisper.cpp` gibt darüber keine Auskunft.

### Behoben

* **Ein geleerter Modellname schaltete die Korrektur ab.** Seit 2.2.0 wird der Name nicht mehr
  mitgeschickt, trotzdem galt das LLM ohne ihn als nicht eingerichtet – der Rohtext wurde
  stillschweigend unkorrigiert eingefügt. Jetzt genügt die Adresse.

### Geändert

* Im Tray-Menü und im Einstellungsdialog heißt die Zeile je nach Betriebsart *Whisper* statt
  *Gateway*. Die Erreichbarkeitsprüfung nennt nicht mehr nur den HTTP-Code, sondern den Dienst
  samt Modell – ein Dienst am falschen Port fällt damit sofort auf.
* Steht das Programm ohne Gateway und ohne LLM da, nennt das Protokoll beim Start die Profile,
  deren Text dadurch roh bleibt.

## [2.2.0] – 2026-12-23

### Neu

* **Aktualisierung per Knopfdruck.** Das Programm sucht beim Start und danach alle sechs Stunden
  nach einer neueren Fassung, lädt sie im Hintergrund und prüft die SHA-256-Prüfsumme. Erst auf
  Klick im Tray-Menü wird installiert; das Setup startet das Programm danach selbst wieder. Je
  Fassung erscheint genau eine Sprechblase, nicht bei jedem Suchlauf. Über *Überspringen* bleibt
  eine Fassung dauerhaft unerwähnt.
* **Mehrere Quellen möglich** (`update_urls`). Die Liste wird der Reihe nach gefragt; voreingestellt
  ist das Release bei GitHub. Ein eigener Spiegel im Heimnetz lässt sich davorhängen, ohne dass am
  Programm etwas geändert werden muss. Leere Liste oder `update_check: "off"` schaltet die Suche ab.
* **Zustand der Dienste im Tray-Menü.** Oben stehen die laufende Version sowie die Erreichbarkeit
  von Gateway und LLM. Geprüft wird zwei Sekunden nach dem Start und auf Wunsch über
  *Dienste prüfen*; ist etwas nicht erreichbar, sagt das Programm es sofort, statt es erst beim
  ersten Diktat auffallen zu lassen.

### Geändert

* **Der Modellname wird nicht mehr mitgeschickt, wenn `llm_model` leer ist.** Der Dienst liefert
  dann, was gerade geladen ist – ein Modellwechsel macht damit keine Konfiguration mehr unbrauchbar.
* Der Installer startet das Programm auch nach einem stillen Setup wieder. Vorher blieb es nach
  einem Update einfach aus.
* Beispieladressen in Quelltext und Anleitung nennen keine privaten Adressen mehr. Ein Schritt im
  Release-Workflow bricht den Build ab, falls doch eine auftaucht.

## [2.1.4] – 2026-11-20

### Behoben

* **Der Einstellungsdialog löschte den Einfügeweg der Profile.** Beim Öffnen kopierte er
  jedes Profil, ließ dabei aber `insert_mode`, `paste_keys` und `newline` aus – beim
  Speichern standen sie wieder leer. Ein Profil fürs Terminal fiel damit auf Strg+V
  zurück und kam in Konsolen nicht mehr an. Betroffen war allein 2.1.3; wer ein Profil
  mit abweichendem Einfügeweg hat, muss ihn nach dem Update einmal neu eintragen.
* Die berechneten Felder `UsesLlm` und `UsesGatewayCorrection` wurden in `config.json`
  mitgeschrieben, obwohl sie nie gelesen werden. Sie bleiben jetzt draußen.

### Neu

* Ein Test prüft, dass die Profilkopie im Dialog jedes Feld mitnimmt (`tests\ProfileClone`).
  Er läuft über Reflexion über alle Felder und schlägt an, sobald ein neues vergessen wird.

## [2.1.3] – 2026-11-18

### Neu

* **Einfügekürzel frei wählbar** (`paste_keys`). Konsolen verstehen Strg+V oft nicht als
  Einfügen, sondern nur Umschalt+Einfg – in Claude Code und ähnlichen Eingabemasken kam
  der Text deshalb nicht an. Erlaubt sind Kombinationen aus Strg, Umschalt, Alt und Win mit
  einer Taste, z. B. `shift+insert` oder `ctrl+shift+v`. Deutsche Schreibweisen wie
  `umschalt+einfg` werden ebenfalls verstanden.
* **Einfügeweg pro Profil.** `insert_mode`, `paste_keys` und `newline` lassen sich je Profil
  abweichend einstellen; leer bedeutet weiterhin „wie allgemein“. Damit kann eine Taste für
  das Terminal getippten Text liefern, während die übrigen beim Einfügen bleiben.
* **Umbruchbehandlung** (`newline`). Im Tippmodus wurde aus jedem Zeilenumbruch ein Enter –
  in einer Eingabemaske schickt das den Text mitten im Diktat ab. Neben `enter` gibt es nun
  `space` (Umbrüche werden zu Leerzeichen, wirkt auch beim Einfügen) und `shift+enter`
  (Umbruch ohne Abschicken).

### Geändert

* Der Einstellungsdialog zeigt die drei Werte als Spalten in der Profiltabelle und als
  Vorgabe unter *Allgemein*. Unbrauchbare Kürzel werden beim Speichern gemeldet, statt
  still auf Strg+V zurückzufallen.
* Beim Start protokolliert das Programm die Profile, die vom allgemeinen Einfügeweg
  abweichen.

## [2.1.2] – 2026-11-11

### Behoben

* Nach einer Installation konnte der Deinstallationseintrag unter *Windows-Einstellungen →
  Apps* fehlen; das Programm liess sich dann nur noch über `unins000.exe` im
  Programmordner entfernen. Der Installer trägt den Eintrag jetzt am Ende der
  Installation selbst nach, falls er nicht vorhanden ist – eine erneute Installation
  stellt ihn damit in jedem Fall wieder her. Die Deinstallation räumt einen so
  nachgetragenen Eintrag wieder ab, damit er nicht als Leiche stehen bleibt.
* Das laufende Programm wird bei der Deinstallation jetzt beendet, bevor überhaupt etwas
  entfernt wird, statt über einen Eintrag in der Deinstallationsliste. Vorher konnte ein
  nicht reagierendes Programm die Deinstallation unbemerkt anhalten; ausserdem sammelte
  sich der Eintrag bei jeder Neuinstallation ein weiteres Mal an.

### Geändert

* Jede Installation schreibt ein Protokoll (`Setup Log <Datum> #<Nr>.txt` im
  Temporärordner). Fehlt hinterher etwas in der Registrierung, ist nachvollziehbar, was
  der Installer getan hat.
* Die AppId steht nur noch an einer Stelle im Installer-Skript und wird von dort auch für
  den Namen des Deinstallationsschlüssels verwendet.

## [2.1.1] – 2026-11-09

### Behoben

* Lieferte das Sprachmodell seine Antwort in deutschen Anführungszeichen, blieben diese
  im eingefügten Text stehen – die Prüfung griff nur bei geraden Zeichen.
* Eine frische Installation brachte eine vorbelegte LLM-Adresse mit, die auf den eigenen
  Rechner zeigte. Das Feld bleibt jetzt leer, bis eine Adresse eingetragen wird.

### Dokumentation

* Anleitung auf 2.1 datiert und um `llm_temperature`, `llm_timeout_seconds` sowie
  `send_vocabulary_to_whisper` ergänzt.
* Klargestellt, dass Begriffe nur bei `endpoint_type: openai` an Whisper gehen; am eigenen
  Gateway wirken sie über den LLM-Prompt und die Ersetzungen.
* `hotkey` und `correct` sind als Altfelder gekennzeichnet, die nur noch für eine parallel
  installierte Vorgängerfassung mitgeschrieben werden.

## [2.1.0] – 2026-11-09

### Neu

* **Profile statt einer festen Taste.** Jede Push-to-Talk-Taste hat jetzt ihren eigenen
  Verarbeitungsweg, eigenen Startton und eine eigene Anweisung an das Sprachmodell.
  Vorgabe sind vier Profile:

  | Taste | Profil | Verhalten |
  |---|---|---|
  | F9 | Diktat | Satzzeichen, Groß-/Kleinschreibung, Füllwörter raus; Wortlaut bleibt |
  | F8 | Formulieren | freie Umformulierung zu sauberer Prosa |
  | F7 | Roh | unveränderte Transkription, keine Nachbearbeitung |
  | F6 | Assistent | das Gesprochene gilt als Auftrag, eingefügt wird das Ergebnis |

* **Nachbearbeitung im Client.** VoicePTT ruft nach der Transkription selbst einen
  OpenAI-kompatiblen Chat-Endpunkt auf (`llm_url`, `llm_model`). Die Prompts liegen damit
  beim Nutzer und lassen sich im Einstellungsdialog ändern, ohne dass der Dienst angefasst
  werden muss.
* **Vokabeltabelle** für Begriffe, die Whisper regelmäßig verhört. Ein Eintrag wirkt an drei
  Stellen: als Vorgabe für Whisper, als Hinweis im LLM-Prompt und – nur bei hinterlegten
  Varianten – als harte Ersetzung im fertigen Text.
* **Einstellungsdialog mit Registerkarten** (Verbindung, Profile, Vokabular, Allgemein),
  inklusive Erreichbarkeitstest für Gateway und LLM und Abruf der Modellliste.

### Geändert

* Das Tray-Menü zeigt die belegten Tasten mit ihrem Profil. Die Einträge für feste Taste und
  LLM-Korrektur entfallen – beides steckt jetzt im Profil.
* Profile mit Korrektur `llm` schicken dem Gateway `correct=false` und holen den Rohtext.

### Beibehalten

* **Die Gateway-Schnittstelle ist unverändert.** Eine parallel betriebene Installation der
  Version 1.x oder 2.0 läuft unberührt weiter.
* Ohne eingetragene LLM-Adresse verhält sich das Programm wie bisher: Die Korrektur macht
  dann wieder das Gateway.
* Antwortet das Sprachmodell nicht oder zu langsam, wird der unveränderte Rohtext eingefügt –
  ein Diktat geht nie verloren.

### Hinweis zu Qwen3 und verwandten Modellen

Diese Modelle denken vor jeder Antwort sichtbar nach, was eine Korrektur von unter einer
Sekunde auf gut 30 Sekunden streckt. VoicePTT schaltet das deshalb pro Anfrage über
`chat_template_kwargs.enable_thinking` ab; der Schalter *Denken* im Profil stellt es
bei Bedarf wieder an. Das von Qwen dokumentierte `/no_think` im Prompt wirkt bei
llama.cpp nicht. Für abweichende Server lässt sich der Anfragekörper über `llm_extra`
ergänzen oder bereinigen.

## [2.0.0] – 2026-09-10

### Neu

* Vollständige Neufassung des Clients in C# / .NET 8 (WinForms) als Tray-Anwendung.
* Offline-Installer auf Basis von Inno Setup: Der Zielrechner braucht weder Python noch
  .NET, die Installation läuft pro Benutzer ohne Adminrechte.
* Einstellungsdialog, Mikrofon- und Tastenwahl im Tray, Autostart-Schalter im Programm.
* `suppress_hotkey`: Die Push-to-Talk-Taste erreicht das aktive Fenster standardmäßig nicht
  mehr.

### Geändert

* Konfiguration liegt in `%APPDATA%\VoicePTT\config.json`, das Protokoll in
  `%LOCALAPPDATA%\VoicePTT\client.log`.
* Der Installer übernimmt die Konfiguration der Python-Fassung und räumt deren Reste auf
  Wunsch auf.
