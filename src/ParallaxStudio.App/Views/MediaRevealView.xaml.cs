using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App.Views;

public partial class MediaRevealView : UserControl
{
    public MediaRevealView() => InitializeComponent();

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ((MainViewModel)DataContext).OpenInfoCommand.Execute(null);
}

/// <summary>Whole lines of text at every text size, so that no line is cut in half.</summary>
public sealed class LineHeight(double factor) : IValueConverter
{
    public static LineHeight Comfortable { get; } = new(1.45);
    public static LineHeight FiveLines { get; } = new(5);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double size and > 0 ? Math.Round(size * factor, 1) : double.PositiveInfinity;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
