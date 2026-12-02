#if MACCATALYST
using Microsoft.Maui.Platform;
using UIKit;
#endif

namespace JoesScanner.Views.Controls;

public sealed class FilterActionButton : Button
{
#if MACCATALYST
    private UILabel? _caption;

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        _caption?.RemoveFromSuperview();
        _caption?.Dispose();
        _caption = null;
        if (Handler?.PlatformView is not UIButton native)
            return;

        // Catalyst can keep drawing the previous native title frame when a recycled row changes state.
        // Keep the button's native title for accessibility and draw its caption independently.
        _caption = new UILabel
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
            UserInteractionEnabled = false,
            IsAccessibilityElement = false
        };
        native.AddSubview(_caption);
        _caption.CenterXAnchor.ConstraintEqualTo(native.CenterXAnchor).Active = true;
        _caption.CenterYAnchor.ConstraintEqualTo(native.CenterYAnchor).Active = true;
        UpdateCaption(native);
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (_caption != null && Handler?.PlatformView is UIButton native &&
            propertyName is nameof(Text) or nameof(TextColor) or nameof(FontSize) or nameof(FontFamily) or nameof(FontAttributes))
            UpdateCaption(native);
    }

    private void UpdateCaption(UIButton native)
    {
        if (_caption == null || native.TitleLabel is not { } title)
            return;

        title.Layer.Opacity = 0;
        _caption.Font = title.Font;
        _caption.Text = Text;
        _caption.TextColor = TextColor?.ToPlatform() ?? native.CurrentTitleColor;
    }
#endif
}
