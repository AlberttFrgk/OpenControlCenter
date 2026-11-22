using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenControlCenter.App.Controls;

/// <summary>Left-anchored usage bar free of WinUI ProgressBar decrease indicator-offset glitches.</summary>
public sealed partial class UsageBar : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(double),
        typeof(UsageBar),
        new PropertyMetadata(0.0, (d, _) => ((UsageBar)d).UpdateFillWidth()));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(UsageBar),
        new PropertyMetadata(100.0, (d, _) => ((UsageBar)d).UpdateFillWidth()));

    public UsageBar()
    {
        InitializeComponent();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFillWidth();

    private void UpdateFillWidth()
    {
        double trackWidth = TrackGrid.ActualWidth;
        if (trackWidth <= 0 || !double.IsFinite(Value) || !double.IsFinite(Maximum) || Maximum <= 0)
        {
            FillBar.Width = 0;
            return;
        }

        double ratio = Math.Clamp(Value / Maximum, 0.0, 1.0);
        FillBar.Width = trackWidth * ratio;
    }
}
