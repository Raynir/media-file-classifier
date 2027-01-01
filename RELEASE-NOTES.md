# Release notes

What's new in each version of Media File Classifier, in plain words. These are the notes shown on the Releases page and in the app's update prompt. `CHANGELOG.md` holds the developer details.

## Unreleased

## 1.11.0 — 2027-01-01

### New

- **Full-screen viewer.** Double-click a photo or video, or press F11, to see it on the whole screen. Go through your results with the arrow keys, show the details beside the picture, or start a slideshow with S. A double-click used to show only the preview in the details panel. Enter still does that.
- **Dashboard.** A new page at the top of the navigation shows how many items your library has and how much space they take, what needs your attention, your photos and videos by year or month, and the latest activity. Click anything to open its list. To start the app here, turn on "Open the dashboard on startup" in Settings › General.
- **Keep working in the background.** When you close the window while work remains, the app asks whether to keep running. It then works on from an icon in the notification area of the taskbar, where you can open, pause or quit it. In Settings › General you can choose what closing the window does, and let the app quit by itself when the work is done.
- **Notifications.** The bell in the status bar opens a list of finished work, warnings and errors from the last 30 days. While you're using another app, Windows notifications tell you about longer work that finished and about problems. You can turn those off in Settings › General.
- **Command palette.** Press Ctrl+K and type a few letters to find and run any command.
- **Previews on hover.** Rest the pointer on a video or animated picture in the grid and it plays, without sound. Videos need to be analyzed first. You can turn this off in Settings › Appearance.
- **Open videos in your own player.** "Open in player" (Ctrl+Alt+O) opens a video in the Windows default app, VLC, mpv, MPC-HC or another program. VLC, mpv and MPC-HC start at the moment you're looking at. Choose the player in Settings › General › Video player.
- **Select by dragging.** Drag a rectangle from an empty space in the grid or list to select several items. Hold Ctrl or Shift to add to the selection.
- **More frames per video.** In Settings › Processing you can let AI analysis look at up to 256 frames of each video, or set no limit. It stays at 16 unless you change it. More frames find more, but take longer.

### Improved

- The frames of a long video stay quick to browse, even when there are a thousand of them.
- The time estimate before a large analysis now includes reading the frames of videos, so it can be longer than before.
- Analyzing a very long video uses less memory, and stops before it fills your drive.
- When a quick check of your folders finds new files, the message offers to show them.
- The app has its own icon.

### Fixed

- When sorted by import date, selecting a range or everything could include items outside the folder or collection you were looking at, so Remove and other actions could change them too.
- Rotated videos, such as many portrait phone videos, showed no picture in the details panel.
- Canceling a search for duplicates could take half a minute or longer, and its "Looking for duplicates" message stayed on the page.
- The app could stay open, with its work stopped, when you closed it while an import was being undone.
- When two copies of the app were open, quitting or starting one could install an update and close the other.
- Changing very many items at once could make the library's files grow by several gigabytes.
- The "Outdated analysis" filter missed videos whose speech can now be turned into text.

## 1.10.0 — 2026-12-29

### New

- **Your own fields.** Add text, number, date, choice and rating fields, such as Event, Source or Rating, in Library › Custom fields…. Fill them in for one item or many at once, then search and filter by them, and sort by any that isn't text. Exports and imports of metadata carry them too. If you change or delete a field, you can undo it.
- **A Tags page.** Tags in the navigation lists every tag in your library with its number of items. Rename, merge or delete a tag on all items at once, and undo it later. The app remembers merged, renamed and blocked tags, so AI analysis doesn't bring the old names back.
- **Edit history.** The new History tab in the details panel shows how an item's details and tags changed, and what changed them: you, the AI or an import. Restore an earlier value, the tags or a whole change. The history starts when you first open your library in this version and is kept for a year. In Settings › Library › Edit history you can keep it for longer or shorter, or clear it.
- **Share details with other photo tools.** The app can write titles, descriptions and tags, including the AI's, to small .xmp files next to your photos and videos. The photos and videos themselves are never changed, and what other tools stored in an .xmp file is kept. This is off until you turn on "Write XMP sidecar files" in Settings › Library, or for single folders in the Folders dialog.
- **Read details from other photo tools.** When you import new files that have an .xmp file next to them, the app takes over the title, description and keywords from it. You can turn this off in Settings › Library. Files already in your library aren't read again.
- **More filters:** duration, file size, orientation, contains text, import date and has location.
- **Counts in the filters.** Each choice in the Filters panel shows how many items it would find.

### Improved

- AI analysis looks at every scene of a video, up to 16, so short scenes are no longer missed as easily. In videos longer than 10 minutes, a faster check can still miss some. Finding scenes takes extra time, and you can turn it off in Settings › Processing. Videos already analyzed stay as they are until you analyze them again.
- The Filters panel is sorted into groups you can collapse, and yes/no filters can be set to Any, Yes or No.
- The "Has duplicates" filter is much faster in large libraries.

