# Search popup (E09, MFC-1140)

One popup under the search box (`SearchBarView`) with **sections** owned by different Stories (D770): Recent searches (E09-S08), tag, person and collection suggestions (E09-S07), saved searches (E09-S09) and the syntax footer (E09-S10). The host is built once; a Story adds a section and nothing else. Code: `Ui/Search/Popup`, view `Ui/Views/Search/SearchPopupHostView.axaml`. Design: `designs/E09-S07-search-suggestions.md` (section 1).

## Adding a section

1. Implement `ISearchPopupSection` (its XML doc comment is the contract). The members:
   - `Order`: use a value of `SearchPopupOrder` (Recent 100, Tags 200, People 210, Collections 220, Saved 300, Footer 900). Sections show in ascending order.
   - `Header`: localized header text; empty for none (the footer).
   - `Modes`: `Empty` (focused box with no text, or only a chip), `Typing` (there is text) or `Any`.
   - `GetRows(context)`: the rows for `context.Text` and `context.Caret`, already limited to your maximum. It runs on the UI thread on every keystroke: answer from memory or a cache (the popup has to paint within 50 ms), never await. An exception is logged and your section is left out for that keystroke.
   - `Activate(row, context)`: what Enter or a click on a row does. Return `SearchPopupAfter.Close` (the popup closes) or `Refresh` (the sections are asked again, and it closes only if none has rows).
   - `Remove(row)`: Delete on a row with `CanRemove` set. Optional; the popup then asks for the rows again.
   - `OpensPopup` (default `true`): `false` for a footer, which shows after a separator only while another section has rows and never opens the popup alone. Give it order 900.
2. Return rows as `SearchPopupRow` (`Text`, `Caption`, `Trailing`, `Icon`, `AutomationName`, `CanRemove`, and your own `Payload`). All rows use the one row template of the design; a section needing something it can't draw (the Help panel, an inline "Clear all") extends the host first, in the Story that needs it.
3. Register it in your layer's module: `services.TryAddEnumerable(ServiceDescriptor.Singleton<ISearchPopupSection, MySection>());`.

## A panel in place of the list (E09-S10)

A section can show a **panel** in the popup instead of the list: `ISearchPopupSection.Panel` gives a `SearchPopupPanel` (title, intro, rows, note), and a row's `Activate` returns `SearchPopupAfter.ShowPanel` to open it. `SearchPopupViewModel.TogglePanel()` opens or closes the first section's panel (the search box's `?` button). The syntax help (`SearchSyntaxSection`, the footer row "Search syntax") is the one panel so far. In a panel:

- the rows are the panel's own (`Text` is the example shown, `Caption` what it means, `Payload` the string to insert); ↑↓ move the highlight, Esc or the close button close it, and a caret move keeps it open while typing leaves it;
- choosing a row (Enter or a click) does **not** call the section: the host raises `TextInserted` with the payload, the search bar puts it at the caret with a space after it, and the box gets the focus back with the caret behind it.

## What the host does

- **Which sections show:** on each keystroke, when the box takes focus, and when the caret moves while the popup is open, the host asks every section whose `Modes` include the current mode. No rows from any section that `OpensPopup`: no popup (D770).
- **Keyboard (D771):** focus stays in the box; the box passes its keys to `SearchPopupViewModel.HandleKey` before its own handling. Down/Up open the popup and move one highlight through all rows of all sections (headers are skipped; Down past the last row goes back to the box, Up from the first row wraps to the last), Alt+Down opens it, Enter activates the highlighted row (with none: the popup closes and the text is searched as before), Delete removes a removable row, Esc closes the popup (with it closed Esc clears the box as before), Tab closes it and moves on. Other keys stay with the text box. A click on a row activates it without taking focus.
- **After an activation** the box gets the focus back with the caret at the end.
- **Opening:** `SearchPopupViewModel.Update` (typing), `SetBoxFocus` (the box focused while empty opens the `Empty` sections; losing the focus closes the popup).

- **Accessibility (E09-S07-T02):** the search box's `AutomationProperties.HelpText` is "Press Down arrow for suggestions" (`Search_HelpText`), and `SearchPopupViewModel.Announcement` ("5 suggestions", "No suggestions") is a polite live region next to the box, changed with the row count at most once every 400 ms (a change inside it waits for the rest). A section must not depend on `SearchBarViewModel`: the host is built with the search bar, so that would be a cycle.
- **Sections built so far:** Recent (100), Filter by (200, `FilterBySection`: tags then collections for the word under the caret, from the in-memory `SuggestionDataCache`), Saved searches (300, `SavedSearchesSection`), Footer (900).

## Tests

`FakeSearchPopupSection` in `tests/MediaFileClassifier.Ui.Tests/Search/Popup` is a section with fixed rows that records what was activated and removed. Test your section's own rows against `GetRows`/`Activate` directly, and its place in the popup with a `SearchPopupViewModel` built from your section and the fake. The popup is a separate window: the UI smoke tool captures it with `popup-shot` (`tools/ui-smoke/search-operators.smoke`).

## Extras the Recent section added (E09-S08)

All optional, with defaults that leave existing sections unchanged:

- `ISearchPopupSection.HeaderAction` (text, default none) and `RunHeaderAction()`: an action at the right end of the header ("Clear all"). It is a stop of the keyboard highlight before the section's rows (Enter or a click runs it; default result `Refresh`). A section shows a question in place by changing its `Header` and returning its own rows (Recent returns "Clear" and "Cancel" rows).
- `ISearchPopupSection.Closed()`: called on each section when an open popup closes, to drop a question that was asked.
- `SearchPopupRow.IsDimmed`, `TrailingTooltip`, `RemoveTooltip`: a dimmed row, a tooltip on the trailing text, and the text of the row's remove button. A row with `CanRemove` shows an × on hover or highlight; a click calls `SearchPopupViewModel.Remove(item)`, as Delete does.
- `SearchPopupContext.SearchFor(text)` and `SearchWithPicture(image)`: what a section that runs a search calls to put text or a picture chip in the box and search at once (the search bar sets them; the section never references `SearchBarViewModel`).
