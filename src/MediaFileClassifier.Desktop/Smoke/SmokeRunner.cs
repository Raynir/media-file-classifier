#pragma warning disable RS0030 // real-time UI automation of the Debug-only --smoke runner, not shipped logic
#if DEBUG
using System.Diagnostics;
using ActivityEvent = MediaFileClassifier.Domain.Activity.ActivityEvent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.NativeDependencies;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Diagnostics;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.Diagnostics;
using MediaFileClassifier.UseCases.Duplicates.Visual;
using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.AddLibraryFolders;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;
using MediaFileClassifier.UseCases.Monitoring.ChangeMonitoringMode;
using MediaFileClassifier.UseCases.Settings;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Desktop.Smoke;

/// <summary>
/// Runs the steps of a smoke script against the real main window, on the UI thread (MFC-1006).
/// </summary>
/// <param name="services">The app's services.</param>
/// <param name="window">The main window.</param>
/// <param name="options">Where the run reads and writes.</param>
/// <param name="log">Collects log entries that fail the run.</param>
internal sealed class SmokeRunner(IServiceProvider services, Window window, SmokeOptions options, SmokeLogWatch log)
{
    private object? pointerDevice;

    // The menu a main-menu or context-menu step opened, for popup-shot.
    private MenuItem? openMainMenu;
    private ContextMenu? openContextMenu;

    /// <summary>
    /// The files <c>library sample</c> copies from <c>tests/SampleMedia</c>: still images, an animated GIF and WebP,
    /// and videos.
    /// </summary>
    public static readonly IReadOnlyList<string> SampleFiles =
    [
        "jpeg-exif.jpg", "png-alpha.png", "webp.webp", "ocr-text.png", "gif-animated.gif", "webp-animated.webp",
        "video-short.mp4", "video-portrait.mp4",
    ];

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// The physical key for each key on a US QWERTY keyboard: the app's shortcuts match physical keys (E16-S01).
    /// </summary>
    private static readonly Dictionary<Key, PhysicalKey> PhysicalKeys = Enum.GetValues<PhysicalKey>()
        .Where(physical => physical != PhysicalKey.None)
        .GroupBy(physical => physical.ToQwertyKey())
        .Where(group => group.Key != Key.None)
        .ToDictionary(group => group.Key, group => group.First());

    private InputElement? lastFocused;
    private bool deactivated;

    /// <summary>
    /// Gets the report lines so far.
    /// </summary>
    public List<string> Report { get; } = [];

