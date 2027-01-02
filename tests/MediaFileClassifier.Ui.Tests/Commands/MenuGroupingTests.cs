using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Commands;

/// <summary>
/// The main menu's order and groups (MFC-1259), with every command of the app registered.
/// </summary>
public sealed class MenuGroupingTests
{
    private static readonly string[] HiddenIds =
    [
        "library.switch-back", "library.resume-import", "library.undo-remove",
        "update.view", "update.restart-now", "update.whats-new",
    ];

    [Fact]
    public async Task NoTwoCommandsOfAGroup_ShareAnOrder()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var registry = app.Services.GetRequiredService<CommandRegistry>();

            var shared = registry.All
                .Where(command => CommandGroups.All.Contains(command.Group))
                .GroupBy(command => (command.Group, command.Order))
                .Where(same => same.Count() > 1)
                .Select(same => $"{same.Key.Group} {same.Key.Order}: {string.Join(", ", same.Select(command => command.Id))}");

            Assert.Empty(shared);
        });
    }

    [Theory]
    [InlineData(
        CommandGroups.Library,
        "library.new library.open library.switch - library.add-folder library.import-files library.folders library.rescan - library.customFields library.excluded-items view.library-info Menu_Maintenance[library.remove-missing library.refresh-index library.regenerate-thumbnails library.redo-videos - library.check-integrity library.compact-database] - library.back-up library.restore library.export-metadata library.import-metadata library.last-import-report - library.delete - library.exit")]
    [InlineData(
        CommandGroups.Edit,
        "edit.undo - edit.select-all edit.select-none - metadata.save metadata.cancel - edit.focus-search")]
    [InlineData(
        CommandGroups.View,
        "Menu_GoTo[view.dashboard library.show-recently-imported library.review-pending library.show-new-suggestions] - view.grid view.list view.thumbnails-larger view.thumbnails-smaller view.refresh-results - Menu_NavigationPanel Menu_DetailsPanel view.toggle-status-bar view.notifications view.reset-layout - Menu_Theme[view.theme-system view.theme-light view.theme-dark]")]
    [InlineData(
        CommandGroups.Tools,
        "library.analyze-pending library.analyze-results library.retry-failed - view.processing-queue view.activity-log - view.command-palette tools.settings tools.pseudo-localization")]
    [InlineData(
        CommandGroups.Help,
        "help.guide help.keyboard-shortcuts help.setupWizard - help.update help.check-for-updates - help.open-log-folder help.copy-diagnostics - help.about")]
    public async Task AGroup_HasItsCommandsInOrder_WithSeparators(string group, string expected)
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var registry = app.Services.GetRequiredService<CommandRegistry>();

            var entries = MainMenuViewModel.BuildEntries(InMenuOrder(registry, group), Localizer.Current);
            Assert.Equal(expected, Describe(entries));
        });
    }

    // The tile menu and the Item menu are built from the same numbers; the tile menu leaves out Preview, previous and next.
    [Theory]
    [InlineData(
        false,
        "item.open viewer.open viewer.slideshow item.previous item.next - item.open-default-app item.open-player item.reveal item.copy-path - item.favorite item.edit-metadata - item.find-similar - DynamicSubmenu item.remove-from-collection item.move-to-start item.move-to-end item.set-as-cover - item.analyze Menu_AnalyzeOnly[item.analyze-embedding item.analyze-describer item.analyze-ocr] item.retry-failed item.export-selection - item.remove item.remove-missing")]
    [InlineData(
        true,
        "viewer.open viewer.slideshow - item.open-default-app item.open-player item.reveal item.copy-path - item.favorite item.edit-metadata - item.find-similar - DynamicSubmenu item.remove-from-collection item.move-to-start item.move-to-end item.set-as-cover - item.analyze Menu_AnalyzeOnly[item.analyze-embedding item.analyze-describer item.analyze-ocr] item.retry-failed item.export-selection - item.remove item.remove-missing")]
    public async Task TheItemMenu_AndTheTileMenu_ShareTheirOrder(bool contextMenu, string expected)
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var registry = app.Services.GetRequiredService<CommandRegistry>();
            var commands = InMenuOrder(registry, CommandGroups.Item).Where(command => !contextMenu || command.InContextMenu).ToList();

            var entries = MainMenuViewModel.BuildEntries(commands, Localizer.Current);
            Assert.Equal(expected, Describe(entries));
        });
    }

    [Fact]
    public async Task ALine_IsHidden_WithTheHiddenGroupBelowIt()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var shown = new AppCommand("test.first", CommandGroups.Help, 100, "Command_About", () => { });
            var hidden = new AppCommand("test.second", CommandGroups.Help, 200, "Command_About", () => { }) { IsVisible = false };
            var last = new AppCommand("test.third", CommandGroups.Help, 300, "Command_About", () => { });

            var lines = MainMenuViewModel.BuildEntries([shown, hidden, last], Localizer.Current).OfType<MenuSeparator>().ToList();

            Assert.Equal([false, true], lines.Select(line => line.IsVisible));
        });
    }

    // Also the commands this platform's capabilities would leave out, so the layout is the whole one.
    private static List<AppCommand> InMenuOrder(CommandRegistry registry, string group) =>
        [.. registry.All.Where(command => command.Group == group).OrderBy(command => command.Order)];

    // Commands that are never shown, such as a toast's buttons, are left out, as the menu hides them.
    private static string Describe(IReadOnlyList<IMenuEntry> entries) => string.Join(' ', entries
        .Where(entry => entry is not AppCommand { Id: var id } || !HiddenIds.Contains(id))
        .Select(entry => entry switch
        {
            AppCommand command => command.Id,
            MenuSubmenu { HeaderKey: "Menu_NavigationPanel" or "Menu_DetailsPanel" } panel => panel.HeaderKey,
            MenuSubmenu submenu => $"{submenu.HeaderKey}[{Describe(submenu.Items)}]",
            MenuSeparator => "-",
            _ => entry.GetType().Name,
        }));
}
