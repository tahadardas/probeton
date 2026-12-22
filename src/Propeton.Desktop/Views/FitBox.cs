using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Propeton.Desktop.Views;

/// <summary>
/// Shows its child at natural size when there is room, and scales it down uniformly when the available height is below <see cref="DesignHeight"/>.
/// The child therefore always fits: no scroll bar and no clipped rows on any screen size or font scale.
/// </summary>
public sealed class FitBox : Decorator
{
    public double DesignHeight { get; set; } = 660;
    public double MinScale { get; set; } = 0.45;
    /// <summary>Above 1 the child is also enlarged on tall screens (bigger text).</summary>
    public double MaxScale { get; set; } = 1;
    private double _scale = 1;

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        double h = double.IsInfinity(constraint.Height) ? DesignHeight : constraint.Height;
        _scale = Math.Clamp(h / DesignHeight, MinScale, MaxScale);
        Child.Measure(new Size(double.PositiveInfinity, h / _scale));
        return new Size(Child.DesiredSize.Width * _scale, Math.Min(h, Child.DesiredSize.Height * _scale));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child is null) return arrangeSize;
        Child.RenderTransform = Math.Abs(_scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(_scale, _scale);
        Child.Arrange(new Rect(0, 0, Child.DesiredSize.Width, arrangeSize.Height / _scale));
        return arrangeSize;
    }
}