    /// <summary>
    /// Runs the steps, stopping at the first one that fails.
    /// </summary>
    /// <param name="steps">The steps.</param>
    /// <returns>The failed step and why, or <see langword="null"/> when every step passed.</returns>
    public async Task<string?> RunAsync(IReadOnlyList<SmokeStep> steps)
    {
        TrackFocus();
        // Backups are suggested in Documents, which a run must not write to.
        services.GetRequiredService<LibraryBackupSettings>().Documents = Path.Combine(options.DataDirectory, "documents");

        // New libraries are suggested in the user's profile, which a run must not write to either.
        if (services.GetRequiredService<ILibraryLocations>() is LibraryLocations locations)
        {
            locations.DefaultParentDirectory = Path.Combine(options.DataDirectory, "libraries");
        }

        foreach (var step in steps)
        {
            log.CurrentStep = $"line {step.Line}: {step.Text}";
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await RunStepAsync(step);
                await SettleAsync();
                Report.Add($"ok    line {step.Line,3}: {step.Text} ({watch.ElapsedMilliseconds} ms){(note is null ? string.Empty : " -> " + note)}");
            }
#pragma warning disable CA1031 // Any exception fails the step, and the report names it.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                var failure = $"line {step.Line}: {step.Text}: {(ex is SmokeStepException or TimeoutException ? ex.Message : ex.ToString())}";
                Report.Add($"FAIL  {failure}");
                return failure;
            }
        }

        log.CurrentStep = "shutdown";
        return null;
    }

    // Turns on the open library's automatic backups with a last backup long ago, and lets the overdue one start within
    // seconds instead of minutes (MFC-368).
    private Task<string?> MakeBackupOverdueAsync(string argument)
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var words = argument.Split(' ');
        var settings = services.GetRequiredService<LibraryBackupSettings>();
        var id = library.Library.Id;
        var folder = settings.Folder(id, library.Library.Name);
        settings.RecordBackup(id, services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-60), folder, isAutomatic: false);
        settings.SaveAutomatic(id, new AutomaticBackupOptions(Enum.Parse<BackupInterval>(words[0]), int.Parse(words[1], CultureInfo.InvariantCulture)));
        services.GetRequiredService<LibraryBackupScheduler>().Hurry(TimeSpan.FromSeconds(1));
        return Task.FromResult<string?>(folder);
    }

    // Stands for "Change…" in the system folder dialog, which a script can't drive: "default" is the suggested folder
    // again, and a folder on a drive that isn't there makes the next backup fail (MFC-368).
    private string SetBackupFolder(string argument)
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var settings = services.GetRequiredService<LibraryBackupSettings>();
        var id = library.Library.Id;
        var folder = argument == "default" ? settings.SuggestedFolder(library.Library.Name) : argument;
        settings.Save(id, folder, settings.IncludeThumbnails(id));
        return folder;
    }

    // Waits until the backup folder holds this many automatic and manual backups, by what is in the files.
    private async Task<string?> ExpectBackupsAsync(string argument)
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var words = argument.Split(' ').Select(word => int.Parse(word, CultureInfo.InvariantCulture)).ToArray();
        var id = library.Library.Id;
        var folder = services.GetRequiredService<LibraryBackupSettings>().Folder(id, library.Library.Name);
        var runner = services.GetRequiredService<LibraryBackupRunner>();
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var list = await services.GetRequiredService<ISender>().Send(new GetLibraryBackupFilesQuery(folder, id));
            var automatic = list.Backups.Count(backup => backup.Info.IsAutomatic);
            var found = $"{automatic} automatic and {list.Backups.Count - automatic} manual: {string.Join(", ", list.Backups.Select(backup => Path.GetFileName(backup.Path)))}";
            if (runner.State != BackupRunState.Running && automatic == words[0] && list.Backups.Count - automatic == words[1])
            {
                return found;
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new SmokeStepException($"found {found}");
            }

            await Task.Delay(200);
        }
    }

    private async Task<string?> RunStepAsync(SmokeStep step)
    {
        switch (step.Verb)
        {
            case "library":
                var opened = await LibraryAsync(step);

                // The first-run wizard stays over a library opened under it, and it has no panels (D1476).
                services.GetRequiredService<SetupWizardHost>().Current?.SkipSetupCommand.Execute(null);
                return opened;
            case "window":
                SmokeScript.TryParseSize(step.Argument, out var width, out var height);
                window.WindowState = WindowState.Normal;
                window.Width = width;
                window.Height = height;
                return null;
            case "dialog-size":
                // Sizes the open dialog or settings window, e.g. to show a long page whole (MFC-133).
                SmokeScript.TryParseSize(step.Argument, out var dialogWidth, out var dialogHeight);
                var sized = Dialog() ?? throw new SmokeStepException("no dialog is open");
                sized.Width = dialogWidth;
                sized.Height = dialogHeight;
                return null;
            case "select":
                return await SelectAsync(step.Argument);
            case "notify":
                SmokeScript.TryParseNotification(step.Argument, out var notification);
                services.GetRequiredService<INotificationService>().Notify(notification!);
                return null;
            case "hide-window":
                window.Hide();
                return null;
            case "show-window":
                window.Show();
                return null;
            case "seed-crash":
                return await SeedCrashAsync();
            case "seed-activity":
                return await SeedActivityAsync();
            case "seed-duplicates":
                return await SeedDuplicatesAsync();
            case "seed-custom-fields":
                return await SeedCustomFieldsAsync();
            case "seed-visual-duplicates":
                return await SeedVisualDuplicatesAsync();
            case "seed-keyframes":
                return await SeedKeyframesAsync(step.Argument);
            case "seed-analyzed":
                return await SeedAnalyzedAsync(step.Argument);
            case "seed-match":
                return await SeedMatchAsync(step.Argument);
            case "seed-review":
                return await SeedReviewAsync(step.Argument);
            case "describe":
                return await DescribeAsync(step.Argument);
            case "exclude":
                return await ExcludeAsync(step.Argument);
            case "add-copy":
                return await AddCopyAsync(step);
            case "activate-search-model":
                // Makes the model with stored vectors the library's active search model, as the first analysis does (MFC-476).
                var activeLibrary = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
                var withVectors = (await activeLibrary.Embeddings.GetModelsInUseAsync(CancellationToken.None)).FirstOrDefault();
                if (withVectors == default)
                {
                    throw new SmokeStepException("no model has vectors: run seed-match first");
                }

                await activeLibrary.UpdateSettingsAsync(settings => settings with { ActiveSearchModelId = withVectors }, CancellationToken.None);
                return withVectors.ToString();
            case "details-tab":
                return await Dispatcher.UIThread.InvokeAsync(() => ShowDetailsTab(step.Argument));
            case "seed-transcript":
                return await SeedTranscriptAsync(step.Argument);
            case "seed-runs":
                return await SeedRunsAsync(step.Argument);
            case "seed-history":
                return await SeedHistoryAsync(step.Argument);
            case "seed-confidence":
                return await SeedConfidenceAsync(step.Argument);
            case "choose-keyframe":
                var strip = services.GetRequiredService<DetailsPanelViewModel>().Strip ?? throw new SmokeStepException("the details panel has no keyframe strip");
                var number = int.Parse(step.Argument, CultureInfo.InvariantCulture);
                if (number > strip.Keyframes.Count)
                {
                    throw new SmokeStepException($"the strip has {strip.Keyframes.Count} keyframes");
                }

                strip.ChooseCommand.Execute(strip.Keyframes[number - 1]);
                return $"{strip.Keyframes[number - 1].TimeText}";
            case "click-match-row":
                // A click on a row of the "Why it matched" card: focuses its editor field (MFC-1181).
                var card = services.GetRequiredService<DetailsPanelViewModel>().WhyCard;
                var matchRow = card.Rows.FirstOrDefault(row => string.Equals(row.Label, step.Argument, StringComparison.OrdinalIgnoreCase)) ?? throw new SmokeStepException($"the card has no row '{step.Argument}'");
                if (matchRow.FocusFieldCommand is not { } focusField)
                {
                    throw new SmokeStepException($"the row '{step.Argument}' has no field to focus");
                }

                focusField.Execute(null);
                return null;
            case "capability":
                // The LibVLC probe runs in the background (MFC-1163); it must not overwrite the flag set here.
                foreach (var contributor in services.GetServices<ICapabilityContributor>().OfType<NativeDependencyCapabilityContributor>())
                {
                    await contributor.BackgroundProbes;
                }

                var (capability, missing) = step.Argument.Split(' ')[0] switch
                {
                    "heic" => (KnownCapabilities.HeicImages, CapabilityReasons.HeicExtensionsMissing()),
                    "avif" => (KnownCapabilities.AvifImages, CapabilityReasons.AvifExtensionsMissing()),
                    _ => (KnownCapabilities.VideoPlayback, CapabilityReasons.FailedToLoad("LibVLC")),
                };
                var capabilities = services.GetRequiredService<ICapabilityService>();
                if (step.Argument.EndsWith("on", StringComparison.Ordinal))
                {
                    capabilities.SetAvailable(capability);
                }
                else
                {
                    capabilities.SetUnavailable(capability, missing);
                }

                return null;
            case "setting":
                SetSetting(step.Argument);
                return null;
            case "save-as":
                // Answers the next Save dialogs with a file in <data folder>\exports, or with the system dialog again for "off" (MFC-476).
                if (step.Argument == "off")
                {
                    WindowsFileDialogs.SmokeSavePath = null;
                    return null;
                }

                var exports = Path.Combine(options.DataDirectory, "exports");
                Directory.CreateDirectory(exports);
                WindowsFileDialogs.SmokeSavePath = Path.Combine(exports, step.Argument);
                return WindowsFileDialogs.SmokeSavePath;
            case "open-file":
                // Answers the next Open dialogs with a file in <data folder>\exports, or with the system dialog again for "off" (MFC-494).
                if (step.Argument == "off")
                {
                    WindowsFileDialogs.SmokeOpenPath = null;
                    return null;
                }

                // "latest-backup" is the newest backup the run made, whose name has the time in it.
                WindowsFileDialogs.SmokeOpenPath = step.Argument == "latest-backup"
                    ? new DirectoryInfo(Path.Combine(options.DataDirectory, "documents"))
                        .EnumerateFiles("*.mfcbackup", SearchOption.AllDirectories)
                        .OrderByDescending(file => file.LastWriteTimeUtc)
                        .First()
                        .FullName
                    : Path.Combine(options.DataDirectory, "exports", step.Argument);
                return WindowsFileDialogs.SmokeOpenPath;
            case "block-backups":
                // Puts a file where the open library's backups folder belongs, so making a backup fails (MFC-494).
                var backups = (services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open")).Layout.BackupsDirectory;
                if (Directory.Exists(backups))
                {
                    Directory.Move(backups, backups + ".moved");
                }

                File.WriteAllText(backups, string.Empty);
                return backups;
            case "overdue-backup":
                return await MakeBackupOverdueAsync(step.Argument);
            case "expect-backups":
                return await ExpectBackupsAsync(step.Argument);
            case "backup-folder":
                return SetBackupFolder(step.Argument);
            case "command":
                var command = services.GetRequiredService<CommandRegistry>()[step.Argument];
                command.Refresh();
                if (!command.IsEnabled || !command.IsApplicable)
                {
                    throw new SmokeStepException($"the command is disabled: {command.DisabledReason ?? "it doesn't apply here"}");
                }

                await command.ExecuteAsync();
                return null;
            case "start":
                // Not awaited: the command shows a modal dialog, which the dialog-* steps drive (MFC-123).
                var started = services.GetRequiredService<CommandRegistry>()[step.Argument];
                started.Refresh();
                if (!started.IsEnabled || !started.IsApplicable)
                {
                    throw new SmokeStepException($"the command is disabled: {started.DisabledReason ?? "it doesn't apply here"}");
                }

                _ = started.ExecuteAsync();
                return null;
            case "dialog-click":
                var button = (Dialog() ?? throw new SmokeStepException("no dialog is open")).GetVisualDescendants()
                    .OfType<Button>()
                    .FirstOrDefault(candidate => candidate.IsEffectivelyVisible && (candidate.Name == step.Argument || candidate.Content as string == step.Argument
                        || AutomationProperties.GetName(candidate) == step.Argument || AutomationProperties.GetName(candidate)?.StartsWith(step.Argument + ", ", StringComparison.Ordinal) == true))
                    ?? throw new SmokeStepException($"the dialog has no visible button '{step.Argument}'");
                if (button.Command is { } buttonCommand)
                {
                    if (!buttonCommand.CanExecute(button.CommandParameter))
                    {
                        throw new SmokeStepException($"the button '{step.Argument}' is disabled");
                    }

                    buttonCommand.Execute(button.CommandParameter);
                    return null;
                }

                // A dialog that handles Click itself, such as LibraryMessageWindow (MFC-121).
                if (!button.IsEffectivelyEnabled)
                {
                    throw new SmokeStepException($"the button '{step.Argument}' is disabled");
                }

                // Raising Click doesn't check a radio button; clicking it does (MFC-830). A check box toggles (MFC-144).
                if (button is RadioButton radio)
                {
                    radio.IsChecked = true;
                    return null;
                }

                if (button is Avalonia.Controls.Primitives.ToggleButton box)
                {
                    box.IsChecked = box.IsChecked != true;
                    return null;
                }

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return null;
            case "dialog-select":
                // Selects a folder in the folders dialog's list by its name, or a category in the settings window's sidebar by its ID, as a click does (MFC-124, MFC-133).
                var lists = (Dialog() ?? throw new SmokeStepException("no dialog is open")).GetVisualDescendants().OfType<ListBox>().ToList();
                if (lists.Count == 0)
                {
                    throw new SmokeStepException("the dialog has no list");
                }

                // The settings window has the category list and, on its Library page, the folder list too.
                var picked = lists
                    .SelectMany(candidate => candidate.Items.OfType<object>().Select(row => (List: candidate, Row: row)))
                    .FirstOrDefault(entry => entry.Row switch
                    {
                        Ui.ViewModels.Libraries.IndexedFolderViewModel folder => folder.Name == step.Argument,
                        Ui.ViewModels.Settings.SettingsCategoryViewModel category => category.Category == step.Argument,
                        _ => false,
                    });
                if (picked.Row is null)
                {
                    throw new SmokeStepException($"the list has no folder or settings category '{step.Argument}'");
                }

                picked.List.SelectedItem = picked.Row;
                return null;
            case "import-files":
                return ImportFiles(step.Argument);
            case "drag-over":
                // What dragging over the window does to the drop overlay (E03-S06); a real OS drag can't be scripted.
                services.GetRequiredService<Ui.ViewModels.Libraries.DropImportViewModel>().IsDragActive = step.Argument != "off";
                return null;
            case "force-busy":
                return ForceBusy(step.Argument);
            case "drop":
                return Drop(step.Argument);
            case "dialog-shot":
                var dialog = Dialog() ?? throw new SmokeStepException("no dialog is open");
                Directory.CreateDirectory(options.OutputDirectory);
                var dialogPath = Path.Combine(options.OutputDirectory, step.Argument + ".png");
                return $"{dialogPath} ({WindowCapture.Save(dialog, dialogPath)})";
            case "dialog-type":
                // Types into the open dialog's focused text box, e.g. a typed confirmation (MFC-122).
                var dialogBox = (Dialog() ?? throw new SmokeStepException("no dialog is open")).FocusManager?.GetFocusedElement() as TextBox
                    ?? throw new SmokeStepException("no text box has the focus in the dialog");
                dialogBox.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = step.Argument, Source = dialogBox });
                return null;
            case "focus":
                var control = FindVisible(step.Argument)
                    ?? Dialog()?.GetVisualDescendants().OfType<Control>().FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Name == step.Argument)
                    ?? throw new SmokeStepException($"no visible control '{step.Argument}'");
                // A composite such as AutoCompleteBox or ListBox takes the focus through its text box or first row.
                if (!control.Focus() && control.GetVisualDescendants().OfType<Control>().FirstOrDefault(part => part is TextBox or ListBoxItem)?.Focus() != true)
                {
                    throw new SmokeStepException($"'{step.Argument}' can't take the focus");
                }

                return null;
            case "scroll-to":
                // Scrolls the control into view in its scroll viewer, for a panel longer than the window (E08-S05).
                (FindVisible(step.Argument) ?? throw new SmokeStepException($"no visible control '{step.Argument}'")).BringIntoView();
                return null;
            case "pointer":
                return DrivePointer(step.Argument);
            case "key":
                return PressKey(step.Argument, FocusedOrWindow());
            case "dialog-key":
                // Presses a key in the open dialog, on its focused control (E16-S03), e.g. Tab to see where the focus goes.
                var keyDialog = Dialog() ?? throw new SmokeStepException("no dialog is open");
                return PressKey(step.Argument, keyDialog.FocusManager?.GetFocusedElement() as Interactive ?? keyDialog);
            case "dialog-focus":
                // Fails unless the open dialog's focus is on the control with this x:Name or type name (MFC-1012).
                var focusDialog = Dialog() ?? throw new SmokeStepException("no dialog is open");
                var focusedIn = focusDialog.FocusManager?.GetFocusedElement() as Control;
                if (focusedIn is null || (focusedIn.Name != step.Argument && focusedIn.GetType().Name != step.Argument))
                {
                    throw new SmokeStepException($"the focus is on {focusedIn?.GetType().Name ?? "nothing"} '{focusedIn?.Name}', not '{step.Argument}'");
                }

                return null;
            case "dialog-scroll":
                // Scrolls the open dialog until the control with this x:Name is in view, for a long page (MFC-830).
                var scrollTarget = (Dialog() ?? throw new SmokeStepException("no dialog is open")).GetVisualDescendants()
                    .OfType<Control>()
                    .FirstOrDefault(candidate => candidate.Name == step.Argument && candidate.IsEffectivelyVisible)
                    ?? throw new SmokeStepException($"the dialog has no visible control '{step.Argument}'");
                scrollTarget.BringIntoView();
                return null;
            case "popup-key":
                // Presses a key in the open popup (flyout, context menu or combo drop-down), on its focused control (MFC-1013).
                var keyPopup = OpenPopup() ?? throw new SmokeStepException("no popup is open");
                return PressKey(step.Argument, keyPopup.FocusManager?.GetFocusedElement() as Interactive ?? keyPopup);
            case "popup-type":
                // Types into the focused text box of the open popup, e.g. a filter of the Filters panel (MFC-521).
                var typePopup = OpenPopup() ?? throw new SmokeStepException("no popup is open");
                var typeTarget = typePopup.FocusManager?.GetFocusedElement() as TextBox ?? throw new SmokeStepException("the popup's focus is not on a text box");
                typeTarget.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = step.Argument, Source = typeTarget });
                return null;
            case "popup-shot":
                var popup = OpenPopup() ?? throw new SmokeStepException("no popup is open");
                Directory.CreateDirectory(options.OutputDirectory);
                var popupPath = Path.Combine(options.OutputDirectory, step.Argument + ".png");
                return $"{popupPath} ({WindowCapture.Save(popup, popupPath)})";
            case "type":
                var target = FocusedOrWindow();
                target.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = step.Argument, Source = target });
                return null;
            case "wait":
                SmokeScript.TryParseDuration(step.Argument, out var duration);
                await Task.Delay(duration);
                return null;
            case "wait-for":
                await WaitForAsync(step);
                return null;
            case "damage-library":
                return await DamageLibraryAsync();
            case "unplug-folder":
                return await UnplugFolderAsync();
            case "plug-folder":
                return PlugFolder();
            case "swap-drive":
                return await SwapDriveAsync();
            case "folder-mode":
                return await SetFolderModeAsync(Enum.Parse<MonitoringMode>(step.Argument));
            case "nav":
                return SelectNavigationEntry(step.Argument);
            case "drop-on":
                return await DropOnEntryAsync(step.Argument);
            case "drop-reorder":
                return await DropReorderAsync(step.Argument);
            case "drop-collection":
                return await DropCollectionAsync(step.Argument, expectRefused: false);
            case "drop-collection-refused":
                return await DropCollectionAsync(step.Argument, expectRefused: true);
            case "expand":
                FindEntry(step.Argument).IsExpanded = true;
                return null;
            case "entry-action":
                return StartEntryAction(step.Argument);
            case "main-menu":
                return OpenMainMenu(step.Argument);
            case "context-menu":
                return OpenContextMenu(step.Argument);
            case "allow-error":
                log.AllowErrors(step.Argument);
                return null;
            case "gallery":
                // The shared 1.7.0 UI pieces in a window of their own (MFC-1171): no screen uses them yet.
                var gallery = UiGallery.Create(step.Argument == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light);
                gallery.Show();
                await Task.Delay(400);
                Directory.CreateDirectory(options.OutputDirectory);
                var galleryPath = Path.Combine(options.OutputDirectory, "gallery-" + step.Argument + ".png");
                var galleryMethod = WindowCapture.Save(gallery, galleryPath);
                gallery.Close();
                return $"{galleryPath} ({galleryMethod})";
            case "shot":
                Directory.CreateDirectory(options.OutputDirectory);
                var path = Path.Combine(options.OutputDirectory, step.Argument + ".png");
                var method = WindowCapture.Save(window, path);
                return $"{path} ({method})";
            default:
                throw new SmokeStepException("unknown step");
        }
    }

    /// <summary>
    /// Damages the open library on purpose, to show the integrity report (E02-S06-T03): backs the database up as a
    /// migration backup, closes the library, writes garbage over the root page of an index of the items, and opens
    /// it again. Page 1 stays intact, so the library still opens; the integrity check finds the damage.
    /// </summary>
    private async Task<string> DamageLibraryAsync()
    {
        var session = services.GetRequiredService<ILibrarySession>();
        var library = session.Current ?? throw new SmokeStepException("no library is open");
        var layout = library.Layout;
        var backup = Path.Combine(
            layout.BackupsDirectory,
            string.Create(CultureInfo.InvariantCulture, $"library-v0-{DateTimeOffset.UtcNow.AddHours(-1):yyyyMMdd-HHmmss-fff}.db"));
        await library.Maintenance.BackupAsync(backup);
        await session.SetCurrentAsync(null);
        await Task.Run(() => CorruptIndexPage(layout.DatabasePath));
        await services.GetRequiredService<LibraryOpener>().OpenAsync(layout.RootDirectory);
        return backup;
    }

    /// <summary>
    /// Takes the sample library's folder away, as unplugging its drive does (E14-S07), and checks the folders, as the
    /// next poll would, so it shows Offline at once.
    /// </summary>
    private async Task<string> UnplugFolderAsync()
    {
        var media = Path.Combine(options.DataDirectory, "media");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(media, media + "-unplugged");
                break;
            }
            catch (IOException) when (attempt < 20)
            {
                // A file in it may still be open for a moment, e.g. a video the player just closed.
                await Task.Delay(250);
            }
        }

        var changed = await services.GetRequiredService<ISender>().Send(new CheckFolderAvailabilityCommand());
        return $"{changed.Count} folder(s) offline";
    }

    /// <summary>
    /// Makes every folder of the open library look as if its drive was swapped for one with a new identity, e.g. a clone
    /// on a new disk (MFC-1051): it stores another volume identity for each, then checks the folders, which finds the
    /// real drive at their roots and shows them Offline, so the folders dialog offers "Use this drive".
    /// </summary>
    private async Task<string> SwapDriveAsync()
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        foreach (var folder in await library.Folders.GetAllAsync())
        {
            folder.ChangeVolumeId("0000-0001");
            await library.Folders.UpdateAvailabilityAndVolumeAsync(folder);
        }

        var changed = await services.GetRequiredService<ISender>().Send(new CheckFolderAvailabilityCommand());
        return $"{changed.Count} folder(s) offline";
    }

    /// <summary>
    /// Sets the monitoring mode of every folder of the open library (E04-S05) through
    /// <see cref="ChangeMonitoringModeCommand"/>, as the mode picker will.
    /// </summary>
    private async Task<string> SetFolderModeAsync(MonitoringMode mode)
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var sender = services.GetRequiredService<ISender>();
        var folders = await IndexedFolders.GetActiveAsync(library, CancellationToken.None);
        var failed = new List<string>();
        foreach (var folder in folders)
        {
            var result = await sender.Send(new ChangeMonitoringModeCommand(folder.Id, mode));
            if (result == ChangeMonitoringModeResult.NotFound)
            {
                failed.Add(folder.DisplayPath);
            }
        }

        if (failed.Count > 0)
        {
            throw new SmokeStepException($"couldn't set {mode} on {string.Join(", ", failed)}");
        }

        return $"{folders.Count} folder(s) set to {mode}";
    }

    /// <summary>
    /// Puts the sample library's folder back and raises a volume event, as plugging the drive in does, so the live
    /// check (E14-S07-T04) brings it back after its debounce, with no other step.
    /// </summary>
    private string PlugFolder()
    {
        var media = Path.Combine(options.DataDirectory, "media");
        Directory.Move(media + "-unplugged", media);
        services.GetRequiredService<WindowsVolumeWatcher>().SimulateVolumeChange();
        return media;
    }

    private static void CorruptIndexPage(string databasePath)
    {
        long pageSize;
        long rootPage;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA page_size";
            pageSize = (long)command.ExecuteScalar()!;
            command.CommandText = "SELECT rootpage FROM sqlite_master WHERE name = 'IX_media_item_hashes_content_hash'";
            rootPage = (long)command.ExecuteScalar()!;
        }

        using var file = new FileStream(databasePath, FileMode.Open, FileAccess.Write);
        file.Position = (rootPage - 1) * pageSize;
        file.Write(Enumerable.Repeat((byte)0xFF, (int)pageSize).ToArray());
    }

    private async Task<string?> LibraryAsync(SmokeStep step)
    {
        var words = SmokeScript.SplitTimeout(step.Argument, out _);
        if (words[0] == "open")
        {
            var folder = Path.GetFullPath(string.Join(' ', words[1..]), options.ScriptDirectory);
            await services.GetRequiredService<LibraryOpener>().OpenAsync(folder);
            return folder;
        }

        var libraries = Path.Combine(options.DataDirectory, "libraries");
        if (words[0] == "switch")
        {
            return await SwitchLibraryAsync(string.Join(' ', words[1..]), libraries);
        }

        if (words[0] == "import")
        {
            return await StartImportAsync(int.Parse(words[1], CultureInfo.InvariantCulture), step.Timeout);
        }

        var samples = options.SampleMediaDirectory ?? throw new SmokeStepException("tests/SampleMedia wasn't found");
        var media = Path.Combine(options.DataDirectory, "media");
        Directory.CreateDirectory(media);
        foreach (var file in SampleFiles)
        {
            File.Copy(Path.Combine(samples, file), Path.Combine(media, file), overwrite: false);
        }

        var sender = services.GetRequiredService<ISender>();
        var created = await sender.Send(new CreateLibraryCommand("Smoke sample", libraries));
        if (!created.Succeeded)
        {
            throw new SmokeStepException($"the library wasn't created: {created.LocationError?.ToString() ?? created.OpenError?.ToString()}");
        }

        await sender.Send(new AddLibraryFoldersCommand([new FolderHandle(media, "media")]));
        var grid = services.GetRequiredService<ThumbnailGridViewModel>();
        await PollAsync(async () => grid.Count >= SampleFiles.Count && await IsIdleAsync(), step.Timeout, $"{SampleFiles.Count} items, scanned and idle");
        return $"{grid.Count} items";
    }

    // Switches as the library list does, and says what the library left behind (E02-S08-T02).
    private async Task<string> SwitchLibraryAsync(string name, string libraries)
    {
        var sender = services.GetRequiredService<ISender>();
        var folder = Path.Combine(libraries, name + ".mfc");
        LeftLibrary? left;
        if (Directory.Exists(folder))
        {
            var opened = await sender.Send(new OpenLibraryCommand(folder));
            left = opened.Succeeded ? opened.Left : throw new SmokeStepException($"the library didn't open: {opened.Error}");
        }
        else
        {
            var created = await sender.Send(new CreateLibraryCommand(name, libraries));
            left = created.Succeeded ? created.Left : throw new SmokeStepException($"the library wasn't created: {created.LocationError?.ToString() ?? created.OpenError?.ToString()}");
        }

        return $"{name}; {left?.ContinuingItems ?? 0} work items of {left?.Name} continue later";
    }

    // Adds a folder with many copies of a sample image and returns while its import runs.
    private async Task<string> StartImportAsync(int count, TimeSpan timeout)
    {
        var samples = options.SampleMediaDirectory ?? throw new SmokeStepException("tests/SampleMedia wasn't found");
        var folder = Path.Combine(options.DataDirectory, "many");
        Directory.CreateDirectory(folder);
        for (var i = 0; i < count; i++)
        {
            File.Copy(Path.Combine(samples, "jpeg-icc-offset.jpg"), Path.Combine(folder, $"copy-{i:D5}.jpg"));
        }

        // The library's count, not the grid's: a search or scope left active would hide the new items.
        var sender = services.GetRequiredService<ISender>();
        async Task<int> CountAsync() => (await sender.Send(new GetLibraryStatisticsQuery()))?.Total ?? 0;
        var before = await CountAsync();
        var total = before;
        await sender.Send(new AddLibraryFoldersCommand([new FolderHandle(folder, "many")]));
        await PollAsync(async () => (total = await CountAsync()) > before, timeout, "the first imported items");
        return await IsIdleAsync() ? throw new SmokeStepException("the import ended already; use more files") : $"{total - before} of {count} items so far";
    }

    // The file picker is a native dialog, so this copies sample files to a folder of their own and imports them as
    // picked files (E03-S05). Not awaited: the result message is a modal dialog, which the dialog-* steps drive.
    private string ImportFiles(string argument)
    {
        var samples = options.SampleMediaDirectory ?? throw new SmokeStepException("tests/SampleMedia wasn't found");
        var picked = Path.Combine(options.DataDirectory, "picked");
        Directory.CreateDirectory(picked);
        var files = new List<FileLocation>();
        foreach (var name in argument.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var target = Path.Combine(picked, name);
            File.Copy(Path.Combine(samples, name), target, overwrite: true);
            files.Add(Infrastructure.Files.LocalFolder.ToLocation(target));
        }

        _ = services.GetRequiredService<FileImporter>().ImportAsync(files);
        return picked;
    }

    // A real drag from File Explorer can't be scripted, so this copies sample files (and a folder for "folder:<name>") to
    // a folder of their own and runs the drop path with them (E03-S06). Not awaited: a dropped folder opens the folders
    // dialog, which the dialog-* steps drive, and the summary comes after it closes.
    private string Drop(string argument)
    {
        var samples = options.SampleMediaDirectory ?? throw new SmokeStepException("tests/SampleMedia wasn't found");
        var dropped = Path.Combine(options.DataDirectory, "dropped");
        Directory.CreateDirectory(dropped);
        var paths = new List<Ui.ViewModels.Libraries.DroppedPath>();
        foreach (var name in argument.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.StartsWith("folder:", StringComparison.Ordinal))
            {
                var folder = Path.Combine(dropped, name["folder:".Length..]);
                Directory.CreateDirectory(folder);
                File.Copy(Path.Combine(samples, "gif-static.gif"), Path.Combine(folder, "gif-static.gif"), overwrite: true);
                File.Copy(Path.Combine(samples, "jpeg-icc-offset.jpg"), Path.Combine(folder, "jpeg-icc-offset.jpg"), overwrite: true);
                paths.Add(new Ui.ViewModels.Libraries.DroppedPath(folder, IsFolder: true));
                continue;
            }

            var target = Path.Combine(dropped, name);
            File.Copy(Path.Combine(samples, name), target, overwrite: true);
            paths.Add(new Ui.ViewModels.Libraries.DroppedPath(target, IsFolder: false));
        }

        _ = services.GetRequiredService<Ui.ViewModels.Libraries.DropImportViewModel>().DropAsync(paths);
        return dropped;
    }

    // A crash can't be scripted (the process ends), so this shows the crash card as the next start does (E19-S08):
    // the report is built from this run's own log, redacted, saved to logs\crash-reports and offered on the card.
    private async Task<string> SeedCrashAsync()
    {
        var startedAt = services.GetRequiredService<IRunMarker>().StartedAt ?? DateTimeOffset.Now.AddMinutes(-1);
        var now = DateTimeOffset.Now;
        var text = DiagnosticsTexts.From(services.GetRequiredService<Ui.Localization.Localizer>());
        var report = await services.GetRequiredService<DiagnosticsReportBuilder>()
            .BuildAsync(Ui.About.AppVersion.Current.Text, text, startedAt, now, now, CancellationToken.None);
        var file = services.GetRequiredService<ICrashReportStore>().Save(startedAt, report.Text);
        services.GetRequiredService<CrashReportViewModel>().Show(new CrashReport(startedAt, Ui.About.AppVersion.Current.Text, report, file));
        return file;
    }

    // The activity log fills as the app works. This adds a spread of events over a few days, including a warning and
    // an error, so the window shows its day headers, links and Errors filter (E15-S04).
    private async Task<string> SeedActivityAsync()
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var folder = (await library.Folders.GetAllAsync(CancellationToken.None)).FirstOrDefault() ?? throw new SmokeStepException("the library has no folder");
        var now = DateTimeOffset.UtcNow;
        ActivityEvent Make(ActivityEventType type, ActivitySeverity severity, TimeSpan ago, string? subject, params (string Name, long Value)[] counts) =>
            ActivityEvent.Create(type, severity, now - ago, subject, counts.ToDictionary(count => count.Name, count => count.Value), folder.Id);

        ActivityEvent[] events =
        [
            Make(ActivityEventType.Rescan, ActivitySeverity.Info, TimeSpan.FromMinutes(20), folder.DisplayPath, (ActivityCounts.Added, 4), (ActivityCounts.Modified, 2), (ActivityCounts.Missing, 1)),
            Make(ActivityEventType.BulkEdit, ActivitySeverity.Info, TimeSpan.FromHours(1), null, (ActivityCounts.Edited, 12)),
            Make(ActivityEventType.Analysis, ActivitySeverity.Warning, TimeSpan.FromHours(30), folder.DisplayPath, (ActivityCounts.Items, 40), (ActivityCounts.Failed, 3)),
            Make(ActivityEventType.Import, ActivitySeverity.Info, TimeSpan.FromHours(31), folder.DisplayPath, (ActivityCounts.Items, 40)),
            Make(ActivityEventType.Import, ActivitySeverity.Error, TimeSpan.FromDays(4), folder.DisplayPath, (ActivityCounts.Items, 8), (ActivityCounts.Failed, 8)),
            Make(ActivityEventType.FolderAdded, ActivitySeverity.Info, TimeSpan.FromDays(4.1), folder.DisplayPath),
        ];
        foreach (var activity in events)
        {
            await library.Activity.AddAsync(activity, CancellationToken.None);
        }

        services.GetRequiredService<ActivityChanges>().Raise();
        return $"{events.Length} events";
    }

    // Runs the drop of the selected items on a navigation entry, as the end of a drag from the grid does (E11-S02-T03):
    // a real drag can't be scripted. It checks the entry's drop hint and the toast the drop leaves.
    private async Task<string> DropOnEntryAsync(string label)
    {
        var navigation = services.GetRequiredService<NavigationPanelViewModel>();
        var entry = FindEntry(label);
        var selection = services.GetRequiredService<SelectionModel>();
        var payload = new ItemDragPayload(selection.Snapshot(), selection.Count);
        if (payload.Count == 0 || entry.DropItems is null || entry.DropHint is null)
        {
            throw new SmokeStepException($"'{label}' takes no drop of {payload.Count} items");
        }

        var hint = entry.DropHint(payload);
        await entry.DropItems(payload);
        return hint;
    }

    // A real drag can't be scripted, so this ends one: the selected items are dropped at an insertion index of the open
    // collection's results, 0 for before the first item, the item count for after the last (E11-S03).
    private async Task<string> DropReorderAsync(string argument)
    {
        if (!int.TryParse(argument, CultureInfo.InvariantCulture, out var index))
        {
            throw new SmokeStepException("the argument is an insertion index");
        }

        var grid = services.GetRequiredService<Ui.ViewModels.Browser.ThumbnailGridViewModel>();
        if (grid.Ordering is not { CanReorder: true })
        {
            throw new SmokeStepException("the results can't be reordered now");
        }

        await grid.DropReorderAsync(index);
        return $"dropped at {index}";
    }

    // Finds a navigation entry by its label at any depth of the tree.
    private NavigationEntry FindEntry(string label) =>
        services.GetRequiredService<NavigationPanelViewModel>().Sections.SelectMany(section => section.Entries).Select(candidate => candidate.Find(found => found.Label == label)).FirstOrDefault(found => found is not null)
            ?? throw new SmokeStepException($"no navigation entry is called '{label}'");

    // Runs the drop of a collection on another one ("Kyoto > Trips") or on the Collections header ("Kyoto > top"), as the
    // end of a drag in the tree does (E11-S04-T02): a real drag can't be scripted. It checks the target's drop rule: the
    // drop must be allowed, or, for drop-collection-refused, refused with a reason.
    private async Task<string> DropCollectionAsync(string argument, bool expectRefused)
    {
        var parts = argument.Split('>', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new SmokeStepException("use 'Name > Target', or 'Name > top' for the top level");
        }

        var dragged = FindEntry(parts[0]);
        var payload = new CollectionDragPayload(dragged.CollectionId ?? throw new SmokeStepException($"'{parts[0]}' is not a collection"), dragged.Label);
        var navigation = services.GetRequiredService<NavigationPanelViewModel>();
        var header = navigation.Sections.Single(section => section.Key == CollectionNavigation.SectionKey);
        var target = parts[1] == "top" ? null : FindEntry(parts[1]);
        var rule = (target is null ? header.CollectionDropRule : target.CollectionDropRule) ?? throw new SmokeStepException($"'{parts[1]}' takes no collection");
        var drop = target is null ? header.DropCollection : target.DropCollection;
        var hint = rule(payload);
        if (expectRefused)
        {
            return hint.IsAllowed ? throw new SmokeStepException($"the drop on '{parts[1]}' should be refused but says '{hint.Text}'") : hint.Text;
        }

        if (!hint.IsAllowed || drop is null)
        {
            throw new SmokeStepException($"the drop on '{parts[1]}' is refused: '{hint.Text}'");
        }

        await drop(payload);
        return hint.Text;
    }

    // Opens a group of the main menu ("library"), or a submenu of it ("library > Menu_Maintenance"), or closes the menu.
    private string OpenMainMenu(string argument)
    {
        var menu = window.GetVisualDescendants().OfType<Menu>().FirstOrDefault(candidate => candidate.Name == "MainMenu")
            ?? throw new SmokeStepException("the window has no main menu");
        menu.Close();
        openMainMenu = null;
        if (argument == "close")
        {
            return "closed";
        }

        var parts = argument.Split('>', 2, StringSplitOptions.TrimEntries);
        var group = menu.Items.OfType<MenuGroupViewModel>().FirstOrDefault(candidate => candidate.Group == parts[0])
            ?? throw new SmokeStepException($"no menu group is called '{parts[0]}'");
        var item = (MenuItem)menu.ContainerFromItem(group)!;
        item.Open();
        if (parts.Length == 2)
        {
            var entry = group.Items.OfType<MenuSubmenu>().FirstOrDefault(candidate => candidate.HeaderKey == parts[1])
                ?? throw new SmokeStepException($"'{parts[0]}' has no submenu '{parts[1]}'");
            item.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            item = item.ContainerFromItem(entry) as MenuItem ?? throw new SmokeStepException($"the submenu '{parts[1]}' isn't shown");
            item.Open();
        }

        openMainMenu = item;
        return argument;
    }

    // Right-clicks a control by its name (e.g. Scroller, for the tile menu) or a navigation entry by its label.
    private string OpenContextMenu(string argument)
    {
        openContextMenu?.Close();
        openContextMenu = null;
        if (argument == "close")
        {
            return "closed";
        }

        var target = (Control?)FindVisible(argument)
            ?? window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.DataContext is NavigationEntry entry && entry.Label == argument)
            ?? throw new SmokeStepException($"no shown control or navigation entry is called '{argument}'");
        using (MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => openContextMenu = menu, handledEventsToo: true))
        {
            target.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
            Dispatcher.UIThread.RunJobs();
        }

        return openContextMenu is null ? throw new SmokeStepException($"'{argument}' opened no menu") : argument;
    }

    // Starts an action of an entry's context menu ("Trips > New sub-collection…"), not awaited: it shows a modal dialog.
    private string StartEntryAction(string argument)
    {
        var parts = argument.Split('>', 2, StringSplitOptions.TrimEntries);
        var entry = FindEntry(parts[0]);
        var action = entry.Actions.FirstOrDefault(candidate => candidate.Label == (parts.Length == 2 ? parts[1] : string.Empty))
            ?? throw new SmokeStepException($"'{parts[0]}' has no action '{(parts.Length == 2 ? parts[1] : string.Empty)}'");
        action.Command.Execute(null);
        return action.Label;
    }

    // Picks a navigation entry by its key, as a click does (E12-S05-T03).
    private string SelectNavigationEntry(string key)
    {
        var navigation = services.GetRequiredService<NavigationPanelViewModel>();
        var entry = navigation.Sections.SelectMany(section => section.Entries).Select(candidate => candidate.Find(found => found.Key == key || found.Label == key)).FirstOrDefault(found => found is not null)
            ?? throw new SmokeStepException($"no navigation entry has the key or label '{key}'");
        navigation.Select(entry);
        return entry.Label;
    }

    // The sample files are all different. This gives the first four items two shared content hashes and groups them, so
    // the library has two Open duplicate groups (E12-S05).
    private async Task<Infrastructure.Abstractions.Repositories.MediaItemSummary> FindItemAsync(string name)
    {
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        return page.FirstOrDefault(item => string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{name}'");
    }

    // A user's description of an item, so that two sides of a metadata import can differ (MFC-494).
    private async Task<string> DescribeAsync(string argument)
    {
        var words = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 2)
        {
            throw new SmokeStepException("expected a file name and a description");
        }

        var item = await FindItemAsync(words[0]);
        var result = await services.GetRequiredService<ISender>().Send(new EditMetadataCommand(
            [item.Id],
            [new MetadataEdit.SetField(DescriptiveField.Description, FieldValue.FromText(words[1]))]));
        return result.Error is null ? words[0] : throw new SmokeStepException($"the description was refused: {result.Error}");
    }

    private async Task<string> ExcludeAsync(string name)
    {
        var item = await FindItemAsync(name);
        await services.GetRequiredService<ISender>().Send(new ExcludeItemsCommand([item.Id]));
        return name;
    }

    // A sample with one byte more, under another name in the library's media folder: the same picture, other contents.
    private async Task<string> AddCopyAsync(SmokeStep step)
    {
        var words = step.Argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 2)
        {
            throw new SmokeStepException("expected a sample file name and a new name");
        }

        var samples = options.SampleMediaDirectory ?? throw new SmokeStepException("tests/SampleMedia wasn't found");
        var target = Path.Combine(options.DataDirectory, "media", words[1]);
        var grid = services.GetRequiredService<ThumbnailGridViewModel>();
        var before = grid.Count;
        await File.WriteAllBytesAsync(target, [.. await File.ReadAllBytesAsync(Path.Combine(samples, words[0])), 0]);
        await PollAsync(async () => grid.Count > before && await IsIdleAsync(), step.Timeout, $"'{words[1]}' scanned and idle");
        return target;
    }

    private async Task<string> SeedDuplicatesAsync()
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var items = (await library.Items.GetPageAsync(0, 4, CancellationToken.None)).ToList();
        if (items.Count < 4)
        {
            throw new SmokeStepException("the library needs four items");
        }

        for (var i = 0; i < items.Count; i++)
        {
            items[i].SetHashes(items[i].Hashes with { ContentHash = (UInt128)(i / 2) + 1 });
        }

        await library.Items.UpdateRangeAsync(items, CancellationToken.None);
        while (await library.Duplicates.ReconcileAsync(100, DateTimeOffset.UtcNow, CancellationToken.None) is { Hashes: > 0 })
        {
        }

        return $"{await library.Duplicates.CountAsync(null, CancellationToken.None)} groups";
    }

    // Fields of every kind the Custom fields dialog shows (E07-S06): values on the first four items, one of them a text
    // that isn't a number, so a type change has an item that doesn't fit, and a deleted field with a value.
    private async Task<string> SeedCustomFieldsAsync()
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var items = (await library.Items.GetPageAsync(0, 4, CancellationToken.None)).ToList();
        if (items.Count < 4)
        {
            throw new SmokeStepException("the library needs four items");
        }

        var sender = services.GetRequiredService<ISender>();
        async Task<Id<CustomField>> CreateAsync(string name, CustomFieldType type, string? unit = null, params string[] choices)
        {
            var result = await sender.Send(new CreateCustomFieldCommand(name, type, unit, choices));
            return result.FieldId ?? throw new SmokeStepException($"the field '{name}' was refused: {result.Error}");
        }

        async Task SetAsync(int item, MetadataEdit edit)
        {
            var result = await sender.Send(new EditMetadataCommand([items[item].Id], [edit]));
            if (result.Error is not null)
            {
                throw new SmokeStepException($"a value was refused: {result.Error}");
            }
        }

        var eventField = await CreateAsync("Event", CustomFieldType.Choice, null, "Wedding", "Birthday", "Holiday");
        var rating = await CreateAsync("Rating", CustomFieldType.Rating);
        var source = await CreateAsync("Source", CustomFieldType.Text);
        await CreateAsync("Distance", CustomFieldType.Number, "km");
        var taken = await CreateAsync("Taken over on", CustomFieldType.Date);
        var remarks = await CreateAsync("Remarks", CustomFieldType.Text);

        for (var i = 0; i < items.Count; i++)
        {
            await SetAsync(i, new MetadataEdit.SetCustomChoice(eventField, i == 0 ? "Wedding" : "Birthday"));
            await SetAsync(i, new MetadataEdit.SetCustomField(source, CustomFieldValue.FromText(i == 0 ? "Grandma's album" : (i * 10).ToString(CultureInfo.CurrentCulture))));
        }

        await SetAsync(0, new MetadataEdit.SetCustomField(rating, CustomFieldValue.FromRating(4)));
        await SetAsync(0, new MetadataEdit.SetCustomField(taken, CustomFieldValue.FromDate(new DateOnly(2026, 12, 24))));
        await SetAsync(1, new MetadataEdit.SetCustomField(remarks, CustomFieldValue.FromText("Scanned")));
        var deleted = await sender.Send(new DeleteCustomFieldCommand(remarks));
        return deleted.Error is null ? "5 fields, 1 deleted" : throw new SmokeStepException($"the field wasn't deleted: {deleted.Error}");
    }

    // Gives the first two sample images perceptual hashes two bits apart and checks them, so the library has a visual
    // near-duplicate group (E12-S02).
    private async Task<string> SeedVisualDuplicatesAsync()
    {
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var images = (await library.Items.GetPageAsync(0, 1000, CancellationToken.None)).Where(item => item.MediaType == MediaType.Image).Take(2).ToList();
        if (images.Count < 2)
        {
            throw new SmokeStepException("the library needs two images");
        }

        var hash = images[0].Hashes.PerceptualHash ?? 0x0123_4567_89AB_CDEFUL;
        images[0].SetHashes(images[0].Hashes with { PerceptualHash = hash });
        images[1].SetHashes(images[1].Hashes with { PerceptualHash = hash ^ 0b101UL });
        await library.Items.UpdateRangeAsync(images, CancellationToken.None);
        var detector = services.GetRequiredService<VisualDuplicateDetector>();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var result = await detector.ReconcileAsync(library, VisualDuplicateDetector.BatchSize, CancellationToken.None);
            if (result is { Items: 0 })
            {
                // Strict also needs a cosine of 0.80 when both images have embeddings, so check the group was made.
                if ((await library.VisualDuplicates.GetGroupsOfAsync([images[0].Id], CancellationToken.None)).Count == 0)
                {
                    throw new SmokeStepException("the two images weren't grouped; their embeddings may be too far apart");
                }

                return $"{await library.Duplicates.CountAsync(null, CancellationToken.None)} groups";
            }

            if (result is null)
            {
                // The vector index is still loading.
                await Task.Delay(100);
            }
        }

        throw new SmokeStepException("the visual duplicate queue didn't empty");
    }

    // Marks an item as indexed for search now, as an analysis does, which otherwise needs the AI model (MFC-1246).
    private async Task<string> SeedAnalyzedAsync(string fileName)
    {
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{fileName}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        await library.AnalyzerStates.SetAsync([AnalyzerState.Done(summary.Id, AnalyzerKeys.Embedding, null, now)]);
        return $"marked {fileName} as analyzed";
    }

    // Keyframes exist only after AI analysis, which needs the model. This does what the analysis does for them: it
    // samples the real video, stores the keyframes and writes their pictures (E14-S13), so the strip shows.
    private async Task<string> SeedKeyframesAsync(string fileName)
    {
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{fileName}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var metadata = await library.Items.GetTechnicalMetadataAsync(summary.Id) ?? throw new SmokeStepException("the item has no metadata yet");
        var path = Path.Combine(options.DataDirectory, "media", fileName);
        var content = new MediaContent(summary.Id, summary.FileModifiedAt, _ => Task.FromResult<Stream>(File.OpenRead(path))) { LocalPath = path };
        MediaFormatDetection format;
        await using (var stream = File.OpenRead(path))
        {
            format = await services.GetRequiredService<IMediaFormatRegistry>().DetectAsync(stream, fileName, CancellationToken.None);
        }

        using var sample = await services.GetRequiredService<IFrameSampler>().SampleAsync(content, format, metadata, FrameSamplingOptions.Default, CancellationToken.None);
        if (sample.Frames.Count == 0)
        {
            throw new SmokeStepException($"no frames were sampled ({string.Join(", ", sample.Warnings.Select(warning => warning.Code))})");
        }

        await library.Keyframes.ReplaceAsync(summary.Id, [.. sample.Frames.Select(frame => frame.ToKeyframe(summary.Id))], CancellationToken.None);
        await services.GetRequiredService<IKeyframeThumbnails>().StoreAsync(library.Layout, summary.Id, sample.Frames, CancellationToken.None);
        return $"{sample.Frames.Count} keyframes";
    }

    // A report with many matches to review, for Merge all (MFC-1202).
    private async Task<string> SeedReviewAsync(string argument)
    {
        if (!int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count == 0)
        {
            throw new SmokeStepException("expected how many matches to review");
        }

        // The package is of this library: its "old" items match the "new" ones, which have no metadata yet. No files exist.
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var folder = (await library.Folders.GetAllAsync(CancellationToken.None))[0];
        var now = DateTimeOffset.Now;
        List<MediaItem> Add(string prefix) =>
        [
            .. Enumerable.Range(1, count).Select(number =>
            {
                var item = MediaItem.Discover(folder.Id, RelativePath.From($"{prefix}/IMG_{number:D5}.jpg"), MediaType.Image, 1_000_000 + number, now, now, null, now);
                item.ChangeStatus(MediaItemStatus.Pending, now);
                item.ChangeStatus(MediaItemStatus.Indexed, now);
                return item;
            }),
        ];
        var old = Add("old");
        var added = Add("new");
        await library.Items.AddRangeAsync([.. old, .. added], CancellationToken.None);
        await library.Metadata.UpdateManyAsync(
            [.. old.Select(item => item.Id)],
            new MetadataOperation(MetadataOperationKind.BulkEdit),
            metadata =>
            {
                metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Harbour at dawn"), now);
                metadata.EditValue(DescriptiveField.Description, FieldValue.FromText("Fishing boats leaving a harbour at dawn."), now);
                return true;
            });

        Directory.CreateDirectory(Path.GetDirectoryName(library.Layout.ImportedPackagePath)!);
        await library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, library.Layout.ImportedPackagePath);
        var opened = await services.GetRequiredService<ILibraryPackageReader>().OpenAsync(library.Layout.ImportedPackagePath);
        await using var package = opened.Package ?? throw new SmokeStepException($"the package can't be read: {opened.Refusal}");

        PackageImportItem Row(MediaItem item, PackageMatchOutcome outcome, PackageMatchKind kind, int? similarity) => new()
        {
            PackageItemId = item.Id.Value,
            FolderLabel = "Archive",
            RelativePath = item.Path.Value,
            MediaType = item.MediaType,
            SizeBytes = item.SizeBytes,
            FileCreatedAt = now,
            FileModifiedAt = now,
            Outcome = outcome,
            Kind = kind,
            Similarity = similarity,
        };
        await library.ImportReport.ReplaceAsync(new PackageImportReport(
            new PackageImport
            {
                Id = Guid.CreateVersion7(),
                PackageName = "Archive.mfcpkg",
                PackageSize = new FileInfo(library.Layout.ImportedPackagePath).Length,
                PackageCreatedAt = package.Manifest.CreatedAt,
                StartedAt = now,
                FinishedAt = now,
                Summary = new PackageImportSummary(),
            },
            [
                .. old.Select((item, index) => Row(item, PackageMatchOutcome.NeedsReview, PackageMatchKind.LookAlike, 99 - (index % 10))),
                .. added.Select((item, index) => index % 3 == 0
                    ? Row(item, PackageMatchOutcome.Unmatched, PackageMatchKind.None, null)
                    : Row(item, PackageMatchOutcome.Matched, PackageMatchKind.ContentHash, null)),
            ],
            [.. old.Select((item, index) => new PackageImportMatch { PackageItemId = item.Id.Value, ItemId = added[index].Id, Rank = 0, Similarity = 99 - (index % 10) })],
            []));
        return $"{count} matches to review";
    }

    // Embeddings need the AI model. This stores vectors of a small smoke model, as the analysis does, so that "find
    // similar" from the image finds the video at its last keyframe (E09-S06-T03): the image's vector is the last
    // keyframe's, the other keyframes point elsewhere, and the whole-video vector is their mean.
    private async Task<string> SeedMatchAsync(string argument)
    {
        var names = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (names.Length != 2)
        {
            throw new SmokeStepException("expected a video and an image file name");
        }

        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        Infrastructure.Abstractions.Repositories.MediaItemSummary Find(string name) => page.FirstOrDefault(item => string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{name}'");
        var video = Find(names[0]);
        var image = Find(names[1]);
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var keyframes = await library.Keyframes.GetForItemAsync(video.Id, CancellationToken.None);
        if (keyframes.Count < 2)
        {
            throw new SmokeStepException("the video needs two or more keyframes: run seed-keyframes first");
        }

        const int Dimension = 8;
        var now = DateTimeOffset.Now;
        var model = ModelRegistration.Create("smoke", "match-vectors", "1", null, Dimension, now);
        await library.Models.AddAsync(model, CancellationToken.None);
        static float[] Axis(int axis)
        {
            var vector = new float[Dimension];
            vector[axis] = 1;
            return vector;
        }

        var frameVectors = keyframes.Select((_, i) => i == keyframes.Count - 1 ? Axis(0) : Axis(1 + (i % (Dimension - 1)))).ToList();
        var mean = new float[Dimension];
        foreach (var vector in frameVectors)
        {
            for (var i = 0; i < Dimension; i++)
            {
                mean[i] += vector[i] / frameVectors.Count;
            }
        }

        List<Embedding> embeddings = [Embedding.Create(video.Id, model, EmbeddingKind.Image, mean, now)];
        embeddings.AddRange(keyframes.Select((keyframe, i) => Embedding.Create(video.Id, model, EmbeddingKind.Image, frameVectors[i], now, keyframe.Id)));
        await library.Embeddings.ReplaceAsync(video.Id, model.Id, embeddings, CancellationToken.None);
        await library.Embeddings.ReplaceAsync(image.Id, model.Id, [Embedding.Create(image.Id, model, EmbeddingKind.Image, Axis(0), now)], CancellationToken.None);
        return $"best keyframe at {keyframes[^1].Timestamp}";
    }

    // Two describer runs need the AI model. This applies two completed runs as the analysis does, keeping the first as
    // the previous run, so the item has runs to compare (E08-S06): "differ" changes the title, the description, the
    // objects and the tags, and gives the title a user edit before the second run; "agree" gives both runs the same results.
    private async Task<string> SeedHistoryAsync(string argument)
    {
        var parts = argument.Split(' ', 3);
        var count = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var days = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, parts[2], StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{parts[2]}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var clock = (SmokeTimeProvider)services.GetRequiredService<TimeProvider>();
        clock.Behind = TimeSpan.FromDays(days);
        try
        {
            for (var edit = 1; edit <= count; edit++)
            {
                var title = FieldValue.FromText(string.Create(CultureInfo.InvariantCulture, $"Seeded title {edit}"));
                await library.Metadata.UpdateAsync(
                    summary.Id,
                    new MetadataOperation(MetadataOperationKind.Edit),
                    metadata => metadata.EditValue(DescriptiveField.Title, title, clock.GetUtcNow()));
            }
        }
        finally
        {
            clock.Behind = TimeSpan.Zero;
        }

        return $"{count} edits from {days} days ago";
    }

    private async Task<string> SeedRunsAsync(string argument)
    {
        var space = argument.IndexOf(' ', StringComparison.Ordinal);
        var mode = argument[..space];
        var staged = mode == "staged";
        var differ = mode == "differ" || staged;
        var fileName = argument[(space + 1)..];
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{fileName}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var first = DateTimeOffset.Now.AddDays(-17);
        var second = DateTimeOffset.Now.AddHours(-1);
        var older = ModelRegistration.Create("smoke", "llava-1.5", "1.5", null, null, first);
        var newer = ModelRegistration.Create("smoke", "llava-1.6", "1.6", null, null, second);
        await library.Models.AddAsync(older, CancellationToken.None);
        await library.Models.AddAsync(newer, CancellationToken.None);

        (DescriptiveField, FieldValue)[] before =
        [
            (DescriptiveField.Title, FieldValue.FromText("Beach")),
            (DescriptiveField.Description, FieldValue.FromText("Two people walking on the beach at sunset.")),
            (DescriptiveField.Summary, FieldValue.FromText("A calm evening by the sea.")),
            (DescriptiveField.Objects, FieldValue.FromList(["person", "sea", "sand"])),
            (DescriptiveField.Scenes, FieldValue.FromList(["beach"])),
        ];
        (DescriptiveField, FieldValue)[] after = differ
            ?
            [
                (DescriptiveField.Title, FieldValue.FromText("Beach day")),
                (DescriptiveField.Description, FieldValue.FromText("Two people and a dog walking on the sandy beach at sunset.")),
                (DescriptiveField.Summary, FieldValue.FromText("A calm evening by the sea.")),
                (DescriptiveField.Objects, FieldValue.FromList(["person", "dog", "sand"])),
                (DescriptiveField.Scenes, FieldValue.FromList(["beach"])),
            ]
            : before;
        string[] tagsBefore = ["beach", "sea", "sunset"];
        string[] tagsAfter = differ ? ["beach", "dog", "sunset"] : tagsBefore;
        await library.Metadata.UpdateAsync(summary.Id, new MetadataOperation(MetadataOperationKind.Edit), metadata =>
        {
            Apply(metadata, older, first, before, tagsBefore);
            if (differ)
            {
                metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), first.AddDays(1));
            }

            if (staged)
            {
                // A staged re-analysis (E08-S06-T03): the newer run is stored for review and changes nothing yet.
                var run = AnalysisRun.Start(summary.Id, AnalyzerKeys.Describer, newer, "smoke", second);
                run.Complete(second);
                metadata.StageRun(
                    run,
                    after.Select(value => AiFieldValue.For(run, value.Item1, value.Item2, null, second)),
                    tagsAfter.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.9, second)));
            }
            else
            {
                Apply(metadata, newer, second, after, tagsAfter);
            }
        });

        // An analysed item is Indexed, so it is in the review and suggestions queues (E08-S01, E08-S06).
        var item = await library.Items.GetAsync(summary.Id, CancellationToken.None) ?? throw new SmokeStepException($"item '{fileName}' is gone");
        if (item.Status != MediaItemStatus.Indexed)
        {
            if (item.Status == MediaItemStatus.Discovered)
            {
                item.ChangeStatus(MediaItemStatus.Pending, second);
            }

            item.ChangeStatus(MediaItemStatus.Indexed, second);
            await library.Items.UpdateAsync(item, CancellationToken.None);
        }

        return staged ? "a run and a staged run" : differ ? "two runs that differ" : "two runs that agree";

        void Apply(ItemMetadata metadata, ModelRegistration model, DateTimeOffset at, (DescriptiveField Field, FieldValue Value)[] values, string[] tags)
        {
            var run = AnalysisRun.Start(summary.Id, AnalyzerKeys.Describer, model, "smoke", at);
            run.Complete(at);
            metadata.ApplyRun(
                run,
                values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, at)),
                tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.9, at)),
                retainedPreviousRuns: 1);
        }
    }

    // The tab strip can't take the focus, so a script picks the details panel's tab here (E06-S09-T06).
    private string ShowDetailsTab(string name)
    {
        if (!Enum.TryParse<MediaFileClassifier.Ui.Shell.DetailsTab>(name, ignoreCase: true, out var tab))
        {
            throw new SmokeStepException("expected overview, technical, transcript or history");
        }

        var panel = services.GetRequiredService<DetailsPanelViewModel>();
        panel.SelectedTab = (int)tab;
        return panel.SelectedTab == (int)tab ? tab.ToString() : throw new SmokeStepException($"the {tab} tab isn't available for the shown item");
    }

    // Transcripts need FFmpeg and a Whisper model. This stores what the analysis stores for a video: a transcript of
    // speech (six English lines), or the "no speech" or "no audio" result (E06-S09-T06).
    private async Task<string> SeedTranscriptAsync(string argument)
    {
        var parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0] is not ("speech" or "nospeech" or "noaudio"))
        {
            throw new SmokeStepException("expected speech|nospeech|noaudio and a file name");
        }

        var fileName = parts[1];
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{fileName}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var now = DateTimeOffset.UtcNow;
        var model = await library.Models.GetOrAddAsync(new ModelIdentity(ProviderIds.Fake, "smoke-whisper", "1", null), now, CancellationToken.None);
        var run = AnalysisRun.Start(summary.Id, AnalyzerKeys.Transcript, model, null, now);
        run.Complete(now);
        string[] lines =
        [
            "Hi everyone, welcome back to the channel.",
            "Today we're at the beach for the sunset.",
            "We watched the sunset over the water while the dog ran along the shore.",
            "It was windy, so we put on our jackets.",
            "Later we walked back to the car and drove home.",
            "Thanks for watching, see you in the next one.",
        ];
        var kind = parts[0] switch { "speech" => TranscriptKind.Speech, "nospeech" => TranscriptKind.NoSpeech, _ => TranscriptKind.NoAudio };
        var segments = kind == TranscriptKind.Speech
            ? lines.Select((text, index) => (TimeSpan.FromSeconds(index * 6.5), TimeSpan.FromSeconds((index * 6.5) + 6), text)).ToList()
            : [];
        var transcript = ItemTranscript.For(run, kind, "en", segments, now);
        List<AiFieldValue> values = kind == TranscriptKind.Speech ? [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(transcript.Text), null, now)] : [];
        var state = AnalyzerState.Done(summary.Id, AnalyzerKeys.Transcript, run.Id, now);
        await library.AnalyzerStates.StoreTranscriptRunAsync(run, values, library.Library.Settings.RetainedPreviousRuns, state, transcript, false, null, CancellationToken.None);
        return $"{kind}, {segments.Count} segments";
    }

    // No describer reports confidence yet, so a smoke run can't get scored AI values by analysing. This stores one AI run
    // for the item as a scoring provider would: a low title, a high summary, no score on the description, and tags that
    // are low, high, medium and unscored (E08-S05).
    private async Task<string> SeedConfidenceAsync(string fileName)
    {
        var source = services.GetRequiredService<IMediaResultSource>();
        var page = await source.GetPageAsync(0, await source.CountAsync(CancellationToken.None), CancellationToken.None);
        var summary = page.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SmokeStepException($"no item named '{fileName}'");
        var library = services.GetRequiredService<ILibrarySession>().Current ?? throw new SmokeStepException("no library is open");
        var now = DateTimeOffset.UtcNow;
        var model = await library.Models.GetOrAddAsync(new ModelIdentity(ProviderIds.Fake, "scoring-describer", "1", null), now, CancellationToken.None);
        var run = AnalysisRun.Start(summary.Id, AnalyzerKeys.Describer, model, "smoke-1", now);
        run.Complete(now);
        List<AiFieldValue> values =
        [
            AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("Beach day"), 0.32, now),
            AiFieldValue.For(run, DescriptiveField.Description, FieldValue.FromText("Two people walking along the water."), null, now),
            AiFieldValue.For(run, DescriptiveField.Summary, FieldValue.FromText("A calm afternoon at the shore."), 0.93, now),
            AiFieldValue.For(run, DescriptiveField.Objects, FieldValue.FromList(["person", "boat"]), 0.65, now),
        ];
        List<TagAssignment> tags =
        [
            TagAssignment.Ai(run, TagName.From("sunset"), 0.32, now, null),
            TagAssignment.Ai(run, TagName.From("beach"), 0.95, now, null),
            TagAssignment.Ai(run, TagName.From("dog"), 0.65, now, null),
            TagAssignment.Ai(run, TagName.From("sea"), null, now, null),
        ];
        var state = AnalyzerState.Done(summary.Id, AnalyzerKeys.Describer, run.Id, now);
        await library.AnalyzerStates.ApplyRunAsync(run, values, tags, library.Library.Settings.RetainedPreviousRuns, state, null, CancellationToken.None);

        // An analysed item is Indexed, so it is in the review queue too (E08-S01, D623).
        var item = await library.Items.GetAsync(summary.Id, CancellationToken.None) ?? throw new SmokeStepException($"item '{fileName}' is gone");
        if (item.Status != MediaItemStatus.Indexed)
        {
            if (item.Status == MediaItemStatus.Discovered)
            {
                item.ChangeStatus(MediaItemStatus.Pending, now);
            }

            item.ChangeStatus(MediaItemStatus.Indexed, now);
            await library.Items.UpdateAsync(item, CancellationToken.None);
        }

        return "4 values and 4 tags";
    }

    private async Task<string> SelectAsync(string fileName)
    {
        var source = services.GetRequiredService<IMediaResultSource>();
        var count = await source.CountAsync(CancellationToken.None);
        const int PageSize = 200;
        for (var offset = 0; offset < count; offset += PageSize)
        {
            var page = await source.GetPageAsync(offset, PageSize, CancellationToken.None);
            for (var i = 0; i < page.Count; i++)
            {
                if (string.Equals(page[i].FileName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    await services.GetRequiredService<ThumbnailGridViewModel>().ClickAsync(offset + i, SelectionGesture.Replace);
                    return $"item {offset + i + 1} of {count}";
                }
            }
        }

        throw new SmokeStepException($"no item named '{fileName}' among the {count} results");
    }

    private void SetSetting(string argument)
    {
        var space = argument.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            throw new SmokeStepException("expected a setting key and a value");
        }

        var key = argument[..space];
        var text = argument[(space + 1)..].Trim();
        var definition = services.GetRequiredService<SettingRegistry>().Find(key)
            ?? throw new SmokeStepException($"no setting '{key}'");
        JsonElement json;
        try
        {
            using var document = JsonDocument.Parse(text);
            json = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            json = JsonSerializer.SerializeToElement(text);
        }

        if (!definition.TryDeserialize(json, out var value))
        {
            throw new SmokeStepException($"'{text}' isn't a valid value for {key}");
        }

        services.GetRequiredService<ISettingsStore>().SetValue(definition, value);
    }

    private string? PressKey(string gestureText, Interactive target)
    {
        SmokeScript.TryParseKey(gestureText, out var parsed);
        var gesture = parsed!;
        var bound = (target as InputElement)?.KeyBindings.FirstOrDefault(b => b.Gesture.Key == gesture.Key && b.Gesture.KeyModifiers == gesture.KeyModifiers);
        if (bound?.Command is { } command && command.CanExecute(bound.CommandParameter))
        {
            command.Execute(bound.CommandParameter);
            return "key binding";
        }

        foreach (var routedEvent in new[] { InputElement.KeyDownEvent, InputElement.KeyUpEvent })
        {
            target.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = routedEvent,
                Key = gesture.Key,
                PhysicalKey = PhysicalKeys.GetValueOrDefault(gesture.Key),
                KeyModifiers = gesture.KeyModifiers,
                Source = target,
            });
        }

        return $"{gesture.Key}/{PhysicalKeys.GetValueOrDefault(gesture.Key)} {gesture.KeyModifiers} to {target.GetType().Name}";
    }

    // Windows takes the keyboard focus off the window when another one is activated, and a key then goes to the menu.
    // A script types on while somebody uses the computer, so the last focused control gets the focus back (MFC-517).
    private Interactive FocusedOrWindow()
    {
        if (window.FocusManager?.GetFocusedElement() is Interactive focused)
        {
            return focused;
        }

        if (deactivated && lastFocused is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
            && TopLevel.GetTopLevel(lastFocused) == window)
        {
            lastFocused.Focus();
            return lastFocused;
        }

        return window;
    }

    private void TrackFocus()
    {
        window.Deactivated += (_, _) => deactivated = true;
        window.AddHandler(
            InputElement.GotFocusEvent,
            (_, e) =>
            {
                lastFocused = e.Source as InputElement;
                deactivated = false;
            },
            handledEventsToo: true);
    }

    private async Task WaitForAsync(SmokeStep step)
    {
        var words = SmokeScript.SplitTimeout(step.Argument, out _);
        switch (words)
        {
            case ["idle"]:
                await PollAsync(IsIdleAsync, step.Timeout, "no pending jobs");
                break;
            case ["items", var text]:
                var count = int.Parse(text, CultureInfo.InvariantCulture);
                var grid = services.GetRequiredService<ThumbnailGridViewModel>();
                await PollAsync(() => Task.FromResult(grid.Count >= count), step.Timeout, $"{count} items");
                break;
            case ["visible", var name]:
                await PollAsync(() => Task.FromResult(FindVisible(name) is not null), step.Timeout, $"a visible control '{name}'");
                break;
            case ["dialog-visible", var name]:
                // In the newest owned window, e.g. a confirmation opened from the settings window (MFC-865).
                await PollAsync(() => Task.FromResult(FindVisibleInDialog(name) is not null), step.Timeout, $"a visible control '{name}' in the dialog");
                break;
            case ["hidden", var name]:
                await PollAsync(() => Task.FromResult(FindVisible(name) is null), step.Timeout, $"no visible control '{name}'");
                break;
            case ["dialog"]:
                await PollAsync(() => Task.FromResult(Dialog() is { IsVisible: true }), step.Timeout, "a dialog");
                break;
            case ["popup"]:
                await PollAsync(() => Task.FromResult(OpenPopup() is not null), step.Timeout, "a popup");
                break;
            case ["no-popup"]:
                await PollAsync(() => Task.FromResult(OpenPopup() is null), step.Timeout, "no popup");
                break;
            case ["no-dialog"]:
                await PollAsync(() => Task.FromResult(Dialog() is null), step.Timeout, "no dialog");
                break;
        }
    }

    /// <summary>
    /// Gets the newest window the main window owns, e.g. a modal dialog, or <see langword="null"/>.
    /// </summary>
    // Shows the busy state of the create dialog ("create on|off") or of opening a library ("open on|off"), which are over in
    // milliseconds on a fast machine (MFC-1161, MFC-1162). The state is set through the members the flows themselves use.
    private string? ForceBusy(string argument)
    {
        var parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var on = parts.Length > 1 && parts[1] == "on";
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        switch (parts.FirstOrDefault())
        {
            case "create":
                var viewModel = Dialog()?.DataContext as Ui.ViewModels.Libraries.CreateLibraryViewModel ?? throw new SmokeStepException("the create-library dialog isn't open");
                typeof(Ui.ViewModels.Libraries.CreateLibraryViewModel).GetProperty("IsCreating", Any)!.GetSetMethod(true)!.Invoke(viewModel, [on]);
                return null;
            case "open":
                var opener = services.GetRequiredService<LibraryOpener>();
                typeof(LibraryOpener).GetMethod("SetOpening", Any)!.Invoke(opener, [on]);
                return null;
            default:
                throw new SmokeStepException("force-busy takes create|open and on|off");
        }
    }

    // The newest one: a dialog can ask its question in a window of its own (Custom fields, MFC-512).
    private Window? Dialog()
    {
        // The guide isn't owned by the main window (D1505), so it counts only while no dialog is open (MFC-1262).
        var dialog = window.OwnedWindows.LastOrDefault()
            ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
                .OfType<Ui.Views.Guide.GuideWindow>().FirstOrDefault();
        while (dialog?.OwnedWindows.LastOrDefault() is { } child)
        {
            dialog = child;
        }

        return dialog;
    }

    /// <summary>
    /// Gets the window of the open popup (a flyout, a context menu or a combo box drop-down), or <see langword="null"/>.
    /// Popups are not owned windows and are not in the main window's visual tree, so this asks the controls that can
    /// open one for their content's top level (MFC-1013).
    /// </summary>
    private TopLevel? OpenPopup()
    {
        // A main menu, or a context menu built for the click, which no control keeps (MFC-1259).
        if (openMainMenu is { IsSubMenuOpen: true } item && item.ContainerFromIndex(0) is { } first && TopLevel.GetTopLevel(first) is { } dropDown && dropDown != window)
        {
            return dropDown;
        }

        if (openContextMenu is { IsOpen: true } opened && TopLevel.GetTopLevel(opened) is { } menuTop && menuTop != window)
        {
            return menuTop;
        }

        foreach (var control in window.GetVisualDescendants().Concat(Dialog()?.GetVisualDescendants() ?? []).OfType<Control>())
        {
            Control? content = null;
            if (control is ComboBox { IsDropDownOpen: true } combo)
            {
                content = combo.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault(p => p.IsOpen)?.Child;
            }
            else if (control is Button { Flyout: Avalonia.Controls.Primitives.FlyoutBase { IsOpen: true } flyout })
            {
                content = (flyout as Flyout)?.Content as Control;
            }
            else if (Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(control) is Flyout { IsOpen: true } attached)
            {
                content = attached.Content as Control;
            }
            else if (control.ContextFlyout is Avalonia.Controls.Primitives.FlyoutBase { IsOpen: true } contextFlyout)
            {
                content = (contextFlyout as Flyout)?.Content as Control ?? (contextFlyout as MenuFlyout)?.Items.OfType<Control>().FirstOrDefault();
            }
            else if (control.ContextMenu is { IsOpen: true } menu)
            {
                content = menu;
            }

            if (content is not null && TopLevel.GetTopLevel(content) is { } top && top != window)
            {
                // A drop-down open inside the flyout, e.g. the rating of the Filters panel, is on top of it (MFC-521).
                var inner = top.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(box => box.IsDropDownOpen)?
                    .GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault(popup => popup.IsOpen)?.Child;
                return (inner is null ? null : TopLevel.GetTopLevel(inner)) ?? top;
            }
        }

        // A popup placed in the page, such as the search popup under the search box (MFC-1140). It is a logical child
        // only, so the visual tree doesn't have it.
        foreach (var popup in window.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.Popup>())
        {
            if (popup is { IsOpen: true, Child: { } child } && TopLevel.GetTopLevel(child) is { } top && top != window)
            {
                return top;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds a shown control by its <c>x:Name</c> or its type name in the newest owned window.
    /// </summary>
    private Control? FindVisibleInDialog(string name) => Dialog()?.GetVisualDescendants()
        .OfType<Control>()
        .FirstOrDefault(control => (control.Name == name || control.GetType().Name == name) && control.IsEffectivelyVisible);

    // Feeds the window the input a mouse would, at a point of a control, so a drag can be driven without moving the
    // user's pointer. The left button stays down between "down" and "up"; "hover" moves with no button. The input types are Avalonia's private API,
    // reached by reflection, as this is Debug-only test tooling.
    private string? DrivePointer(string argument)
    {
        var parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var control = FindVisible(parts[1]) ?? throw new SmokeStepException($"no visible control '{parts[1]}'");
        var local = new Point(double.Parse(parts[2], CultureInfo.InvariantCulture), double.Parse(parts[3], CultureInfo.InvariantCulture));
        var position = control.TranslatePoint(local, window) ?? throw new SmokeStepException($"'{parts[1]}' isn't in the window");
        var modifiers = parts.Length < 5 ? RawInputModifiers.None : parts[4] == "Ctrl" ? RawInputModifiers.Control : RawInputModifiers.Shift;
        var (type, held) = parts[0] switch
        {
            "down" => (RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton),
            "up" => (RawPointerEventType.LeftButtonUp, RawInputModifiers.None),
            "hover" => (RawPointerEventType.Move, RawInputModifiers.None),
            _ => (RawPointerEventType.Move, RawInputModifiers.LeftMouseButton),
        };

        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var platform = typeof(TopLevel).GetProperty("PlatformImpl", Any)!.GetValue(window)!;
        var input = (Delegate)platform.GetType().GetProperty("Input", Any)!.GetValue(platform)!;
        var device = typeof(MouseDevice).GetConstructors(Any).OrderBy(candidate => candidate.GetParameters().Length).First();
        pointerDevice ??= device.Invoke([.. device.GetParameters().Select(parameter => parameter.HasDefaultValue ? parameter.DefaultValue : null)]);
        var root = typeof(TopLevel).GetProperty("InputRoot", Any)?.GetValue(window) ?? window;
        var constructor = typeof(RawPointerEventArgs).GetConstructors(Any)
            .Single(candidate => candidate.GetParameters() is { Length: 6 } all && all[4].ParameterType == typeof(Point));
        input.DynamicInvoke(constructor.Invoke([pointerDevice, (ulong)Environment.TickCount64, root, type, position, modifiers | held]));
        return null;
    }

    /// <summary>
    /// Finds a shown control by its <c>x:Name</c> or its type name.
    /// </summary>
    private Control? FindVisible(string name) => window.GetVisualDescendants()
        .OfType<Control>()
        .FirstOrDefault(control => (control.Name == name || control.GetType().Name == name)
            && control.IsEffectivelyVisible
            && control.Bounds.Width > 0
            && control.Bounds.Height > 0);

    private async Task<bool> IsIdleAsync()
        => await services.GetRequiredService<IJobSystem>().CountPendingAsync() == 0;

    private static async Task PollAsync(Func<Task<bool>> condition, TimeSpan timeout, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.Elapsed > timeout)
            {
                throw new TimeoutException($"timed out after {timeout.TotalSeconds:0.#} s waiting for {what}");
            }

            await Task.Delay(PollInterval);
        }
    }

    /// <summary>
    /// Lets bindings, layout and two rendered frames catch up, so the next step and a screenshot see the result.
    /// </summary>
    private async Task SettleAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        for (var i = 0; i < 2; i++)
        {
            var frame = new TaskCompletionSource();
            window.RequestAnimationFrame(_ => frame.TrySetResult());
            await Task.WhenAny(frame.Task, Task.Delay(500));
        }

        await Task.Delay(100);
    }
}

/// <summary>
/// A smoke step that failed, with the reason for the report.
/// </summary>
/// <param name="message">The reason.</param>
internal sealed class SmokeStepException(string message) : Exception(message);
#endif
