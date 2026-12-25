using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// Asked before another library replaces the open one (E02-S08-T02), in this order: unsaved edits, then the work that
/// can't continue later. Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the query for the running work.</param>
/// <param name="unsaved">Asks about staged changes.</param>
public sealed class LeaveLibraryGuard(ISender sender, UnsavedChangesGuard unsaved)
{
    /// <summary>
    /// Gets or sets how the user is asked about work that would be lost: <see langword="true"/> to leave and lose it.
    /// It's called only when there is some. The dialog comes with MFC-353; until then the work is cancelled without asking.
    /// </summary>
    public Func<LeaveLibraryStatus, Task<bool>> AskAboutLostWork { get; set; } = _ => Task.FromResult(true);

    /// <summary>
    /// Asks whether the open library may be left. Nothing is stopped here: the work goes on until the next library is open.
    /// </summary>
    /// <returns><see langword="true"/> to go on; <see langword="false"/> if the user chose Stay or a save failed.</returns>
    public async Task<bool> ConfirmLeaveAsync() =>
        await unsaved.ConfirmLeaveAsync()
            && (await sender.Send(new GetLeaveLibraryStatusQuery()) is not { LostWork.Count: > 0 } status || await AskAboutLostWork(status));
}
