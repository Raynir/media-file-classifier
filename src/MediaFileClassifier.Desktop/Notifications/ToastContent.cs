using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Writes a notification the way Windows wants it.
/// </summary>
internal static class ToastContent
{
    private const int MaxButtons = 2;

    // Windows shows about four lines and refuses a notification over 5 KB.
    private const int MaxBytes = 5000;
    private const int MaxTitle = 150;
    private const int MaxDetails = 400;
    private const int MaxLabel = 60;

    /// <summary>
    /// The XML of a notification.
    /// </summary>
    /// <param name="notification">The notification.</param>
    /// <param name="chosenDataDirectory">The app's data folder when it isn't the usual one.</param>
    /// <returns>The XML.</returns>
    public static string ToXml(SystemNotification notification, string? chosenDataDirectory)
    {
        // Folders can't be cut, so the details give way.
        var xml = Write(notification, chosenDataDirectory);
        return Encoding.UTF8.GetByteCount(xml) <= MaxBytes ? xml : Write(notification with { Details = null }, chosenDataDirectory);
    }

    private static string Write(SystemNotification notification, string? chosenDataDirectory)
    {
        var launch = new NotificationLaunch(notification.EntryId, notification.LibraryDirectory, Button: null, chosenDataDirectory);
        var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"), new XElement("text", Clean(notification.Title, MaxTitle)));
        if (!string.IsNullOrWhiteSpace(notification.Details))
        {
            binding.Add(new XElement("text", Clean(notification.Details, MaxDetails)));
        }

        if (!string.IsNullOrWhiteSpace(notification.LibraryName))
        {
            binding.Add(new XElement("text", new XAttribute("placement", "attribution"), Clean(notification.LibraryName, MaxTitle)));
        }

        var toast = new XElement("toast", new XAttribute("launch", Clean(launch.ToString())), new XElement("visual", binding));
        if (notification.Buttons.Count > 0)
        {
            toast.Add(new XElement("actions", notification.Buttons.Take(MaxButtons).Select((label, index) => new XElement(
                "action",
                new XAttribute("content", Clean(label, MaxLabel)),
                new XAttribute("arguments", Clean((launch with { Button = index }).ToString()))))));
        }

        if (notification.IsSilent)
        {
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        return toast.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// The tag of a key: Windows takes at most 64 characters.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The tag.</returns>
    public static string Tag(string key) => Hash(key);

    /// <summary>
    /// The group of a library's notifications. Copies of the app with other data folders have groups of their own.
    /// </summary>
    /// <param name="dataDirectory">The app's data folder.</param>
    /// <param name="libraryDirectory">The library's folder, or <see langword="null"/> for the app's own notifications.</param>
    /// <returns>The group.</returns>
    public static string Group(string dataDirectory, string? libraryDirectory) =>
        Hash(Folder(dataDirectory) + "|" + (libraryDirectory is null ? null : Folder(libraryDirectory)));

    private static string Folder(string path) => Path.TrimEndingDirectorySeparator(path).ToUpperInvariant();

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    // XML can't hold every character that a file name can.
    private static string Clean(string text, int maxLength = int.MaxValue)
    {
        var clean = new StringBuilder(Math.Min(text.Length, maxLength));
        for (var i = 0; i < text.Length; i++)
        {
            var isPair = i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]);
            var length = isPair ? 2 : 1;
            if (clean.Length + length > maxLength)
            {
                clean.Length = Math.Min(clean.Length, maxLength - 1);
                if (clean.Length > 0 && char.IsHighSurrogate(clean[^1]))
                {
                    clean.Length--;
                }

                return clean.Append('…').ToString();
            }

            if (isPair || XmlConvert.IsXmlChar(text[i]))
            {
                clean.Append(text, i, length);
            }

            i += length - 1;
        }

        return clean.ToString();
    }
}
