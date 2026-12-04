using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;

namespace Luma.UI;

/// <summary>Small builders so settings pages stay consistent and short.</summary>
public static class Kit
{
    public static void ApplyResources(ResourceDictionary resources)
    {
        resources["Luma.Ink"] = Theme.Ink;
        resources["Luma.Muted"] = Theme.Muted;
        resources["Luma.Faint"] = Theme.Faint;
        resources["Luma.Accent"] = Theme.Accent;
        resources["Luma.OnAccent"] = Theme.OnAccent;
        resources["Luma.Panel"] = Theme.Panel;
        resources["Luma.PanelRaised"] = Theme.PanelRaised;
        resources["Luma.Line"] = Theme.Line;
        resources["Luma.LineStrong"] = Theme.LineStrong;
        resources["Luma.Hover"] = Theme.Hover;
    }

    public static TextBlock Title(string text) => new()
    {
        Text = text, FontFamily = Theme.Display, FontSize = 26, FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Ink, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Heading(string text, double size = 15) => new()
    {
        Text = text, FontFamily = Theme.Display, FontSize = size, FontWeight = FontWeights.SemiBold,
        Foreground = Theme.Ink, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Body(string text, Brush brush = null, double size = 13) => new()
    {
        Text = text, FontFamily = Theme.Text, FontSize = size, Foreground = brush ?? Theme.Muted,
        TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.45,
    };

    public static TextBlock Caption(string text) => Body(text, Theme.Faint, 12);

    public static Border Card(UIElement child, double padding = 18, Brush background = null) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(14),
        Background = background ?? Theme.Panel,
        BorderBrush = Theme.Line,
        BorderThickness = new Thickness(1),
        Margin = new Thickness(0, 0, 0, 12),
    };

    public static StackPanel VStack(double spacing, params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children.Where(c => c != null))
        {
            if (stack.Children.Count > 0 && child is FrameworkElement fe && fe.Margin.Top == 0)
                fe.Margin = new Thickness(fe.Margin.Left, spacing, fe.Margin.Right, fe.Margin.Bottom);
            stack.Children.Add(child);
        }
        return stack;
    }

    public static StackPanel HStack(double spacing, params UIElement[] children)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children.Where(c => c != null))
        {
            if (stack.Children.Count > 0 && child is FrameworkElement fe)
                fe.Margin = new Thickness(spacing, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            stack.Children.Add(child);
        }
        return stack;
    }

    /// <summary>Title + description on the left, control on the right.</summary>
    public static Grid Row(string title, string description, UIElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
        text.Children.Add(new TextBlock { Text = title, FontFamily = Theme.Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(description))
            text.Children.Add(new TextBlock { Text = description, FontFamily = Theme.Text, FontSize = 12.5, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        grid.Children.Add(text);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    public static Border Divider() => new() { Height = 1, Background = Theme.Line, Margin = new Thickness(0, 2, 0, 2) };

    public static ToggleButton Switch(bool on, Action<bool> changed, string name)
    {
        var toggle = new ToggleButton { IsChecked = on };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "Luma.Switch");
        System.Windows.Automation.AutomationProperties.SetName(toggle, name);
        toggle.Checked += (_, _) => changed(true);
        toggle.Unchecked += (_, _) => changed(false);
        return toggle;
    }

    public static Border Segmented<T>(IReadOnlyList<(T Value, string Label)> options, T current, Action<T> changed, string name)
    {
        var group = name + Guid.NewGuid().ToString("N");
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, label) in options)
        {
            var radio = new RadioButton { Content = label, GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
            radio.SetResourceReference(FrameworkElement.StyleProperty, "Luma.Segment");
            var captured = value;
            radio.Checked += (_, _) => changed(captured);
            panel.Children.Add(radio);
        }
        System.Windows.Automation.AutomationProperties.SetName(panel, name);
        return new Border
        {
            Child = panel, CornerRadius = new CornerRadius(11), Background = Theme.Hover,
            BorderBrush = Theme.Line, BorderThickness = new Thickness(1), Padding = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    public static FrameworkElement SliderWithValue(double min, double max, double value, double step, Func<double, string> format,
        Action<double> changed, string name, double width = 240)
    {
        var label = new TextBlock { Text = format(value), FontFamily = Theme.Text, FontSize = 13, Foreground = Theme.Ink, MinWidth = 70, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = width, IsSnapToTickEnabled = step > 0, TickFrequency = step > 0 ? step : 1, LargeChange = step > 0 ? step * 2 : 1, SmallChange = step > 0 ? step : 1, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => { label.Text = format(e.NewValue); changed(e.NewValue); };
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        stack.Children.Add(slider);
        stack.Children.Add(label);
        return stack;
    }

    public static ComboBox Combo<T>(IReadOnlyList<(T Value, string Label)> options, T current, Action<T> changed, string name, double width = 240)
    {
        var combo = new ComboBox { Width = width };
        System.Windows.Automation.AutomationProperties.SetName(combo, name);
        var index = 0;
        for (var i = 0; i < options.Count; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Value });
            if (EqualityComparer<T>.Default.Equals(options[i].Value, current)) index = i;
        }
        combo.SelectedIndex = options.Count == 0 ? -1 : index;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is T value) changed(value);
        };
        return combo;
    }

    public static Border Pill(string text, Brush foreground, Brush background = null, string glyph = null)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) stack.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 11, Foreground = foreground, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = text, FontFamily = Theme.Text, FontSize = 12, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Child = stack, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 4),
            Background = background ?? Theme.Hover, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static System.Windows.Controls.TextBox Input(string placeholder, string value = "", double width = double.NaN)
    {
        var box = new System.Windows.Controls.TextBox { Text = value ?? "", Tag = placeholder, Width = width };
        System.Windows.Automation.AutomationProperties.SetName(box, placeholder);
        return box;
    }
}
