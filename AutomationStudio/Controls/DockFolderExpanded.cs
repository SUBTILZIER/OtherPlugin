using System.Globalization;
using System.Windows.Data;

namespace AutomationStudioWpf.Controls;

public sealed class DockFolderExpanded : IMultiValueConverter
{
    public object Convert(object[] values, Type target, object parameter, CultureInfo culture) =>
        values is [IReadOnlySet<string> ids, string id] && ids.Contains(id);

    public object[] ConvertBack(object value, Type[] targets, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
