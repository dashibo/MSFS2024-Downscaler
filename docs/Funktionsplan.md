# DownScaler24K – Funktionsplan Version 1

Stand: 01.12.2026 · Titel in der App: „DownScaler24K - by kobiwaldi v1.3“ (Version kommt aus `<Version>` in DownScaler24K.App.csproj) („Scaler“ in Akzentblau, „24K“ in Gold und fett)

Design-Vorschau: `design/Downscaler24K-Design.html` · App-Icon: `design/DownScaler24K-icon.svg`

Oberfläche: Navigationsleiste links mit **Bibliothek** (Quellen, Rangliste der Pakete), **Paket** (Analyse, Regeln, Optionen, Liste, Vorschau, Vorschaubilder) und **Backups** (Liste, Wiederherstellen).

## Ziel

Weniger VRAM, weniger Ruckler, flüssigeres Fliegen in MSFS 2020 und MSFS 2024 – durch gezieltes Verkleinern und Komprimieren von Addon-Texturen, ohne unnötigen Qualitätsverlust.

## Technik

- C# mit .NET 10 LTS, WPF mit Fluent-Design (`ThemeMode="System"`, folgt Hell/Dunkel und Akzentfarbe von Windows)
- Eine einzelne Exe ohne Installation, x64, Windows 10 und 11, keine Admin-Rechte
- Eigene Lese- und Schreibmodule für DDS und KTX2 (ohne Fremdbibliothek)
- BC-Dekodierung für die Vorschau und BC-Kodierung für Neuberechnung: BCnEncoder.NET (MIT). Falls die Kodierung zu langsam ist: Microsoft `texconv` (MIT, Grafikkarte) als Alternative
- Alle Texte der Oberfläche in Ressourcendateien, damit später Englisch ohne Umbau möglich ist
- Unterstützung langer Pfade (> 260 Zeichen)
- Keine Code-Signatur in Version 1

## Unterstützte Dateien

| Herkunft | Container | Formate |
|---|---|---|
| MSFS 2024 | KTX2 (echte KTX2-Dateien) | BC1, BC3, BC7, unkomprimiert |
| MSFS 2024 | `.ktx2`-Endung mit DDS-Inhalt | BC5, BC7 |
| MSFS 2020 (auch in 2024 nutzbar) | DDS (alter Kopf und DX10-Kopf) | BC1/DXT1, BC3/DXT5, BC5, BC7, unkomprimiert |

- Das Format wird immer an den ersten Bytes erkannt, nie an der Dateiendung.
- Die `.json`-Begleitdatei jeder Textur wird gelesen (Texturtyp, Farbraum) und unverändert übernommen.
- Nicht unterstützt, mit klarer Meldung übersprungen: verschlüsselte Marketplace-Pakete, KTX2 mit zstd- oder Basis-Kompression, Texturen in BGL/CGL-Dateien.

## Ablauf

1. **Quelle wählen:** ein einzelnes Paket, den Community-Ordner (automatisch gefunden für MSFS 2020 und 2024, Steam und MS Store) oder eigene Bibliotheksordner, z. B. den Ordner eines Addon-Linkers.
2. **Analyse:** alle Texturen einlesen; Übersicht nach Auflösung, Format, Mipmaps, Texturtyp; Hinweise zu Problemen.
3. **Regeln festlegen:** Voreinstellung wählen, bei Bedarf pro Kategorie und pro Textur anpassen.
4. **Vorschau:** Vorher/Nachher für die gerade ausgewählte Textur.
5. **Ausführen:** als Kopie oder direkt mit Backup.
6. **Prüfen und Bericht:** jede neue Datei wird kontrolliert, am Ende gibt es einen Bericht.

## Funktionen

