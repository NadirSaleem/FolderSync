using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace FolderSync.Gui;

/// <summary>
/// true to Visible, false to Collapsed. Exists so the view models can expose plain bools and
/// stay free of WinUI types — <c>ActionRow.ShowResolution</c> used to be a <c>Visibility</c>,
/// which was one of the two things keeping them out of the test project.
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
