using System.Text.Encodings.Web;
using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// What a notification carries for a click: Windows keeps it as text and gives it back, also to a newer version of the app.
/// </summary>
/// <param name="Entry">The entry of the notification history.</param>
/// <param name="Library">The library's folder.</param>
/// <param name="Button">The button's index.</param>
/// <param name="Data">The app's data folder when it was chosen with <c>--data-dir</c>: Windows doesn't start the app with it.</param>
internal sealed record NotificationLaunch(Guid? Entry, string? Library, int? Button, string? Data)
{
    // Plain letters instead of \u escapes: Windows takes 5 KB for a whole notification.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Reads the text of a click. It comes from outside, so folders that aren't full paths are dropped.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>What it says; empty when it can't be read, so that a click still opens the app.</returns>
    public static NotificationLaunch Parse(string? text)
    {
        try
        {
            if (!string.IsNullOrEmpty(text) && JsonSerializer.Deserialize<NotificationLaunch>(text, Options) is { } launch)
            {
                return launch with { Library = Folder(launch.Library), Data = Folder(launch.Data), Button = launch.Button is >= 0 ? launch.Button : null };
            }
        }
        catch (JsonException)
        {
            // Not from this app, or from a version that writes something else.
        }

        return new(null, null, null, null);
    }

    /// <inheritdoc />
    public override string ToString() => JsonSerializer.Serialize(this, Options);

    /// <summary>
    /// What the app hears of the click.
    /// </summary>
    /// <returns>The click.</returns>
    public SystemNotificationClick ToClick() => new(Entry, Library, Button);

    private static string? Folder(string? path) => path is not null && Path.IsPathFullyQualified(path) ? path : null;
}
