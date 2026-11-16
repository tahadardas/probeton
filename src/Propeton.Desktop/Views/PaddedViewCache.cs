using System.Windows;
using System.Windows.Controls;

namespace Propeton.Desktop.Views;

/// <summary>
/// Keeps one WPF logical parent per reusable view. Re-wrapping the same UIElement in a new Border crashes WPF
/// with "already the logical child of another element" when an operator revisits a menu page.
/// </summary>
public sealed class PaddedViewCache
{
    private readonly Dictionary<UIElement, Border> _wrappers = new(ReferenceEqualityComparer.Instance);

    public Border Wrap(UIElement view)
    {
        if (_wrappers.TryGetValue(view, out var existing)) return existing;
        var wrapper = new Border { Padding = new Thickness(18), Child = view };
        _wrappers.Add(view, wrapper);
        return wrapper;
    }
}
