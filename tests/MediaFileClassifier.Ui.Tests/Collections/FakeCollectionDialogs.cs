using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Tests.Collections;

/// <summary>
/// <see cref="ICollectionDialogs"/> answered by the test: <see cref="OnName"/> types into the name dialog and confirms or
/// cancels it, <see cref="DeleteAnswer"/> answers the delete question. It records what the dialogs showed.
/// </summary>
internal sealed class FakeCollectionDialogs : ICollectionDialogs
{
    /// <summary>
    /// Gets or sets what the test does with the name dialog; the default cancels it.
    /// </summary>
    public Func<CollectionNameViewModel, Task>? OnName { get; set; }

    /// <summary>
    /// Gets or sets what the test does with the picker (tick rows, then OK or Cancel); the default cancels it.
    /// </summary>
    public Action<CollectionPickerViewModel>? OnPicker { get; set; }

    /// <summary>
    /// Gets or sets what the test does with the "Move to…" picker (choose a row, then Move or Cancel); the default cancels it.
    /// </summary>
    public Action<MoveCollectionViewModel>? OnMove { get; set; }

    /// <summary>
    /// Gets the "Move to…" pickers shown, in order.
    /// </summary>
    public List<MoveCollectionViewModel> Moves { get; } = [];

    /// <summary>
    /// Gets or sets whether the delete question is answered with Delete.
    /// </summary>
    public bool DeleteAnswer { get; set; }

    /// <summary>
    /// Gets or sets what the test does with the delete question before it is answered, such as choosing the radio button of a
    /// parent's dialog; the default does nothing.
    /// </summary>
    public Action<DeleteCollectionViewModel>? OnDelete { get; set; }

    /// <summary>
    /// Gets the name dialogs shown, in order.
    /// </summary>
    public List<CollectionNameViewModel> Names { get; } = [];

    /// <summary>
    /// Gets the delete questions shown, in order.
    /// </summary>
    public List<DeleteCollectionViewModel> Deletes { get; } = [];

    /// <summary>
    /// Gets the pickers shown, in order.
    /// </summary>
    public List<CollectionPickerViewModel> Pickers { get; } = [];

    /// <inheritdoc />
    public async Task<bool> ShowNameAsync(CollectionNameViewModel name)
    {
        Names.Add(name);
        var saved = false;
        name.Answered += (_, answer) => saved = answer;
        if (OnName is not null)
        {
            await OnName(name);
        }

        return saved;
    }

    /// <inheritdoc />
    public Task<bool> ConfirmDeleteAsync(DeleteCollectionViewModel confirmation)
    {
        Deletes.Add(confirmation);
        OnDelete?.Invoke(confirmation);
        return Task.FromResult(DeleteAnswer);
    }

    /// <inheritdoc />
    public Task<bool> ShowPickerAsync(CollectionPickerViewModel picker)
    {
        Pickers.Add(picker);
        var ok = false;
        picker.Answered += (_, answer) => ok = answer;
        OnPicker?.Invoke(picker);
        return Task.FromResult(ok);
    }

    /// <inheritdoc />
    public Task<bool> ShowMoveAsync(MoveCollectionViewModel move)
    {
        Moves.Add(move);
        var ok = false;
        move.Answered += (_, answer) => ok = answer;
        OnMove?.Invoke(move);
        return Task.FromResult(ok);
    }

    /// <summary>
    /// Types a name and presses the primary button.
    /// </summary>
    /// <param name="name">The dialog.</param>
    /// <param name="text">The name to type.</param>
    /// <returns>A task that completes when the button's command has run.</returns>
    public static async Task TypeAndConfirmAsync(CollectionNameViewModel name, string text)
    {
        name.Name = text;
        await name.ConfirmCommand.ExecuteAsync(null);
    }
}
