namespace MediaFileClassifier.Infrastructure.Abstractions.Updates;

/// <summary>
/// Tells whether other copies of this program run. An update replaces the program for all of them and closes them
/// without a normal exit, whatever data folder they use, so it is installed only while there are none (MFC-1249).
/// </summary>
public interface IRunningAppCopies
{
    /// <summary>
    /// Looks for other copies now.
    /// </summary>
    /// <returns><see langword="true"/> when at least one runs.</returns>
    bool IsAnotherRunning();
}