### Fixed

- A search or filter that found nothing said that your library had no media. The app now says that nothing matched, and an empty folder says "Nothing here yet."
- After saving changes to many items, the message that confirms it could be cut off.

## 1.9.0 — 2026-12-27

### New

- **Back up and restore your library.** Library › Back up library… saves everything the app knows about your files, such as tags, descriptions, collections and analysis results, to one backup file. Library › Restore library… brings it back, and you can undo a restore within 14 days. Your photos and videos themselves aren't in the backup.
- **Automatic backups.** Let the app make a backup daily, weekly or monthly while your library is open, and choose how many to keep. Older automatic backups are deleted, but backups you make yourself never are. This is off until you turn it on in Settings › Library › Backups.
- **Restore a backup as a separate library**, for example on a new computer. Choose Library › Restore library… while no library is open, or "Restore from a backup…" on the welcome screen. If the setup wizard is showing, use the menu or skip the setup first.
- **Switch between libraries.** A button above the navigation tree shows the open library and lists your other ones. Switching no longer needs a restart, and imports and analysis continue when you open their library again.
- **More picture formats:** HEIC and HEIF (iPhone photos), AVIF, TIFF, BMP and RAW files from cameras (CR2, CR3, NEF, ARW, DNG and RAF). HEIC and AVIF may need free or low-cost extensions from the Microsoft Store. The app links to them in Settings › General › App data when they're missing.
- **More video formats:** MOV, MKV, WebM and AVI.
- **RAW and JPEG pairs are one item.** When a RAW file and its JPEG or HEIC have the same name in the same folder, you see one picture with a RAW badge. The details panel lists the RAW file and can show it in its folder.
- **Processing that stays out of your way.** On battery, processing now slows down by itself. In Settings › Processing you can also slow it down or pause AI analysis while you use the computer, or let AI analysis run only at certain hours, for example at night. The status bar says why work is slow or waiting, and "Run now" starts it anyway.

### Improved

- Merging many matches from an import report shows its progress and can be cancelled. What was merged so far is kept.
- The bar on the import report uses patterns as well as colors.
- A metadata import that was paused when its library closed is offered again when you open that library.

### Fixed

- Quitting or switching libraries while something was being undone could leave it half undone. The app now finishes the undo first.
- Files imported just before a library closed were never analyzed on their own.
- Closing a library while import matches were being merged could leave merged matches listed as "Needs review".
- After a restored backup, "Needs review" could use values from a different import.
- Opening another library while an import was being undone, or a damaged library was being repaired from a backup, went back to the first library.
- The copy of the library that "Undo import" replaced could stay on the disk for good.

## 1.8.0 — 2026-12-24

### New

- **Export metadata.** Save what the app knows about your files (tags, descriptions, favorites, collections, saved searches and analysis results) to one library package, for the whole library, chosen folders or the selected files. You can also export a spreadsheet (.csv) or a JSON file for other programs. Your media files themselves aren't copied. Find it in Library › Export metadata….
- **Import metadata.** Bring a library package into the library you have open, for example from another computer. The app finds the same files even if they were moved or renamed, and merges what it's sure about. When your library and the package disagree, your value stays until you decide. Find it in Library › Import metadata….
- **Import report.** After an import, a report shows which files matched, which matches need your review, which weren't found and where values differ. Confirm or skip matches one by one or all together, and choose which values to keep. Library › Last import report… opens it again.
- **Undo import.** Every import makes a backup first, so you can take the whole import back within 14 days, or until your next import. The app tells you first what you changed since then, because those changes are undone too.

### Improved

- The rows of the "Why it matched" card can be used from the keyboard.
- The Transcript tab highlights your search words only when the video was found by what is said in it.
- The red buttons for actions that delete or replace something are easier to read in the dark theme.

### Fixed

- Deleting a library left its custom collection covers and image search pictures on the disk.
- Processing that was paused and resumed at just the wrong moment could stay waiting until something else started.
- A saved image search whose picture is damaged was still listed as an image search.
- The tooltip of a saved picture search had an empty gap under the picture.

## 1.7.0 — 2026-12-20

### New

- **Video transcripts.** The app can now write down what people say in your videos, on your computer, in English and Russian, so searching for words someone said finds the video. Pick a speech model size in Settings › AI & Models › Models (Small suits most computers); the first one you install is used. Music, noise and silence count as "no speech" instead of producing made-up text. Transcription needs FFmpeg, and the "Transcribe speech in videos" switch in the analysis profile turns it off.
- **Transcript tab.** A video's details show its transcript with times and a Copy button, and choosing a line moves the player there. When a video has no transcript, the tab says why and offers to transcribe it.
- **Contains speech filter.** Show only the videos in which someone speaks.
- **Why it matched.** Search results show badges for what matched, the matched words are highlighted in the details, and a "Why it matched" card lists the matching fields; clicking a row takes you to that field.
- **Jump to the moment.** Selecting a video result opens it paused just before the moment that matched, whether a scene or the spoken words, with a bar to go back to the start or to the match.

