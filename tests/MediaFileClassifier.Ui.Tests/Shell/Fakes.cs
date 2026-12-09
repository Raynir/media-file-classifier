using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Settings kept in memory, counting the saves.
/// </summary>
internal sealed class FakeSettingsService : ISettingsService
{
    public AppSettings Current { get; private set; } = new();

    public int SaveCount { get; private set; }

    public Exception? SaveError { get; set; }

    public void Save(AppSettings settings)
    {
        if (SaveError is not null)
        {
            throw SaveError;
        }

        Current = settings;
        SaveCount++;
    }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        Save(change(Current));
        return Current;
    }
}
