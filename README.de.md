<a href="https://easypdm.celmer.info/de/"><img src="site/images/banner-readme.png" alt="EasyPDM — ein kostenloses PDM für kleine Konstruktionsteams: Nummern, Revisionen, Stücklisten und Schriftfelder direkt aus dem CAD. SolidWorks, FreeCAD, SolidCraft, MitCad. Kostenlos, Open Source." width="100%"></a>

# EasyPDM — PDM-System für CAD-Dateien

[English](README.md) | [Polski](README.pl.md) | **Deutsch**

[![Release](https://img.shields.io/github/v/release/pawelcel/EasyPDM?label=release)](https://github.com/pawelcel/EasyPDM/releases/latest) [![License: MIT](https://img.shields.io/github/license/pawelcel/EasyPDM)](LICENSE) [![Tests](https://img.shields.io/github/actions/workflow/status/pawelcel/EasyPDM/build.yml?branch=main&label=tests)](https://github.com/pawelcel/EasyPDM/actions/workflows/build.yml) [![Wiki](https://img.shields.io/badge/Doku-Wiki-blue)](https://github.com/pawelcel/EasyPDM/wiki) [![YouTube](https://img.shields.io/badge/YouTube-Videoserie-FF0000?logo=youtube&logoColor=white)](https://www.youtube.com/playlist?list=PLe2vSF7-ieUA)

**Ein kostenloses, selbst gehostetes PDM für kleine Konstruktionsteams.** Teilenummern,
Revisionen, Status, eine fertige Stückliste und Schriftfelder, die sich selbst ausfüllen —
direkt aus SolidWorks, FreeCAD, SolidCraft und MitCad. Schluss mit `Halter_v3_FINAL_WIRKLICH.SLDPRT`
auf dem Netzlaufwerk und der Frage „welche Version ist die aktuelle?“.

**[⬇ Neueste Version herunterladen](https://github.com/pawelcel/EasyPDM/releases/latest)** ·
**[Live-Demo ausprobieren](https://easypdmdemo.celmer.info/)** (Anmeldung `admin` / `admin`, täglich zurückgesetzt) ·
**[Videos ansehen](https://www.youtube.com/playlist?list=PLe2vSF7-ieUA)** (auf Englisch) ·
**[Website](https://easypdm.celmer.info/)**

## Warum EasyPDM

- **Eine Nummer, eine Historie** — jedes Teil und jede Baugruppe hat eine eigene Nummer,
  Revision, einen Status und ein Protokoll, wer wann was geändert hat.
- **Senden und Holen aus dem CAD-Programm** — ein Klick lädt ein Teil oder eine ganze
  Baugruppe hoch, ein Klick holt sie mit allen Komponenten zurück.
- **Stückliste sofort** — jede Baugruppe listet ihre Komponenten mit Menge, Werkstoff,
  Hersteller und Bestellnummern, bereit für den CSV-Export.
- **Zeichnungen füllen sich selbst aus** — Benennung, Zeichnungsnummer, Revision, Werkstoff,
  Bearbeitungen, Firmenlogo und auf Baugruppenzeichnungen eine Stückliste, nummeriert wie
  die Positionsnummern.
- **Status, Prüfung und Sperren** — in Arbeit → in Prüfung → freigegeben, und niemand
  überschreibt, woran jemand anderes arbeitet.
- **Ihres, auf Ihrem eigenen Rechner** — kein Cloud-Konto, kein Abo, Open Source (MIT).

## Funktioniert mit Ihrem CAD

<p>
<a href="https://github.com/pawelcel/EasyPDM-SolidWorks-Addon"><img src="https://raw.githubusercontent.com/pawelcel/EasyPDM-SolidWorks-Addon/main/docs/images/banner.png" alt="EasyPDM für SolidWorks" width="24%"></a>
<a href="https://github.com/pawelcel/EasyPDM-FreeCAD-Addon"><img src="https://raw.githubusercontent.com/pawelcel/EasyPDM-FreeCAD-Addon/main/docs/images/banner.png" alt="EasyPDM für FreeCAD" width="24%"></a>
<a href="https://github.com/pawelcel/EasyPDM-SolidCraft-Addon"><img src="https://raw.githubusercontent.com/pawelcel/EasyPDM-SolidCraft-Addon/main/docs/images/banner.png" alt="EasyPDM für SolidCraft" width="24%"></a>
<a href="https://github.com/pawelcel/EasyPDM-MitCad-Addon"><img src="https://raw.githubusercontent.com/pawelcel/EasyPDM-MitCad-Addon/main/docs/images/banner.png" alt="EasyPDM für MitCad" width="24%"></a>
</p>

| CAD-Programm | Was Sie bekommen |
|---|---|
| **SolidWorks** | Add-in mit EasyPDM-Registerkarte und Dokumentbereich, Zeichnungsblätter — [Repository](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon) · [Wiki](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/wiki) |
| **FreeCAD** | EasyPDM-Arbeitsbereich mit Dokumentbereich, Zeichnungsblätter — [Repository](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon) · [Wiki](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/wiki) |
| **SolidCraft** | Plugin und Begleit-App, Zeichnungsblätter — [Repository](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon) · [Wiki](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon/wiki) |
| **MitCad** | Programm mit einem Symbol im Infobereich — [Repository](https://github.com/pawelcel/EasyPDM-MitCad-Addon) · [Wiki](https://github.com/pawelcel/EasyPDM-MitCad-Addon/wiki) |

Alles andere — die Browser-App, Kataloge, Stückliste — ist gleich, egal womit Sie
konstruieren.

## Schnellstart

1. **Den Server einmal installieren**, auf einem beliebigen Rechner in der Firma, der
   eingeschaltet bleibt:
   - **Windows** — zuerst [PostgreSQL](https://www.postgresql.org/download/windows/)
     installieren (Version 18 empfohlen), dann `EasyPDM_Windows_v<Version>.exe` aus der
     [neuesten Version](https://github.com/pawelcel/EasyPDM/releases/latest) ausführen; der
     Assistent fragt einmal nach dem `postgres`-Passwort und legt die eigene Datenbank von
     EasyPDM an.
   - **Docker** —
     ```bash
     git clone https://github.com/pawelcel/EasyPDM.git && cd EasyPDM && ./install-easypdm-docker.sh
     ```
   - **Linux ohne Docker** — das `.tar.gz`-Paket aus derselben Version,
     [Schritt für Schritt im Wiki](https://github.com/pawelcel/EasyPDM/wiki/Installation).
2. **`http://localhost:5000` öffnen** (oder die Adresse des Rechners von einem anderen aus)
   und als `admin` / `admin` anmelden — danach dieses Passwort ändern. Ein Beispielprojekt
   wartet schon.
3. **Ihr CAD-Programm anbinden** — das Add-on aus der Tabelle oben installieren und sich
   darin anmelden.

Alle anderen im Team öffnen einfach die Adresse im Browser.

## Videos

Auf YouTube, auf Englisch — [die ganze Playlist](https://www.youtube.com/playlist?list=PLe2vSF7-ieUA):

1. [Wozu PDM und was EasyPDM ist](https://youtu.be/OaqyJQCHkt4)
2. [Installation — Windows, Docker oder Linux](https://youtu.be/ZwAWCJN9tWg)
3. [Projekte und Struktur](https://youtu.be/ZB3pXQY6-e0)
4. [Von CAD ins PDM — das Upload-Makro](https://youtu.be/vMQPxwWQrGc)
5. [Eine ganze Baugruppe — Hochladen, Herunterladen, Aktualisieren und Zeichnungen](https://youtu.be/vXHYbRlPu_s)
6. [Die Felder eines Teils — Status, Sperren, Werkstoffe und Bearbeitungen](https://youtu.be/JxMLm7bmuck)
7. [PDM → Zeichnung — das Schriftfeld füllt sich selbst](https://youtu.be/ZJiMQNJRsB0)
8. [Stückliste und Dokumentation — die Stückliste, die niemand abtippt](https://youtu.be/mJW8TSQ7EpU)
9. [Kunde — für wen Sie konstruieren](https://youtu.be/hkTmkpIT-MA)
10. [Kundenfreigabe und Meine Arbeit — wer freigegeben hat, wer was macht](https://youtu.be/cAq8tcFrdJ8)

## Mehr erfahren

- 📖 **[Wiki](https://github.com/pawelcel/EasyPDM/wiki)** (auf Englisch, mit Screenshots):
  [Installation](https://github.com/pawelcel/EasyPDM/wiki/Installation) ·
  [EasyPDM verwenden](https://github.com/pawelcel/EasyPDM/wiki/Using-EasyPDM) ·
  [CAD-Integrationen](https://github.com/pawelcel/EasyPDM/wiki/CAD-Integrations) ·
  [Einstellungen](https://github.com/pawelcel/EasyPDM/wiki/Settings) ·
  [Technischer Überblick](https://github.com/pawelcel/EasyPDM/wiki/Technical-Overview)
- 🛠 **Administratoren und Entwickler** — Architektur, API und Serverdetails in
  [`TECHNICAL.md`](TECHNICAL.md)
- 📝 **Was ist neu** — [`CHANGELOG.md`](CHANGELOG.md)
- 🔒 **Sicherheitsprobleme** — bitte vertraulich melden, siehe [`SECURITY.md`](SECURITY.md)

## Über das Projekt

Ich bin Konstrukteur im Maschinenbau und wusste genau, was mir bei der Arbeit mit
CAD-Dateien fehlte. Den Code habe ich nicht selbst geschrieben: Claude, ein KI-Modell von
Anthropic, hat ihn nach meinen Anforderungen geschrieben. Ich habe EasyPDM für den eigenen
Gebrauch gebaut, und da es funktioniert — warum nicht teilen.

Einen Fehler gefunden oder fehlt etwas? [Issue eröffnen](https://github.com/pawelcel/EasyPDM/issues).
Wenn EasyPDM Ihnen Zeit spart, können Sie mir
[einen Kaffee spendieren](https://buymeacoffee.com/easypdm). Lizenz: [MIT](LICENSE).
