using System.Windows;
using System.Windows.Input;

namespace GuideRecorder;

public partial class RecordingBar : Window
{
    public event EventHandler? PauseToggled;
    public event EventHandler? StopRequested;

    public RecordingBar()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Top centre of the primary screen.
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top + 8;
        };
    }

    public void SetState(bool paused, int stepCount)
    {
        StateText.Text = paused ? "Paused" : "Recording";
        Dot.Opacity = paused ? 0.35 : 1;
        PauseButton.Content = paused ? "Resume" : "Pause";
        CountText.Text = $"  ·  {stepCount} step{(stepCount == 1 ? "" : "s")}";
    }

    private void Bar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => PauseToggled?.Invoke(this, EventArgs.Empty);
    private void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
}