### 1. Paket- und Bibliotheksansicht
- Ordner per Dialog oder Ziehen und Ablegen.
- Community-Ordner und beliebig viele eigene Bibliotheksordner.
- Verknüpfte Ordner (Symlinks und Junctions von Addon-Linkern) werden erkannt; jedes Paket wird nur einmal gezählt; die Liste zeigt den echten Speicherort und „verlinkt“.
- Rangliste: welches Paket wie viel Speicherplatz einsparen kann.
- Verschachtelte Pakete (eine `manifest.json` in einem Unterordner) werden erkannt und gemeldet.

### 2. Analyse
- Pro Paket: Anzahl Texturen, Gesamtgröße, Container, Formate, mit/ohne Mipmaps, unkomprimierte Texturen.
- Gruppiert nach Auflösung (8K, 4K, 2K, 1K, 512 und kleiner) mit der Angabe, was bei den aktuellen Regeln passiert.
- Nicht-quadratische Texturen: maßgeblich ist die längere Seite, das Seitenverhältnis bleibt.

### 3. Zielauflösungen
- Wählbar: **8K, 4K, 2K, 1K, 512** oder **Original** (nicht anfassen).
- Nur Verkleinern: Eine Textur wird nur bearbeitet, wenn ihre längere Seite größer als das Ziel ist. Kein Hochskalieren. Nicht erreichbare Ziele sind ausgegraut.

### 4. Regeln nach Texturtyp mit Voreinstellungen
Kategorien werden aus Ordnername, Dateiname und den Flags der `.json` erkannt:

| Kategorie | Erkennung (Beispiele) |
|---|---|
| Außen, Farbe | `texture.exterior`, `ALBD`/`ALBEDO`, ohne `NO_GAMMA_CORRECTION` |
| Außen, Normal/Material | `_N`, `NORM`, `COMP`, `_M`, Flags `TANGENT_DXT5N`, `METAL_ROUGH_AO_DATA` |
| Cockpit | `texture.interior`, `texture.vc`, `_VC_` |

Voreinstellungen (jede Zelle frei änderbar, Änderungen ergeben „Benutzerdefiniert“):

| Voreinstellung | Außen, Farbe | Außen, Normal/Material | Cockpit |
|---|---|---|---|
| Qualität | 4K | 4K | Original |
| Ausgewogen | 4K | 2K | 4K |
| VRAM sparen | 2K | 1K | 2K |
| KI-Verkehr | 1K | 1K | 512 |

- Die Kategorie-Erkennung ist ein Vorschlag; der Nutzer kann jede Kategorie und jede einzelne Textur anders einstellen (Rechtsklick, Mehrfachauswahl), z. B. Cockpit trotzdem verkleinern.
- Eigene Voreinstellungen speichern.

### 5. Verkleinern
- **Mit Mipmaps (verlustfrei):** die passende Mip-Stufe wird Bit für Bit übernommen, nichts wird neu komprimiert.
- **Ohne Mipmaps (neu kodiert):** dekodieren, farbraumrichtig verkleinern (sRGB für Farbtexturen, linear für Material-Texturen, Normal Maps normiert), im selben BC-Format neu kodieren.
- Einstellung „Texturen ohne Mipmaps“: **Wie Original** (Standard) oder **Mipmaps erzeugen**.
- Normal Maps lassen sich über die Regeln ausnehmen.

### 6. Unkomprimierte Texturen komprimieren
- Unkomprimierte DDS/KTX2-Texturen werden erkannt und hervorgehoben (größter VRAM-Gewinn pro Datei).
- Ziel-Format je Typ: Farbtextur → BC7 sRGB, Material-Textur → BC7 linear, Normal Map → BC5.
- Kann mit dem Verkleinern kombiniert oder einzeln gewählt werden.

### 7. Vorschaubilder von Liveries (eigener Punkt)
- Eigener Abschnitt mit eigenem Hinweis, unabhängig von den Texturen.
- Erkennt übergroße Vorschaubilder (`thumbnail*.png`) und verkleinert sie auf eine sinnvolle Größe; Dateiname und PNG-Format bleiben.
- Die zulässigen Größen lese ich vor der Umsetzung in der MSFS-SDK-Dokumentation nach.

