using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.Ui.Views.CustomFields;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.CustomFields;

/// <summary>
/// Library ▸ Custom fields…, which opens the dialog on the open library (MFC-512).
/// </summary>
public sealed partial class CustomFieldCommands(
    Func<CustomFieldsViewModel> customFields,
    Localizer localizer,
    CustomFieldItemsNavigator navigator,
    ILibrarySession? session = null,
    ILogger<CustomFieldCommands>? logger = null) : ICommandContributor
{
    /// <summary>
    /// The command's ID.
    /// </summary>
    public const string CustomFields = "library.customFields";

    private readonly ILogger logger = logger ?? NullLogger<CustomFieldCommands>.Instance;

    private bool isShowing;

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var command = registry.Add(new AppCommand(CustomFields, CommandGroups.Library, 300, "Command_CustomFields", ShowAsync)
        {
            IsVisible = LibraryDialogs.IsSupported,
            WhyDisabled = () => session?.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        if (session is not null)
        {
            session.CurrentChanged += (_, _) => UiDispatch.Post(command.Refresh);
        }
    }

    private async Task ShowAsync()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return;
        }

        // The fields are read before the window shows, so a second run could open a second dialog.
        if (isShowing)
        {
            return;
        }

        isShowing = true;

        // A menu command has no caller to catch, so a failure is logged, not thrown.
        try
        {
            var viewModel = customFields();
            var window = new CustomFieldsWindow { DataContext = viewModel };
            viewModel.CloseRequested += (_, _) => window.Close();
            await viewModel.LoadAsync();
            try
            {
                await window.ShowDialog(owner);
            }
            finally
            {
                viewModel.Closed();
            }

            if (viewModel.ItemsToShow is { } list)
            {
                navigator.Show(list.Ids, list.Label);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogShowFailed(logger, ex);
        }
        finally
        {
            isShowing = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the custom fields")]
    private static partial void LogShowFailed(ILogger logger, Exception exception);
}
