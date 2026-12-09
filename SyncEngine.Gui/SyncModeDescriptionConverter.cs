using Microsoft.UI.Xaml.Data;
using FolderSync.Engine;

namespace FolderSync.Gui;

public sealed class SyncModeDescriptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is SyncMode mode ? Describe(mode) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();

    private static string Describe(SyncMode mode) => mode switch
    {
        SyncMode.Echo =>
            "The source is the master copy. New and updated files are copied to the destination. " +
            "Deletes in the source are repeated in the destination, so the destination always ends up " +
            "matching the source exactly.",
        SyncMode.Sync =>
            "New and updated files are copied both ways, so neither folder is the master copy. " +
            "Deletes on either side are repeated on the other. A file changed in both folders since " +
            "the last run is flagged as a conflict instead of being overwritten.",
        SyncMode.Contribute =>
            "New and updated files are copied to the destination, like Echo. Nothing is ever deleted " +
            "in the destination, even if it was deleted in the source.",
        _ => string.Empty
    };
}
