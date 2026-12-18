using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FolderSync.Gui;

/// <summary>
/// Lifts a control off the surface behind it, so a <see cref="ThemeShadow"/> on it has a depth
/// to cast from, and drops it flat again while it is disabled.
/// </summary>
/// <remarks>
/// <para>
/// This exists because <c>UIElement.Translation</c> — the only way to give an element depth — is
/// a Composition-backed property and not a DependencyProperty, so a <see cref="Setter"/> cannot
/// touch it (XamlCompiler WMC0095). Written on each control instead, it would be eight copies of
/// one number, and it would still be wrong while the control is disabled: a raised button that
/// cannot be pressed goes on inviting a click it will not accept, and every Fluent disabled state
/// is flat. An attached property can be set in a Style, so the depth is declared once and the
/// enabled state is handled here rather than at each call site.
/// </para>
/// <para>
/// The shadow itself stays on the control throughout. It needs no removing: with no depth there
/// is nothing for it to cast, so zeroing the translation is enough to take it away.
/// </para>
/// </remarks>
public static class Elevation
{
    public static readonly DependencyProperty ZProperty =
        DependencyProperty.RegisterAttached(
            "Z", typeof(double), typeof(Elevation), new PropertyMetadata(0d, OnZChanged));

    public static double GetZ(DependencyObject element) => (double)element.GetValue(ZProperty);

    public static void SetZ(DependencyObject element, double value) => element.SetValue(ZProperty, value);

    private static void OnZChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Control control)
            return;

        // Detached first so that re-applying the style — or setting the depth twice for any
        // other reason — cannot leave two handlers both writing the translation.
        control.IsEnabledChanged -= OnIsEnabledChanged;
        control.IsEnabledChanged += OnIsEnabledChanged;

        Apply(control);
    }

    private static void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Apply((Control)sender);

    private static void Apply(Control control) =>
        control.Translation = control.IsEnabled
            ? new Vector3(0, 0, (float)GetZ(control))
            : Vector3.Zero;
}
