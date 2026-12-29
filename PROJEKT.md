# GTA Tool – FiveM Converter

Tool zum Umwandeln von GTA-V-Addons/Replaces in fertige FiveM-Resources.

## Feste Regeln (vom Nutzer vorgegeben)

1. **Immer `win-unpacked` mitbauen.** Nach jeder Änderung wird `npm run build` ausgeführt
   (erzeugt `dist\win-unpacked\GTA Tool.exe`).
2. **Keine Installer-EXE**, bevor der Nutzer `win-unpacked` ausdrücklich freigibt.
   Erst dann: `npm run build:installer`.
3. **Keine Projekte.** Dateien öffnen → bearbeiten → exportieren. Kein Projekt-Anlegen, keine Projektdateien.
4. **Startoberfläche** mit Auswahl (Fahrzeuge, Kleidung, …). Aus jedem Studio muss man
   **immer zurück zur Startoberfläche** kommen.
5. **Vehicle Studio direkt startbar** ohne Startoberfläche: `GTA Tool.exe --vehicle-studio`
   (Verknüpfung `Vehicle Studio.lnk` liegt in `win-unpacked`).
6. **Design:** sehr schlicht, sehr übersichtlich, leicht bedienbar, für Anfänger geeignet. Alles auf Deutsch.
7. Export immer in einen **Ordner nach Wahl** als **komplett fertiges FiveM-Script** (direkt auf dem Server startbar).

## Vehicle Studio – Anforderungen

- Lesen: `dlc.rpf` (auch verschachtelte RPFs), Ordner (FiveM-Resources, lose Dateien), einzelne `.yft/.ytd/.meta`
- Alles erkennen: Fahrzeuge, Tuningteile (über carvariations → carcols-Kits + Namensschema), Felgen, Texturen
- Texturen: exportieren, bearbeiten (externes Bildprogramm, automatische Übernahme), ersetzen, importieren
- Modelle (Fahrzeug, Tuningteile, Felgen): nach Blender exportieren, bearbeiten, direkt zurück importieren
- Export: fertige FiveM-Resource (`fxmanifest.lua`, `stream/`, `data/`, Namen über `AddTextEntry`)

## Architektur

```
app/                    Electron-Oberfläche (HTML/CSS/JS, kein Framework)
  main.js               Fenster, Dialoge, Startargumente, Backend-Prozess, Blender-Start
  preload.js            sichere Brücke zur Oberfläche
  renderer/             Startoberfläche + Vehicle Studio
backend/GtaBackend/     .NET 10 Konsolenprogramm, JSON-Zeilen über stdin/stdout
                        nutzt vendor/CodeWalker/CodeWalker.Core (MIT) für RPF/YTD/YFT/Meta
blender/gta_tool_bridge.py  läuft in Blender: Import via Sollumz, Button „Speichern & zurück zum GTA Tool“
tools/texconv.exe       DirectXTex (MIT) – DDS ⇄ PNG, BC-Kompression, Mipmaps
vendor/CodeWalker/      CodeWalker-Quellcode (MIT)
dist/win-unpacked/      Build-Ergebnis
```

