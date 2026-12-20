using Avalonia.Controls;
using Avalonia.Interactivity;
using Material.Icons;

namespace Dashboard;

public partial class MainWindow : Window
{
    // Each step: icon, text. Edit these freely.
    private readonly (MaterialIconKind Icon, string Text)[] _steps =
    {
        (MaterialIconKind.Webcam,     "Connect a camera for the demonstration."),
        (MaterialIconKind.VolumeHigh, "Connect speakers or headphones to hear the alerts."),
        (MaterialIconKind.Lightbulb,  "Connect an LED lamp."),
        (MaterialIconKind.Steering,   "Connect the steering wheel."),
    };

    private int _index = 0;

    public MainWindow()
    {
        InitializeComponent();
        ShowStep();
    }

    private void ShowStep()
    {
        var step = _steps[_index];
        StepCounter.Text = $"Step {_index + 1} of {_steps.Length}";
        StepIcon.Kind = step.Icon;
        StepText.Text = step.Text;

        BackButton.IsEnabled = _index > 0;
        NextButton.Content = _index == _steps.Length - 1 ? "OK" : "Next";
    }

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        if (_index > 0) _index--;
        ShowStep();
    }

    private void OnNext(object? sender, RoutedEventArgs e)
    {
        if (_index < _steps.Length - 1)
        {
            _index++;
            ShowStep();
        }
        else
        {
            new DashboardWindow().Show(); // open the main screen first
            Close();                      // then close the welcome window
        }
    }
}