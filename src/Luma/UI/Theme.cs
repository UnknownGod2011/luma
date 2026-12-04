using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Path = System.Windows.Shapes.Path;

namespace Luma.UI;

/// <summary>Luma's visual language: graphite glass, icy cyan from the crystal, ghost lavender.</summary>
public static class Theme
{
    public static bool Light { get; set; }
    public static bool HighContrast { get; set; }

    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI Semibold, Segoe UI");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static Color Ice => Color.FromRgb(0x8A, 0xDA, 0xFF);
    public static Color IceDeep => Color.FromRgb(0x3F, 0xA9, 0xE6);
    public static Color Lavender => Color.FromRgb(0xC3, 0xB4, 0xFF);
    public static Color Danger => Color.FromRgb(0xFF, 0x7A, 0x8A);
    public static Color Success => Color.FromRgb(0x7D, 0xE3, 0xB4);

    public static Brush Ink => Solid(HighContrast ? (Light ? Colors.Black : Colors.White) : Light ? Color.FromRgb(0x14, 0x1A, 0x22) : Color.FromRgb(0xEE, 0xF4, 0xFA));
    public static Brush Muted => Solid(Light ? Color.FromRgb(0x55, 0x60, 0x6E) : Color.FromRgb(0xA9, 0xB6, 0xC4));
    public static Brush Faint => Solid(Light ? Color.FromRgb(0x7B, 0x86, 0x94) : Color.FromRgb(0x7D, 0x8A, 0x99));
    public static Brush Accent => Solid(Light ? IceDeep : Ice);
    public static Brush AccentDeep => Solid(IceDeep);
    public static Brush OnAccent => Solid(Color.FromRgb(0x06, 0x1A, 0x2A));
    public static Brush LavenderBrush => Solid(Lavender);
    public static Brush DangerBrush => Solid(Danger);
    public static Brush SuccessBrush => Solid(Success);

