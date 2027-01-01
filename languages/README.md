# Translating AAP

One file per language: [`en.json`](en.json) (English), [`it.json`](it.json) (Italian, the original).

To add a language:

1. Copy `en.json` to a file named after the [language code](https://en.wikipedia.org/wiki/List_of_ISO_639_language_codes): `fr.json`, `de.json`, `pt-BR.json`…
2. In the first line, write the name of the language in that language: `"language.name": "Français"`.
3. Translate the texts on the right of each `:`. Do not touch the keys on the left.

That is all: the language appears by itself in **Tools → Language**, and it is used automatically on a Windows PC in that language.

Things to keep:

| In the text | What it is |
|---|---|
| `{0}`, `{1}`, `{0:P0}` | Values filled in by the program (a name, a number, a percentage). Keep them all exactly as written; they can change position. |
| `_` in the menus | The next letter is the Alt shortcut: `_File` → Alt+F. Use any letter of the word, a different one for each item of the same menu. |
| `\n` | New line. |
| `\"` and `\\` | A quotation mark and a backslash. |

**Plurals.** Keys ending in `.one` and `.other` are the singular and plural forms. Languages with more forms (Polish, Russian, Czech…) also
need `.few` and `.many`; Japanese, Chinese or Korean only need `.other`. The check below says exactly which ones are missing.

**Release notes** (optional). The ones shown in *What's new* are in `release-notes/<code>/v1.3.0.md`; without them AAP shows the English ones.

**Checking.** `dotnet test tests/CdWave.Tests` lists missing or extra texts and wrong `{0}`. A text that is missing anyway is shown in English.
Without the .NET SDK, just send the `.json` file with an [issue](https://github.com/garetjax76/AdvancedAudioPlayer/issues).
