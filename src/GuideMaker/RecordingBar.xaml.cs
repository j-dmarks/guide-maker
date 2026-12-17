using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GuideMaker;

public partial class RecordingBar : Window
{
    public event EventHandler? PauseToggled;
    public event EventHandler? StopRequested;

    private bool? _pulsing;

    public RecordingBar()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Top centre of the primary screen (the window has a transparent margin for the shadow).
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top;
        };
    }

    public void SetState(bool paused, int stepCount)
    {
        StateText.Text = paused ? "Paused" : "Recording";
        Dot.Opacity = paused ? 0.4 : 1;
        PauseGlyph.Text = paused ? "" : ""; // play / pause
        PauseLabel.Text = paused ? "Resume" : "Pause";
        AutomationProperties.SetName(PauseButton, PauseLabel.Text);
        CountText.Text = $"{stepCount} step{(stepCount == 1 ? "" : "s")}";
        SetPulse(!paused);
    }

    /// <summary>Shows the keyboard shortcut that stops recording on the Stop button (null: there isn't one).</summary>
    public void ShowStopShortcut(string? keys)
    {
        StopButton.ToolTip = keys is null ? "Stop recording" : $"Stop recording ({keys}, from any app)";
        AutomationProperties.SetAcceleratorKey(StopButton, keys ?? "");
    }

    /// <summary>A soft ring that keeps growing out of the red dot while recording.</summary>
    private void SetPulse(bool on)
    {
        if (_pulsing == on) return; // restarting it on every step would make it stutter
        _pulsing = on;
        var scale = (ScaleTransform)Pulse.RenderTransform;
        if (on)
        {
            var duration = new Duration(TimeSpan.FromSeconds(1.4));
            var grow = new DoubleAnimation(1, 2.4, duration) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase() };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            Pulse.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 0, duration) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Pulse.BeginAnimation(OpacityProperty, null);
            Pulse.Opacity = 0;
        }
    }

    private void Bar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => PauseToggled?.Invoke(this, EventArgs.Empty);
    private void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
}