    /// <summary>Glass surface with an opaque fallback when high contrast is requested.</summary>
    public static Brush Glass => HighContrast
        ? Solid(Light ? Colors.White : Color.FromRgb(0x10, 0x12, 0x16))
        : Solid(Light ? Color.FromArgb(0xF0, 0xFA, 0xFC, 0xFE) : Color.FromArgb(0xEC, 0x17, 0x1C, 0x24));
    public static Brush GlassStrong => Solid(Light ? Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF6, 0x12, 0x16, 0x1D));
    public static Brush Surface => Solid(Light ? Color.FromRgb(0xF4, 0xF7, 0xFA) : Color.FromRgb(0x10, 0x13, 0x19));
    public static Brush Panel => Solid(Light ? Colors.White : Color.FromRgb(0x17, 0x1C, 0x24));
    public static Brush PanelRaised => Solid(Light ? Color.FromRgb(0xEE, 0xF3, 0xF8) : Color.FromRgb(0x1E, 0x25, 0x2F));
    public static Brush Line => Solid(HighContrast ? (Light ? Colors.Black : Colors.White) : Light ? Color.FromArgb(0x24, 0x10, 0x20, 0x30) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    public static Brush LineStrong => Solid(Light ? Color.FromArgb(0x40, 0x10, 0x20, 0x30) : Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF));
    public static Brush Hover => Solid(Light ? Color.FromArgb(0x14, 0x10, 0x40, 0x80) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    public static Brush Pressed => Solid(Light ? Color.FromArgb(0x24, 0x10, 0x40, 0x80) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));

    public static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static System.Windows.Media.Effects.Effect SoftShadow(double blur = 18, double opacity = 0.32) =>
        new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = blur, ShadowDepth = 3, Direction = 270, Opacity = opacity, Color = Colors.Black, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };

    // Segoe Fluent / MDL2 glyphs
    public const string GlyphMic = "\uE720";
    public const string GlyphSpeaker = "\uE767";
    public const string GlyphMute = "\uE74F";
    public const string GlyphSettings = "\uE713";
    public const string GlyphStop = "\uE71A";
    public const string GlyphCopy = "\uE8C8";
    public const string GlyphExpand = "\uE8A7";
    public const string GlyphClose = "\uE711";
    public const string GlyphSend = "\uE724";
    public const string GlyphFolder = "\uE838";
    public const string GlyphHome = "\uE80F";
    public const string GlyphChevronDown = "\uE70D";
    public const string GlyphChevronUp = "\uE70E";
    public const string GlyphInsert = "\uE8A1";
    public const string GlyphKeyboard = "\uE765";
    public const string GlyphMore = "\uE712";
    public const string GlyphSparkle = "\uE945";
    public const string GlyphCheck = "\uE73E";
    public const string GlyphWarning = "\uE7BA";

    public static readonly Geometry CursorArrow = Geometry.Parse("M2,1 L14,10 L8.1,10.3 L11,16 L8.3,17.3 L5.4,11.7 L2.4,15 Z");

    public static TextBlock Label(string text, double size = 13, Brush brush = null, FontWeight? weight = null, bool wrap = true) => new()
    {
        Text = text,
        FontFamily = Text,
        FontSize = size,
        Foreground = brush ?? Ink,
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
    };

    public static TextBlock Glyph(string glyph, double size = 14, Brush brush = null) => new()
    {
        Text = glyph,
        FontFamily = Icons,
        FontSize = size,
        Foreground = brush ?? Ink,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Round glass icon button with hover/pressed/active states and a minimum hit target.</summary>
    public static Button RoundButton(object content, string tooltip, double diameter = 32)
    {
        var button = new Button
        {
            Content = content,
            ToolTip = tooltip,
            Width = Math.Max(diameter, 28),
            Height = Math.Max(diameter, 28),
            Cursor = Cursors.Hand,
            Focusable = true,
            Padding = new Thickness(0),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        button.Template = RoundTemplate(diameter);
        return button;
    }

    private static ControlTemplate RoundTemplate(double d)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Face");
        border.SetValue(Border.WidthProperty, d);
        border.SetValue(Border.HeightProperty, d);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(d / 2));
        border.SetValue(Border.BackgroundProperty, GlassStrong);
        border.SetValue(Border.BorderBrushProperty, LineStrong);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, PanelRaised, "Face"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Face"));
        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.RenderTransformProperty, new ScaleTransform(0.94, 0.94), "Face"));
        pressed.Setters.Add(new Setter(UIElement.RenderTransformOriginProperty, new System.Windows.Point(0.5, 0.5), "Face"));
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Face"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "Face"));
        var active = new Trigger { Property = FrameworkElement.TagProperty, Value = "active" };
        active.Setters.Add(new Setter(Border.BackgroundProperty, Solid(Color.FromArgb(0xFF, 0x1C, 0x4E, 0x6E)), "Face"));
        active.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Face"));
        var alert = new Trigger { Property = FrameworkElement.TagProperty, Value = "alert" };
        alert.Setters.Add(new Setter(Border.BackgroundProperty, Solid(Color.FromArgb(0xFF, 0x5A, 0x1E, 0x2A)), "Face"));
        alert.Setters.Add(new Setter(Border.BorderBrushProperty, DangerBrush, "Face"));
        template.Triggers.Add(hover);
        template.Triggers.Add(pressed);
        template.Triggers.Add(focus);
        template.Triggers.Add(active);
        template.Triggers.Add(alert);
        return template;
    }

    /// <summary>Rectangular text button: primary (accent fill) or quiet (outline).</summary>
    public static Button TextButton(string text, bool primary = false, string glyph = null, double height = 34)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (glyph != null) stack.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 13, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = primary ? OnAccent : Ink });
        stack.Children.Add(new TextBlock { Text = text, FontFamily = Text, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = primary ? OnAccent : Ink });
        var button = new Button { Content = stack, Height = height, Cursor = Cursors.Hand, Padding = new Thickness(14, 0, 14, 0), MinWidth = 64 };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Face");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(height / 2.6));
        border.SetValue(Border.BackgroundProperty, primary ? Accent : Panel);
        border.SetValue(Border.BorderBrushProperty, primary ? Accent : LineStrong);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "Face"));
        if (!primary) hover.Setters.Add(new Setter(Border.BackgroundProperty, PanelRaised, "Face"));
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? Ink : Accent, "Face"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "Face"));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Face"));
        template.Triggers.Add(hover);
        template.Triggers.Add(focus);
        template.Triggers.Add(disabled);
        button.Template = template;
        return button;
    }

    public static Path CursorIcon(double size = 12, Brush brush = null) => new()
    {
        Data = CursorArrow,
        Width = size,
        Height = size * 1.1,
        Stretch = Stretch.Uniform,
        Stroke = brush ?? Ink,
        StrokeThickness = 1.5,
        StrokeLineJoin = PenLineJoin.Round,
    };

    public static void FadeIn(UIElement element, double ms = 140)
    {
        element.Visibility = Visibility.Visible;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(element.Opacity, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase() });
    }

    public static void FadeOut(UIElement element, double ms = 160, Action done = null)
    {
        var animation = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase() };
        animation.Completed += (_, _) =>
        {
            if (element.Opacity <= 0.01) element.Visibility = Visibility.Collapsed;
            done?.Invoke();
        };
        element.BeginAnimation(UIElement.OpacityProperty, animation);
    }
}
