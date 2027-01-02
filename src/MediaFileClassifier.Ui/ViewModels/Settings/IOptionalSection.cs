using System.ComponentModel;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// A hand-built settings section that sometimes has nothing to say. Its heading is hidden with it (G4, MFC-1260).
/// </summary>
public interface IOptionalSection : INotifyPropertyChanged
{
    /// <summary>
    /// Gets a value indicating whether the section has anything to show.
    /// </summary>
    bool HasContent { get; }
}
