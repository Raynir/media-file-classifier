using MediaFileClassifier.Ui.Platform;

namespace MediaFileClassifier.Ui.Tests.Commands;

/// <summary>
/// An <see cref="ITextClipboard"/> that keeps the last text.
/// </summary>
internal sealed class FakeTextClipboard : ITextClipboard
{
    public string? Text { get; private set; }

    /// <summary>
    /// Gets or sets the failure to throw instead, as when another app holds the clipboard.
    /// </summary>
    public Exception? Failure { get; set; }

    public Task SetTextAsync(string text)
    {
        if (Failure is not null)
        {
            return Task.FromException(Failure);
        }

        Text = text;
        return Task.CompletedTask;
    }
}