- **Arbeitsordner statt Projekt:** Beim Öffnen wird alles in einen temporären Sitzungsordner
  (`%TEMP%\GTATool\sitzung-*`) entpackt (`stream\`, `data\`). Alle Bearbeitungen passieren dort.
  Export kopiert daraus die Resource.
- **GTA-Schlüssel:** Werden aus `GTA5.exe` (GTA-Ordner in den Einstellungen) erzeugt – nötig für verschlüsselte RPFs.
- **Blender:** Blender 4.x + Sollumz 2.9 (`bpy.ops.sollumz.import_assets/export_assets`, NATIVE/GEN8).
  Externe Texturen sucht Sollumz als DDS in `<modellordner>/<modellname>/`.
  Tuningteile: bei IndexError mit `split_by_group=False` neu importieren.

## Befehle

| Befehl | Zweck |
| --- | --- |
| `npm run build` | Backend veröffentlichen + `dist\win-unpacked` bauen (**immer nach Änderungen**) |
| `npm run build:installer` | Installer-EXE – **nur nach Freigabe durch den Nutzer** |
| `npm start` | Entwicklungsstart |

## Status

Siehe Abschnitt „Fortschritt“ unten (wird laufend gepflegt).

## Fortschritt

### Stand 18.11.2026 – Version 0.1.0 (nur win-unpacked, Installer noch NICHT freigegeben)

- [x] Startoberfläche (Fahrzeuge aktiv; Kleidung/Waffen/Props „bald“), „← Startseite“ in jedem Studio
- [x] Direktstart `--vehicle-studio` + `Vehicle Studio.lnk` in win-unpacked
- [x] Öffnen: dlc.rpf (auch NG-verschlüsselt, verschachtelte RPFs), Ordner, Einzeldateien, Drag & Drop, „Hinzufügen“
- [x] Erkennung: Fahrzeuge (vehicles.meta, Namen aus GXT2), Tuningteile über Modkits + Namensschema, Felgen, YTDs,
      Replace ohne Meta, Escrow-Erkennung, 16-MB-Warnung, fehlerhafte Metas
- [x] Texturen: Liste mit Vorschau, Export PNG/DDS, Bearbeiten im Bildprogramm mit Auto-Übernahme,
      Ersetzen, Importieren, Löschen; Mipmaps bis 4×4, Format bleibt erhalten; eingebettete Texturen in YFT
- [x] Blender: Karosserie/Tuningteile/Felgen öffnen (Sollumz), Knopf „Speichern & zurück zum GTA Tool“ → automatische Übernahme
- [x] FiveM-Export: fxmanifest.lua (data_file in richtiger Reihenfolge), stream, data, client/names.lua (AddTextEntry), LIESMICH.txt
- [x] Backups jeder geänderten Datei im Sitzungsordner (`backup\`)

Getestet mit: Skyline R34 (dlc.rpf, 9 Tuningteile), Diablo GTR (145 Dateien), Audi RS4 (fehlerhafte carcols.meta).
Blender-Rundweg (Fahrzeug + Tuningteil) headless und über die App geprüft. **Noch nicht im FiveM-Client getestet.**

### Stand 18.11.2026 (2) – Nutzerwünsche umgesetzt

- [x] Öffnen nur noch über **„Ordner importieren“** und **„Dateien öffnen“** (kein dlc.rpf-Knopf mehr).
      Der Ordner wird automatisch durchsucht (RPFs, lose Dateien, Metas).
- [x] **3D-Ansicht** (three.js 0.187, `app/renderer/vendor/three`) im Fahrzeug-, Tuningteil- und Texturbereich.
      Backend wandelt YFT → GLB (`Model3D.cs`, `model.glb`): _hi-Modell, Räder an allen 4 Positionen
      (Frag-Matrizen, rechte Seite gespiegelt), Texturen aus YTD/eingebettet, Ersatzfarben für GTA-Standardtexturen.
      Tuningteile werden am Bone aus `carcols.meta` (`<bone>`) ins durchsichtige Fahrzeug gesetzt (grün markiert).
      **Aktualisiert sich automatisch** nach Blender-Übernahme, Textur bearbeiten/ersetzen/importieren/löschen und Datei ersetzen
      (Kamera bleibt stehen). Lackfarben-Auswahl nur für die Vorschau.
- Wissen: Frag-Matrizen sind 3×4 (M44 = 0 → auf 1 setzen). Die Grundpose `BoneTransforms` kann leer sein → Skelett-Kette nutzen.
- Testmodus: `GTA_TOOL_HIDDEN=1` → Fenster außerhalb des Bildschirms ohne Fokus (für CDP-Tests).

### Stand 18.11.2026 (3) – Paint.NET + Folierungen

- [x] Textur **„Ersetzen“ öffnet direkt Paint.NET** (automatisch erkannt: `C:\Program Files\paint.net\paintdotnet.exe`),
      Speichern übernimmt automatisch. „Datei …“ = Ersetzen durch Bilddatei.
- [x] **Folierungen (Livery)** je Fahrzeug im Baum: Folien-Slot erkennen (Shader-Parameter `DiffuseSampler2`,
      Texturen `<basis>_1, _2 …`), Liste mit Vorschau, 3D-Anzeige je Folie (Folie liegt transparent über dem Lack,
      zweiter UV-Kanal), neue leere Folie erstellen (+ UV-Vorlage, beides in Paint.NET), Bild als Folie importieren,
      bearbeiten (Paint.NET), aus Datei ersetzen, exportieren (PNG), UV-Vorlage speichern (auch mit Folie als Hintergrund),
      löschen mit Nachrücken der Nummern. Livery-Tuningteile (VMT_LIVERY_MOD) werden mit aufgeführt.
- Backend: `Livery.cs` (`livery.info/template/add/create/remove`), `model.glb` mit Parameter `livery` ("-" = ohne).
- Fix: GLTFLoader teilt ein Material über viele Meshes → Folie am Material merken (`userData.liveryMap`), sonst nur auf
  dem ersten Karosserieteil sichtbar. Leere (durchsichtige) Folien werden als „leer“ markiert; in 3D wird die erste
  Folie mit Inhalt gezeigt. Getestet: Audi RS4 (Camouflage), Diablo GTR (Drache), Skyline.

### Stand 18.11.2026 (4) – Folien auf Anbauteilen

- [x] **Tuningteile in der Vorschau anbauen** (Fahrzeug-, Folien- und Texturansicht, Bereich „🔧 Tuningteile anbauen“):
      je Kategorie ein Teil wie im Spiel, Teile übernehmen die gewählte Folie, Serienteile aus `carcols.meta`
      `<turnOffBones>` werden ausgeblendet (auch Kind-Bones; bei Skin-Meshes per Vertex-Haupt-Bone). Nur Vorschau.
- Teil-Ansicht zeigt das Teil ebenfalls mit der gewählten Folie.
- Hinweis: Teile mit Shader ohne Folien-Slot (z. B. `vehicle_paint2`) zeigen auch im Spiel keine Folie.

### Stand 18.11.2026 (5) – Mitgelieferte Motorsounds

- [x] Neuer Bereich **„🔊 Motorsound“** je Fahrzeug (Nutzerwunsch: Sounds, die beim Auto dabei sind):
      Sound-Packs erkennen (`audio\<quelle>\sfx\<pack>\*.awc`, `audio\<quelle>\audioconfig\*.rel`), alle Sounds auflisten,
      **abspielen**, als WAV **exportieren** (einzeln/alle), **ersetzen** (WAV), **bearbeiten** (Audacity bzw. WAV-Standardprogramm,
      Speichern übernimmt automatisch), ganzen Pack exportieren, Pack importieren (Hinzufügen), Sound-Einstellungen (.rel)
      als XML bearbeiten, Verknüpfung `audioNameHash` in vehicles.meta setzen.
- WAV-Import: beliebige WAV (Stereo/24 Bit/Float/Zusatz-Chunks) → Mono 16 Bit, Original-Samplerate und **Original-Länge**
  (sonst ungültig, v. a. granulare Motorsounds). AWC-Neuaufbau über CodeWalker-XML (ADPCM-Kodierung automatisch).
- FiveM-Export: `audioconfig/*.rel` + `sfx/<pack>/*.awc`, `data_file AUDIO_GAMEDATA/SOUNDDATA/SYNTHDATA/DYNAMIXDATA/…`
  ('audioconfig/x_game.dat' für x_game.dat151.rel) und `AUDIO_WAVEPACK 'sfx/<pack>'`.
- Getestet mit ox_doorlock-/patoche-Audiodateien (Kopie): Ersetzen mit Testton, REL-XML-Rundweg byte-genau.
  **Mit echtem Fahrzeug-Soundpack noch nicht getestet** (keiner auf dem Rechner).

### Stand 19.11.2026 – Replace → Addon, Namen ändern

- [x] **Replace → Addon** („🔁 In Addon umwandeln“ bei Fahrzeugen ohne vehicles.meta): Original-Fahrzeugdaten werden
      einmalig aus der GTA-Installation gelesen (`Vanilla.cs`: update.rpf, update2.rpf, 92 DLC-Packs; 935 Fahrzeuge,
      ~2 s; Cache `%APPDATA%\GTA Tool\gta-fahrzeugdaten.json`). Umwandeln: Dateien auf neuen Spawn-Namen umbenennen,
      vehicles.meta (Original-Eintrag + modelName/txdName/gameName/Marke, txdRelationships), carvariations.meta,
      eigene handling.meta (Kopie, optional), Motorsound des Originals bleibt (audioNameHash).
- Basisspiel-Variationen kommen aus `x64/data/carvariations.ymt` (PSO) → Namen per JenkIndex auflösen
  (`<id>_<modell>_modkit`), Format an .meta angleichen (char_array/bool), ungelöste Kits → `0_default_modkit`
  (51 Fahrzeuge), ungelöste Kennzeichen → „Standard White“.
- [x] **Namen ändern** („✏ Namen ändern“ bei Addons): Spawn-Name, Anzeigename, Marke – Dateien und Metas werden angepasst.
- Anzeigenamen eigener Fahrzeuge in `labels.json` der Sitzung → `client/names.lua` (AddTextEntry).
- Reine Sound-Packs werden als „Sound-Pack“ erkannt (keine falsche Replace-Meldung).
- Getestet: Test-Replace `elegy2` → `myelegy` (Export geprüft), Skyline umbenannt → `r34gtr`. **Im Spiel noch ungetestet.**

### Stand 19.11.2026 (2) – Clothing Studio

Start: Kachel „Kleidung“ oder `GTA Tool.exe --clothing-studio` (`Clothing Studio.lnk` in win-unpacked).
Eigene Sitzung je Studio (`sessions.vehicles/clothing` in main.js, `globalThis.sessionDir` = aktive Sitzung, `studio:set`).

- [x] Öffnen (Ordner/Dateien/Drag & Drop): erkennt Freemode-Kleidung (Komponenten + Requisiten), Geschlecht und Sammlung
      aus Dateinamen oder Ordnernamen (DLC-Ordner `mp_m_freemode_01_<sammlung>`); Dateien werden kanonisch benannt
      (`<ped>[_<sammlung>]^<teil>…`), damit m/w sich nicht überschreiben.
- [x] **3D auf dem Charakter**: Freemode-Körper (head/uppr/lowr/feet/hand _000 + Skelett) einmalig aus x64v.rpf
      (`%APPDATA%\GTA Tool\freemode\koerper`), Kleidung mit gewählter Texturvariante; Requisiten am Bone (SKEL_Head …).
- [x] **Position/Größe**: Regler X/Y/Z (±5 cm) + Größe (90–110 %), Live-Vorschau, „Übernehmen“ schreibt die YDD.
- [x] **Texturen**: Varianten anzeigen (auf Modell + Karten), Ersetzen (Paint.NET, Auto-Übernahme), Datei …, Export,
      neue Variante importieren (neue YTD mit nächstem Buchstaben), Variante löschen (Buchstaben rücken nach).
- [x] **UV-Vorlage** (UV0) in Paint.NET öffnen oder speichern.
- [x] **Blender**: Sollumz-Import mit Freemode-Skelett (`dwd_import_external_skeleton`), Körper als gesperrte Referenz,
      Export nur des Kleidungsstücks → automatische Übernahme (Bridge `--ydd --skeleton --body`).
- [x] **Männlich ⇄ weiblich**: `blender/clothing_convert.py` (headless, aus FiveM Asset Studio): Skelett-Retarget,
      Körperform-Anpassung, Haut-Abstand; legt neues Teil für das andere Geschlecht an (Texturen kopiert). ~9 s.
- [x] **Addon ⇄ Replace**: Addon → Replace mit wählbarer GTA-Nummer; Replace → Addon in Sammlung `mp_m_/mp_f_<name>`.
- [x] **Texturen zu Original-GTA-Kleidung**: Katalog aller 5540 Original-Teile (Basisspiel + DLCs, Patches beachtet),
      Browser mit 3D-Vorschau, Übernahme als Addon (mit/ohne Original-Texturen) → eigene Varianten hinzufügen.
      Liste zeigt Original-Namen (`jbib_000_u`, Texturen `a_uni …`) mit Suche.
- [x] **Textur verschieben**: Regler waagerecht/senkrecht/Größe mit Live-Vorschau (`Viewer3D.setMainUv`, Kachel-Wiederholung);
      „Übernehmen“ → `textures.transform` rechnet alle Texturen der Datei um (bilinear, gleiches Format/Mipmaps),
      wahlweise für alle Varianten. UVs des Modells bleiben unverändert.
- [x] **FiveM-Export**: stream (Modelle/Texturen), YMT je Sammlung (CPedVariationInfo per CodeWalker-XML, Rundweg
      geprüft), Shop-Meta (`SHOP_PED_APPAREL_META_FILE`), fxmanifest, LIESMICH; Nummern werden lückenlos gemacht.
- Getestet mit grzyClothTool-Westen (m/w) und GTA jbib 005. **Im Spiel noch ungetestet.** YMT-Neuaufbau verwirft
  Sonderflags der Original-YMT (Audio, Kleidungsphysik, Requisiten-Flags) – bei Bedarf später übernehmen.

### Stand 19.11.2026 (3) – Letzte Ordner merken

- [x] Alle Dialoge starten im zuletzt benutzten Ordner: `lastImportDir` (Ordner/Dateien/Bilder/WAV/YFT/YTD öffnen,
      auch Drag & Drop; bei gewählten Ordnern der Ordner darüber) und `lastExportDir`/`lastResourceDir` (Texturen, Sounds,
      UV-Vorlagen, Datei speichern, FiveM-Resources). Gespeichert in `%APPDATA%\GTA Tool\settings.json`.
- Testhinweis: Automatische Tests dürfen keine Temp-Pfade in den Einstellungen hinterlassen.

### Stand 19.11.2026 (4) – MLO Studio

Start: Kachel „MLO / Interiors“ oder `GTA Tool.exe --mlo-studio` (`MLO Studio.lnk`). Eigene Sitzung `sessions.mlo`.

- [x] Öffnen (Ordner/Dateien/dlc.rpf/Drag & Drop): erkennt MLO-Archetypen in .ytyp (Räume, Portale, Objekt-Sets),
      Platzierung in .ymap (CMloInstanceDef), Modelle, Texturdateien, Kollisionen.
- [x] **GTA-Objektkatalog** (`Props.cs`): 149 466 Archetypen aus allen Archiven (~4 s, `%APPDATA%\GTA Tool\gta-objekte.json`);
      Original-Objekte werden für die 3D-Ansicht bei Bedarf nach `gta-objekte\` geholt. Namen über Katalog-Hash aufgelöst.
- [x] **3D-Szene** (viewer3d `scene*`): Archetyp-GLB einmal laden, je Objekt klonen; fehlende Modelle = gelbe Boxen;
      Klick wählt Objekt, TransformControls (Verschieben/Drehen) speichern beim Loslassen sofort in die YTYP.
- [x] **Objekte**: Zahlenfelder Position/Drehung (Grad)/Größe, Duplizieren, Löschen (Raum-/Portal-Indizes nachgezogen),
      Einfügen (GTA-Objekte suchen, Paket-Modelle, eigenes .ydr + .ytd importieren → neuer Archetyp im YTYP),
      Raumfilter, Suche, Liste.
- [x] **Kollision anzeigen** (YBN → GLB, in MLO-Raum umgerechnet, auf Raumgrenzen ±1 m begrenzt), eigene Ansicht je .ybn.
- [x] **Texturen** (eingebettet in YDR und YTD): Vorschau, Ersetzen (Paint.NET), Datei …, Export PNG/DDS, Import.
- [x] **Blender** für .ydr und .ybn (Bridge `--file`, Export über Wurzelobjekt), automatische Übernahme.
- [x] **Platzierung in der Welt** (ymap): Position + Drehung, Extents werden neu berechnet.
- [x] **FiveM-Export**: stream + fxmanifest (`this_is_a_map 'yes'`).
- Drehungen: MLO-Objekte speichern sie invertiert, die ymap-Platzierung direkt (wie CodeWalker).
- Getestet mit ace_realestateagency (50 Objekte): verschieben/drehen per Zahlenfeld, Einfügen (GTA-Stuhl), Löschen,
  Export neu eingelesen (51 Objekte, Werte korrekt). Blender-Rundweg YDR/YBN headless geprüft. **Im Spiel ungetestet.**
- Bekannt: Kollisionen (.ybn) werden beim Verschieben des Interiors in der Welt nicht mitbewegt (Hinweis im Tool).

### Stand 19.11.2026 (5) – Fehlende Modelle (z. B. Türen) im MLO

- Nutzer-Meldung „Türen werden nicht angezeigt“ (mlo_cafecute): Die Innentüren (0x67F12F1D ×4, 0x4592D9BE) u. a.
  verweisen auf Modelle, die weder im Paket noch in GTA Legacy (alle 92 DLCs) noch auf der Platte liegen →
  stammen aus einer fremden Resource, im Spiel ebenfalls unsichtbar. Alle 1662 GTA-Türen laden korrekt.
- Neu: deutliche orange Platzhalter, Hinweis-Box mit Liste der fehlenden Modelle (Klick springt hin),
  **„Modell ersetzen …“** im Objekt-Panel (`mlo.swapArchetype`, optional alle gleichen Objekte, auch Objekt-Sets).
- Diagnose-Befehle: `debug.hashes` (Hashes in allen GTA-Archiven suchen), `debug.ymap`, `debug.ydr`.

### Stand 20.11.2026 – Animation Studio

Start: Kachel „Animationen“ oder `GTA Tool.exe --anim-studio` (`Animation Studio.lnk`). Eigene Sitzung `sessions.anim`.
Backend `Animation.cs` (Klasse `Animations`), Oberfläche `anim.js`, Rig-Export `Model3D.ExportRig`.

- [x] **Import**: Ordner/Dateien/Drag & Drop/RPF – `.ycd` und CodeWalker-/Sollumz-XML (`.ycd.xml` → wird zu .ycd).
      Erkennung je Clip: Personen-, Gesichts-, Objekt-, UV- oder Kamera-Animation, Dauer, Frames, Tempo, Laufweg.
- [x] **3D-Vorschau**: Freemode-Körper (m/w) als Skin-GLB mit Skelett (`rig2-<ped>.glb` in `%APPDATA%\GTA Tool\freemode`,
      Bones mit `extras.tag`, Wurzelknoten „GTA“ dreht Z→Y). Backend tastet Clips mit 30 fps ab (`anim.sample`, Float32 Base64),
      three.js `AnimationMixer`. Abspielleiste (Start/Pause, Zeitleiste, 0,1–2×, Wiederholen), Laufweg (Mover) mit Kamera-Folgen.
      Oberschenkel-Rollbones folgen wie in CodeWalker. Bind-Matrizen = CodeWalker (`TransformationsInverted` geprüft, identisch).
- [x] **Bearbeiten** (XML-Rundweg über CodeWalker): Clip umbenennen, duplizieren, löschen (unbenutzte Animationen fliegen raus),
      Tempo & Ausschnitt (Rate/Start/Ende), Clip in andere Datei kopieren oder neue Datei daraus, Datei umbenennen/löschen.
      Lua-Beispielcode je Clip zum Kopieren.
- [x] **Blender**: Bridge `--ycd <xml> --clip <name> --skeleton --body` – Körper mit Skelett, Sollumz-Import der YCD-XML,
      Ziel-Armature gesetzt, Clip-Action auf das Skelett gelegt (30 fps). „Speichern & zurück“ exportiert CWXML; übernommen wird
      **nur der bearbeitete Clip + seine Animation** (Rest der Datei bleibt unverändert). Länge wird bei Ganz-Clips mitgenommen.
      Headless geprüft (`--auto-export --test-edit`): nur der geänderte Kopf-Bone weicht ab.
- [x] **Export**: einzelne Datei als .ycd oder .ycd.xml; FiveM-Resource (stream/*.ycd, fxmanifest, LIESMICH mit allen
      Datei-/Clip-Namen, optional `client.lua` mit `/animtest <datei> <clip>` und `/animstop`).
- Getestet: cwalk (FiveM), GTA `move_m@generic` (66 Clips, Gang sieht korrekt aus), hug_dog, UV-Animation (MLO).
  **Im Spiel noch ungetestet.**
- Hinweis Sollumz: YCD nur als XML (kein Binär-Import/-Export).

### Stand 20.11.2026 (2) – GitHub, Erkennung, Updates

- Repo: https://github.com/TDIJunkie/GTA-TOOL (Branch `main`, CodeWalker als Submodul `vendor/CodeWalker`).
- [x] **Automatische Suche** (`app/detect.js`): GTA V (Rockstar-/Steam-/Epic-Registry, libraryfolders.vdf, Epic-Manifeste,
      Uninstall-Einträge, typische Ordner, begrenzte Laufwerkssuche), Blender (Program Files, Uninstall, .blend-Zuordnung,
      Steam, PATH, Ordner `*blender*` auf allen Laufwerken, Laufwerkssuche), Sollumz (Benutzer-/portable Add-on- und
      Extension-Ordner, Version aus `blender_manifest.toml`). Bevorzugt Blender ≥ 4.2 mit Sollumz. ~2–3 s im Hintergrund.
- [x] **Hinweis beim Start**, wenn etwas fehlt (mit Download-Links, „nicht mehr anzeigen“ = `setupDismissed`);
      Einstellungen zeigen „Gefundene Programme“ + „Erneut suchen“. Blender-Funktionen prüfen Blender **und** Sollumz (`requireBlender`).
- [x] **Updates** (`electron-updater`, GitHub-Releases): Prüfung beim Start, Download im Hintergrund, Dialog „Jetzt neu starten“;
      sonst Installation beim Beenden. Nur in der installierten Version (nicht win-unpacked).
- **Release veröffentlichen:** Version in `package.json` erhöhen → commit → `git tag vX.Y.Z` → `git push origin vX.Y.Z`.
  GitHub Actions (`.github/workflows/release.yml`) baut den Installer und lädt `GTA-Tool-Setup-X.Y.Z.exe` + `latest.yml` hoch.
  Der Workflow legt genau ein Release an (Setup-EXE + `latest.yml`, Text aus `.github/release-notes.md`), keine Blockmap
  (`differentialPackage: false` → Updates laden immer das ganze Setup). **Release nur nach Freigabe durch den Nutzer.**
- Wichtig: Für Updates bei anderen Nutzern muss das Repo (bzw. die Releases) **öffentlich** sein.

### Stand 20.11.2026 (3) – SFTP (Version 0.2.0, vom Nutzer getestet und veröffentlicht)

- [x] **Server verwalten** (`app/sftp.js`, `app/renderer/sftp.js`, Einstellungen → „SFTP-Server“): Host, Port, Benutzer,
      Passwort oder Schlüsseldatei (+ Passphrase), Startordner, „Verbindung testen“. Geheimnisse mit `safeStorage` (Windows-DPAPI)
      verschlüsselt in settings.json (`sftpServers`). Server-Schlüssel wird beim ersten Verbinden gemerkt; Änderung → Warnung, kein Verbinden.
- [x] **Import**: Knopf „🌐 Vom Server (SFTP)“ in allen vier Studios (Startfläche + „Hinzufügen“). Server-Browser mit Ordnern,
      Mehrfachauswahl (nichts gewählt = ganzer Ordner). Download in `%TEMP%\GTATool\sftp-*` (Ordnernamen bleiben erhalten), dann normal öffnen.
- [x] **Export**: im Export-Dialog „Ordner auf dem PC“ / „Server (SFTP)“. Export in Zwischenordner → Upload nach `<zielordner>/<resource>`;
      vorhandene Resource auf dem Server wird nach Rückfrage komplett ersetzt. Letzter Server/Ordner wird gemerkt (`sftpLast`).
- Bibliothek `ssh2-sftp-client` 11.0.0 (reines JS, `npmRebuild: false`).
- Getestet mit eigenem lokalen Test-SFTP-Server (ssh2): falsches Passwort, Auflisten, Download/Upload byte-genau, neue Zielordner,
  Überschreiben, Host-Key-Wechsel, Verbindungsabbruch mitten im Download (Neuversuch); kompletter Ablauf über die Oberfläche.
  Übertragung schonend (4 parallele Anfragen), bei Fehler Neuverbindung + sequenziell (Fix für „No response from server“ beim Nutzer).
  Schlüsseldatei-Anmeldung noch ungetestet.
- [x] **Fix 21.11.2026 – Original-Resource bleibt erhalten** (Nutzer: MLO vom Server, Textur geändert, hochgeladen → kaputt).
      Ursache: MLO-/Prop-Export baute eine neue Minimal-Resource (nur flaches `stream/` + eigenes fxmanifest) und der Upload löschte
      die Server-Version → `fxmanifest.lua`, `client.lua`, Metas, Unterordner (`stream/ytyp/…`) weg. Jetzt: `Session.Open` sichert beim
      Öffnen eines Ordners alle Nicht-stream-Dateien nach `original/<quelle>` (+ `originals.json`); `Session.ExportPreserving` stellt die
      Resource 1:1 wieder her und legt Sitzungsdateien an ihren Ursprungspfad (Index-Origin), neue nach `stream/`, gelöschte fehlen.
- [x] **Alle Studios: Original erhalten + Abgleich-Upload** (Wunsch Nutzer 21.11.2026):
      `ExportMerge.Run` (Program.cs) umschließt alle fünf Exporte: Studio exportiert in Zwischenordner, danach Einsortieren in die
      Original-Resource (Sitzungsdatei → Index-Origin, sonst gleicher Dateiname, sonst neu; Original-Dateinamen exakt). fxmanifest bleibt,
      nur Einträge für wirklich neue Dateien werden ergänzt; erzeugte .lua/LIESMICH werden nicht übernommen. Resources mit .rpf: alter Weg.
      Name exakt (`ExportMerge.ResName` = `safeResourceName` in main.js: nur ordner-unzulässige Zeichen ersetzt, Groß/klein bleibt);
      Dialoge schlagen den Original-Namen vor (`session:original`, `Sftp.originalName/keepNotice`).
      Packs mit einem Meta-Ordner je Fahrzeug (`data/auto1/vehicles.meta`, `data/auto2/…`): `Session.MetaTarget` legt gleichnamige
      Metas aus anderen Ordnern in `data/<quelle>/<ordner>/` ab statt sie zu überschreiben (vorher nur 1 Auto erkannt).
      Getestet mit hv_restaurants: 14 Fahrzeuge, Export 1:1, Änderung landet nur in `data/hvburger1/vehicles.meta`.
      SFTP-Upload (`sftp.upload`): Stand je Server-Datei (Größe, mtime, MD5) aus Import/Upload in `%APPDATA%\GTA Tool\sftp-stand.json`;
      nur neue/geänderte Dateien hochladen (unklar → `md5sum` per SSH, sonst hochladen), beim Import bekannte und jetzt fehlende Dateien
      löschen, unbekannte Server-Dateien nicht anfassen (werden gemeldet). Vorher Sicherung nur der überschriebenen/gelöschten Dateien
      nach `%APPDATA%\GTA Tool\server-sicherungen` (letzte 5 je Resource); scheitert sie, wird nichts verändert.
      Getestet: Import per Test-SFTP → Änderung/Löschen/Neu → Upload 2 Dateien + 1 gelöscht, 209 übersprungen; zweiter Upload 0;
      unveränderter Rundlauf aller Studios (diabli, jobwesten, cwalk, mlo_cafecute) ohne Verluste. Kleidung erzeugt .ymt/.meta immer neu.

### Stand 20.11.2026 (4) – Prop Studio (Version 0.3.0)

Start: Kachel „Props / Objekte“ oder `GTA Tool.exe --prop-studio` (`Prop Studio.lnk`). Sitzung `sessions.prop`.
Backend `PropPack.cs`, Oberfläche `props.js`.

- [x] **Import**: Ordner/Dateien/Drag & Drop/RPF/SFTP – .ydr, .yft (+ _hi), .ytd, .ybn, .ytyp. Zuordnung Modell ↔ Archetyp
      (name/assetName) ↔ Texturdatei (txd bzw. gleichnamige .ytd) ↔ eigene .ybn. Hinweise: Archetypen ohne Modell, MLO im Paket.
- [x] **Ansicht**: 3D (Modell / Kollision umschaltbar; Kollision auch eingebettet aus .ydr/.yft – `Mlo.LoadBounds`),
      Größe, Kollision ja/nein, Sichtweite, Texturdateien; Lua-Spawn-Code zum Kopieren.
- [x] **Archetypen**: fehlende automatisch anlegen (vorhandene Nicht-MLO-.ytyp oder neue `<name>.ytyp`; BBox aus dem Modell,
      Fragment/Drawable, Sichtweite 150 m), beim Export immer automatisch. Sichtweite ändern.
- [x] **Bearbeiten**: Umbenennen (Modell, _hi, .ybn, eigene .ytd, Archetyp), Löschen (Textur nur wenn ungenutzt), Modell ersetzen.
- [x] **Texturen**: eingebettet + .ytd – Bearbeiten (Paint.NET, Auto-Übernahme), Datei …, Export PNG/DDS, Importieren, Löschen.
- [x] **Blender** (.ydr/.yft/.ybn) über `mlo:blender` mit Parameter `studio: 'prop'`.
- [x] **Aus GTA-Objekt erstellen**: Katalogsuche + 3D-Vorschau, Kopie unter eigenem Namen (Modell + .ytd) + Archetyp.
- [x] **Export**: stream + `data_file 'DLC_ITYP_REQUEST' 'stream/x.ytyp'`, LIESMICH, optional `/spawnprop <name>` und `/delprops`; SFTP-Ziel.
- Getestet: Backend (Archetyp anlegen in vorhandener und neuer .ytyp, umbenennen, Sichtweite, löschen, Export),
  Oberfläche (GTA-Stuhl übernehmen, 3D, Kollision, eigenes Modell ohne Archetyp, Export). **Im Spiel noch ungetestet.**
  Blender für Props nicht erneut getestet (gleicher Weg wie MLO-.ydr). Archetyp-Flags = 0.
- [x] **Neues Prop in Blender** („✨ Neu in Blender“): Bridge `--new-prop <name>` startet mit Würfel „Form“ (Ursprung unten),
      Anleitung im Panel. „Speichern & zurück“: sichtbare Meshes werden kopiert (Modifikatoren angewendet, Weltlage eingebacken,
      Materialien kopiert, Farbe ohne Bild → 16×16-Farbtextur, fehlende UVs → Smart UV, „UVMap 0“ + weiße „Color 1“),
      Sollumz `autoconvertmaterials` + `converttodrawable` mit eingebetteter Kollision (Material CONCRETE), Export NATIVE .ydr;
      Kopien werden danach wieder gelöscht → beliebig oft zurückschicken. Sollumz nimmt den Texturnamen aus dem Bild-Dateinamen
      und bettet nur DDS ein → Bilder werden nach `out\texturen\<name>.png` gelegt, Nodes bekommen Bild-Kopien mit diesem Pfad.
      Backend `prop.applyNew`: .ydr ins Paket, Bilder → `<name>.ytd` (texconv), Archetyp anlegen/aktualisieren (BBox, txd).
      Headless getestet (`--auto-export --test-model`): Bevel-Würfel rot + Zylinder → 2 Texturen, Kollision, Archetyp, 3D korrekt.

### Stand 20.11.2026 (5) – Neues Interior (MLO) mit Karte und Blender (Version 0.3.0)

- [x] **Karte** (`MapView.cs`, `map.build` → `%APPDATA%\GTA Tool\karte2.glb`): Radar-Geometrie aus
      `x64e.rpf\levels\gta5\minimap.rpf\*.ydd` (65 Kacheln, ~145 000 Dreiecke, echte Weltkoordinaten, Vertexfarben, unbeleuchtet).
      Höhe der Geometrie bleibt als Ebenen-Reihenfolge erhalten (sonst überdecken Grundflächen die Straßen).
      Viewer-Kartenmodus (`mapShow/mapHide/mapSetMarker/mapOn`): Draufsicht, Norden oben, Ziehen = verschieben, Klick = Position,
      Marker = Grundriss (Breite × Tiefe, Drehung) + Nadel.
- [x] **Bodenhöhe** (`map.height`): heightmap.dat (update.rpf, sonst common.rpf), CodeWalker `HeightmapFile`, Zeile von BBMin.Y
      aus (geprüft: Chiliad 800 m, Flughafen 16 m, Vinewood-Schild 349 m). Vorschlag = Min-Höhe der Zelle (Max = Dächer).
- [x] **Dialog „✨ Neues Interior“** (MLO Studio: Startfläche, Übersicht, Hinzufügen): Name, Karte, X/Y/Z, Drehung, Größe,
      Koordinaten einfügen (`vector3(...)`).
- [x] **Umliegende GTA-Gebäude in Blender** (Häkchen im Dialog, Standard an; auch bei „In Blender weiterbearbeiten“):
      main.js `surroundingsFile` → `world.area` (Radius max(40, Diagonale/2+30), max. 600 Objekte) + GLB je Modell
      (Cache `gta-objekte-glb`) → `umgebung.json` → Bridge `--surroundings`: Sammlung „GTA-Umgebung (nur Referenz)“,
      Meshes je Modell einmal (verlinkte Daten), Platzierung = inverse(Interior-Position·Drehung) · Entity-Matrix,
      nicht anklickbar/nicht gerendert, **nicht exportiert**. Panel: Ausblenden / anklickbar. Wird in der .blend gespeichert
      und nur neu geladen, wenn sich Position/Drehung geändert haben. Test: Vanilla Unicorn, 600 Objekte, .blend ≈ 60 MB.
- [x] **Blender-Modus** `--new-mlo <name> --pos x,y,z --heading h --size w,d,h --doors tueren.json --blend-save …`:
      Vorlage (Boden, 4 Wände mit Türöffnung, Decke) in Sammlungen „Gebäude“, „Räume“ (Draht-Boxen), „Portale“ (Rahmen),
      „Türen“ (Platzhalter in Originalgröße, Drehpunkt = Scharnier, Unterkante auf Boden; Liste aus dem Objektkatalog `mlo.doorList`).
      Panel-Knöpfe: Raum / Portal hinzufügen, Tür einfügen. Export: Hülle → `<name>_shell.ydr` (+ Texturen), Kollision →
      `<name>.ybn` **in lokalen Koordinaten des Interiors** (bis 26.12.2026: `<name>_col.ybn` in Weltkoordinaten), `mlo.json` (Räume = Welt-BBox, Portale = 4 Ecken in
      GTA-Reihenfolge, Raum-Zuordnung über Normale ±0,3 m, Türen an nächstes Portal). Blend wird unter
      `%APPDATA%\GTA Tool\blender-quellen\<name>.blend` gespeichert → „In Blender weiterbearbeiten“ (öffnet die .blend).
- [x] **Backend `MloCreate.ApplyNew`**: YTYP (Hülle-Archetyp + MLO mit limbo + Räumen, Portalen, Türen, Timecycles wie
      funktionierendes Custom-MLO) und YMAP (CMloInstanceDef) per CodeWalker-XML → binär; Drehung + Extents über `Mlo.SetPlacement`.
      Vom Tool erzeugte Objekte haben GUIDs `0x6A7A0000+i`; alle anderen (im MLO Studio eingefügten) bleiben beim erneuten Zurückschicken erhalten.
- Getestet headless: Vorlage + Anbau (2 Räume, 2 Portale, 1 Tür), Kollision passt zum Interior,
  MLO Studio liest es ein (3D, Räume, Platzierung), eingefügter Stuhl bleibt beim Neuaufbau erhalten; Karte/Klick/Höhe/Einfügen über die Oberfläche.
  **Blender-Fenster selbst (Panel, Knöpfe) und das Interior im Spiel sind ungetestet.** Die Kollision wandert beim Ändern der Platzierung
  von selbst mit (sie ist lokal).

### Stand 20.11.2026 (6) – 3D-Platzieren in der echten GTA-Welt (Version 0.3.0)

- [x] **Welt-Index** (`World.cs`, `world.build` → `%APPDATA%\GTA Tool\gta-welt2.json`, enthält seit 25.12.2026 auch Kollisionsdateien, Fundstellen und Plätze der GTA-Interiors; `Houses` = Stand der Häuserliste, bei neuer Liste wird neu eingelesen): alle YMAPs mit HD-/ORPHANHD-Objekten
      (x64*.rpf, dlcpacks, update.rpf – spätere ersetzen gleichnamige), Bereich je YMAP. 6 222 YMAPs, ~15 s einmalig.
- [x] **Umgebung** (`world.area`): HD-Objekte im Umkreis (60–300 m, max. 1 500, nächste zuerst), tatsächliche Ausrichtung über
      CodeWalker (`YmapEntityDef.Orientation`), Duplikate (gleiche Stelle aus mehreren YMAPs) gefiltert. Modelle über den Objektkatalog
      als GLB mit 128-px-Texturen (`Model3D.TextureLimit`), Cache `%APPDATA%\GTA Tool\gta-objekte-glb\`; .ydd-Pakete übersprungen.
- [x] **Viewer-Weltmodus** (`worldShow/worldAdd/worldSetObject/worldModeSet/worldSnap/worldSetValues/worldHide`): alles relativ zum
      Ursprung, Objekt = rote Box (neues Interior, Pfeil = Eingang) oder Klon der geladenen MLO-Szene; TransformControls
      (Verschieben; Drehen nur um die Hochachse), „Auf den Boden setzen“ per Strahl nach unten.
- [x] **Dialog** `placement.js` (`WorldPlace.open`): Umkreis, Modus, Boden, Zahlenfelder in beide Richtungen.
      Eingebunden in „Neues Interior“ („🎯 In 3D genau platzieren“) und im Platzierungsbereich bestehender Interiors
      („🎯 In der Welt platzieren (3D)“ → speichert YMAP; bei Tool-Interiors Hinweis, die Kollision über Blender neu zu erzeugen).
- Getestet (unsichtbar): Index + Umgebung am Flughafen in 16 s (643 Objekte), Boden-Einrasten, Drehung 75° gespeichert.
  Viele Umgebungsobjekte erscheinen ohne Textur (gemeinsame GTA-Texturdateien werden nicht geladen) – reicht zur Orientierung.

### Offen / nächste Schritte

- [ ] Animation Studio: neue Animation in Blender von Grund auf erstellen; Clip-Tags/Eigenschaften bearbeiten;
      Objekt-/UV-Animationen in 3D (am passenden Modell)

- [ ] Spieltest der exportierten Resource im FiveM-Client (mit dem Nutzer)
- [ ] Test mit einem echten Fahrzeug-Soundpack
- [ ] Meta-Editor (Handling-Werte, Namen) und Reparatur fehlerhafter Metas
- [ ] 3D-Vorschau im Tool
- [ ] Textur-Verkleinerung (für >16-MB-Dateien)
- [ ] Kleidung, Waffen, Props & Maps

### Testhinweis

App mit `--remote-debugging-port=9333` starten und per DevTools-Protokoll steuern – **niemals Fenster in den
Vordergrund holen** (der Nutzer spielt evtl. gerade).
Im versteckten Fenster (`GTA_TOOL_HIDDEN=1`) zeichnet requestAnimationFrame kaum neu → vor jedem CDP-Screenshot
`Viewer3D.renderNow()` aufrufen, sonst zeigt das Bild einen veralteten Stand. Nach Tests `settings.json` (lastImportDir) zurücksetzen.

### Stand 21.11.2026 – Fremde .rpf in Resources
- [x] FiveM legt teils leere `resource.rpf` im alten **RPF2**-Format an (Kopf „RPF2“, nur Nullen). CodeWalker bricht damit ab
      („Invalid Resource - not GTAV!“). `Session.IsGtaRpf` prüft den Kopf („RPF7“); fremde .rpf werden beim Öffnen mit Hinweis
      übersprungen, zählen nicht als Archiv für `SaveOriginal` und bleiben beim Export unverändert erhalten.
- [x] **Umgebung auch beim Bearbeiten bestehender Interiors** (Modell oder Kollision → „In Blender bearbeiten“):
      Renderer `surroundingsFor` sucht das Interior mit YMAP-Platzierung und die Entity des Modells → `place`
      ({inst, ent} = Welt-Matrix des Modells; Kollision: {world, inst}). Bridge rechnet die Umgebung mit inverse(Welt)
      in die Datei-Koordinaten. Interior-Kollisionen liegen relativ zum Interior, bei alten Exporten und manchen fremden MLOs in Weltkoordinaten →
      automatische Erkennung (Bridge `_file_is_local`, Backend `CollisionGlb`: näher an 0/0/0 als an der Interior-Position).
      Getestet mit Paleto Sheriff: Modell und Kollision treffen dieselbe GTA-Oberfläche.
- [x] **Restliches Interior als Referenz** beim Bearbeiten von Modell/Kollision: alle übrigen Entities (eigene Modelle per
      `model.glb`, GTA-Objekte per `archGlbFile`) und alle anderen .ybn (`mlo.collisionGlb` → Interior-Koordinaten) →
      `umgebung.json` Feld `mlo`. Bridge: `_instance_glbs` (gemeinsam mit GTA-Umgebung), Sammlungen „Interior (nur Referenz)“
      und „Interior-Kollision (nur Referenz)“ (Drahtgitter), Basis = inverse(Datei-Welt) · Interior-Platzierung.
      Ohne YMAP-Platzierung: nur Interior-Referenz, keine GTA-Gebäude. Panel: je Sammlung Ausblenden/Gesperrt.
      Test Paleto Sheriff: 367 Modelle, Kollision und Interior-Dach deckungsgleich (3,61 m).
- [x] **Flache Kollisions-Boxen bleiben flach**: Sollumz speichert eine Poly-Box nur über 4 Ecken; bei Dicke 0 (Fläche)
      kam sie beim Neuladen als Klotz zurück. Bridge `fix_flat_boxes()` (vor dem Export in `do_export_ydd`) gibt Boxen
      unter 2 cm eine Mindestdicke von 2 cm, waagerechte Flächen nach unten (Oberkante bleibt). Hinweis: Box-Nummern
      („Bound Poly Box.203“) ändern sich nach jedem Export, weil Sollumz die Teile neu sortiert.
- [x] **Auswahl beim Öffnen in Blender** (Modell/Kollision im MLO Studio): Dialog mit Haken für „Umliegende GTA-Gebäude“,
      „Restliche Modelle des Interiors“, „Restliche Kollisionen des Interiors“ + Knopf „Nur diese Datei“. Auswahl wird in
      localStorage (`gtatool.mloBlenderOptions`) gemerkt. Renderer filtert `surroundings` (center/mlo.models/gta/collisions);
      nichts gewählt → ohne `--surroundings`.
- [x] **Umgeformte Poly-Boxen bleiben in Form**: Eine im Edit-Mode umgeformte „Bound Poly Box“ (z. B. L-Form) speicherte
      Sollumz nur als Hüllquader. Bridge `convert_shaped_boxes()` (vor `fix_flat_boxes`) stellt Boxen, deren Mesh kein
      einfacher 8-Ecken-Quader mehr ist, auf `sollumz_bound_poly_triangle` um. Beim Neuladen landen diese Dreiecke im
      gemeinsamen Objekt „Bound Poly Mesh“. Test: L-Form aus Box.203 → Export → Neuladen: Platte + Wand erhalten.

### Stand 24.11.2026 – Weapon Studio

Start: Kachel „Waffen“ oder `GTA Tool.exe --weapon-studio` (`Weapon Studio.lnk`). Sitzung `sessions.weapon`.
Backend `Weapons.cs`, Oberfläche `weapons.js`.

- [x] **Import**: Ordner/Dateien/Drag & Drop/RPF (Addon mit dlc.rpf)/SFTP. Erkennung über den Wurzel-Knoten der Metas:
      CWeaponInfoBlob (weapons), CWeaponComponentInfoBlob, CWeaponModelInfo__InitDataList (Archetypen: Modell ↔ txdName),
      CWeaponAnimationsSets, CPedModelInfo__PersonalityDataList. Texturen: txdName, txdName+hi, Modellname(+hi).
      Ohne weapons.meta: w_*-Modelle = Replace der GTA-Waffe. Nicht-w_-Modelle unter „Sonstige Modelle“.
- [x] **Ansicht Waffe**: Anzeigename (GXT2, AddTextEntry aus Original-Lua, eigene in labels.json), Art, Schaden, Magazin,
      Reichweite, Schüsse/min, 3D normal/Hochdetail (_hi), Aufsätze (weaponcomponents + AttachPoints), Geschoss-Modell, Lua-Code.
- [x] **Bearbeiten**: Anzeigename (legt bei Bedarf HumanNameHash an), Blender für Normal- und _hi-Modell (`mlo:blender`,
      studio 'weapon'), „Auch als Hochdetail-Modell“ (kopiert normal → _hi), Modell ersetzen, Texturen wie in den anderen Studios.
- [x] **Export**: stream, Waffen-Metas unter data/, data_file-Reihenfolge COMPONENTS → METADATA → ANIMATIONS → PED_PERSONALITY →
      WEAPONINFO, client/names.lua (AddTextEntry), optional client/test.lua `/waffe WEAPON_NAME`, LIESMICH; SFTP-Ziel, Original erhalten.
- Getestet mit `mpchristmas2/dlc.rpf` (Zielsuch-Raketenwerfer, Annäherungsmine, Schneeball): Erkennung, Anzeigename,
  Export, erneutes Öffnen + Export byte-identisch, Blender-Rundweg headless (Skalierung übernommen, 10 Waffen-Knochen erhalten),
  Oberfläche über CDP (Blender-Start mit Dummy). **Im Spiel noch ungetestet.** Waffenwerte (Schaden usw.) nur Anzeige.
- [x] **Original-GTA-Waffen laden** (Wunsch Nutzer 24.11.2026): Dialog „🔫 Original-GTA-Waffe laden“ (Startfläche, Hinzufügen,
      Übersicht). Einmaliger Katalog `%APPDATA%\GTA Tool\gta-waffen.json` (`Weapons.BuildGta`): w_*.ydr aus dem Objekt-Katalog,
      Modell → WEAPON_/COMPONENT_ aus allen *weapon*.meta der Installation, Anzeigenamen aus german/american .gxt2
      (121 Waffen, 550 Einzelteile, ~8 s). Suche nach Name/WEAPON_/Modell, Einzelteile optional, 3D-Vorschau (`weapon:gtaPreview`).
      Laden kopiert Modell, _hi, .ytd und +hi.ytd unter Originalnamen in die Sitzung (Replace).
- [x] **Texturen normal ⇄ +hi abgleichen**: Die +hi.ytd enthält dieselben Texturen in doppelter Auflösung (in der Hand sichtbar).
      Ersetzen/Löschen wirkt in beiden Dateien, wenn die Textur dort existiert; Hinzufügen in beiden; Bearbeiten im Bildprogramm
      wird nach dem Speichern per `tex:copyTo` in die Partner-Datei übernommen.
      Getestet (CDP): Katalog einlesen, Suche „Pistole“, Vorschau, Laden, Löschen von w_pi_pistol_s in beiden Dateien, copyTo.

### Stand 25.11.2026 – MLO Studio: mehrere Ordner / mehrere MLOs
- [x] **Aufgeteilte Interiors** (Wunsch Nutzer 25.11.2026): Startfläche „📁📁 Mehrere Ordner“ – Liste sammeln (➕ Ordner
      hinzufügen, Strg+Klick im Dialog geht auch), dann „Alle laden“. Übersicht: „Geladen (n)“ + „Weiteren Ordner dazuladen“ /
      „Mehrere Ordner dazuladen“. Hinzufügen bleibt beim aktuellen Interior; kommt ein neues MLO dazu, wird es angezeigt.
      Nach Hinzufügen wird der 3D-Cache geleert (fehlende Modelle können jetzt aus dem 2. Ordner kommen).
- [x] `mlo:open` reicht die Warnungen von `session.open` durch (z. B. „kommt doppelt vor“ bei gleichnamigen Dateien) + Toast.
- Export: alles zusammen in einer Resource (wie bisher, `stream` ist gemeinsam).

### Stand 25.11.2026 (2) – .zip / .rar / .7z öffnen (alle Studios)
- [x] `Session.Open` entpackt Archive (NuGet **SharpCompress** 0.50.12) in einen Temp-Ordner (`%TEMP%\gtatool_archiv_*`, wird danach gelöscht)
      und liest ihn wie einen Ordner. Enthält das Archiv nur einen Ordner, wird dieser genommen → Resource-Name bleibt (Export/Original).
      Auch Archive innerhalb eines geöffneten Ordners. Mehrteilige RAR (`name.part1.rar …`): alle Teile im selben Ordner, nur Teil 1 wird geöffnet.
      Solide RAR/7z über `ExtractAllEntries`, sonst je Eintrag (0.50 erlaubt den Reader nur bei solide/7z). Schutz vor `../`-Pfaden.
      Passwort-Archive → verständliche Meldung (nicht unterstützt). Datei-Dialoge + Startflächen-Texte um .zip/.rar/.7z ergänzt.
- Getestet (Backend direkt, MLO „moreo_cafecute“): zip, 7z, mehrteiliges RAR5, solides RAR, Ordner mit zip, zip+rar zusammen →
  jeweils 252 Objekte/27 Modelle/3 Kollisionen, Original-Resource erkannt, Dateien byte-gleich, Temp aufgeräumt. Oberfläche nicht per CDP getestet.

### Stand 25.11.2026 (3) – Vehicle Studio: Blaulicht & Extras (Einsatzfahrzeuge)
- [x] Neue Ansicht „🚨 Blaulicht & Extras“ je Fahrzeug (Baum + Aktion in der Fahrzeugansicht), Backend `Emergency.cs`.
  - **Fahrzeugtyp** Zivil / Polizei / Sheriff / Rettung / Feuerwehr / Abschlepp: `vehicleClass` (VC_EMERGENCY, Original wird in
    `einsatz.json` der Sitzung gemerkt und bei „Zivil“ wiederhergestellt) + Flags FLAG_LAW_ENFORCEMENT / FLAG_EMERGENCY_SERVICE /
    FLAG_REPORT_CRIME_IF_STANDING_ON.
  - **Blaulicht**: eigener `<Sirens>`-Eintrag in carcols.meta (Farbe links/rechts je Bone-X, Muster Doppelblitz/Wechsel/gleichzeitig/
    Rundum, optional Scheinwerfer-Wechsel), ID automatisch ab 100 (JenkHash des Modells, frei), Name `gtatool|farbe|muster|wigwag|modell`
    → Formular wird beim Wiederöffnen gefüllt. `sirenSettings` in carvariations; fehlt carvariations/carcols, wird sie angelegt.
  - **Sirenen-Ton** = `audioNameHash` (POLICE, SHERIFF, AMBULANCE, FIRETRUK …) – ändert auch den Motorsound, Original gemerkt.
  - **Extras**: Liste aus der YFT (Bones `extra_N`, 10 = `extra_ten`), „schaltbar“ = Fragment-Kind vorhanden; beim Spawnen zufällig /
    alle (FLAG_EXTRAS_ALL) / ausgewählte (`requiredExtras`); Vorschau: Auge blendet Extra inkl. Kind-Bones aus.
  - 3D-Vorschau: Blaulicht-Punkte als farbige Rauten (`vehicle.sirenMarkers`).
- [x] **Blender** (Bridge, nur bei Fahrzeugen): Bereich „Blaulicht & Extras“ – Blaulicht-Punkt am 3D-Cursor (auch gespiegelt; Parent = Teil
  unter dem Cursor, z. B. Lichtbalken), alle Blaulichter entfernen, Extra entfernen (inkl. aller Kind-Bones/Teile/Kollision),
  „Auswahl als neues Extra“ (Teil des Autos oder importiertes Mesh → Bone + Vertex-Gruppe 100 % + Kollisionsbox mit COPY_TRANSFORMS).
  Bone-Tags berechnet Sollumz aus dem Namen = GTA-Formel `ElfHash(NAME) % 0xFE8F + 0x170` (an 20 GTA-Einsatzfahrzeugen geprüft).
  Texturen neuer Teile → `texturen\` → `BlenderBridge.Apply` fügt sie in `<modell>.ytd` ein (Fehler nur als Warnung).
- Getestet: Backend mit GTA-police.yft (Polizei → Zivil hin/zurück, Export mit CARCOLS/VARIATION-data_file), Blender headless
  (Lichtbalken = Extra 1 entfernt, Würfel als Extra 1 schaltbar, 2 Blaulicht-Punkte mit richtigen Tags, keine Sollumz-Warnungen),
  Oberfläche per CDP (versteckt). **Im Spiel noch ungetestet.**
- [x] **Teile aufs Auto setzen** (Wunsch Nutzer 25.11.2026, z. B. hv_polizei: Lichtbalken/Gitter/Rufnummern sind eigene Modelle):
  Abschnitt „🧩 Teile aufs Auto setzen“ in Blaulicht & Extras. Teil wählen (Tuning-/weitere Teile aus dem Paket, eigene .yft/.ydr,
  GTA-Objekt über `props.extract`), im Szenen-Viewer (MLO-Gizmo, Auto `locked`) verschieben/drehen, Zahlenfelder + 1-cm-Knöpfe.
  „Fest einbauen“ → `vehicle:bakeParts`: Blender **-b** (ohne Fenster) mit `--attach teile.json` → `attach_parts()` importiert jedes Teil,
  setzt Lage (GTA-Quaternion), `vehicle_make_extra()` → Extra N mit Kollision; danach `blender.apply` + bei „immer dran“
  `requiredExtras` (equipApply mit `lights: null` = Blaulicht unangetastet). Teil-Texturen nur, wenn Bilddaten vorhanden; Texturen,
  die das Auto schon hat, werden nicht überschrieben. Getestet: Blender headless (2 hv-Teile → Extra 3/4 schaltbar), App per CDP.
  Offen: Greifpunkt liegt am Ursprung des Teils (bei Tuningteilen = Fahrzeugmitte), nicht in der Teilmitte.
- [x] Umlaut-Mojibake in BlenderBridge.cs/Textures.cs (Meldungen wie „verschlÃ¼sselt“) repariert.

### Stand 26.11.2026 – Blender 5.3 geprüft
- Getestet headless mit **Blender 5.3.0 + Sollumz 2.9.1** (D:\Blender): Fahrzeug, Blaulicht/Extras-Werkzeuge, Teile einbauen,
  neues Prop, neues MLO, Kleidung (.ydd), Animation (Import/Bearbeiten/Export), Einzelmodell (.ydr) – alle 8 OK, Ausgaben vom
  Backend wieder lesbar.
- **Wichtig:** Sollumz ab 2.8 braucht für .yft/.ydr/.ydd die Zusatz-Bibliothek **PyMateria** (in Blender: Add-on-Einstellungen
  von Sollumz, Lizenz von cfx.re bestätigen → installieren). Pro Blender-Version getrennt (liegt in
  `extensions\.user\user_default\sollumz\lib\pythonX.Y\site-packages`). Ohne: „Binary resource formats require PyMateria“.
  `detect.js` erkennt das jetzt (`sollumz.native`), Einstellungen/Start-Hinweis zeigen es, `requireBlender` bricht mit klarer Meldung ab.
  Bugfix nebenbei: `requireBlender` suchte Sollumz ohne Blender-Version (konnte die Sollumz einer anderen Blender-Version finden).
- Blender 5 hat `Action.fcurves` entfernt (Kurven je Slot in Channelbags) – nur die Testfunktion `test_edit` war betroffen, angepasst.

### Stand 27.11.2026 – Blender wird optional (Phase 1: Hintergrund-Funktionen ohne Blender/Sollumz)
Ziel (Nutzerwunsch): Das Tool soll ohne Blender/Sollumz auskommen. Entscheidung: **Blender bleibt optional** (nur noch für freies
Modellieren und Animationen); alles Automatische läuft im Backend (C# + CodeWalker). Reihenfolge: 1. Hintergrund-Funktionen ✔,
danach 3D-Editor im Tool, GLB/FBX-Import/Export (Sollumz-Ersatz), neues Prop/MLO ohne Blender.
- [x] **Kleidung männlich ⇄ weiblich** ohne Blender: `PedRetarget.cs` (`clothing.genderConvert`) – gleicher Ablauf wie das frühere
      `clothing_convert.py` (Skelett-Retarget über Bone-Gewichte, Körperform per Punkt-Gitter/kNN, Haut-Abstand über nächsten
      Dreieckspunkt). Alle LODs, starre Teile (Requisiten) relativ zum Ziel-Bone, Bone-Indizes per Name umgemappt, Grenzen neu.
      Vergleich mit Blender-Ergebnis (jbib_005_u, lowr_001_r): Abweichung Ø 0,005–0,02 cm, max. 0,65 mm. ~1 s statt ~9 s.
- [x] **Fahrzeug-Modell bearbeiten ohne Blender**: `VehicleEdit.cs` über CodeWalker-XML (YFT → XML → YFT), immer `.yft` + `_hi.yft`:
      `vehicle.addSirens` (Bone sirenN, Eltern = kleinste Teil-Box unter dem Punkt, sonst chassis; Tag = ElfHash(GROSS) % 0xFE8F + 0x170),
      `vehicle.removeSirens` / `vehicle.removeExtra` (Bone + Kinder-Bones, starre Modelle, Skin-Dreiecke, Physik-Kind + Kollision +
      Transform, Gruppen, Glasfenster-ItemID, Gelenke/Lichter; alle Indizes neu nummeriert),
      `vehicle.bakeParts` (Teil .ydr/.yft → eigenes Modell am neuen Bone extra_N, Shader angehängt, eingebettete Texturen → `<modell>.ytd`,
      Physik-Gruppe + Kind + Kollisionsbox; Kind-Transform = Bone-Lage − PositionOffset).
- [x] Oberfläche „🛠 Blaulicht-Punkte & Extras im Modell ändern“: Punkte **per Klick in der 3D-Ansicht** (`Viewer3D.pickPoint`,
      gelbe Marker `setPointMarkers`, gespiegelt), Liste, „Punkte einbauen“, „Alle Blaulichter entfernen“, Extras entfernen.
      Blender nur noch unter „Freies Modellieren (optional)“. „Fest einbauen“ läuft ohne Blender.
- [x] Start-Hinweis meldet nur noch fehlendes GTA; Blender/Sollumz in den Einstellungen als „optional“.
- Getestet: GTA-police (Rundweg, Extra 1 entfernen = 10 Bones, Punkte setzen, Koffer als Extra, Zählung Kinder/Kollision/Gruppen/
  Transforms je 28), App per CDP (Addon-Umwandlung, Extra entfernen, 2 Klick-Punkte → siren1/2 am Lichtbalken extra_2).
  **Im Spiel noch ungetestet.** Noch mit Blender: neues Prop/MLO, freies Modellieren, Animationen.

### Stand 15.12.2026 – Material-Maps & Texturen löschen (alle Studios)
- Neuer Knopf „🧱 Maps …“ an jeder Farbtextur (Vehicle, Clothing, Weapon, Prop, MLO): Normal, Specular, Roughness, Metallic, Displacement, Opacity.
  Backend `textures.addMaps` (`TextureMaps.cs`): Specular/Roughness/Metallic → GTA-Glanz-Map `_s` (RGB = Stärke, A = Glätte, DXT5),
  Normal → `_n` (optional Grün umdrehen), Displacement → `_h` (HeightSampler, nur Parallax-Shader), Opacity → Alpha der Farbtextur.
  Maps werden in allen Materialien eingetragen, die die Farbtextur benutzen; vorhandene, nur dort benutzte Maps werden ersetzt,
  Farbtexturen nie überschrieben (GTA nutzt die Farbtextur oft auch als SpecSampler). Kleidung: Maps eingebettet in die .ydd (alle Varianten).
- Löschen überall (`UI.deleteTextures`), auch eingebettete Texturen in .yft/.ydr/.ydd; leeres eingebettetes Wörterbuch wird entfernt.
- Getestet: police.ytd/.yft (Shader zeigen auf police_badges_n/_s), jbib_005_u.ydd (3 Materialien), GLB-Vorschau unverändert, IPC-Weg über die App.

### Stand 23.12.2026 – Zusatz-Skins für Original-Waffen, Farbe & Maps, Fehlerbehebungen (Version 0.6.0)
- [x] **Zusatz-Skins** (Wunsch Nutzer): Weapon Studio → „🎨 Zusatz-Skin für Original-Waffe“. Original bleibt, Skin ist eine eigene Komponente
      wie Rockstars VARMOD_LUXE. Backend `WeaponSkins.cs` (`weapon.skinInfo/skinCreate/skinLabel/skinDelete/skinMerge`):
  - Kopie von Modell, _hi, .ytd, +hi.ytd und Magazinen als `<modell>_<skin>`; Komponente `COMPONENT_<WAFFE>_SKIN_<NAME>` vom Typ
    `CWeaponComponentVariantModelInfo` (Magazine über ExtraComponents); Original-CWeaponInfo (neueste Fassung aus der Installation) + Eintrag am
    Bone `gun_root`. Grenzen aus den GTA-Metas: 7 AttachPoints, 12 Komponenten je Punkt. Nicht für Wurfwaffen/Geräte (98 Waffen möglich).
  - Metas immer `gtatool_skins_{weapons,components,archetypes}.meta` (Wiedererkennung). data_file: weapons = `WEAPONINFO_FILE_PATCH`.
    Zwei Resources, die dieselbe Waffe patchen, überschreiben sich → alle Skins einer Waffe in eine Resource; beim gemeinsamen Öffnen
    vereint `Consolidate` sie automatisch.
  - Export: `client/gtatool_skins.lua` (AddTextEntry, Exports `setSkin`/`getSkins`, optional Befehl `/skin`, Auswahl per KVP gemerkt).
    Wird auch in erhaltene Original-Resources übernommen (`ExportMerge`, client_script-Eintrag).
  - Waffen-Katalog `gta-waffen.json` hat jetzt eine Version (2) → wird einmalig neu eingelesen (~8 s).
- [x] **Waffen-Tönung** (`WeaponTint.cs`): Farbtexturen vieler Waffen sind fast weiß, Alpha 32–160 = Spalte der Palette `_dpal`, Zeile = Tint.
      Alpha 255 = keine Tönung (an 8 Rockstar-Skins geprüft). Skins bekommen die Standard-Tönung eingerechnet; 3D-Vorschau zeigt echte Farben.
- [x] **Farbe & Maps** (`TextureMaps.Request`): neu Farbtextur, Occlusion (in Farbe + Glanz eingerechnet, Stärke einstellbar), mehrere Bilder auf
      einmal (Zuordnung nach Dateinamen), **kachelbares Material** (Poliigon usw.: n-mal wiederholen, Kanten/Gravuren/Normal-Map der Original-Textur bleiben).
      Waffen: normale und +hi-Datei werden je in passender Größe gebaut (vorher bekam +hi die kleine Fassung).
- [x] **Fehler behoben**: Maps änderten Materialien fremder Modelle mit gleichem Texturnamen (jetzt `scope`) · Displacement stellte Waffen/Fahrzeuge/Kleidung
      auf einen Gebäude-Shader um (`ShaderUpgrade.Bound`) · Texturen mit Mipmaps bis 1×1 ließen sich nicht anzeigen/exportieren/bearbeiten (`Textures.DdsFile`) ·
      nach Backend-Absturz fehlten die GTA-Schlüssel · Sicherungen derselben Sekunde überschrieben sich · settings.json wird sicher geschrieben (.bak) ·
      Esc schloss alle Dialoge, Doppelklick führte Aktionen zweimal aus · Hinweise verdeckten Knöpfe (jetzt oben rechts) ·
      MLO: Ansicht zoomte wegen einzelner weit entfernter Objekte ins Nichts, Laden lief nach Studio-Wechsel weiter.
- Getestet: Backend + Oberfläche per CDP (alle Studios öffnen/exportieren), Lua mit nachgebauten FiveM-Funktionen. **Zusatz-Skins im Spiel noch ungetestet.**
- Testhinweis: `location.reload()` wird von `will-navigate` blockiert → App neu starten. Mit `--use-angle=swiftshader` bleibt die Grafikkarte frei.

### Stand 24.12.2026 – Live-Editor in allen Studios, Formen & Muster (Version 0.7.0)
- [x] **Live-Editor** (Wunsch Nutzer): Knopf „🎨 Live-Editor“ bei Fahrzeug (Auto, Einzelteil, Folierung), Kleidung, MLO, Prop, Waffe.
      Bilder aus dem Explorer, per Strg+V oder aus der Liste auf das Modell ziehen, an Griffen verschieben/skalieren/drehen; Text, Umfärben,
      Hintergrund entfernen, Farbe, Deckkraft, Mischen, andere Seite, Ebenen, Rückgängig.
  - `liveedit.js` = Oberfläche (`LiveEdit.open(spec)`), `live3d.js` = `LiveEngine` (malt auf der GPU in den UV-Raum der echten Textur).
    `Viewer3D.setLive` sperrt die 3D-Ansicht für die Studios, solange der Editor offen ist; `Viewer3D.keepPlace` bringt Ansicht und Kamera zurück.
  - Zwei Wege: **„In die Textur“** (überall) und **„Aufkleber“** (eigene dünne Fläche im Modell, Shader `vehicle_decal`/`decal`, Textur
    `aufkleber_<8hex>`; nur Fahrzeug, MLO, Prop). Aufkleber sind einzeln löschbar.
  - Backend `LiveEdit.cs`: `live.pixels/png/apply/stickers/removeStickers`. Unveränderte 4×4-Blöcke bleiben in allen Mipmaps bitgleich.
    Waffen und `ped_palette`-Kleidung: Palette wird für die Vorschau eingerechnet, bemalte Stellen bekommen Alpha 255 (keine Tönung).
  - „Letzte Änderung zurücknehmen“: Sicherung in `<Sitzung>/live-undo` (max. 5 Schritte).
- [x] **Formen & Muster** (Wunsch Nutzer): Leiste unter der 3D-Ansicht mit 64 Vorlagen (Streifen, Wellen & Effekte, Formen, Muster), `liveshapes.js`.
  - Vorlagen werden bei jeder Änderung neu gezeichnet (Farben, Anzahl, Dicke …, „Neu würfeln“). `band` = passt sich der Länge an, `tile` = nahtlos
    kachelbar (Naht je Muster gemessen). Neue Vorlage = ein Eintrag in `GROUPS` + Zeichenfunktion.
  - „↔ Ganze Länge“ (`LiveEngine.fullLength`) zieht ein Band über das ganze Teil und wählt Mitte/Tiefe nach der äußeren Oberfläche.
  - „Nur auf dem Lack“ (`lack` → `Sticker.PaintOnly`): Scheiben, Lampen und Innenraum bleiben frei. Andere Seite: Formen werden echt gespiegelt.
- [x] **Original-GTA-Kleidung als Replace** (`clothing.addFromGta` mit `replace`): behält Original-Name, -Nummer und -Buchstaben, zählt nicht als
      Addon (keine YMT). Auch Kleidung aus DLC-Sammlungen (`mp_m_freemode_01_male_apt01^…`) wird als Replace erkannt (`Item.Replace`).
- [x] **Eigene Kopie eines GTA-Objekts im MLO** (`mlo.ownCopy`): für ein Objekt oder alle gleichen; .ydr, .yft und einzelne Modelle aus
      Sammeldateien .ydd (`Props.SingleModel`, jetzt auch bei „GTA-Objekt als Vorlage“ im Prop Studio).
- Getestet: alle fünf Studios per CDP (Ziehen, Anpassen, Übernehmen, Schließen), Fahrzeug-Rücknahme bitgleich, 12 Texturen ohne Änderung
  außerhalb des bemalten Bereichs. **Im Spiel noch ungetestet** (vor allem Aufkleber und eigene Kopien aus .yft).

### Stand 24.12.2026 – Folierung im Live-Editor wählen und anlegen (Version 0.7.1)
- [x] Abschnitt „Folierung“ im Live-Editor (Fahrzeuge): Folien mit Vorschaubild umschalten, „Ohne Folie“, „➕ Neue Folie“ (leer), „⧉ Kopie von Folie X“,
      dazu Auswahl „Als Tuningteil“, wenn das Auto Folien als Tuningteile mitbringt (nur auswählen, nicht neu anlegen).
  - `liverySource(v)` in `vehicles.js` liefert die Folien (`spec.skins`), `switchSkin`/`rehang` in `liveedit.js` wechseln und hängen Bilder samt Verlauf um.
  - Liegen noch nicht übernommene Bilder auf der Folie, fragt das Tool: mitnehmen, erst übernehmen oder abbrechen.
  - `live:newLivery` läuft über `withUndo`, eine neue Folie lässt sich also zurücknehmen. Backend: `Livery.Create` mit `copyYtd`/`copyName`.

### Stand 25.12.2026 – Kollision im Live-Editor, Texturen aus Blender (Version 0.8.0)
- [x] **Kollision im Live-Editor** (Wunsch Nutzer; Props und MLO): Umschalter „🎨 Gestalten | 🧱 Kollision“, Knopf „🧱 Kollision einfügen“.
      Kasten, Wand, Boden, Rampe, Zylinder, Kugel, Kapsel, genaue Form; ziehen, skalieren, drehen, Material wählen, Rückgängig.
  - `livecoll.js` = Oberfläche, Backend `Collision.cs` (`collision.read/related/applyModel/applyInterior`).
  - Interior als Ganzes: Teile landen in `<mlo>_tool_extra.ybn` (lokal, bis 26.12.2026 `_col_extra`) und beim Export in `<mlo>.ybn`, siehe Stand 26.12.2026 (3).
  - **Fehler behoben**: Eingebettete Kollision wirkt im Spiel nur, wenn der Archetyp `physicsDictionary` = Modellname hat. Das hat das Tool bisher
    nie gesetzt; `EnsureArchetypes` holt es beim Export nach.
- [x] **Texturen aus Blender übernehmen** (Wunsch Nutzer; Fahrzeug, Kleidung, MLO, Prop, Waffe): bemalt (auch ungespeichert), Datei in einem anderen
      Programm überschrieben, anderes Bild am Material, neues Material mit Bild.
  - Brücke: `remember_textures` (Stand beim Öffnen) → `find_changed_textures` → `<export>/bilder` + `bilder.json`. Sollumz bekommt beim Export nur
    Namensverweise, weil es selbst nur DDS schreibt und Gemaltes verliert.
  - Backend `BlenderTextures.cs`: gleiche Textur → in jeder .ytd ersetzt, in der sie liegt (auch „+hi“, Größenverhältnis bleibt); eingebettete bleiben
    eingebettet; neue kommen in die .ytd der bisherigen Textur, sonst in die erste, sonst ins Modell. Kleidung und Folierungen behalten ihren Namen.
  - **Fehler behoben**: Eingebettete Texturen mit Großbuchstaben im Namen gingen beim Weg über Blender verloren · Kam etwas aus Blender zurück, während
    ein anderes Studio offen war, las das Studio die falschen Dateien ein (`…:analyze` benutzt jetzt die eigene Sitzung) · Blender direkt nach
    „Speichern & zurück“ geschlossen → letzte Änderung konnte verloren gehen.
- Test ohne Fenster: `--auto-export --test-textures paint[:name]|disk:<bild>|swap:<bild>|newmat:<bild>`. Alle fünf Studios auch über die App geprüft.
  Poliigon-Add-on bringt Blender beim Beenden im Hintergrund zum Absturz (unabhängig vom Tool). **Im Spiel noch ungetestet.**
- Korrekturen an CodeWalker (Submodul des Originals) stehen in `scripts/patch-codewalker.js` und werden bei jedem Backend-Build eingespielt, damit sie auch im
  Release auf GitHub enthalten sind. Eigene Änderungen direkt in `vendor/CodeWalker` gehen dort verloren.

### Stand 25.12.2026 (2) – Gebäude begehbar machen (MLO Studio, noch ohne Versionsnummer)
- [x] **„🚪 Gebäude begehbar machen“** (hieß zuerst „Wohnwagen begehbar machen“, Häuser siehe Stand 26.12.2026) (Wunsch Nutzer: Wohnwagen auf der Karte wählen, das Tool macht ihn begehbar, ohne Möbel):
      Karte mit Punkten (Wohnwagen 38, Hütten & Baucontainer 180, Container 2 767) → 3D-Umgebung mit Türvorschlag → „Begehbar machen“.
      Andere Stelle: im 3D-Bild auf die Wand klicken. Leere Kartenstelle anklicken = dort umsehen und selbst etwas auswählen.
  - Ergebnis: Türöffnung im Original-Modell, Tür (Original ausgeschnitten / GTA-Tür / offen), Raum mit Boden, Wänden, Decke, Portal, Kollision, Licht,
    bei Bedarf Stufen, auf Wunsch durchsichtige Fenster. Anpassen (Möbel bleiben am Platz), Wieder zumachen, mehrere je Paket.
  - Oberfläche: `walkin.js` (Dialog), `mlo.js` (`walkDialog`, `walkRemove`), `viewer3d.js` (`mapPins`, `worldPick`, `worldMark`, `worldView`).
    `S.viewerBusy`: solange ein Dialog das 3D-Fenster benutzt, zeichnet das Studio nicht hinein.
  - Backend `walkin.spots/look/fit/build/remove/list`: `WalkIn.cs` (Fundstellen, Türen/Fenster an der Textur erkennen, Raum per Strahlen einmessen;
    `KnownDoors` = modellierte Türen ohne eigene Textur, z. B. `prop_portacabin01`), `WalkInCut.cs` (Modell und Kollision exakt aufschneiden),
    `WalkInBuild.cs` (Ablauf, YMAP/Kollision der Karte anpassen), `WalkInShell.cs` (Innenraum, Tür, Stufen).
  - **Dateien im Paket**: `<name>.ytyp` (Interior + Archetypen von `_a1…`, `_door`, `_stufen`), `_shell.ydr`, `<name>.ybn`, `_milo_.ymap`, `_manifest.ymf`, `_aussen.ymap` (aufgeschnittene
    Außenteile) und die geöffnete Karten-Kollision (.ybn). Original-Karten (.ymap) werden seit dem Umbau vom 26.12.2026 nicht mehr geschrieben, siehe unten.
  - Pläne liegen in `<Sitzung>/begehbar`, unveränderte Karten-Dateien in `begehbar/basis`. Alle Pläne eines Pakets werden immer zusammen neu gebaut.
    Nach dem Schließen lässt sich ein exportiertes Paket normal weiterbearbeiten, Tür und Raum aber nicht mehr verschieben.
  - Grenzen: große Kartenstücke (Gelände, Straßen, Häuserblöcke) lassen sich nicht aufschneiden; jeder Raum ist ein Quader mit waagerechtem Boden (seit 0.13.0 gehen mehrere Räume, auch gedreht).
- [x] **Portale nach draußen** zeigen jetzt wie bei GTA aus dem Raum hinaus (1 530 von 1 656 Original-Portalen), gilt auch für „Neues Interior“.
- [x] **Export**: selbst erstellte Interiors bekommen `data_file 'DLC_ITYP_REQUEST' 'stream/<name>.ytyp'` im fxmanifest.
- [x] Vorschau im MLO Studio zeigt auch Texturen, die nur in GTA liegen (`mlo.gtaYtds`, nur zum Ansehen).
- Getestet: 11 verschiedene Wohnwagen, Container und Hütten gebaut und gerendert (Blender), Kollision fern der Tür höchstens 4 mm neben dem Original (Rundung),
  YMAP am Beispiel bis auf das eine Objekt gleich, zweimal bauen = gleiche Dateien, zwei Wagen in einem Paket, zumachen = Ausgangszustand, eigene Karten-Datei im
  Paket bleibt erhalten, kompletter Ablauf über die App. **Im Spiel noch ungetestet.**

### Stand 26.12.2026 – Häuser automatisch begehbar machen
- [x] Menüpunkt heißt „🚪 Gebäude begehbar machen“ (Wunsch Nutzer), Karte zeigt jetzt auch **Häuser** (rote Punkte, 493 Stück). Namen: `haus_1`, `wohnwagen_1`, `huette_1`, `container_1`.
- [x] **Häuserliste** `backend/GtaBackend/gebaeude.json` (in die Exe eingebettet): 438 geprüfte Häuser mit bis zu 3 Türen im Modellraum
      `[x, y, z, dirx, diry, Breite, Höhe, Art]` (0 = Tür-Textur, 1 = türgroße Glas-/Sammelfläche, 2 = freie Wand → GTA-Tür). Entstanden aus einer Durchsuchung
      von 2 346 Gebäuden der Karte, alle Treffer als Bild angesehen. Häuser ohne Eintrag gehen auch: im 3D-Bild anklicken, dann sucht `DoorSpots` live.
  - `WalkInHouse.cs`: `DoorSpots` (Türstellen suchen und bewerten), `Standing` (kann man davor stehen; `Footing`: abgestellte Dinge zählen nicht als Boden),
    `Largest` (größtes Rechteck im Grundriss – Dachüberstände, Veranden, L-Formen), `WallSpots`, `Share` (Wände gehören zum gewählten Haus), `Existing`.
  - Raum höchstens 28 × 16 m und 2,7 m hoch, ein leerer Raum auf der Türebene; Lampen je nach Größe in mehreren Reihen.
  - Hat GTA dort schon ein eigenes Interior (Läden, Sheriff, Trevors Wohnwagen …), kommt eine Warnung; solche Türen stehen nicht in der Liste.
  - Lose oder fehlende Tür (`noLeaf` aus `walkin.fit`): Oberfläche nimmt von selbst eine GTA-Tür.
- [x] **Kollision vor der Tür** (`InFront`, `Cut.Upright`): GTA-Kollision steht bei Häusern oft 25 cm vor der sichtbaren Wand. Dort werden bis 60 cm vor der Tür nur
      senkrechte Flächen entfernt, Boden und Stufen bleiben.
- [x] **Doppeltüren** (Wunsch Nutzer): Haken „Doppeltür (zwei Flügel)“ im Dialog, bei erkannten Doppeltüren von selbst gesetzt.
  - `Opening.Double`; `WalkInHouse.Doubles` erkennt ein breites Türbild oder zwei Flügel nebeneinander und nimmt die ganze Öffnung, wenn der Raum dahinter breit genug ist.
  - Originaltür: `MakeDoor` teilt die Türfläche in der Mitte → `<name>_door.ydr` und `<name>_door2.ydr`, Scharniere außen, beide am selben Portal.
  - GTA-Tür: `GtaLeaves` nimmt das Gegenstück (`PartnerOf`: `…_l` ↔ `…_r`), sonst zweimal dasselbe Modell, eins umgedreht. Das Scharnier richtet sich nach dem
    Modell – damit stimmt „links/rechts“ jetzt auch bei einzelnen GTA-Türen, deren Scharnier rechts sitzt.
  - `OneLeaf`: breite Türbilder mit nur einem Flügel (teils mit Seitenfenstern) bleiben eine einzelne Tür. Überlappende Vorschläge an langen Glasfronten fallen weg.
  - „Neues Interior“: Haken „Doppeltür am Eingang“ (`--double 1`), in Blender Knopf „Doppeltür einfügen“ (auf Wunsch gleich mit passendem Portal).
- [x] Schneller: Raster `Tris` für alle Messstrahlen (etwa 12-mal), Archiv-Verzeichnis und Karten-Dateien im Zwischenspeicher.
- Getestet: über 60 Häuser und Wohnwagen gebaut und die Kollision mit Strahlen geprüft (Tür frei, Boden, Wände, Decke), Wohnwagen und Container
  gegen die alten Messwerte verglichen, Klick auf die Wand (auch oben), zwei Gebäude in einem Paket, Export und Zumachen in der fertig gebauten Version.
  Doppeltüren: alle 164 erkannten als Bild angesehen, 58 Häuser gebaut und Durchgang geprüft, 78 Wohnwagen/Hütten/Container unverändert. **Im Spiel noch ungetestet.**

### Stand 26.12.2026 (2) – Keine umgeschriebenen Original-Karten mehr
- **Anlass**: Resource „Weaponcontainer“ (Container am Flughafen) enthielt `ap1_01_a_strm_18.ymap` und `hei_ap1_01_a_strm_18.ymap` als umgeschriebene Originale. Spieler stürzten beim
  Laden des Flughafens ab (GTA5_b3889.exe+93AFD7). **Die umgeschriebenen Karten waren NICHT die Ursache**, sondern die fehlende `_manifest.ymf` – siehe Stand 26.12.2026 (3).
  Der Umbau bleibt trotzdem: Umgeschriebene Originale vertragen sich nicht mit anderen Resources und GTA-Updates. **Regel: Original-YMAPs werden nur gelesen.**
- [x] `OwnMap.cs`: eigene Karte `<name>_aussen.ymap` (parent 0, flags 0, contentFlags 1; Objekte ORPHANHD, parentIndex -1, flags 1572864, Lage/Drehung roh vom Original,
      auch Tönung und Erweiterungen). `lodDist` 250, bei Originalen mit größerer Sichtweite deren Wert – sonst Lücke in der Ferne.
- [x] **Ausblenden per Skript**: `CreateModelHide`/`RemoveModelHide` in `client.lua`; hat die Resource schon eine, dann `gta_tool_ausblenden.lua` (vorhandene Einträge bleiben).
      Umkreis 2 m, kleiner (`r = …`), wenn ein gleiches Modell danebensteht, das bleiben soll. Liste in der Sitzung: `ausblenden.json`. `ExportMerge` lässt das Skript durch.
- [x] **Bereiche** rechnet `OwnMap.SetExtents` statt `YmapFile.CalcExtents` (kennt die Modelle nicht): Objekte ± Modellgröße (unbekannt ± 10 m), Laden ± (lodDist + 20 m). Auch `Mlo.SetPlacement`.
- [x] Fehler nebenbei gefunden: `_milo.ymap` hatte bisher den **Kartennamen 0** (CodeWalker nimmt `Name`, das war leer) und einen Objektbereich ohne Ausdehnung.
- [x] `MapCheck.cs` – **Prüfung vor jedem Export** (alle Studios, sobald eine .ymap dabei ist): erst Zwischenordner, dann prüfen, dann ans Ziel. Abbruch bei: Name wie eine Original-Karte
      (mit/ohne `hei_`, Liste aller 7 576 Namen in `gta-karten.json`, neu nach GTA-Update), parentIndex ohne parent, lodLevel HD ohne parentIndex, eigener Archetyp ohne .ytyp
      oder ohne DLC_ITYP_REQUEST. Karten aus einer geöffneten fremden Resource gehen unverändert durch (Hash beim Öffnen in `index.json`), nur Warnung.
      `SetPlacement` weigert sich, eine Karte mit Original-Namen zu ändern.
- [x] **Alte Exporte umwandeln** (`mlo.oldMaps`/`mlo.convertMaps`): beim Öffnen und vor dem Export mit Rückfrage. Erkennung am Fingerabdruck (nur `<name>_aN` an gleicher Stelle,
      Objekte genau 150 m tiefer) oder `author 'GTA Tool'`. Nur gedrehte Objekte, LOD-Modelle und Interiors in Original-Karten lassen sich nicht umwandeln.
- Objekte, die es nur in der Einzelspieler-Fassung einer Karte gibt (nicht in der `hei_`-Fassung, die FiveM lädt), kommen nicht in die eigene Karte.
- Weiter im Paket: geöffnete **Kollisions-Dateien (.ybn)** der Karte unter Original-Namen – ohne sie läuft man gegen die alte Wand.
- Getestet: „Weaponcontainer“ mit dem alten Stand nachgebaut, umgewandelt und neu gebaut (gleiches Ergebnis, zurückgelesen), 19 Häuser alt gegen neu Objekt für Objekt verglichen,
  zweites und drittes Gebäude in einer schon exportierten Resource, fremde Resource, alle Abbruch-Prüfungen, Ablauf in der App. **Im Spiel noch ungetestet.**

### Stand 26.12.2026 (3) – `_manifest.ymf` und lokale Interior-Kollision (Ursache des Absturzes)
- **Ursache von GTA5_b3889.exe+93AFD7**: Im Export fehlte `stream/_manifest.ymf`. Ohne sie wird die Innenraum-ymap nicht als Innenraum angemeldet, GTA findet beim Laden keinen
  CInteriorProxy und stürzt ab. Mit der Datei läuft der Weaponcontainer (vom Nutzer im Spiel getestet, mit einer von Hand ergänzten Datei).
- [x] `PackManifest.cs`: ein gemeinsames Manifest je Paket. `imapDependencies_2` (Innenraum-ymap mit INTERIOR_DATA, `_aussen` mit leeren Flags, nur wenn die Datei da ist),
      `itypDependencies_2` (dazu die ytyps benutzter GTA-Objekte), `Interiors` → Bounds. Vorhandene Manifeste (PSO, RBF, XML-Text) werden ergänzt, nie gelöscht oder verdoppelt.
      Für den Weaponcontainer Byte für Byte gleich der Vorlage. Archetyp → ytyp steht in `gta-ytyps.json` neben dem Welt-Index (baut sich selbst).
      CodeWalkers `YmfFile` liest `manifestFlags` an falscher Stelle (immer 0) → Flags über die XML-Ansicht lesen. `XmlPso` unterscheidet Groß/Klein → Namen klein schreiben.
- [x] **Namen**: Innenraum-ymap `<name>_milo_.ymap`, CMapData.name = Dateiname. Kollision `<name>.ybn` in **lokalen Koordinaten**, `physicsDictionary` = `<name>`.
      So ist es in den Originalen (394 Interiors in den Manifesten: alle haben ein gleichnamiges Bound; 60 geprüfte Kollisionen sind alle lokal; alle 524 MLO-Archetypen haben physicsDictionary).
- [x] `MloPack.cs`: `Upgrade` stellt beim Öffnen alte Tool-Pakete um (`_milo` → `_milo_`, `_col.ybn` → lokale `<name>.ybn`, `_col_extra` → `_tool_extra`) und sagt es dem Nutzer.
      `Finish` baut beim Export die Teile aus dem Live-Editor in `<name>.ybn` ein; die einzeln bearbeitbare Fassung liegt in `<resource>/gta_tool/` (wird nicht gestreamt).
      Unveränderte Teile → die fertige Datei wird genau so weitergegeben, sonst rundet CodeWalker die Punkte bei jedem Export neu.
      Fremde Interiors ohne lokale `<name>.ybn` bekommen weiter eine eigene `<name>_col_extra.ybn` in Weltkoordinaten.
- [x] `MapCheck.CheckInteriors` – Abbruch, wenn: Innenraum-ymap nicht mit INTERIOR_DATA im Manifest, CMapData.name ≠ Dateiname, .ybn aus Bounds fehlt oder nicht lokal,
      geschriebenes Manifest zurückgelesen (`YmfFile`) abweicht. Unveränderte fremde Karten: nur Warnung.
- [x] Nach dem Hochladen per SFTP warnt der Ergebnis-Dialog, wenn auf dem Server noch alte .ymap/.ytyp/.ybn liegen, die nicht zum Export gehören (sonst steht das Interior doppelt).
- Bekannt: Interiors aus Blender haben in der Kollision noch keine Raumnummern (die Originale schon). „Gebäude begehbar machen“ setzt sie.
- Getestet: neu gebaut, alter Export umgestellt (gleiches Ergebnis), mehrere MLOs/Resources, fremde Manifeste, alle Abbruch-Prüfungen, Tür versetzt (Möbel und Kollision bleiben stehen),
  Interior aus Blender (headless), Häuser alt gegen neu, Ablauf in der App. **Vom Tool selbst exportierte Pakete sind im Spiel noch ungetestet.**

### Stand 26.12.2026 (4) – Hochhäuser und große Gebäude mit Treppe (Version 0.9.0)
- [x] `WalkInFloors.cs`: bis zu 10 Etagen. Jede Etage ist ein eigener Raum und ein eigenes Modell (`_e2` …), dazwischen liegen waagerechte Portale. Treppenhaus mit zwei Läufen in einer Ecke.
      `walkin.fit` bekommt `floors` (0 = Vorschlag, höchstens 3), den von Hand geänderten Raum und die Fenster; liefert `levels`, `stairs`, `maxFloors` (auch Etagen, die nur mit niedrigeren Räumen passen).
- [x] Oberfläche: Auswahl „Etagen“, alle Etagen (lila) und das Treppenhaus (gelb) im 3D-Bild. Kartengruppe „Hochhäuser & große Gebäude“ = ab drei Etagen (9. Wert der ersten Tür in `gebaeude.json`).
- [x] Große Kartenstücke ab 25 m Höhe dürfen bis 130 m breit sein (`Ent.Big`). Fenster, die mehr als 1,5 m vor der Raumwand liegen, bleiben zu (sonst entsteht ein langer Schacht).
- Häuserliste erweitert: alle Gebäude ab 8 m Höhe vermessen (vorher nur bis 22 m Höhe und 40 m Breite).
- Getestet: Treppen in der Kollision von unten bis oben „abgelaufen“ (Stufenhöhe, Kopffreiheit, Löcher im Boden), Bilder aus Blender, Ablauf in der App. **Im Spiel noch ungetestet.**

### Stand 26.12.2026 (5) – Animal Studio (Version 0.10.0)
- Start: Kachel „Tiere“ oder `GTA Tool.exe --animal-studio` (`Animal Studio.lnk`). Sitzung `sessions.animal`.
- [x] Neuer Bereich „Tiere“: `Animals.cs` (Vorlagen, Analyse, Export), `AnimalShape.cs` (Teile zusammenlegen, umbenennen, Größe), `tiere.json` (32 GTA-Tiere mit peds.meta-Eintrag im Klartext), `animals.js`, `animal:*` in `main.js`.
- Ein Tier = `.yft` (Skelett, Ragdoll), `.ydd`, `.ytd`, `.ymt` + Eintrag in `data/peds.meta`. Hunde & Co. liegen in GTA in Einzelteilen: als neues Tier zu einer Datei vereint (`IsStreamedGfx=false`), als Ersatz bleiben es Einzelteile (`a_c_husky^head_000_r.ydd`).
- Eigene Animationen: `creatures@<name>@move.ycd` + `data/clip_sets.xml` (`CLIP_SETS_FILE`); `fallbackId` = Clip-Set des GTA-Tieres, fehlende Clips kommen von dort. Nötig bei geänderter Größe, Tempo oder Blender-Bearbeitung. Export verlangt Stehen, Laufen und Rennen; „Fehlende Animationen ergänzen“ holt sie vom GTA-Tier.
- Größe: Modell, Skelett, Ragdoll (Masse k³, Trägheit k⁵) und Positionsspuren der Animationen zusammen. `PedCapsuleName` bleibt, einstellbar unter „Verhalten“.
- Blender-Brücke `--animal`: „3D-Datei laden“, „Einpassen“, „Umdrehen“, „Zum Tier machen“ (Gewichte vom GTA-Tier, alle Bilder in eine Textur, Fern-Modelle, GTA-Material `ped.sps`). Nur umgeformt: Fern-Modelle werden beim Export neu erzeugt.
- Fellfarben: `head_diff_000_a/b/c`, das Spiel würfelt. Nach „Zum Tier machen“ werden alle angeglichen, sonst über den Knopf oder im Live-Editor.
- Behoben (auch für Personen-Animationen): Sollumz liest Drehungen mit fünf Kanälen falsch → werden vor Blender ausgerechnet. Teilen sich Clips eine Animation, bekommt der bearbeitete eine eigene. Tempo geht jetzt auch bei Clips aus mehreren Animationen.
- Getestet: alle 32 Tiere angelegt, Größe/Umbenennen/Export/Wiederöffnen, Blender ohne Fenster, Oberfläche. **Im Spiel noch ungetestet**, vor allem `CLIP_SETS_FILE` (eigene Animationen).

### Stand 26.12.2026 (6) – Standardeinrichtungen und neuer Editor zum Platzieren (Version 0.10.0)
- [x] `Furnish.cs` + `einrichtung.json` (12 Vorlagen): misst den Raum aus der Kollision aus, stellt GTA-Möbel in Gruppen auf, hält Türen, Treppen und Wege frei. Möbel tragen GUIDs `0x6A7Bxxxx` – nur diese werden ersetzt oder ausgeräumt.
- Bei Rockstar-Interiors liegt die Raumbox oft um den Nullpunkt des Raums. `RoomBox` nimmt deshalb die Kollision mit der Raumnummer, sonst die Portale.
- [x] Oberfläche: „🛋 Einrichten“ im MLO Studio, eine Auswahl je Etage bei „Gebäude begehbar“ (`Plan.Furniture`). Neubau ohne Änderung an Raum/Auswahl fasst die Möbel nicht an.
- Behoben: Beim Neubau blieb der Raum eingefügter Objekte nicht erhalten (falsche Etage bei geänderter Raumhöhe) → `MloCreate.RoomFor`.
- [x] `placer.js` + Abschnitt „Platzieren“ in `viewer3d.js`: gemeinsamer Editor für Teile am Auto und Objekte im Interior; Ziehen auch in der Welt-Platzierung. Haftet an Boden/Wand/Karosserie, Raster, Winkel, Magnet,
      Mehrfachauswahl, Rückgängig, Tasten, „Decke weg“, Vollbild. Was auf einem Möbel steht, kommt beim Schieben mit.
- Rückgängig im MLO: `main.js` merkt sich die YTYP vor jeder Änderung (60 Schritte); ändert etwas anderes die Datei, verfallen die Stände.
- Behoben: zwei schnelle Neuaufbauten der Ansicht hängten sie doppelt ein (`renderNo`).
- Getestet: Einrichtungen in eigenen und GTA-Interiors, Bilder von oben, Bedienung mit echter Maus in der App (ohne Fenster). **Im Spiel noch ungetestet.**

### Stand 26.12.2026 (7) – Felgen Studio (Version 0.10.0)
- Start: Kachel „Felgen & Reifen“ oder `GTA Tool.exe --wheel-studio` (`Wheel Studio.lnk`). Sitzung `sessions.wheel`.
- [x] `Wheels.cs` (Lesen, Bauen, GTA-Katalog, carcols, Export), `wheelgen.js` (Felgen- und Reifenform), `wheeltex.js` (Flanke, Profil, Farbtafel), `wheelload.js` (GLB/FBX/OBJ/STL), `wheels.js` (Oberfläche), `wheel:*` in `main.js`.
- Felge = `.ydr`, 1 m Durchmesser, Achse X, Außenseite −X, Shader `vehicle_tire`, 3 Detailstufen. `matDiffuseColor` 4 = Felgenfarbe aus der Werkstatt, 5 = Farbe der Textur. `rimRadius` in der carcols = Innenradius des Reifens.
- Jede Felge ist ein Satz Regler („Rezept“) in `felgen.json`: `neu` (Regler), `vorlage` (GTA/Download, `felgen/<name>/quelle.felge`), `modell` (3D-Datei). Die `.ydr` wird 0,9 s nach der letzten Änderung neu gebaut. Rezepte und Vorlagen gehen beim Export mit, damit alles wieder bearbeitbar ist.
- Eigener Reifen auf einer Vorlage: Reifen-Dreiecke werden erkannt (`findTire`) und ersetzt. Bringt die Vorlage gleichnamige Texturen mit, weicht `prefix()` auf `_v2` aus.
- Zusätzliche Felgen: Eintrag in `data/felgen/carcols.meta` (Motorrad: vorn und hinten), Namen per `felgen.lua`. Ersetzen = gleicher Dateiname wie die GTA-Felge, kein Eintrag.
- Blender: das Ergebnis wird zur neuen Vorlage, die Regler beginnen darauf neu.
- Getestet: 30 GTA-Felgen verlustfrei gelesen/geschrieben, alle Formen und Profile angesehen, Ersetzen/Zusätzlich, 3D-Modell (OBJ), Umbenennen, Duplizieren, Löschen, Export und Wiederöffnen, Blender ohne Fenster. **Im Spiel noch ungetestet.** Offen: Vorschau am Auto.

### Stand 26.12.2026 (8) – Neues Design, Scheinwerfer & Lichter (Version 0.11.0)
- [x] Design: feste Leiste links (`#rail`, `data-goto`), Startseite mit Titelbild `hero.jpg` (lokal mit SDXL erzeugt), eigene Farbe je Studio (`[data-studio]` in `styles.css`), Punkt in der Leiste bei nicht exportierten Änderungen (`App.markDirty`).
- [x] `icons.js` ersetzt Emojis im Text automatisch durch Lucide-Symbole (Lizenz: `vendor/lucide-LICENSE.txt`). Neue Emojis brauchen dort einen Eintrag, sonst bleibt das Emoji stehen.
- [x] Leistung: Schatten werden nur bei Szenenänderung gerechnet, die 3D-Schleife ruht, wenn die Ansicht nicht zu sehen ist, Texturen werden beim Wechsel freigegeben, 3D-Lader der Felgen kommen erst bei Bedarf, GTA-Schlüssel laden gleich beim Start. `PublishReadyToRun` brachte nichts und ist wieder draußen.
- [x] Vehicle Studio „💡 Scheinwerfer & Lichter“: `VehicleLights.cs`, `vehiclelamps.js`, Abschnitt „Lichtpunkte“ in `viewer3d.js`.
  - Lichtkegel, Auspuffflammen, Neon und Insassen hängen an Bones (`headlight_l`, `exhaust`, `neon_l`, `seat_dside_f` …). Fehlen sie oder liegen sie mittig, passt das Licht nicht.
  - Die richtige Stelle kommt aus den Lampengläsern: Shader `vehicle_lightsemissive`, Licht-Nummer im Alpha der Vertexfarbe (1/2 Scheinwerfer, 3/4 Rücklicht …). Liegt bei fünf GTA-Fahrzeugen meist wenige Zentimeter neben Rockstars Punkt (Bus-Scheinwerfer 11 cm).
  - Hängt am Bone ein Teil des Autos (Netz oder Kollision), behält das Teil den alten Bone als `<name>_teil`, und der Punkt wird neu angelegt. Kinder eines verschobenen Bones bleiben an ihrem Platz.
  - Lichtfarbe, Reichweite, Breite: `<Lights>` in der `carcols.meta`, verknüpft über `lightSettings` in der `carvariations.meta`. Freie Nummern 214–254 (GTA belegt bis 213), Startnummer aus dem Modellnamen. Nur mit eigenen Metas, nicht bei Replace.
  - Getestet mit GTA-Autos: Punkte setzen, entfernen, anlegen, ziehen, rückgängig, `_hi`-Modell, Export. **Im Spiel noch ungetestet.**

### Stand 26.12.2026 (9) – Insel Studio (Version 0.11.0)
- Start: Kachel „Inseln“ oder `GTA Tool.exe --island-studio`. Sitzung `sessions.island`.
- [x] `islandgen.js` (Form, Farben, Bewuchs aus Reglern und Zufallszahl), `islands.js` (Oberfläche, Karte), `Islands.cs` (Gelände, Kollision, Karte, Export), Bodentexturen in `app/renderer/insel/` (lokal mit SDXL erzeugt).
- Gelände: Shader `terrain_cb_w_4lyr`, vier Lagen in der Reihenfolge Strand, Wiese, Fels, Waldboden, gemischt über die Vertexfarben.
- Getestet: Vorlagen angesehen, Platz auf der Karte wählen und ziehen, Platzprüfung, Bereich verlassen und zurück. **Im Spiel noch ungetestet.** Auf der Minimap erscheint nur ein Symbol, keine gezeichnete Insel.

### Stand 26.12.2026 (10) – Tattoo Studio und Hair Studio (Version 0.11.0)
- Start: Kacheln „Tattoos“ und „Haare & Bärte“ oder `--tattoo-studio` / `--hair-studio`. Sitzungen `sessions.tattoo`, `sessions.hair`.
- [x] Backend: `Skin.cs` (GTA-Katalog, Bilder, Körper, Frisur lesen und formen, Overlay-Dateien schreiben), `SkinPack.cs` (Öffnen, Speichern, Export). Oberfläche: `skinview.js` (Körper, Haut- und Haarmaterial, für beide Studios), `tattoodraw.js` (Zeichentisch, Ebenen), `tattoos.js`, `hair.js`. 32 Motive in `app/renderer/tattoo/` (lokal mit SDXL erzeugt, freigestellt).
- Platz auf der Haut: zweiter UV-Kanal, je Körperbereich eine Kachel (Oberkörper 0, Kopf −2, linker Arm −4, rechter Arm −6, linkes Bein −8, rechtes Bein −10). `uvPos` = Mitte (y nach oben), `scale` = **halbe** Größe, `rotation` gegen den Uhrzeigersinn, negatives `scale x` = gespiegelt. Die Größe in cm rechnet `measure()` in `skinview.js` aus dem Modell aus (gewichteter Median).
- Neue Tattoos: `<sammlung>_overlays.xml` (`PED_OVERLAY_FILE`), `shop_tattoo.meta` (`TATTOO_SHOP_DLC_FILE`), je Bild eine `.ytd`. Der Sammlungsname muss wie die XML-Datei heißen. Listen für Tattoo-Scripte in `anbindung/`.
- Originale ersetzen = gleicher `.ytd`-Name. Bärte und Augenbrauen haben oft drei Bilder (Farbe, `_n`, `_s`). `Skin.WriteReplace` schreibt Relief und Glanz glatt mit.
- Bärte und Augenbrauen nutzen den ersten UV-Kanal des Kopfes. Als neues Overlay werden sie mit `SkinView.faceToHead` auf den zweiten umgerechnet. Das Bild ist eine Maske (Grün = Helligkeit), die Farbe kommt aus der Haarfarbe.
- Haar-Texturen: Grün = Helligkeit, Rot = Strähnen, Vertexfarbe Grün 0,5 = normal. Das letzte kleine Teil vieler Frisuren ist eine Hülle, die in der Vorschau ausgeblendet ist (`helperOf`). Wofür GTA sie nutzt, ist nicht geklärt. Sie bleibt in der Datei.
- Frisuren formen: Die Punkte werden in der App verändert und mit `skin.reshape` geschrieben, immer von der Kopie in `form-basis/` aus. So lässt sich auch Abgeschnittenes zurückholen. Gröbere Detailstufen folgen den nächsten Punkten.
- Die 64 Haarfarben sind Näherungswerte, es gibt in den Spieldateien keine lesbare Tabelle dafür.
- Test-Befehle im Export: `/tattoo`, `/frisur`, `/bart`, `/haarfarbe`.
- Getestet: alle 23 Schnellplätze bei Mann und Frau angesehen, Zeichnen, Ziehen, Rückgängig, Export, Wiederöffnen mit und ohne Notizen, Frisuren formen/schneiden/kopieren/ersetzen, Bart, Brauen und Haaransatz malen. **Im Spiel noch ungetestet**, vor allem: Einfärben neuer Haaransätze durch die Haarfarbe.

### Stand 27.12.2026 (11) – Server-Check (Version 0.12.0)
- Start: Kachel „Server-Check“ oder `--check-studio`. Keine Sitzung: gearbeitet wird direkt im gewählten Ordner. Prüfen liest nur.
- [x] `ServerCheck.cs` (Suche), `ServerFix.cs` (Reparaturen, Sicherung, Rückgängig), `servercheck.js` (Oberfläche), Handler `check:*` in `main.js`.
- Größe = Speicher im Spiel aus dem RSC7-Kopf, gerechnet wie im FiveM-Server (`ResourceStreamComponent.cpp`, meldet ab 16/32/48/64 MiB). Hinweis ab 16, Prüfen ab 32, Wichtig ab 48.
- Resources werden wie bei FiveM gesucht: nur Ordner in [Klammern] werden weiter durchsucht. Aus der `server.cfg` werden nur ensure/start/stop/exec gelesen (dort stehen Schlüssel und Passwörter). Probleme in nicht gestarteten Resources sind nur Hinweise.
- `_manifest.ymf` darf mehrfach vorkommen. Fehlendes `DLC_ITYP_REQUEST` wird nicht gemeldet, wenn eine `_manifest.ymf` da ist oder die Liste aus GTA stammt (gekaufte MLOs laufen so).
- Verkleinern: unkomprimierte Texturen erst packen (DXT1/DXT5), dann die jeweils größte Textur halbieren, indem die erste Mip-Stufe wegfällt.
- Neue Nummern: Tuning ab 2000, Blaulicht 40–255. `kitName` und `carvariations.meta` ändern sich mit.
- Sicherung: `GTA-Tool-Sicherung/<Zeit>/` neben dem obersten Ordner „resources“, nie darin. Rückgängig immer von der neuesten Reparatur aus.
- SFTP: Auswahl wird geladen, repariert und mit `sftp.upload` zurückgeschickt (nur Geändertes, Herausgenommenes wird auch dort gelöscht).
- Getestet: DEV-Server (nur gelesen), nachgebauter Server mit eingebauten Fehlern, alle Reparaturen und Rückgängig (danach Byte für Byte gleich), SFTP gegen einen lokalen Testserver. **Verkleinerte Dateien im Spiel noch ungetestet.**

### Stand 27.12.2026 (12) – Ganze Häuser mit mehreren Räumen (Version 0.13.0)
- Wunsch Nutzer: verwinkelte Häuser richtig berechnen, Form anpassen, mehrere Räume.
- [x] Backend: `WalkInRooms.cs` (Grundriss messen, Räume suchen, Kanten einrasten, Verbindungen), Befehl `walkin.shape`. Oberfläche: `walkplan.js` (Grundriss als SVG), Räume und Verbindungen in `walkin.js`.
- Räume: je Etage ein Hauptraum (`e0`, `e1` … mit Haustür und Treppe) und bis zu 12 weitere (`Extra`, `r1` …, Datei `<name>_r1.ydr`). `Turn` dreht einen Raum in Grad um den Nullpunkt der Haustür.
- Verbindungen (`Link`): offen, durchgang, tuer, wand. Räume bis 1 m Abstand werden verbunden, schräge Übergänge als Keil. Standard-Zimmertür ist `v_ilev_ra_door3`.
- Der Grundriss ist ein Raster von 0,3 m. Räume mit weniger als 2,1 m Höhe werden nicht vorgeschlagen, ab vier Etagen nur im Erdgeschoss.
- `walkin.fit` mit `keep` lässt Etagen und Treppe von Hand eingerichteter Häuser stehen. `stairs.rect` steht nur in der Antwort, nicht im gespeicherten Plan.
- Sprossenfenster: `Panes` in `WalkIn.cs` fasst kleine Scheiben zu einem Fenster zusammen.
- Einrichtung: `OutlineOf` gibt `Furnish` den genauen Umriss. Vorher zählte bei schmalen, schrägen Räumen die Terrasse nebenan als Boden.
- Getestet: über 100 Häuser vermessen, vier mit Möbeln gebaut und die Lage aller Möbel nachgerechnet, Innenräume und Kollision angesehen, Ablauf in der App (ändern, bauen, wieder öffnen, exportieren, zumachen). Gebäude mit nur einem Raum ergeben dieselben Dateien wie Version 0.12.0. **Im Spiel noch ungetestet.**

### Stand 27.12.2026 (13) – Vehicle Studio: GTA-Fahrzeuge, Folien-Platz, Logos entfernen, Blaulicht neu (Version 0.14.0)
- Wunsch Nutzer: Original-Fahrzeuge bearbeiten, Folierung auch ohne vorhandene, Logos automatisch entfernen, Blaulicht verbessern.
- [x] **GTA-Fahrzeuge** (`GtaVehicles.cs`, `gtaVehicles.*`): Katalog `gta-fahrzeuge.json.gz` (Version 2, enthält auch Kits und Blinkmuster). Beim Laden kommen gemeinsame GTA-Texturen in den Ordner `geteilt` der Sitzung; sie dienen nur der Vorschau und werden nicht exportiert.
- [x] **Folien-Platz** (`LiverySlot.cs`): Lack-Shader werden zu `vehicle_paint3`, neue UV-Fläche je Seite, feste Aufdrucke werden in Folie 1 übernommen. Zweites System: Tuning-Folien (`VMT_LIVERY_MOD`, Teil-.yft mit eigener Textur).
- [x] A8-Texturen sind im Spiel schwarz + Alpha (`Textures.Decode`), beim Bemalen mit Farbe werden sie zu DXT5.
- [x] **Logos entfernen** (`Logos.cs`, `debadge.js`): „sicher erkannt“ entscheidet der **Texturname**. Der GTA-Shader `vehicle_badges` allein reicht nicht, er steckt auch in Federn, Gittern, Nähten und Blechen. Entfernt wird in allen LOD-Stufen. „Glätten“ füllt aufgemalte Stellen vom Rand her, fremde Farbreste am Rand zählen nicht mit. Feste Aufdrucke lassen sich ganz durchsichtig machen.
- [x] **Blaulicht** (`SirenPattern.cs`, `sirens.js`): liest und schreibt jedes Licht einzeln, unveränderte Werte bleiben Zeichen für Zeichen stehen. `siren: null` = Muster nicht anfassen. Richtung = `flashiness/delta` im Bogenmaß (0 vorne, 90° links, 180° hinten, 270° rechts). Ausschalten behält den Eintrag, die Nummer steht als `sirenOff` in `einsatz.json`.
  - GTA benutzt die Muster-Nummern 0–20. Neue Punkte bekommen bei eigenen Mustern automatisch das passende Blinken (`VehicleSirens.refit`), fremde Muster bleiben unberührt.
  - `vehicle.sirenMarkers` gibt es nicht mehr, die Vorschau zeichnet `Viewer3D.lampShow` mit `tick`.
- Achtung beim Testen: Blender-Bilder der Vorschau-GLB ignorieren die Transparenz auf dem Lack. Aufdrucke immer in der App ansehen.
- Getestet: 133 Original-Autos mit neuem Folien-Platz, Logo-Suche an 256 Autos, alle 12 Blinkmuster an 7 Einsatzwagen geschrieben und zurückgelesen, Export, Abläufe in der App mit echten Klicks. **Im Spiel noch nicht getestet.**

### Stand 28.12.2026 (14) – Vehicle Studio: Lackierbar machen, ohne Folie fahren (Version 0.15.0)
- Wunsch Nutzer: Autos ohne Lack lackierbar machen und jedes Fahrzeug auch ohne Folie fahren können.
- [x] **Lackierbar machen** (`Paintwork.cs`, `paintwork.js`, `paintwork.info/apply`): Ob eine Fläche die Wagenfarbe annimmt, steht in `matDiffuseColor`: (2, n, n) = Farbe Nummer n (1 Haupt-, 2 Zweitfarbe, 4 Felgen, 5 keine, 6 Innenraum, 7 Armaturen), alles andere ist eine feste Farbe. An 157 Original-Fahrzeugen geprüft.
  - Der Anteil wird gemessen, indem das Auto von fünf Seiten „fotografiert“ wird. Arten: `paint`, `print` (Farbe + festes Muster), `covered` (Textur verdeckt die Farbe), `fixed`, `none`.
  - Umstellen: `vehicle_paint1` (mit Folie `vehicle_paint3`), Farbtextur `vehicle_generic_smallspecmap` (4×4 weiß, liegt in GTAs `vehshare`), alle Detailstufen und Tuningteile. Räder behalten ihr altes Material (`Detach`).
  - Bisheriges Aussehen wird Folie 1, dazu eine leere Folie. Nimmt die Fläche schon Farbe an, wird das Bild so umgerechnet, dass die Wagenfarbe darunter wählbar bleibt (`Film`).
- [x] **Ohne Folie fahren** (`Livery.Blank`, `Livery.Spawn`): durchsichtige Folie; Start-Folie steht in der `carvariations.meta` bei jeder Farbe unter `liveries`.
  - Wichtig: GTA-Streifenwagen haben ihr Schwarz-Weiß **nicht** in der Folie, sondern in der Lacktextur. Die Folien sind nur die Dachnummern. `MakeSlot` mit `variants` setzt deshalb jede Folie als Muster + Nummer in einer gemeinsamen Aufteilung neu zusammen (ab 3 Folien 1024 px, sonst wird die .ytd zu groß).
- [x] Vorschau genauer: Lacktextur wird mit der Farbe malgenommen (kommt über den Platz `emissiveTexture` in der GLB), feste Farben und Türkanten stimmen, Schriften und Embleme liegen über der Folie.
- [x] Übertragen auf eine neue Aufteilung: Die äußerste Fläche gewinnt, beide Detailstufen malen mit. Vorher fehlten Schriften, und an Kanten blitzte Lack durch.
- [x] **Einzelnes aus Packs laden** (`PackPick.cs`, `packpick.js`; Vehicle und Clothing Studio): Packs werden erst in einen Auswahl-Ordner gelesen (`stageOpen` in `main.js`). Ab zwei Teilen fragt das Tool: ganzes Pack oder Auswahl, mit Suche und 3D-Vorschau. Abbrechen lässt Offenes unberührt.
  - Entfernt wird nur, was eindeutig zu nicht gewählten Autos gehört (Modelle, Texturen, Metas, Tuning-Kits, Blaulicht-Muster, Sounds). Gemeinsam Benutztes bleibt.
  - Dazuladen (`Merge`): Viele Packs haben **eine** gemeinsame `vehicles.meta`. Einträge werden deshalb einzeln zusammengeführt, nie ganze Dateien ersetzt. Offene Autos behalten ihre Änderungen, ein erneut geladenes Auto ersetzt nur sich selbst. Einzelne Dateien (neue `handling.meta`, `.ytd`) ersetzen die offene Fassung.
  - Getestet: 1 eigenes Pack mit gemeinsamen Metas, 4 GTA-DLCs, 2 Kleidungspacks; Autos einzeln und nacheinander geladen und mit dem ganzen Pack verglichen.
  - Eine Auswahl stellt **keine** Original-Resource wieder her (`DropOriginal`). Sonst hieße der Export wie das Pack und würde es auf dem Server ersetzen. Zusätzliche Skripte fehlen dann, das Tool sagt es.
- Testhilfe: `debug.unpaint` macht aus einem GTA-Auto eins ohne Lack.
- Getestet: Erkennung an 128 Original-Autos, Umstellen an 13 nachgestellten und 8 echten Fällen, leere Folie und Start-Folie an 32 Autos, feste Muster an 12 von 62 Autos, Bildvergleich vorher/nachher, Abläufe in der App mit echten Klicks. **Im Spiel noch nicht getestet**, gekaufte Addon-Autos ebenfalls nicht.

### Stand 28.12.2026 (15) – Ped Studio, Map Studio, Tuning-Menü, Detailstufen, Bilder und mehr (Version 0.15.0)
- Wunsch Nutzer (Auswahl aus einer Liste): Map-Editor für draußen, eigene Tuningteile, eigene Peds, Texturen beim Export verkleinern, Icons, Fehler melden, Animation mit Gegenstand, Felgen am Auto, Detailstufen.
- [x] **Ped Studio** (`Peds.cs`, `peds.js`, `ped.*`; Kachel „Figuren“ oder `--ped-studio`, Sitzung `sessions.ped`)
  - Verzeichnis aller 1.070 GTA-Figuren in `gta-figuren.json` (userData, einmalig ~10 s), Bilder in `gta-figuren-bild`. Figuren liegen in GTA in **einem Stück** (`name.ydd`) oder in **Einzelteilen** (`name/head_000_r.ydd` → `neu^head_000_r.ydd`, `IsStreamedGfx = true`). Hüte und Brillen: `name_p.*`, in der peds.meta `PropsName`.
  - **Wichtig:** In den Binärdateien (`peds.ymt`) stehen viele Namen nur als Prüfsumme. Eine peds.meta mit `hash_…` kann das Spiel nicht lesen. `Clear` sucht den Klartext in Textdateien und Dateinamen des Spiels. Bei 232 Figuren bleibt etwas offen (meist die Stimme), das ersetzt `FillOpen` durch die Angabe einer ähnlichen Figur, und das Tool sagt es.
  - Aussehen und feste NPCs stehen in `figuren.json` und bleiben beim Wiederöffnen erhalten. `gta_tool_npcs.lua` stellt NPCs nur in der Nähe auf (80 m). Test-Befehle: `/figur`, `/figurweg`, `/ichbin`, `/figurhier` (gibt den Platz zum Einfügen aus).
  - Nicht enthalten: Form der Figur in Blender ändern, eigenes 3D-Modell als Figur.
- [x] **Map Studio** (`MapEdit.cs`, `mapedit.js`, `mapobjects.js`; Kachel „Karte“ oder `--map-studio`, Sitzung `sessions.map`): Objekte in Weltkoordinaten, echte GTA-Umgebung, eigene Modelle, Reihen, Ausblenden (`CreateModelHide`, Radius richtet sich nach dem nächsten gleichen Objekt). Neue Objekte im Umkreis von 400 m kommen in eine offene Karte, sonst in `<resource>_karte.ymap`. Gesperrt: Karten von Rockstar, Innenräume, Karten mit LOD-Baum.
- [x] **Tuning-Menü** (`Tuning.cs`, `tuningmenu.js`): benennen, sortieren, entfernen, eigene Teile einbauen und platzieren.
- [x] **Detailstufen** (`Lods.cs`, `lods.js`): Quadrik-Vereinfachung ohne neue Punkte, deshalb bleiben UV, Normalen und Gewichte gleich. Vorbild sind die Originaldateien.
- [x] **Bilder** (`iconshot.js`), **Gegenstand in der Hand** (`handprop.js`), **Felge am Auto** (`wheels.js`), **Texturen beim Export verkleinern** (`ServerFix.Big/ShrinkExport`, arbeitet nur am Export), **Fehler melden** (`app/report.js`, `report.js`; ohne Namen, Pfade und Zugangsdaten, nichts geht von selbst raus).
- [x] Fehler behoben: Im Tool vergebene Namen gingen verloren, wenn eine geöffnete Resource wieder exportiert wurde. Sie stehen jetzt in `client/gta_tool_namen.lua` (`VehicleConvert.WriteNames`).
- Getestet: Figuren in einem Stück und in Einzelteilen (erstellen, einkleiden, bemalen, umbenennen, exportieren, wieder öffnen), Figuren ohne peds.meta, Karte mit eigenen Modellen, Namen über zwei Export-Runden, Detailstufen für Auto, Kleidung, Prop und Interior, die fertige Fassung in `win-unpacked` mit allen Seiten. **Im Spiel noch nicht getestet.** Offen: SFTP-Upload mit Verkleinern.

### Stand 28.12.2026 (16) – Autopacks auf dem Server: ein Auto wählen, zurück ins Pack (Version 0.15.0)
- Wunsch Nutzer: Bei einem großen Autopack auf dem Server nicht erst alles laden, sondern das Auto wählen. Beim Export soll es im selben Pack wieder überschrieben werden.
- [x] **Auswahl vor dem Laden** (`ServerPack.cs`, `app/serverpack.js`, `packpick.js`; nur Vehicle Studio): Geholt werden zuerst nur die Dateiliste, die fxmanifest.lua, die `vehicles.meta` und die Namen. Das Backend sagt über `need`, welche Dateien noch fehlen, bis alles für das gewählte Auto da ist. Vorschau erst auf Knopfdruck. „Ganzes Pack laden“ gibt es weiter.
- [x] **Zurück ins Pack**: `serverpack.json` in der Sitzung merkt sich, woher jede Datei kommt und wie sie beim Laden aussah. Der Export vergleicht damit und lädt nur Geändertes hoch.
  - **Wichtig:** Gemeinsame Metas werden nie ganz ersetzt. Die Einträge des Autos kommen einzeln in die frisch vom Server geholte Fassung.
  - Tuning-, Blaulicht- und Licht-Nummern, die ein nicht geladenes Auto schon benutzt, bekommen eine freie Nummer (`FixNumbers`).
  - Vorher wird alles Betroffene gesichert (`<Pack>_teil_<Datum>` in `server-sicherungen`). Dateien, die andere Autos brauchen, werden nicht gelöscht. Der Pack-Name ist für „Als eigene Resource“ gesperrt.
  - Dafür gibt es `sftp.overlay`. `sftp.upload` darf man hier **nicht** nehmen: Es löscht Dateien, die aus einem früheren Import bekannt sind und jetzt fehlen, also den Rest des Packs.
- [x] **Herunterladen schneller, alle Studios**: mehrere Dateien gleichzeitig (höchstens 12 kleine oder 3 große). Testpack mit 359 Dateien: 9 statt 47 Sekunden. FTP lädt weiter nacheinander.
- [x] Verknüpfungen (Symlinks) auf dem Server werden aufgelöst, auch Ordner. Hinter einem verknüpften Ordner wird beim Hochladen nichts gelöscht.
- [x] Fehler behoben: Metas mit doppeltem Ende (`</CHandlingDataMgr></CHandlingDataMgr>`) galten als kaputt. In einem gekauften Pack betraf das 29 von 34 `handling.meta`. `MetaData.ParseXml` liest jetzt wie GTA nur bis zum Ende des ersten Blocks.
- Getestet mit eigenem Test-Server (SFTP und FTP): eigene Metas je Auto, gemeinsame Metas, 4.979 Dateien, mehrere Resources, Kopie eines gekauften Packs mit 34 Autos, Abbruch beim Hochladen, Änderung durch andere in der Zwischenzeit. Danach jeweils alle Dateien des Packs verglichen. **Noch nicht getestet:** echter Server, im Spiel.
- Offen: Kleidungspacks vom Server werden weiter erst ganz geladen. Packs vom PC werden als eigene Resource exportiert.

### Stand 29.12.2026 (17) – „Gebäude begehbar machen“: Karte war leer (Version 0.15.0)
- [x] Fehler behoben (seit 0.13.0): In `walkin.js` gab es im Zustand `st` zweimal `view` (Kartenausschnitt und 3D/Grundriss). Die Kamera bekam keine Position, Karte und Punkte blieben unsichtbar. Der Kartenausschnitt heißt jetzt `place`.
- [x] Alle JS-Dateien auf doppelte Schlüssel in Objekten geprüft: keine weiteren.
- Getestet: Karte öffnen, Punkt anklicken, Tür in 3D, „Andere Stelle wählen“ zurück zur Karte.
