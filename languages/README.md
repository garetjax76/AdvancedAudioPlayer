# Translating AAP

One file per language. English ([`en.json`](en.json)) and Italian ([`it.json`](it.json), the original) are built into the program;
any other file is read from a folder on your PC, with no need to rebuild or reinstall anything.

To add a language:

1. In AAP choose **Tools → Language → Add or fix a language…**: the folder opens, with `_template.json` inside (the English texts of your version).
2. Save a copy in the same folder, named after the [language code](https://en.wikipedia.org/wiki/List_of_ISO_639_language_codes): `fr.json`, `de.json`, `pt-BR.json`…
3. In the first line, write the name of the language in that language: `"language.name": "Français"`.
4. Translate the texts on the right of each `:`. Do not touch the keys on the left.

Open **Tools → Language** again: the language is there. After editing the file, choose the language once more to see the changes.
It is also used automatically on a Windows PC in that language.

To **fix a built-in text**, create `en.json` or `it.json` in that folder with just the texts to change:
`{ "menu.file": "_File" }`.

The folder is `%LOCALAPPDATA%\AAP\languages`, and updates do not touch it. To give the language to someone else, copy the file to the same folder on their PC.
**To include it in AAP for everyone**, attach it to an [issue](https://github.com/garetjax76/AdvancedAudioPlayer/issues).

Things to keep:

| In the text | What it is |
|---|---|
| `{0}`, `{1}`, `{0:P0}` | Values filled in by the program (a name, a number, a percentage). Keep them all exactly as written; they can change position. |
| `_` in the menus | The next letter is the Alt shortcut: `_File` → Alt+F. Use any letter of the word, a different one for each item of the same menu. |
| `\n` | New line. |
| `\"` and `\\` | A quotation mark and a backslash. |

**Plurals.** Keys ending in `.one` and `.other` are the singular and plural forms. Languages with more forms (Polish, Russian, Czech…) also
need `.few` and `.many`; Japanese, Chinese or Korean only need `.other`. The menu says exactly which ones are missing.

**Release notes** (optional). The ones shown in *What's new* are in `release-notes/<code>/v1.3.0.md`; without them AAP shows the English ones.

**Checking.** If something is wrong, the Language menu says so: a file that cannot be read (with the line of the error), or how many texts are
missing or have the wrong `{0}` (hover to see which ones). Those texts are shown in English; the others work. After an update, new texts
are reported in the same way.

For files included in the program, `dotnet test tests/CdWave.Tests` makes the same checks.