### 8. Vorher/Nachher-Vorschau
- Nur für die ausgewählte Textur.
- Schieberegler, Einpassen / 1:1 / 200 %, Kanalansicht R/G/B/A für Material-Texturen.

### 9. Ausgabe
- **Kopie erzeugen:** `converted_<Name>\<Name>\…` mit identischer Ordnerstruktur; Inhalt wahlweise komplettes Paket oder nur geänderte Dateien.
- **Direkt ersetzen mit Backup:** Originale vorher nach `DownScaler24K_Backup\<Name>\<Datum Uhrzeit>\` (gleiche Struktur, gleiches Laufwerk, schnelles Verschieben). Knopf „Wiederherstellen“.
- **Direkt ersetzen ohne Backup** (seit 1.4.0): Originale werden endgültig überschrieben. Rote Warnung und Rückfrage (Standard „Nein“); neue Dateien werden zuerst in `<Paket>\.downscaler24k-neu` geschrieben und geprüft, dann einzeln ersetzt. Pakete mit Backup werden erst wiederhergestellt (ein Mod) oder übersprungen (viele Mods).
- In allen Fällen wird `layout.json` neu erzeugt.

### 10. Sicherheit
- Läuft MSFS 2020 oder 2024, ist „Direkt ersetzen“ gesperrt.
- Warnung, wenn eine Kopie im Community-Ordner landet (doppelte Pakete).
- Bereits verkleinerte Pakete werden am Backup erkannt; ein neuer Lauf startet immer vom Original.
- Speicherplatz wird vorher geprüft; Abbrechen jederzeit, ohne halbfertige Dateien.
- Die Quelle wird beim Modus „Kopie“ nie verändert; der Ausgabeordner darf nicht in der Quelle liegen.

### 11. Prüfung und Bericht
- Jede neue Datei wird erneut eingelesen (Kopf, Auflösung, Größe); verlustfreie Texturen werden Bit für Bit gegen die Quell-Mip-Stufe geprüft.
- Bericht als Textdatei im Ausgabe- bzw. Backup-Ordner.

### 12. Einstellungen merken
- Letzte Ordner, Voreinstellung, Fenstergröße.
- Pro Paket die verwendeten Regeln; nach einem Addon-Update mit einem Klick neu anwenden; geänderte Originale werden erkannt.

## Nicht in Version 1 (entschieden)

- Doppelte Texturen über Pakete hinweg zusammenlegen oder melden
- VRAM-Anzeige statt Dateigröße
- Vorher/Nachher-Messung im Simulator
- 3D-Modelle, Szenerie-Texturen in BGL-Dateien, Grafikeinstellungen des Simulators

## Bau-Reihenfolge

1. Projektgerüst, Fluent-Fenster, Titel, Icon, Hell/Dunkel
2. DDS- und KTX2-Module (lesen, Mip-Stufen schreiben) mit Tests gegen die Beispielpakete
3. Scanner und Analyse (einzelnes Paket), Texturliste
4. Verlustfreies Verkleinern, Ausgabe als Kopie, `layout.json`, Prüfung, Bericht
5. Vorschau (BC-Dekodierung, Schieberegler, Zoom, Kanäle)
6. Neu kodieren (ohne Mipmaps) und unkomprimierte Texturen komprimieren
7. Regeln, Kategorien, Voreinstellungen, Einzel-Überschreibung
8. Direkt ersetzen mit Backup, Wiederherstellen, Simulator-Prüfung
9. Community-Ordner, Bibliotheksordner, Links, Rangliste
10. Vorschaubilder von Liveries
11. Einstellungen merken, Pakete nach Update neu anwenden
12. Gesamttest mit allen Beispielen, Single-File-Exe bauen

## Voraussetzung

- .NET 10 SDK auf dem Entwicklungsrechner (aktuell nicht installiert)
