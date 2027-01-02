# The in-app guide

**Help › Guide** opens the guide in a window of its own (E13-S13, D1504 to D1521). It works offline and without a library.

## Where things are

| What | Where |
|---|---|
| Topic texts | `src/MediaFileClassifier.Ui/Resources/Guide.resx`, translations beside it (`Guide.ru.resx`) |
| Topic list, groups, related topics, picture names | `src/MediaFileClassifier.Ui/Guide/GuideCatalog.cs` |
| Markup reader and search | `src/MediaFileClassifier.Ui/Guide/` |
| Window | `src/MediaFileClassifier.Ui/Views/Guide/`, `ViewModels/Guide/` |
| The window's own labels | `Strings.resx`, keys `Guide_*` |

## Write a topic

The 32 topics and their IDs are already in `GuideCatalog`. To add a topic's text, add three entries to `Guide.resx`:

| Entry | Holds |
|---|---|
| `<id>_Title` | The title |
| `<id>_Summary` | One to three sentences under the title |
| `<id>_Body` | The text, with the markup below |

A topic shows in the list, in search and in links once its English title and body exist. Its related topics come from `GuideCatalog`.

Tone and length (D1511, D1478): 400 to 800 words, plain words, "you", US spelling, the app's own labels in bold. The main steps come first, numbered; details, limits and surprises after. Say what happens to the user's files wherever it could worry them.

## Markup

One block per line. Blank lines only end a list.

| Markup | Shows |
|---|---|
| `## Heading {#anchor}` | A section. The anchor is lowercase letters, digits and hyphens, and stays the same in every language. With three or more sections the topic gets an **In this topic** box |
| `1. text` and `- text` | Numbered steps and a bulleted list |
| `**text**` | A label in bold |
| `{command:library.add-folder}` | The command's button and its key tag |
| `{key:view.command-palette}` | Only the key tag |
| `{topic:find-similar#anchor\|text}` or `{topic:find-similar\|text}` | A link to a topic |
| `{settings:library\|text}` | A link to a Settings page: `general`, `appearance`, `library`, `search`, `aimodels`, `processing`, `updates` |
| `{picture:name\|caption\|description}` | A picture, on a line of its own. The description is for screen readers |

- The button's label and shortcut come from the command, so they need no translation. Without a shortcut there is no key tag, so a sentence must read well without one.
- Never make a button for a command that deletes or removes something (D1510): name it in bold and say where it is.
- A link to a topic without a text shows as plain words until the topic is written.
- Damaged markup shows as plain text.

## Pictures

`{picture:name|…}` in topic `add-files` needs `add-files/name` in `GuideCatalog.Pictures`. The files are `src/MediaFileClassifier.Ui/Assets/Guide/<topic>-<name>.<light|dark>.<language>.webp`, included as `AvaloniaResource`. A missing file falls back to the English one for the same theme; with neither, only the caption shows.

## Translations

A topic is translated as a whole: when `<id>_Body` is missing in the user's language, the topic shows in English with a note. A translation keeps the anchors, commands, links and pictures of the English text.

## Open the guide from code

`GuidePresenter.Show(topicId, anchor)` opens the guide, or brings it to the front, at a topic and heading.

## Tests

`tests/MediaFileClassifier.Ui.Tests/Guide/GuideContentTests.cs` checks every entry of `Guide.resx`, so a new topic needs no new test:

- A topic with any entry has a title, a summary and a body, and its ID is in the catalog.
- Every heading has an anchor, and no anchor is used twice.
- Every command, Settings page, topic, heading and picture named exists. A heading of a topic that isn't written yet can't be checked until it is.
- No button is for a command that deletes or removes. A new command whose ID says "remove", "delete", "trash" and so on must be added to the test's list.
- No braces or `**` are left over, which would mean damaged markup.
- A translation has the same anchors, commands, links and pictures as the English text.

Run them with `dotnet test --project tests/MediaFileClassifier.Ui.Tests --filter-class '*GuideContentTests'`. To look at the window, run `tools/ui-smoke/guide-window.smoke` ([testing.md](testing.md)).
