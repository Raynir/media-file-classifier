using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Commands;

/// <summary>
/// The submenu of a command with an <see cref="AppCommand.SubmenuLoader"/> (E11-S02-T03): its entries depend on the
/// context, so they are loaded when the commands are refreshed, which menus do as they open. One instance stands for
/// the command in every menu, and the entries change under an open menu when the load finishes.
/// </summary>
public sealed class DynamicSubmenu : ObservableObject, IMenuEntry
{
    private readonly AppCommand owner;
    private CancellationTokenSource? loading;

    /// <summary>
    /// Initializes a new instance of the <see cref="DynamicSubmenu"/> class.
    /// </summary>
    /// <param name="owner">The command that has the loader.</param>
    internal DynamicSubmenu(AppCommand owner)
    {
        this.owner = owner;
        owner.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Label));
    }

    /// <inheritdoc />
    public string Label => owner.Label;

    /// <inheritdoc />
    public string PlainLabel => owner.PlainLabel;

    /// <inheritdoc />
    public IReadOnlyList<IMenuEntry> Items { get; private set; } = [];

    /// <inheritdoc />
    public bool IsVisible => true;

    /// <inheritdoc />
    public string? DisabledReason => owner.DisabledReason;

    /// <inheritdoc />
    public Geometry? Icon => owner.Icon;

    /// <inheritdoc />
    ICommand? IMenuEntry.Command => null;

    /// <inheritdoc />
    KeyGesture? IMenuEntry.Gesture => null;

    /// <inheritdoc />
    MenuItemToggleType IMenuEntry.ToggleType => MenuItemToggleType.None;

    /// <inheritdoc />
    bool IMenuEntry.IsChecked => false;

    /// <summary>
    /// Loads the entries again, or empties them when the command doesn't apply. A load still running is dropped.
    /// </summary>
    /// <param name="applies">Whether the command is enabled and applies to the context.</param>
    internal void Reload(bool applies)
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        if (!applies)
        {
            Set([]);
            return;
        }

        var source = new CancellationTokenSource();
        loading = source;
        _ = LoadAsync(source.Token);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var items = await owner.SubmenuLoader!(cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                Set(items);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer load took over.
        }
    }

    private void Set(IReadOnlyList<IMenuEntry> items)
    {
        Items = items;
        OnPropertyChanged(nameof(Items));
    }
}
