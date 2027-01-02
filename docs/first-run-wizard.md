# First-run setup wizard

E19-S07 (MFC-167), decisions D843–D850 and the PR's DNEW-1 and DNEW-2. This page covers the framework (MFC-896, T01)
and the automatic tier choice (MFC-875). The steps' own controls come with T02 (MFC-898).

## When it shows

- **First launch:** no recent libraries and `setup.completed` not set → the wizard is the first screen, in the main
  content area (not an overlay). A library opened while it shows doesn't replace it.
- **Panels (D1476):** while the wizard shows, there is no navigation panel, details panel or model banner; the menu and
  status bar stay. The welcome screen has no details panel.
- **Unfinished first run:** closing the app midway keeps the step in `setup.step`; the next start resumes there if the
  user has no library yet, and the welcome screen shows a "Finish setting up" banner (Continue / Dismiss). Dismiss
  records `setup.completed`.
- **Rerun (DNEW-2):** Help › Setup wizard… and Settings › AI & Models › "Run setup again" swap the wizard in for the open
  page, as Duplicates and Review do. Close or Skip setup brings that page back. Esc never leaves the wizard.

## Steps (D843–D849)

| Step | First run | Rerun | Now |
|---|---|---|---|
| Welcome and privacy | yes | no | Three privacy lines and the "Check for updates automatically" switch. |
| Hardware | yes | yes | What was detected and the tier that suits it (`RecommendModelTierQuery`). |
| Models | yes | yes | Choose and download models. |
| Local server | only when one is found | same | Use a detected LM Studio or Ollama. |
| Library | yes | no | Create the first library and add folders. |
| Done | yes | yes | What was done or skipped. |

Every step has **Skip**, every step but the first has **Back**, and every page but Done has **Skip setup**. A step's
answer is applied only when the user presses Next (D844); Skip and Back apply nothing.

The Welcome step's switch is the setting of Settings › Updates (`updates.checkAutomatically`, D850, `docs/auto-update.md`),
read when the step opens and written by Next. In a build that can't update itself (`dotnet run`, D874) it is off and
disabled under the text Settings › Updates shows, "Updates work only in the installed app.", and Next leaves the setting alone.

## Settings keys

Both are app settings in `settings.json`, hidden (the wizard edits them itself):

| Key | Meaning |
|---|---|
| `setup.completed` | The first-run wizard was finished, skipped or dismissed. It never shows on its own again. |
| `setup.step` | The step an unfinished first run was on (`Welcome`, `Hardware`, …), empty otherwise. |

## Tier selection (MFC-875, DNEW-1)

`ModelTierAdvisor` picks the tier from the execution provider: the one chosen in Settings › Hardware, else the detected
one, else the CPU. The default tier is used if it suits the provider, else the first one that does. The model banner's
Download and its consent use the same choice as the wizard, so a first download is Compact on a suitable GPU and Standard
on the CPU. See "Automatic tier selection" in `docs/model-delivery.md`.

## The steps' own controls (MFC-898, D845–D848)

Each step has a view-model type and a `DataTemplate` in `SetupWizardView.axaml`; the host (`SetupWizardHost`) builds them
and falls back to text-only steps when a service they need isn't registered (unit tests). The `WizardStepViewModel`
hooks are `CanGoNext` (Next's CanExecute), `NextLabel`, and `Result` / `SkippedResult` (the Done page's lines).

| Step | Controls | Next saves | Skip |
|---|---|---|---|
| Hardware | What was found and a card per tier (`ListBox`, arrow keys switch); the recommended one is preselected, or the tier already set in Settings. Disabled cards say why ("Needs a graphics card"). | Settings › Hardware › Model tier: **Automatic** when the recommended card is kept (so the tier follows the hardware later), else the chosen tier. | Leaves the setting. |
| Models | Search model (required), Text in pictures (ticked), Descriptions (Florence-2 base, unticked, "Not needed if you use a local AI server"); size, license, total. | Nothing beyond the download: the button is the consent. | Downloads nothing. |
| Local server | LM Studio (1234) and Ollama (127.0.0.1:11434/v1), found with the existing connection tests; a server already saved as an endpoint on the same port isn't offered again. Only included when one is found. | One saved endpoint (once), preferring server describers. | Saves nothing. |
| Library | The create-library name and location fields (shared with the Create library dialog, `LibraryLocationFieldsViewModel`) and the folders to add. | Creates the library, then adds the folders (once; Back and Next again don't create twice). | Creates nothing. |
| Done | What was done or skipped, a notice with a button that opens the app-data `ffmpeg` folder when FFmpeg wasn't found (MFC-1166), and "Go to my library". | | |

**Detection.** `HardwareStepViewModel.Detect()` and `ServerStepViewModel.Detect()` start when the wizard opens, so the
result is usually there when the step shows. A failed hardware detection is tried again when the step is entered again.

**Downloads.** The search model downloads through the model banner (`ModelBannerViewModel.StartDownloadAsync`, no second
consent), so progress, failure and Retry carry on after the wizard closes; the optional models download beside it. The
footer shows a percent strip, "Models ready" for 3 seconds, or a failure with Retry, Cancel and Import. Next is enabled
at once: the user needn't wait. When everything is installed the step says so.

**Finishing.** Go to my library opens the new library and puts the cursor in the search box. The Done page's library line
has no file count, because importing has only just started.

## Testing it

- `SetupWizardViewModelTests`, `SetupWizardFlowTests`, `SetupWizardStepsTests`, `SetupWizardStepsFlowTests`, `WelcomeStepViewModelTests` (Ui.Tests), `ModelTierAdvisorTests` (UseCases.Tests).
- Real app (steps, with a library created under C:\Users\Public): `--smoke tools/ui-smoke/setup-wizard-steps.smoke`.
- Real app: `dotnet run --project src/MediaFileClassifier.Desktop -- --smoke tools/ui-smoke/setup-wizard.smoke --out artifacts/ui-smoke/wizard`.
  Hardware detection takes several seconds in a Debug build, so the script waits 20 s on that step.
