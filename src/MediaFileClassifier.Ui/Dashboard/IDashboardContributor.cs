using MediaFileClassifier.Ui.ViewModels.Dashboard;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// Adds one feature's tiles, attention rows and parts to the dashboard (E15-S05-T01). Register an implementation with
/// <c>services.TryAddEnumerable(ServiceDescriptor.Singleton&lt;IDashboardContributor, MyTiles&gt;())</c>.
/// The dashboard asks each element for its figures while the page is visible, so a contributor keeps no timer.
/// </summary>
public interface IDashboardContributor
{
    /// <summary>
    /// Adds the feature's elements. It runs once, when the dashboard is first shown.
    /// </summary>
    /// <param name="dashboard">The dashboard to add them to.</param>
    void Register(DashboardViewModel dashboard);
}
