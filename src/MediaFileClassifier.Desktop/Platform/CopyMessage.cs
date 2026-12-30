using System.Text;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// One line of tab-separated, escaped texts, which running copies of the app exchange (D1341).
/// </summary>
internal static class CopyMessage
{
    private const int MaxBytes = 8192;

    public static async Task WriteAsync(Stream stream, IReadOnlyList<string> parts, CancellationToken cancellationToken)
    {
        var line = string.Join('\t', parts.Select(Uri.EscapeDataString)) + "\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one message.
    /// </summary>
    /// <returns>Its texts, or none when the other side hung up or sent too much.</returns>
    public static async Task<IReadOnlyList<string>> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return [];
            }

            var end = Array.IndexOf(buffer, (byte)'\n', length, read);
            length += read;
            if (end >= 0)
            {
                var line = Encoding.UTF8.GetString(buffer, 0, end);
                return line.Length == 0 ? [] : [.. line.Split('\t').Select(Uri.UnescapeDataString)];
            }
        }

        return [];
    }
}
