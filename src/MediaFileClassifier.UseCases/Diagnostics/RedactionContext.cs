namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// What the redaction of a report knows about this user's data (E19-S08-T02, D853): the folders that become
/// placeholders, the folders that are kept as they are, and the names and search text to mask.
/// </summary>
public sealed record RedactionContext
{
    /// <summary>Gets the user's profile folder, e.g. <c>C:\Users\Ann</c>, which becomes <c>%USERPROFILE%</c>.</summary>
    public string? UserProfile { get; init; }

    /// <summary>Gets the app's data folder (settings, logs, models), which becomes <c>&lt;app data&gt;</c>.</summary>
    public string? AppDataDirectory { get; init; }

    /// <summary>
    /// Gets the program folders kept as they are, such as the install folder and the runtime: they hold no user data.
    /// A part of one under the user's profile still shows <c>%USERPROFILE%</c>.
    /// </summary>
    public IReadOnlyList<string> ProgramDirectories { get; init; } = [];

    /// <summary>Gets the library folders, the first being the open library; they become <c>&lt;library&gt;</c>.</summary>
    public IReadOnlyList<string> LibraryDirectories { get; init; } = [];

    /// <summary>Gets the library, collection, tag, saved-search and folder names, masked as <c>&lt;name N&gt;</c>.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Gets the recent and saved search text, masked as <c>&lt;search text&gt;</c>.</summary>
    public IReadOnlyList<string> SearchTexts { get; init; } = [];

    /// <summary>Gets the Windows user name, masked as <c>&lt;user&gt;</c>.</summary>
    public string? UserName { get; init; }

    /// <summary>Gets the computer's name, masked as <c>&lt;computer&gt;</c>.</summary>
    public string? MachineName { get; init; }
}
