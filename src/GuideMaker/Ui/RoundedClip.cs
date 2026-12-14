using System.Windows;
using System.Windows.Media;

namespace GuideMaker.Ui;

/// <summary>
/// Clips an element (such as an Image) to a rounded rectangle that follows its size.
/// Usage: <c>ui:RoundedClip.Radius="8"</c>.
/// </summary>
public static class RoundedClip
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(double), typeof(RoundedClip), new PropertyMetadata(0.0, OnRadiusChanged));

    public static double GetRadius(DependencyObject d) => (double)d.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject d, double value) => d.SetValue(RadiusProperty, value);

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.SizeChanged -= Update;
        if ((double)e.NewValue > 0) fe.SizeChanged += Update;
        Apply(fe);
    }

    private static void Update(object sender, SizeChangedEventArgs e) => Apply((FrameworkElement)sender);

    private static void Apply(FrameworkElement fe)
    {
        double r = GetRadius(fe);
        fe.Clip = r > 0 && fe.ActualWidth > 0
            ? new RectangleGeometry(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight), r, r)
            : null;
    }
}
