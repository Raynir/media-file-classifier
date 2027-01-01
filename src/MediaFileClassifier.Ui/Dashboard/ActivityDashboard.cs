using System.Globalization;
using MediaFileClassifier.Ui.Activity;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Activity.GetActivityPage;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// The dashboard's "Recent activity": the newest entries of the activity log, in its words (MFC-868).
/// </summary>
/// <param name="sender">Reads the activity log.</param>
/// <param name="changes">Tells when something was logged.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="clock">Tells which entries are from today.</param>
/// <param name="services">Finds what the links open.</param>
public sealed class ActivityDashboard(
    ISender sender, ActivityChanges changes, Localizer localizer, TimeProvider clock, IServiceProvider services) : IDashboardContributor
{
    /// <summary>The ID of the recent activity.</summary>
    public const string RecentId = "activity.recent";

    /// <summary>The number of entries shown.</summary>
    public const int Count = 5;

    private readonly ActivityPresentation presentation = new(localizer);

    /// <inheritdoc />
    public void Register(DashboardViewModel dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        var recent = new RecentActivityViewModel();
        var presenter = ActivityLogPresenter.IsSupported ? services.GetService<ActivityLogPresenter>() : null;
        dashboard.Add(new DashboardPart(
            RecentId,
            "Dashboard_Recent",
            100,
            DashboardPlace.End,
            recent,
            token => LoadAsync(recent, token),
            presenter is null ? null : "Dashboard_OpenActivityLog",
            presenter is null ? null : presenter.Show)
        {
            FollowsItems = false,
            Follow = ask => new EventFollow(handler => changes.Changed += handler, handler => changes.Changed -= handler, ask),

            // "Yesterday" comes at midnight, when nothing else changes.
            Every = TimeSpan.FromMinutes(1),
        });
    }

    private async Task<PartFigures?> LoadAsync(RecentActivityViewModel recent, CancellationToken cancellationToken)
    {
        var page = await sender.Send(new GetActivityPageQuery(ActivityFilter.All, 0, Count), cancellationToken);
        if (page.Entries.Count == 0)
        {
            return null;
        }

        var rows = page.Entries.Select(Row).ToList();
        return new PartFigures(Show: () => recent.Show(rows));
    }

    private RecentActivityRow Row(ActivityEntry entry)
    {
        var local = TimeZoneInfo.ConvertTime(entry.Event.OccurredAt, clock.LocalTimeZone).DateTime;
        var days = (clock.GetLocalNow().Date - local.Date).Days;
        var when = days == 0 ? local.ToString("t", CultureInfo.CurrentCulture)
            : days == 1 ? localizer.Get("Activity_Yesterday")
            : local.ToString("d", CultureInfo.CurrentCulture);
        var navigator = entry.ShowFolderId is null ? null : services.GetService<IActivityNavigator>();
        Action? show = navigator is null ? null : () => navigator.ShowFolder(entry.ShowFolderId!.Value);
        return new RecentActivityRow(entry.Event.Id, when, presentation.Title(entry.Event), presentation.Detail(entry.Event), show);
    }
}
