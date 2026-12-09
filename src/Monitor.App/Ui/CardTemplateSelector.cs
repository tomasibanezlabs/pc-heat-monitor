using System.Windows;
using System.Windows.Controls;

namespace PcHeatMonitor.App.Ui;

/// <summary>The cards grid holds the parts and the Internet card (task 11): each gets its own template.</summary>
public sealed class CardTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Part { get; set; }
    public DataTemplate? Internet { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is ViewModels.InternetCardViewModel ? Internet : Part;
}
