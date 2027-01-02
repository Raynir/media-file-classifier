using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Navigation;

/// <summary>
/// Commands that move the navigation panel (E15-S01-T03): "Recently imported" in the Library menu, which the import
/// notification's "Show imported items" action also runs, and "New suggestions" (E08-S06-T04), which the staged-results
/// notification's "Open New suggestions" action runs.
/// </summary>
/// <param name="services">Provides the navigation panel when the command runs, so a head without one still registers the command.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="session">Holds the open library; the command needs one.</param>
public sealed class NavigationCommands(IServiceProvider services, Localizer localizer, ILibrarySession? session = null) : ICommandContributor
{
    /// <summary>Command ID: select the Recently imported entry, so the browser shows the latest imports.</summary>
    public const string ShowRecentlyImported = "library.show-recently-imported";

    /// <summary>Command ID: open the New suggestions queue (E08-S06-T04), which the staged-results notification runs.</summary>
    public const string ShowNewSuggestions = "library.show-new-suggestions";

    /// <summary>Command ID: open the dashboard (E15-S05-T01).</summary>
    public const string ShowDashboard = "view.dashboard";

    /// <summary>Resource key of the View menu's submenu with the pages.</summary>
    public const string GoToSubmenu = "Menu_GoTo";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var command = registry.Add(new AppCommand(ShowRecentlyImported, CommandGroups.View, 110, "Command_ShowRecentlyImported", ShowRecentlyImportedEntry)
        {
            Submenu = GoToSubmenu,
            IconKey = "Icon.Status.Pending",
            WhyDisabled = () => session?.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        var suggestions = registry.Add(new AppCommand(ShowNewSuggestions, CommandGroups.View, 130, "Command_ShowNewSuggestions", () => SelectEntry(LibraryNavigation.NewSuggestionsKey))
        {
            Submenu = GoToSubmenu,
            IconKey = "Icon.Provenance.NewSuggestion",
            WhyDisabled = () => session?.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        var dashboard = registry.Add(new AppCommand(ShowDashboard, CommandGroups.View, 100, "Command_ShowDashboard", () => SelectEntry(LibraryNavigation.DashboardKey))
        {
            Submenu = GoToSubmenu,
            IconKey = "Icon.Dashboard",
            WhyDisabled = () => session?.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        if (session is not null)
        {
            session.CurrentChanged += (_, _) => UiDispatch.Post(() =>
            {
                command.Refresh();
                suggestions.Refresh();
                dashboard.Refresh();
            });
        }
    }

    private void ShowRecentlyImportedEntry() => SelectEntry(LibraryNavigation.RecentlyImportedKey);

    // Selecting the entry opens what it shows and marks it, like a click.
    private void SelectEntry(string key)
    {
        var navigation = services.GetRequiredService<NavigationPanelViewModel>();
        var entry = navigation.Sections
            .FirstOrDefault(section => section.Key == LibraryNavigation.SectionKey)?
            .Entries.FirstOrDefault(candidate => candidate.Key == key);
        navigation.Select(entry);
    }
}
