# Dashboard (E15-S05)

A page with the library's figures and what needs the user (MFC-216, D1358 to D1362). It takes the media browser's place, as Tags and Duplicates do, and is the first entry of the navigation panel's Library section. The code is in `Ui/Dashboard`, `Ui/ViewModels/Dashboard` and `Ui/Views/Dashboard`.

## Adding a tile, a row or a part

A feature implements `IDashboardContributor` and registers it in its module with `TryAddEnumerable`, as `LibraryDashboard` does. The dashboard itself doesn't change.

| Element | Where | Load returns |
|---------|-------|--------------|
| `DashboardTile` | Your library | `TileFigures`: the value, then optional lines (each can be a link and a share of the bar), a progress bar and a button |
| `AttentionRow` | Needs attention, by order: problems first, then things to do | `AttentionFigures`: text, detail and an optional button |
| `DashboardPart` | Between or after these sections | `PartFigures`; the part brings its own content view model, whose view is registered in `ViewLocator`. `PartFigures.Show` puts what was loaded into it |

Each has an ID, a title key, an order and a load function. A row or a part whose load returns `null` has nothing to show and is hidden; a tile always shows, so it returns figures.

- **Refresh:** the dashboard calls load when the page is shown, when the library changes, and when the element's source reports a change, at most once per `MinInterval` (1 s). Items' changes are followed unless `FollowsItems` is off; `Follow` adds another source, and `Every` a timer. Nothing loads while the page is hidden.
- **Failure:** an exception affects only its own element, which shows "Couldn't load." and Try again. Load doesn't catch or log.
- **Clicks** open the browser with `DashboardLink.Open`, which also puts "‹ Dashboard" above the results, and the list must hold exactly as many items as the figure says (D1359). `LibraryDashboardTests.EveryFigure_IsWhatItsClickShows` checks it.
- **First import:** attention rows are hidden while an import runs and the activity log has no finished one, except rows with `ShowsDuringFirstImport`.

## What is on it

| Class | Tiles and rows |
|-------|----------------|
| `LibraryDashboard` | Items, Media files, Library data; offline folders, failed, missing, duplicates |
| `ProcessingDashboard` | Indexed; unavailable AI providers, outdated analysis |
| `ReviewDashboard` | Items to review, new suggestions |
| `DateChartDashboard` | Photos and videos by year |
| `ActivityDashboard` | Recent activity |

Rows are ordered by their order number: providers 100, folders 200, failed 300, missing 400, review 500, suggestions 600, duplicates 700, outdated 800.

- **Analyze** goes through `AnalysisRunner`, as the Analyze commands do: it asks from 500 items and offers to stage the results. Each item runs only its outdated analyzers. The button is disabled while a re-analysis is queued or running.
- **Outdated analysis** is counted by the browser's own search, so it matches the filter, and at most every 10 s.

## Chart and recent activity

- **Chart:** one bar per year, or per month when everything lies within 24 months (`GetItemsByDateQuery`), at most every 10 s. Everything older than 30 years is the first bar, Earlier; everything after the current year is the last, Later. It is hidden with fewer than two bars. A click sets the Date filter, so the list holds exactly the bar's items. The chart is one Tab stop: Left, Right, Home and End move between the bars. Bars are at most 48 px wide and packed from the left; year labels are left out evenly when they don't fit.
- **Recent activity:** the newest 5 entries of the activity log with their "Show items" link, hidden while the log is empty.

## Behaviour

- **Way back:** "‹ Dashboard" stays until the filters, the search or the page change (a sort keeps it). It focuses what was clicked, or the next row if that one is gone.
- **Start view:** Settings ▸ General ▸ Open the dashboard on startup (`general.startOnDashboard`) is off by default. It applies when the app starts with the last library, not when a notification starts it. Another library opened from the dashboard keeps the dashboard.
- **Details panel:** hidden while the page shows, and its commands and Edit metadata are disabled. The saved layout isn't touched.
- **Search:** a search or a filter set from the page opens the browser with the results. Other pages keep the search in the hidden browser.
- **Empty library:** the page shows only Add folder….

Smoke script: `tools/ui-smoke/dashboard.smoke`.
