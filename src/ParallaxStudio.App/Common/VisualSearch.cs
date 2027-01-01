using System.Windows;
using System.Windows.Media;

namespace ParallaxStudio.App.Common;

internal static class VisualSearch
{
    /// <summary>True when the element, or anything that contains it, is a <typeparamref name="T"/>.</summary>
    public static bool IsWithin<T>(object? source) where T : DependencyObject
    {
        var element = source as DependencyObject;
        while (element is not null)
        {
            if (element is T) return true;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }
}
