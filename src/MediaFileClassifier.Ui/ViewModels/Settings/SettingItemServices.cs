using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// The services every <see cref="SettingItemViewModel"/> uses.
/// </summary>
/// <param name="Store">The setting values.</param>
/// <param name="Sender">Sends the change commands.</param>
/// <param name="Localizer">UI strings.</param>
/// <param name="Statuses">What some settings depend on, or <c>null</c> for nothing.</param>
public sealed record SettingItemServices(ISettingsStore Store, ISender Sender, Localizer Localizer, IReadOnlyList<ISettingStatus>? Statuses = null);
