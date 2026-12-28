using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Media.Sidecars;

/// <summary>
/// Writes XMP sidecars (E07-S10-T01): reads the existing one, merges the changes, writes a temporary file next to it and
/// renames that over the old one.
/// </summary>
public sealed partial class XmpSidecarWriter : ISidecarWriter
{
    /// <summary>
    /// How deep the elements of a sidecar may nest. Real ones stay under 20; copying a tree of 10,000 levels overflows the
    /// stack, which would close the app.
    /// </summary>
    internal const int MaxDepth = 256;

    // Win32 errors in the low word of an IOException's HResult.
    private const int ErrorWriteProtect = 19;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorHandleDiskFull = 39;
    private const int ErrorFileExists = 80;
    private const int ErrorDiskFull = 112;
    private const int ErrorAlreadyExists = 183;

    // One write at a time: overlapping ones for the same sidecar would lose changes and share the temporary file.
    private readonly Lock gate = new();
    private readonly ISidecarLocator locator;
    private readonly ILogger<XmpSidecarWriter> logger;
    private readonly Action<string>? beforeReplace;

    /// <summary>
    /// Initializes a new instance of the <see cref="XmpSidecarWriter"/> class.
    /// </summary>
    /// <param name="locator">Finds the sidecar.</param>
    /// <param name="logger">Logger.</param>
    public XmpSidecarWriter(ISidecarLocator locator, ILogger<XmpSidecarWriter> logger)
        : this(locator, logger, beforeReplace: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="XmpSidecarWriter"/> class that tests can interrupt.
    /// </summary>
    /// <param name="locator">Finds the sidecar.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="beforeReplace">Called with the temporary file's path once it is complete.</param>
    internal XmpSidecarWriter(ISidecarLocator locator, ILogger<XmpSidecarWriter> logger, Action<string>? beforeReplace)
    {
        this.locator = locator;
        this.logger = logger;
        this.beforeReplace = beforeReplace;
    }

    /// <inheritdoc />
    public Task<SidecarWriteResult> WriteAsync(string mediaPath, SidecarUpdate update, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        ArgumentNullException.ThrowIfNull(update);

        return Task.Run(
            () =>
            {
                lock (gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Write(mediaPath, update, cancellationToken);
                }
            },
            cancellationToken);
    }

    private static byte[] ReadAll(string path)
    {
        // Readers and a rename are fine meanwhile; a program that is writing the file is not.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        return content;
    }

    private static XDocument Parse(byte[] content)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using (var depthReader = XmlReader.Create(new MemoryStream(content, writable: false), settings))
        {
            while (depthReader.Read())
            {
                if (depthReader.Depth > MaxDepth)
                {
                    throw new InvalidDataException($"The sidecar nests elements more than {MaxDepth} levels deep.");
                }
            }
        }

        using var reader = XmlReader.Create(new MemoryStream(content, writable: false), settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static byte[] Serialize(XDocument document, byte[]? original)
    {
        var hasMark = original is not null && original.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasMark),
            OmitXmlDeclaration = document.Declaration is null,

            // A carriage return that is part of a value stays one.
            NewLineHandling = NewLineHandling.Entitize,
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            document.Save(writer);
        }

        // XML readers turn \r\n into \n, so the file's own line ends are put back.
        return original is not null && original.AsSpan().IndexOf("\r\n"u8) >= 0
            ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(stream.ToArray()).Replace("\n", "\r\n", StringComparison.Ordinal))
            : stream.ToArray();
    }

    // The "exists" errors: another tool created the sidecar just before the rename.
    private static bool IsInUse(IOException exception) =>
        OperatingSystem.IsWindows()
        && (exception.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation or ErrorFileExists or ErrorAlreadyExists;

    // Windows reports "access denied", not a sharing violation, for a rename over a file that is open elsewhere.
    private static bool IsOpenElsewhere(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException ex)
        {
            return IsInUse(ex);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next write replaces it.
            _ = ex;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar {Path} isn't valid XMP and was left as it is")]
    private static partial void LogDamaged(ILogger logger, string path, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar {Path} wasn't written: {Result}")]
    private static partial void LogNotWritten(ILogger logger, string path, SidecarWriteResult result, Exception? exception);

    private SidecarWriteResult Write(string mediaPath, SidecarUpdate update, CancellationToken cancellationToken)
    {
        if (!File.Exists(mediaPath))
        {
            return SidecarWriteResult.MediaMissing;
        }

        var path = locator.Locate(mediaPath).WritePath;
        try
        {
            var original = File.Exists(path) ? ReadAll(path) : null;
            var document = original is null ? XmpMerger.CreateEmpty() : Parse(original);
            if (!XmpMerger.Merge(document, update))
            {
                return SidecarWriteResult.Unchanged;
            }

            var result = Replace(path, original, Serialize(document, original), cancellationToken);
            if (result != SidecarWriteResult.Written)
            {
                LogNotWritten(logger, path, result, null);
            }

            return result;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            LogDamaged(logger, path, ex);
            return SidecarWriteResult.Damaged;
        }
        catch (Exception ex) when (GetResult(ex) is not null)
        {
            var result = GetResult(ex)!.Value;
            LogNotWritten(logger, path, result, ex);
            return result;
        }

        SidecarWriteResult? GetResult(Exception exception) => exception switch
        {
            UnauthorizedAccessException => IsOpenElsewhere(path) ? SidecarWriteResult.InUse : SidecarWriteResult.AccessDenied,

            // The sidecar was deleted or renamed between finding and reading it.
            FileNotFoundException => SidecarWriteResult.InUse,
            IOException io when IsInUse(io) => SidecarWriteResult.InUse,
            IOException io when OperatingSystem.IsWindows() && (io.HResult & 0xFFFF) == ErrorWriteProtect => SidecarWriteResult.AccessDenied,
            IOException io when OperatingSystem.IsWindows() && (io.HResult & 0xFFFF) is ErrorDiskFull or ErrorHandleDiskFull => SidecarWriteResult.DiskFull,
            _ => null,
        };
    }

    private SidecarWriteResult Replace(string path, byte[]? original, byte[] content, CancellationToken cancellationToken)
    {
        // A rename can get past the read-only mark, depending on the system.
        if (original is not null && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            return SidecarWriteResult.AccessDenied;
        }

        var temporary = path + ISidecarWriter.TemporarySuffix;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            beforeReplace?.Invoke(temporary);
            cancellationToken.ThrowIfCancellationRequested();

            // Another tool may have saved the sidecar since it was read; its changes must not be lost.
            var current = File.Exists(path) ? ReadAll(path) : null;
            if (original is null ? current is not null : current is null || !current.AsSpan().SequenceEqual(original))
            {
                return SidecarWriteResult.InUse;
            }

            File.Move(temporary, path, overwrite: original is not null);
            return SidecarWriteResult.Written;
        }
        finally
        {
            TryDelete(temporary);
        }
    }
}