### Improved

- Wherever the app says FFmpeg is missing, it now links to the page where you can download it.
- After you switch the speech model size, the app offers to transcribe again the videos done with the other size. Videos indexed before this version are transcribed through the analysis profile's offer to update outdated items.

### Fixed

- The search model banner could show "Missing" right after the setup wizard had installed the model.
- Single review's counts could be wrong after Undo on a busy computer.
- Downloading or importing the Florence-2 large model fetched the base model instead.

## 1.6.0 — 2026-12-17

### New

- **Installer.** Download the Setup.exe to install the app for your Windows account, without administrator rights. It adds a Start menu shortcut and starts the app; if the Visual C++ runtime is missing, Setup installs it first. To pick the install folder yourself, download the Setup-ChooseFolder zip instead. If you used the 1.5.0 zip, install this version once with Setup: your settings and libraries carry over.
- **Automatic updates.** The installed app checks for a new version when it starts and once a day, tells you when one is ready, and restarts into it when you choose, without cutting off imports or analysis. Settings › Updates turns the checks off or switches to Beta releases.
- **Setup wizard.** The first start walks you through your hardware, the AI models to download, a local AI server if one is running, and your first library, so you can search without visiting Settings. Help › Setup wizard… runs it again.
- **Crash reports.** After the app didn't close properly, the next start offers a report you can view, copy, save or post on GitHub. It holds only the version, system details and recent log lines, with your folder and file names removed, and nothing is sent anywhere. Help › Copy diagnostics copies the same report at any time.
- **Remove app data.** Settings › General › App data shows where settings, logs, caches and models are stored, and removes them on request. Your libraries and your own files are kept.

### Improved

- The AI model tier now follows your computer: the first download picks the one that suits your graphics card and memory.
- The app starts faster, and the window stays responsive while analysis runs.
- Model downloads resume after an interruption or restart, and the list of models can be updated without a new app version.
- Creating or opening a library shows progress.
- FFmpeg, which video previews and analysis need, can live in the `ffmpeg` folder of the app's data folder, where updates leave it alone. The setup wizard tells you when it's missing and opens that folder. Videos imported before FFmpeg was found are processed again once it is.

### Fixed

- Duplicate groups no longer fall behind while analysis runs.
- Importing new files no longer fills the log with needless warnings.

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

The first release. Media File Classifier is a Windows app that finds any photo or video on your computer when you describe it. It reads your files with AI models that run on your own computer, so nothing leaves it.

### Find things

- **Search by meaning and by words at once.** Type "dog on a beach at sunset" in English or Russian. Results update as you type, and a Russian word is found in any of its forms. Searching stays fast in a library of 100,000 items.
- **Search by picture.** Pick, drop or paste an image to find similar ones, or choose Find similar on any item.
- **Filter and sort.** Quick chips for images and videos, and a Filters flyout with date, resolution, file format and more. Sort by relevance, name, date taken, size or date imported.
- **Browse your folders.** A folder tree with live counts, a thumbnail grid that stays smooth at 100,000 items, a list view, and Recently imported.

### Understand your media

- **AI descriptions, tags and text.** Each picture gets a title, a description and tags in English and Russian, and the text in it is read (Latin and Cyrillic). Videos and animated GIF or WebP files are analyzed from several key frames, so a clip is searchable too.
- **Run on your hardware.** Models run locally on the processor, or on a DirectX 12 graphics card when there is one. Download the models once from Settings › AI & Models, or import them from a folder on a computer without internet. A local model server such as LM Studio or Ollama can write the descriptions instead.
- **Background analysis.** New files are analyzed automatically. A processing queue shows progress, time left and failures, and you can search while it works.

### Make it yours

- **Edit and organize.** Edit titles, descriptions and tags for one item or many at once. Every value shows whether it came from the AI or from you, and new AI suggestions are marked. Mark favorites with a heart or Ctrl+D.
- **Play your media.** Videos and animated images play in the details panel, with a strip of key frames to jump to. Open an item in its default app or reveal it in File Explorer.
- **Add files your way.** Add whole folders, pick files, or drop them onto the window. JPEG, PNG, GIF, WebP and MP4 are supported.
- **Your files stay where they are.** A library is a separate folder with the index and thumbnails. Items on an unplugged drive show as offline instead of disappearing.
- **Everyday comfort.** Light and dark themes, full keyboard shortcuts that work on English and Russian layouts, a command palette, and a layout that adapts to the window width.
