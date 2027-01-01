using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Commands.Palette;

/// <summary>
/// The command palette (E13-S09): finds any command by name and runs it, and shows a loaded submenu as a second step.
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    /// <summary>
    /// The IDs of the commands last run from the palette, newest first. Not registered, so Settings doesn't show it.
    /// </summary>
    public static readonly TextSetting Recent = new(
        "commands.recent", SettingScope.App, SettingCategories.Appearance, "Setting_RecentCommands", defaultValue: string.Empty);

    private const int RecentShown = 5;
    private const int RecentKept = 20;

    private readonly CommandRegistry commands;
    private readonly Localizer localizer;
    private readonly ISettingsStore? settings;

    private readonly ILogger<CommandPaletteViewModel>? logger;

    private AppCommand? submenu;
    private IReadOnlyList<IMenuEntry>? submenuEntries;
    private CancellationTokenSource? loading;

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandPaletteViewModel"/> class.
    /// </summary>
    /// <param name="state">Whether the palette is open.</param>
    /// <param name="commands">All commands.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="settings">Keeps the recently used commands.</param>
    /// <param name="logger">Logs a submenu that can't be loaded.</param>
    public CommandPaletteViewModel(
        CommandPaletteState state,
        CommandRegistry commands,
        Localizer localizer,
        ISettingsStore? settings = null,
        ILogger<CommandPaletteViewModel>? logger = null)
    {
        this.logger = logger;
        State = state;
        this.commands = commands;
        this.localizer = localizer;
        this.settings = settings;
        state.PropertyChanged += (_, _) => OnOpenChanged();
    }

    /// <summary>
    /// Gets whether the palette is open.
    /// </summary>
    public CommandPaletteState State { get; }

    /// <summary>
    /// Gets or sets the typed text.
    /// </summary>
    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    /// <summary>
    /// Gets the rows of the list.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<PaletteRow> Rows { get; private set; } = [];

    /// <summary>
    /// Gets or sets the highlighted row, or -1.
    /// </summary>
    [ObservableProperty]
    public partial int Highlighted { get; set; } = -1;

    /// <summary>
    /// Gets what a screen reader says about the highlighted entry.
    /// </summary>
    [ObservableProperty]
    public partial string Announced { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the name of the submenu shown as the second step, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Placeholder))]
    [NotifyPropertyChangedFor(nameof(IsSecondStep))]
    public partial string? StepTitle { get; private set; }

    /// <summary>
    /// Gets a message shown instead of rows, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    /// <summary>
    /// Gets the second line of <see cref="Message"/>, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Hint { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the submenu failed to load.
    /// </summary>
    [ObservableProperty]
    public partial bool CanRetry { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a submenu shows.
    /// </summary>
    public bool IsSecondStep => StepTitle is not null;

    /// <summary>
    /// Gets the text of the empty box.
    /// </summary>
    public string Placeholder => localizer.Get(IsSecondStep ? "Palette_SearchStep" : "Palette_Search");

    /// <summary>
    /// Gets what to announce after typing stops: how many entries were found.
    /// </summary>
    public string CountText
    {
        get
        {
            var count = Rows.OfType<PaletteEntry>().Count();
            return count switch
            {
                0 => localizer.Get("Palette_NoResults"),
                1 => localizer.Get("Palette_OneCommand"),
                _ => localizer.Format("Palette_Commands", count),
            };
        }
    }

    /// <summary>
    /// Gets or sets a value telling whether the palette may open now: not over a card or the full-screen viewer.
    /// </summary>
    public Func<bool>? CanOpen { get; set; }

    /// <summary>
    /// Raised to close the palette and then run what was chosen, so the view can put the focus back first (D1357).
    /// </summary>
    public event Action<Action>? Chosen;

    /// <summary>
    /// Gets the commands the palette lists, in menu order.
    /// </summary>
    /// <returns>The commands.</returns>
    public IReadOnlyList<AppCommand> Listed()
        => [.. commands.All
            .Where(command => command.IsVisible
                && command.Id != PaletteCommands.Open
                && (command.Group != CommandGroups.ShortcutOnly || command.PaletteLabelKey is not null))
            .OrderBy(command => GroupIndex(command))
            .ThenBy(command => command.PaletteGroupKey, StringComparer.Ordinal)
            .ThenBy(command => command.Order)
            .ThenBy(command => command.Id, StringComparer.Ordinal)];

    /// <summary>
    /// The label the palette shows: the menu's label without the access key, after a fixed submenu's name.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <returns>The label.</returns>
    public string LabelOf(AppCommand command)
    {
        var label = command.PaletteLabelKey is { } key ? Plain(localizer.Get(key)) : command.PlainLabel;
        return command.Submenu is { } heading ? $"{Plain(localizer.Get(heading))}: {label}" : label;
    }

    /// <summary>
    /// Moves the highlight, wrapping around at the ends.
    /// </summary>
    /// <param name="steps">Rows to move, negative for up.</param>
    /// <param name="wrap">Whether to wrap around, else stop at the end.</param>
    public void Move(int steps, bool wrap = true)
    {
        var entries = Enumerable.Range(0, Rows.Count).Where(index => Rows[index] is PaletteEntry).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var at = entries.IndexOf(Highlighted) + steps;
        at = wrap ? ((at % entries.Count) + entries.Count) % entries.Count : Math.Clamp(at, 0, entries.Count - 1);
        Highlighted = entries[at];
    }

    /// <summary>
    /// Runs the highlighted entry, or opens its submenu.
    /// </summary>
    public void Choose() => Choose(Highlighted);

    /// <summary>
    /// Runs the entry of a row, or opens its submenu. A greyed row does nothing.
    /// </summary>
    /// <param name="index">The row.</param>
    public void Choose(int index)
    {
        if (index < 0 || index >= Rows.Count || Rows[index] is not PaletteEntry row)
        {
            return;
        }

        if (!row.IsAvailable)
        {
            Announced = row.AccessibleName;
            return;
        }

        if (row.Entry is { Command: { } entryCommand })
        {
            var owner = submenu!;
            Close(() => entryCommand.Execute(null), owner.Id);
            return;
        }

        var command = row.Command!;

        // It may have stopped applying since the list was built: then the row turns grey and the palette stays.
        command.Refresh();
        if (!command.IsEnabled || !command.IsApplicable)
        {
            row.Describe(command.DisabledReason ?? localizer.Get("Command_NotApplicable"), Name);
            Announced = row.AccessibleName;
            return;
        }

        if (command.SubmenuLoader is not null)
        {
            OpenSubmenu(command);
            return;
        }

        Close(() => _ = command.ExecuteAsync(), command.Id);
    }

    /// <summary>
    /// Goes back from the second step, or closes the palette.
    /// </summary>
    public void Back()
    {
        if (!IsSecondStep)
        {
            State.IsOpen = false;
            return;
        }

        var from = submenu;
        LeaveSubmenu();
        Query = string.Empty;
        Build();
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i] is PaletteEntry entry && entry.Command == from)
            {
                Highlighted = i;
                break;
            }
        }
    }

    /// <summary>
    /// Loads the submenu of the second step again.
    /// </summary>
    public void Retry()
    {
        if (submenu is { } command)
        {
            OpenSubmenu(command);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The palette couldn't load the submenu of {CommandId}.")]
    private static partial void LogLoadFailed(ILogger logger, string commandId, Exception exception);

    partial void OnQueryChanged(string value) => Build();

    partial void OnHighlightedChanged(int value)
    {
        if (value >= 0 && value < Rows.Count && Rows[value] is PaletteEntry row)
        {
            Announced = row.AccessibleName;
        }
    }

    private static string Plain(string label) => label.Replace("_", string.Empty, StringComparison.Ordinal);

    private static int GroupIndex(AppCommand command)
    {
        for (var i = 0; i < CommandGroups.All.Count; i++)
        {
            if (CommandGroups.All[i] == command.Group)
            {
                return i;
            }
        }

        return CommandGroups.All.Count;
    }

    private void OnOpenChanged()
    {
        LeaveSubmenu();
        if (!State.IsOpen)
        {
            Rows = [];
            Highlighted = -1;
            return;
        }

        if (CanOpen?.Invoke() == false)
        {
            State.IsOpen = false;
            return;
        }

        commands.Refresh();
        Query = string.Empty;
        OnPropertyChanged(nameof(Placeholder));
        Build();
    }

    private void Close(Action run, string id)
    {
        Remember(id);
        Chosen?.Invoke(run);
    }

    private IReadOnlyList<string> RecentIds()
        => settings?.Get(Recent).Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    private void Remember(string id)
        => settings?.SetValue(Recent, string.Join(' ', RecentIds().Where(other => other != id).Prepend(id).Take(RecentKept)));

    private string GroupName(AppCommand command)
        => Plain(localizer.Get(command.PaletteGroupKey ?? CommandGroups.HeaderKey(command.Group)));

    private PaletteEntry Row(AppCommand command, IReadOnlyList<int>? matched = null)
    {
        var row = new PaletteEntry
        {
            Command = command,
            Label = LabelOf(command),
            Matched = matched ?? [],
            Gesture = command.GestureText,
            IsChecked = PaletteEntry.ShowsCheck(command.ToggleType, command.IsChecked),
            HasSubmenu = command.SubmenuLoader is not null,
        };
        row.Describe(command.IsEnabled ? null : command.DisabledReason, Name);
        return row;
    }

    private string Name(PaletteEntry row)
    {
        var parts = new List<string> { row.Label };
        if (row.Gesture is not null)
        {
            parts.Add(row.Gesture);
        }

        if (row.IsChecked)
        {
            parts.Add(localizer.Get("Palette_Checked"));
        }

        if (row.HasSubmenu)
        {
            parts.Add(localizer.Get("Palette_Submenu"));
        }

        if (row.Reason is not null)
        {
            parts.Add(localizer.Get("Palette_Unavailable"));
            parts.Add(row.Reason);
        }

        return string.Join(", ", parts);
    }

    private void Build()
    {
        if (!State.IsOpen)
        {
            return;
        }

        if (IsSecondStep)
        {
            BuildStep();
        }
        else
        {
            Rows = string.IsNullOrWhiteSpace(Query) ? BuildAll() : BuildMatches();
            ShowMessage(Rows.Count == 0 ? "Palette_NoResults" : null, "Palette_TryAnother");
        }

        // The first entry that can run, else the first.
        var first = Rows.OfType<PaletteEntry>().FirstOrDefault(row => row.IsAvailable) ?? Rows.OfType<PaletteEntry>().FirstOrDefault();
        Highlighted = -1;
        Highlighted = first is null ? -1 : Rows.TakeWhile(row => row != first).Count();
        OnPropertyChanged(nameof(CountText));
    }

    private List<PaletteRow> BuildAll()
    {
        var listed = Listed().Where(command => command.IsEnabled).ToList();
        var rows = new List<PaletteRow>();
        var recent = RecentIds()
            .Select(id => listed.Find(command => command.Id == id))
            .OfType<AppCommand>()
            .Take(RecentShown)
            .ToList();
        if (recent.Count > 0)
        {
            rows.Add(new PaletteHeading(localizer.Get("Palette_RecentlyUsed")));
            rows.AddRange(recent.Select(command => Row(command)));
        }

        string? previous = null;
        foreach (var command in listed)
        {
            var group = GroupName(command);
            if (group != previous)
            {
                rows.Add(new PaletteHeading(group));
                previous = group;
            }

            rows.Add(Row(command));
        }

        return rows;
    }

    private List<PaletteRow> BuildMatches()
    {
        var recent = RecentIds().ToList();
        return [.. Listed()
            .Select((command, index) => (command, index, match: PaletteMatcher.Match(Query, LabelOf(command), GroupName(command))))
            .Where(found => found.match is not null)
            .OrderBy(found => !found.command.IsEnabled)
            .ThenBy(found => found.match!.Score)
            .ThenBy(found => recent.IndexOf(found.command.Id) is var at && at >= 0 ? at : int.MaxValue)
            .ThenBy(found => found.index)
            .Select(found => (PaletteRow)Row(found.command, found.match!.Matched))];
    }

    private void OpenSubmenu(AppCommand command)
    {
        LeaveSubmenu();
        submenu = command;
        StepTitle = LabelOf(command);
        Query = string.Empty;
        Build();
        var source = new CancellationTokenSource();
        loading = source;
        _ = LoadAsync(command, source.Token);
    }

    private void LeaveSubmenu()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        submenu = null;
        submenuEntries = null;
        StepTitle = null;
        CanRetry = false;
        Message = null;
        Hint = null;
    }

    private async Task LoadAsync(AppCommand command, CancellationToken cancellationToken)
    {
        CanRetry = false;
        ShowMessage(null);
        try
        {
            var load = command.SubmenuLoader!(cancellationToken);
            if (!load.IsCompleted && await Task.WhenAny(load, Task.Delay(TimeSpan.FromMilliseconds(200), TimeProvider.System, cancellationToken)) != load)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ShowMessage("Palette_Loading");
            }

            var entries = await load;
            if (!cancellationToken.IsCancellationRequested)
            {
                submenuEntries = entries;
                Build();
            }
        }
        catch (OperationCanceledException)
        {
            // Went back, closed or loading again.
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (logger is not null)
            {
                LogLoadFailed(logger, command.Id, exception);
            }

            ShowMessage("Palette_LoadFailed");
            CanRetry = true;
        }
    }

    private void BuildStep()
    {
        if (submenuEntries is null)
        {
            Rows = [];
            return;
        }

        var rows = new List<(int Score, PaletteEntry Row)>();
        foreach (var entry in submenuEntries.Where(entry => entry.IsVisible && entry is not MenuSeparator))
        {
            var match = PaletteMatcher.Match(Query, entry.PlainLabel);
            if (match is null)
            {
                continue;
            }

            var row = new PaletteEntry
            {
                Entry = entry,
                Label = entry.PlainLabel,
                Matched = match.Matched,
                IsChecked = PaletteEntry.ShowsCheck(entry.ToggleType, entry.IsChecked),
            };
            var canRun = entry.Command?.CanExecute(null) == true;
            row.Describe(canRun ? null : entry.DisabledReason ?? string.Empty, Name);
            rows.Add((match.Score, row));
        }

        // The menu's order while nothing is typed: every score is the same then.
        Rows = [.. rows.OrderBy(found => !found.Row.IsAvailable).ThenBy(found => found.Score).Select(found => (PaletteRow)found.Row)];
        ShowMessage(Rows.Count == 0 ? "Palette_NoResults" : null, "Palette_TryAnother");
    }

    private void ShowMessage(string? key, string? hint = null)
    {
        Message = key is null ? null : localizer.Get(key);
        Hint = key is null || hint is null ? null : localizer.Get(hint);
    }
}
