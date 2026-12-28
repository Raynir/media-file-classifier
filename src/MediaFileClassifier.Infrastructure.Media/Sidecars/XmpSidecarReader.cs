using System.Xml;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Media.Sidecars;

/// <summary>
/// Reads XMP sidecars (E07-S10-T05).
/// </summary>
/// <param name="locator">Finds the sidecar.</param>
/// <param name="logger">Logger.</param>
public sealed partial class XmpSidecarReader(ISidecarLocator locator, ILogger<XmpSidecarReader> logger) : ISidecarReader
{
    /// <inheritdoc />
    public Task<SidecarReadResult> ReadAsync(string mediaPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);

        return Task.Run(() => Read(mediaPath), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar {Path} wasn't read: {Status}")]
    private static partial void LogNotRead(ILogger logger, string path, SidecarReadStatus status, Exception exception);

    private SidecarReadResult Read(string mediaPath)
    {
        if (locator.Locate(mediaPath).ReadPath is not { } path)
        {
            return new SidecarReadResult(SidecarReadStatus.NotFound, null);
        }

        try
        {
            return XmpMerger.Read(SidecarFile.Parse(SidecarFile.ReadAll(path)), path);
        }
        catch (Exception ex) when (GetStatus(ex) is not null)
        {
            var status = GetStatus(ex)!.Value;
            LogNotRead(logger, path, status, ex);
            return new SidecarReadResult(status, path);
        }

        SidecarReadStatus? GetStatus(Exception exception) => exception switch
        {
            XmlException or InvalidDataException => SidecarReadStatus.Damaged,
            UnauthorizedAccessException => SidecarReadStatus.AccessDenied,

            // Another program replaces the sidecar, or shortens it, at this moment.
            FileNotFoundException or EndOfStreamException => SidecarReadStatus.InUse,
            IOException io when SidecarFile.IsInUse(io) => SidecarReadStatus.InUse,
            _ => null,
        };
    }
}
