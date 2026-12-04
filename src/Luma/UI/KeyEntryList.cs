using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBox = System.Windows.Controls.TextBox;

namespace Luma.UI;

/// <summary>
/// One box per API key, a "+" to add another, and "×" to remove a box. Pasting several keys into
/// one box (one per line, or separated by spaces/commas) spreads them over separate boxes. The
/// text is cleared once the keys are handed to the vault, so secrets never stay on screen.
/// </summary>
public sealed class KeyEntryList : StackPanel
{
    private const int MaxRows = 20;
    private readonly string _provider;
    private readonly StackPanel _rows = new();
    private readonly Button _add;
    private bool _spreading;

    public KeyEntryList(string providerDisplayName)
    {
        _provider = providerDisplayName;
        Children.Add(_rows);
        _add = Theme.TextButton("Add another key", glyph: "\uE710", height: 30);
        _add.HorizontalAlignment = HorizontalAlignment.Left;
        _add.Margin = new Thickness(0, 2, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(_add, $"Add another {_provider} key box");
        _add.Click += (_, _) => AddRow("").Focus();
        Children.Add(_add);
        AddRow("");
    }

    /// <summary>Raised when the user presses Enter in a box.</summary>
    public event Action Submitted;

    public IReadOnlyList<string> Keys => _rows.Children.OfType<Grid>()
        .Select(r => r.Children.OfType<TextBox>().First().Text)
        .SelectMany(Split)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    public void Clear()
    {
        _rows.Children.Clear();
        AddRow("");
    }

    private TextBox AddRow(string text, int index = -1)
    {
        if (_rows.Children.Count >= MaxRows) return _rows.Children.OfType<Grid>().Last().Children.OfType<TextBox>().First();
        var box = new TextBox
        {
            Tag = $"Paste a {_provider} API key",
            Text = text,
            FontFamily = Theme.Mono,
            FontSize = 12.5,
            MinHeight = 36,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.NoWrap,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var remove = Theme.RoundButton(Theme.Glyph(Theme.GlyphClose, 10), "Remove this box", 30);
        remove.Margin = new Thickness(8, 0, 0, 0);
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(box);
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        remove.Click += (_, _) =>
        {
            if (_rows.Children.Count <= 1) { box.Text = ""; box.Focus(); return; }
            _rows.Children.Remove(row);
            Renumber();
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Submitted?.Invoke(); e.Handled = true; } };
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true)) return;
            var pasted = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string;
            var tokens = Split(pasted).ToList();
            if (tokens.Count <= 1) return; // a single key pastes normally
            e.CancelCommand();
            Spread(row, box, tokens);
        });
        // Text set programmatically (or by assistive tech) with several keys is spread the same way.
        box.TextChanged += (_, _) =>
        {
            if (_spreading) return;
            var tokens = Split(box.Text).ToList();
            if (tokens.Count > 1) Spread(row, box, tokens);
        };
        if (index < 0 || index > _rows.Children.Count) _rows.Children.Add(row);
        else _rows.Children.Insert(index, row);
        Renumber();
        return box;
    }

    private void Spread(Grid row, TextBox box, IReadOnlyList<string> tokens)
    {
        _spreading = true;
        try
        {
            box.Text = tokens[0];
            var index = _rows.Children.IndexOf(row);
            foreach (var token in tokens.Skip(1))
            {
                // Fill an empty box after this one before creating new ones.
                var next = _rows.Children.OfType<Grid>().Skip(index + 1).Select(r => r.Children.OfType<TextBox>().First()).FirstOrDefault(b => b.Text.Length == 0);
                if (next != null) { next.Text = token; index = _rows.Children.IndexOf((Grid)next.Parent); }
                else { AddRow(token, ++index); }
            }
        }
        finally { _spreading = false; }
    }

    private void Renumber()
    {
        var i = 0;
        foreach (var row in _rows.Children.OfType<Grid>())
        {
            i++;
            System.Windows.Automation.AutomationProperties.SetName(row.Children.OfType<TextBox>().First(), $"{_provider} API key {i}");
        }
        _add.IsEnabled = _rows.Children.Count < MaxRows;
    }

    internal static IEnumerable<string> Split(string text) =>
        (text ?? "").Split(new[] { '\r', '\n', '\t', ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().Trim('"', '\'', '`'))
            .Where(t => t.Length > 0);
}
