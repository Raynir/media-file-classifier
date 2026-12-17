# Release notes

What's new in each version of Media File Classifier, in plain words. These are the notes shown on the Releases page and in the app's update prompt. `CHANGELOG.md` holds the developer details.

## Unreleased

## 1.5.0 — 2026-12-11

### New

- **Search operators.** Type `"exact phrase"`, `-word`, `tag:`, `type:`, `format:`, `folder:`, `collection:`, `favorite:`, `after:`, `before:`, `ocr:`, `filename:` or `text:` in the search box. Operators also show up in the filter panel and the filter chips, and the two stay in step.
- **Recent searches, suggestions and saved searches.** The search box now lists your recent searches, suggests tags and collections as you type, and lets you save a search under a name with the star.
- **Find similar to several items.** Select several items and choose Find similar to list the ones that look like all of them.

### Fixed

- Empty tooltips in the navigation panel no longer open a blank bubble, and long tooltips wrap instead of running off the screen.
- Choosing a date preset such as "Last 7 days" while the search text had an `after:` or `before:` operator no longer drops the preset.

## 1.4.1 — 2026-12-09

Internal improvements only. There are no changes you will notice in the app.

## 1.4.0 — 2026-12-08

### New

- **Collections.** Group items in collections from the new Collections section of the navigation panel: create, rename and delete them, drag items onto them, and open one to see its items, reorder them and choose a cover.
- **Nested collections.** A collection can hold other collections, shown as a tree. A parent can include its sub-collections' items, and deleting a parent asks what should happen to the ones inside it.

### Fixed

- The navigation panel scrolls when you drag items near its top or bottom edge, so collections below the fold can be reached.
- Dragging items over a collection in the collapsed navigation panel shows where they will go.

## 1.3.0 — 2026-12-05

### New

- **Review queue.** A Pending review entry in the navigation panel counts the analyzed items waiting for your check. Review them one at a time with a large preview, or on a grid page of tiles.
- **Review actions.** Accept what the AI found, edit it, reject it, re-analyze the item, or undo your last review step.
- **Confidence.** The queue can show the items the AI was least sure about first.
- **Compare AI runs.** Details › Overview can compare an item's previous and new AI result side by side, field by field.

## 1.2.0 — 2026-12-01

### New

- **Duplicates.** The app finds exact copies of a file and visually similar pictures (re-saved, resized or converted) and lists them under Duplicates in the navigation panel.
- **Resolve duplicates.** Pick the copy to keep, choose a value for each conflicting field, and the others go to the Recycle Bin. Their tags and other details are merged into the one you keep.
- **Library information** now shows how many duplicate groups are open and how much space the extra copies take.

## 1.1.0 — 2026-11-27

### New

- **Folders stay up to date.** The app watches your folders and picks up new, changed, renamed, moved and deleted files while it runs, and catches up on anything that changed while it was closed.
- **Network and cloud folders.** Each folder has a monitoring mode (Auto, Watch, Poll or Manual) in the folders dialog. Network folders are checked on a schedule instead of watched.
- **Drives that move.** Unplugging a drive no longer blocks ejecting it. A folder whose drive came back under another letter is found again, and Use this drive lets a folder take over a cloned or restored disk.
- **Activity log.** View › Activity log lists what the app did to your library, grouped by day, with filters.
- **Pause and resume.** Pause background work as a whole, by kind (disk, processor, AI analysis) or per job, from the processing queue or the button in the status bar.
- Settings › Library has a switch to turn folder monitoring off and a setting for notifications.

### Fixed

- Many fixes to folder watching, rescans and drive handling: renamed folders and files that moved between drives keep their details, your favorites and review marks are no longer lost during a rescan, and folders are no longer listed twice when a drive reconnects.
- The activity log stays fast on long lists, and its "Today" heading becomes "Yesterday" after midnight.
- Looking for a moved drive no longer shows Windows' "No disk in drive" message for an empty card reader.

## 1.0.1 — 2026-11-22

### Fixed

- The app could close with a Windows error while reading text on the GPU when several items were analyzed at once. It no longer does.
- The processing queue names each job's stage in words, such as "Analyzing", instead of an internal code.

## 1.0.0 — 2026-11-22

The first release. Media File Classifier indexes the pictures, videos and other media on your computer with AI that runs locally, and lets you find them by describing what is in them.

### New

- **Command line.** `--data-dir <folder>` keeps the app's data in a folder of your choice, which is handy for trying the app out.
- **Help › About** shows the version of the app.
- **Open models folder** in the AI & Models settings shows where the models are stored.
- **Compact database** in the Library menu gives back the space left over after deleting folders.

### Improved

- The README now explains what the app does, the system requirements and how to get started with the models.
- Many menu commands that do not apply are now disabled, with a tooltip that says why.
- **Import from file** asks for the folder with the model files and picks the right ones by name.
- When many folders go offline at once, for example when a hub is unplugged, the results refresh once instead of repeatedly.
- The download is about 110 MB smaller.

### Fixed

- The selected "All" chip is readable in the light theme.
- The empty band between the toolbar and the filter chips is gone.
- A field's header in a narrow details panel wraps instead of cutting off "Confirm AI".
- Dialogs open with the keyboard focus on a control, and Enter or Space on a focused button presses it instead of running a shortcut.
- The Favorite column's header shows a star in the list view.
- A background job that could not store its results now still finishes and leaves the queue.
- When the view scrolls while work is starting, the items on screen are processed next.
