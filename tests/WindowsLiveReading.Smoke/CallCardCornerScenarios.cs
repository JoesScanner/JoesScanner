using JoesScanner.Models;
using JoesScanner.Views;
using JoesScanner.Views.Controls;
using NativeElement = Microsoft.UI.Xaml.FrameworkElement;
using Rect = global::Windows.Foundation.Rect;

namespace JoesScanner.WinUI;

internal sealed partial class LiveReadingSmokeApplication
{
    private static async Task ExerciseCardCornersAsync(Window window)
    {
        var page = new MainPage(_ => { });
        var card = (Border)page.LiveCardTemplate.CreateContent();
        var model = new CallItem("Short dispatch");
        card.BindingContext = model;
        card.HorizontalOptions = LayoutOptions.Start;
        card.VerticalOptions = LayoutOptions.Start;
        var host = new Grid { Padding = 12 };
        host.Add(card);
        page.Content = host;
        window.Page = page;
        var children = ((IVisualTreeElement)card).GetVisualTreeDescendants();
        var star = children.OfType<Button>().Single(button => button.AutomationId == "ToggleCallFavorite");
        var duration = children.OfType<CallCardDurationLabel>().Single();
        var contentLayout = (VerticalStackLayout)card.Content!;

        foreach (var width in new[] { 224, 410 })
        foreach (var scale in new[] { 1.0, 1.5 })
        foreach (var transcript in new[] { "Short dispatch", string.Join(" ", Enumerable.Repeat("Longer dispatch text", 8)) })
        {
            card.WidthRequest = width;
            card.Scale = scale;
            model.Transcription = transcript;
            Rect? initial = null;
            foreach (var seconds in new[] { 9.9, 10.0, 99.9, 100.0 })
            {
                model.SetDuration(seconds);
                await WaitForAsync(() => duration.Handler != null && duration.Width > 0 &&
                    Math.Abs(card.Width - width) < 1 && duration.Text == CallCardMetadata.FormatDuration(seconds, false),
                    "native card layout and bound duration");
                // Let WinUI arrange the new text before sampling transformed native bounds.
                await Task.Delay(50);
                Rect Bounds(VisualElement view)
                {
                    var native = (NativeElement)view.Handler!.PlatformView!;
                    return native.TransformToVisual(null).TransformBounds(new Rect(0, 0, native.ActualWidth, native.ActualHeight));
                }
                var content = Bounds(contentLayout);
                var button = Bounds(star);
                var label = Bounds(duration);
                initial ??= button;
                Check(Math.Abs(button.X - initial.Value.X) <= 1 && Math.Abs(button.Right - content.Right) <= 1 &&
                    Math.Abs(button.Top - content.Top) <= 1 && Math.Abs(label.Right - content.Right) <= 1 &&
                    Math.Abs(label.Bottom - content.Bottom) <= scale && button.Bottom <= label.Top + 1,
                    $"Card corners moved or overlapped at width {width}, scale {scale}, duration {seconds}: {button}, {label}, {content}.");
            }
        }
        Console.WriteLine("PASS Native Live card corners at four durations, two widths, two render scales and two transcript lengths.");
    }
}
