using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;

namespace MediaFileClassifier.Infrastructure.Diagnostics;

/// <summary>
/// The unclean-exit markers as JSON files in <c>running\</c> under the app data folder (E19-S08-T01, D851): one file
/// per run, holding when it started, its version, and the process ID and start time that tell a live run from a dead
/// one. Errors writing or deleting a marker never reach the caller: at worst a crash goes unnoticed.
/// </summary>
public sealed class FileRunMarker : IRunMarker
{
    private const string Extension = ".json";

    private readonly object gate = new();
    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly Func<int, DateTimeOffset, bool> isRunning;
    private readonly int processId;
    private readonly DateTimeOffset processStartedAt;
    private readonly List<string> uncleanFiles = [];
    private string? ownFile;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileRunMarker"/> class for this process.
    /// </summary>
    /// <param name="paths">The app folders.</param>
    /// <param name="clock">The clock.</param>
    public FileRunMarker(IAppPaths paths, TimeProvider clock)
        : this(paths, clock, Environment.ProcessId, CurrentProcessStart(), IsProcessRunning)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileRunMarker"/> class. Tests give the process identity and check.
    /// </summary>
    /// <param name="paths">The app folders.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="processId">This run's process ID.</param>
    /// <param name="processStartedAt">When this run's process started.</param>
    /// <param name="isRunning">Whether the process with an ID and start time is still running.</param>
    public FileRunMarker(IAppPaths paths, TimeProvider clock, int processId, DateTimeOffset processStartedAt, Func<int, DateTimeOffset, bool> isRunning)
    {
        ArgumentNullException.ThrowIfNull(paths);
        directory = Path.Combine(paths.DataDirectory, AppDataEntries.RunMarkersFolderName);
        this.clock = clock;
        this.processId = processId;
        this.processStartedAt = processStartedAt;
        this.isRunning = isRunning;
    }

    /// <inheritdoc />
    public DateTimeOffset? StartedAt { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<UncleanExit> UncleanExits { get; private set; } = [];

    /// <summary>
    /// Gets the reason the marker couldn't be written or read, for the log; <see langword="null"/> when all went well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <inheritdoc />
    public void Begin(string version)
    {
        lock (gate)
        {
            if (StartedAt is not null)
            {
                return;
            }

            StartedAt = clock.GetUtcNow();
            UncleanExits = FindUncleanExits();
            try
            {
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, $"{processId.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}{Extension}");
                File.WriteAllBytes(file, Serialize(StartedAt.Value, version));
                ownFile = file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem = ex.Message;
            }
        }
    }

    /// <inheritdoc />
    public void MarkCleanExit()
    {
        lock (gate)
        {
            if (ownFile is not null && TryDelete(ownFile))
            {
                ownFile = null;
            }
        }
    }

    /// <inheritdoc />
    public void Acknowledge()
    {
        lock (gate)
        {
            // Only files found as unclean at Begin: a marker of a run still going is never in this list.
            uncleanFiles.RemoveAll(TryDelete);
        }
    }

    private static bool IsProcessRunning(int id, DateTimeOffset startedAt)
    {
        try
        {
            using var process = Process.GetProcessById(id);

            // The ID may have been reused by another process since: the start time tells them apart.
            return !process.HasExited && (new DateTimeOffset(process.StartTime.ToUniversalTime()) - startedAt).Duration() < TimeSpan.FromSeconds(2);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Gone, or a process this user can't see, which can't be one of this user's app windows.
            return false;
        }
    }

    private static DateTimeOffset CurrentProcessStart()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime());
    }

    private byte[] Serialize(DateTimeOffset startedAt, string version)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("startedAt", startedAt);
            writer.WriteString("version", version);
            writer.WriteNumber("processId", processId);
            writer.WriteString("processStartedAt", processStartedAt);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private List<UncleanExit> FindUncleanExits()
    {
        var exits = new List<UncleanExit>();
        string[] files;
        try
        {
            files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*" + Extension) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = ex.Message;
            return exits;
        }

        foreach (var file in files)
        {
            if (ReadMarker(file) is not { } marker)
            {
                continue;
            }

            // This run hasn't written its own marker yet, so a marker with this process ID is an earlier run's.
            if (marker.ProcessId is { } id && id != processId && marker.ProcessStartedAt is { } processStart && isRunning(id, processStart))
            {
                continue;
            }

            uncleanFiles.Add(file);
            exits.Add(new UncleanExit(marker.StartedAt, marker.Version));
        }

        exits.Sort((a, b) => a.StartedAt.CompareTo(b.StartedAt));
        return exits;
    }

    private static Marker? ReadMarker(string file)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            try
            {
                using var json = JsonDocument.Parse(bytes);
                var root = json.RootElement;
                if (root.TryGetProperty("startedAt", out var started) && started.TryGetDateTimeOffset(out var startedAt))
                {
                    var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    int? id = root.TryGetProperty("processId", out var p) && p.TryGetInt32(out var number) ? number : null;
                    DateTimeOffset? processStart = root.TryGetProperty("processStartedAt", out var ps) && ps.TryGetDateTimeOffset(out var time) ? time : null;
                    return new Marker(startedAt, version ?? "unknown", id, processStart);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // A marker cut short by a power cut, or damaged into JSON of another shape (reading a value of the wrong
                // kind throws InvalidOperationException): still an unclean exit, timed by the file.
            }

            return new Marker(new DateTimeOffset(File.GetLastWriteTimeUtc(file)), "unknown", null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Being written right now by a starting run, or locked: leave it for the next start.
            return null;
        }
    }

    private sealed record Marker(DateTimeOffset StartedAt, string Version, int? ProcessId, DateTimeOffset? ProcessStartedAt);
}
