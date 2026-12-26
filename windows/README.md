# Blitztext für Windows

Taste halten, sprechen, loslassen: Der Text steht dort, wo der Cursor ist. Windows 10 oder 11, 64 Bit.

## Installieren

1. `Blitztext-Setup-1.0.4.exe` starten. Administratorrechte sind nicht nötig.
2. Windows warnt eventuell („Der Computer wurde durch Windows geschützt“), weil das Setup nicht signiert ist: **Weitere Informationen > Trotzdem ausführen**.
3. Beim ersten Start den OpenAI API-Key einfügen und auf **Prüfen und speichern** klicken.

Den vorhandenen Key vom Mac weiterverwenden: **Schlüsselbundverwaltung** öffnen, nach `app.blitztext.preview.credentials` suchen, doppelklicken, **Passwort einblenden**.

## Tasten

| Taste | Modus |
|---|---|
| Umschalt + Win halten | Blitztext: Wortlaut (Mac: fn + Umschalt) |
| Strg + Win halten | Blitztext+: sauber formuliert (Mac: fn + Control) |
| Alt + Win halten | Blitztext $%&!: Ärger in ruhigen Ton (Mac: fn + Option) |
| Win + Leertaste halten | Blitztext :): mit Emojis (Mac: fn + Cmd). Die Tastatursprache wechselst du dann mit Alt + Umschalt |
| Esc | laufende Aufnahme verwerfen |

Alle Belegungen lassen sich unter **Einstellungen > Tasten** ändern, auch auf Maustasten.

## Wenn nichts passiert

- **Keine Anzeige beim Drücken:** Unter **Tasten** eine andere Belegung wählen. Die Fn-Taste selbst geht nicht, Windows meldet sie den Programmen nicht.
- **Der Anfang fehlt:** Erst sprechen, wenn die Anzeige von „Moment …“ auf Rot wechselt. Bluetooth-Kopfhörer wie AirPods brauchen dafür ein bis zwei Sekunden, ein USB-Mikrofon praktisch keine.
- **Musik klingt beim Diktieren schlecht:** AirPods und andere Bluetooth-Kopfhörer wechseln zum Aufnehmen in den Telefonmodus. Blitztext schaltet die Musik so lange stumm und blendet sie danach leise wieder ein (**Allgemein > Musik und Ton während der Aufnahme stummschalten**). Ganz ohne Unterbrechung geht es nur mit einem anderen Mikrofon, zum Beispiel per USB.
- **Kein Ton:** Unter **Allgemein > Mikrofon** auf **Testen** klicken. Virtuelle Mikrofone (Oculus, Steam) liefern nur Stille.
- **Sonst:** Rechtsklick auf das Symbol neben der Uhr, **Protokoll zeigen**. Darin stehen Gerät und Fehler, nie Texte oder der Key.

## Gut zu wissen

- Audio und Text gehen direkt an OpenAI. Eine Spracherkennung ohne Internet wie am Mac gibt es unter Windows nicht.
- Der API-Key liegt in der Windows-Anmeldeinformationsverwaltung und wird beim Deinstallieren entfernt. Er gehört nie in den Code, ins Setup oder in dieses öffentliche Repo.
- Wechselst du beim Diktieren das Fenster, landet der Text in der Zwischenablage statt im falschen Feld.
- In Programmen, die als Administrator laufen, reagieren die Tasten nicht.

## Bauen

`Blitztext Windows bauen` (GitHub Actions) testet, baut das Setup, installiert es auf einem Windows-Rechner, prüft die App mit `--selftest` und deinstalliert sie wieder. Lokal, auch am Mac:

```bash
dotnet test windows/Blitztext.Tests
dotnet publish windows/Blitztext.Windows -c Release -o windows/publish
```
