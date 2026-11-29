namespace JoesScanner.Views.Controls;

public partial class AudioOptionsMenu : ContentView
{
    private Func<double?, Task>? select;

    public AudioOptionsMenu() => InitializeComponent();

    public void Open(double? value, Func<double?, Task> apply)
    {
        select = apply;
        foreach (var button in Choices.Children.OfType<Button>())
        {
            bool current = Step(button) == value;
            button.BorderWidth = current ? 3 : 1;
            button.Text = button.Text.TrimEnd(' ', '✓') + (current ? " ✓" : "");
        }
        IsVisible = true;
    }

    private static double? Step(Button button) =>
        int.TryParse(button.CommandParameter?.ToString(), out var step) ? step : null;

    private void OnAudioMenuBackdropTapped(object? sender, TappedEventArgs e) => IsVisible = false;

    private async void OnAudioMenuOptionClicked(object? sender, EventArgs e)
    {
        IsVisible = false;
        if (sender is Button button && select != null) await select(Step(button));
    }
}
