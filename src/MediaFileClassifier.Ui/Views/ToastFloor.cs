using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// Marks a page's bottom button bar, which the toasts stay above (D1475):
/// <c>&lt;Grid shv:ToastFloor.IsButtonBar="True"&gt;</c>. It does nothing outside the shell.
/// </summary>
public static class ToastFloor
{
    /// <summary>
    /// Whether the control is a bar of buttons at the bottom of a page.
    /// </summary>
    public static readonly AttachedProperty<bool> IsButtonBarProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsButtonBar", typeof(ToastFloor));

    static ToastFloor() => IsButtonBarProperty.Changed.AddClassHandler<Control>((control, e) =>
    {
        if (e.NewValue is true)
        {
            control.AttachedToVisualTree += OnAttached;
            control.DetachedFromVisualTree += OnDetached;
        }
    });

    /// <summary>
    /// Gets whether the control is a bar of buttons at the bottom of a page.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <returns>Whether it is.</returns>
    public static bool GetIsButtonBar(Control control) => control.GetValue(IsButtonBarProperty);

    /// <summary>
    /// Sets whether the control is a bar of buttons at the bottom of a page.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="value">Whether it is.</param>
    public static void SetIsButtonBar(Control control, bool value) => control.SetValue(IsButtonBarProperty, value);

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control bar && bar.FindAncestorOfType<MainView>() is { } shell)
        {
            shell.ButtonBars.Add(bar);
        }
    }

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // Already out of the tree, so the shell is found from where it was.
        if (sender is Control bar && e.AttachmentPoint?.FindAncestorOfType<MainView>(includeSelf: true) is { } shell)
        {
            shell.ButtonBars.Remove(bar);
        }
    }
}
