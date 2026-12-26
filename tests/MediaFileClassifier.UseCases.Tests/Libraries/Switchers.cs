using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Makes library switchers for tests that build their handlers by hand.
/// </summary>
internal static class Switchers
{
    public static LibrarySwitcher For(
        ILibrarySession session, ILibraryStore store, LibraryWorkRegistry? work = null, PackageExports? exports = null, IJobSystem? jobs = null) =>
        new(session, store, work ?? new LibraryWorkRegistry(), exports ?? new PackageExports(), new ManualClock(), NullLogger<LibrarySwitcher>.Instance, jobs);
}
