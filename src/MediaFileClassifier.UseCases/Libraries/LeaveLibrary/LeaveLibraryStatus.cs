namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// What closing the open library does to its work (E02-S08-T02, D1009).
/// </summary>
/// <param name="LibraryDirectory">The open library's folder.</param>
/// <param name="Name">The open library's name.</param>
/// <param name="LostWork">The running work that would be cancelled for good, each kind once; ask before leaving when there is any.</param>
/// <param name="ContinuingItems">The work items that continue when the library is opened again, counted as the quit confirmation does.</param>
public sealed record LeaveLibraryStatus(string LibraryDirectory, string Name, IReadOnlyList<LibraryWorkKind> LostWork, int ContinuingItems);

/// <summary>
/// The library that was open before another one replaced it.
/// </summary>
/// <param name="LibraryDirectory">Its folder, to switch back to.</param>
/// <param name="Name">Its name.</param>
/// <param name="ContinuingItems">The work items that continue when it's opened again; 0 when nothing was pending.</param>
public sealed record LeftLibrary(string LibraryDirectory, string Name, int ContinuingItems);
