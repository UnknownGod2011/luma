using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = System.Windows.Documents.Block;
using Brush = System.Windows.Media.Brush;
using Inline = System.Windows.Documents.Inline;
using List = System.Windows.Documents.List;
using Table = System.Windows.Documents.Table;
using TableCell = System.Windows.Documents.TableCell;
using TableRow = System.Windows.Documents.TableRow;

namespace Luma.UI;

/// <summary>
/// Renders model output (untrusted) as native WPF text. HTML is disabled and shown as text;
/// links are plain Hyperlinks that open only http/https URLs after an explicit click.
/// </summary>
public static class Markdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    public static FlowDocument ToDocument(string markdown, double fontSize = 14)
    {
        var doc = new FlowDocument
        {
            FontFamily = Theme.Text,
            FontSize = fontSize,
            Foreground = Theme.Ink,
            PagePadding = new Thickness(0),
            LineHeight = fontSize * 1.5,
            TextAlignment = TextAlignment.Left,
        };
        AppendTo(doc.Blocks, markdown, fontSize);
        return doc;
    }

    public static void AppendTo(BlockCollection blocks, string markdown, double fontSize = 14)
    {
        var parsed = Markdig.Markdown.Parse(markdown ?? "", Pipeline);
        foreach (var block in parsed)
        {
            var rendered = RenderBlock(block, fontSize);
            if (rendered != null) blocks.Add(rendered);
        }
    }

    private static Block RenderBlock(Markdig.Syntax.Block block, double size)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var p = new Paragraph { FontWeight = FontWeights.SemiBold, FontSize = size * (heading.Level <= 1 ? 1.3 : heading.Level == 2 ? 1.16 : 1.05), Margin = new Thickness(0, size * 0.6, 0, size * 0.25) };
                AddInlines(p.Inlines, heading.Inline);
                return p;
            }
            case ParagraphBlock paragraph:
            {
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, size * 0.6) };
                AddInlines(p.Inlines, paragraph.Inline);
                return p;
            }
            case ListBlock list:
            {
                var l = new List
                {
                    MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 0, 0, size * 0.6),
                    Padding = new Thickness(size * 1.4, 0, 0, 0),
                };
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var li = new ListItem();
                    foreach (var child in item)
                    {
                        var rendered = RenderBlock(child, size);
                        if (rendered is Paragraph rp) rp.Margin = new Thickness(0, 0, 0, size * 0.2);
                        if (rendered != null) li.Blocks.Add(rendered);
                    }
                    l.ListItems.Add(li);
                }
                return l;
            }
            case QuoteBlock quote:
            {
                var section = new Section { BorderBrush = Theme.Accent, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Foreground = Theme.Muted, Margin = new Thickness(0, 0, 0, size * 0.6) };
                foreach (var child in quote)
                {
                    var rendered = RenderBlock(child, size);
                    if (rendered != null) section.Blocks.Add(rendered);
                }
                return section;
            }
            case FencedCodeBlock or CodeBlock:
            {
                var code = (LeafBlock)block;
                var text = code.Lines.ToString().TrimEnd('\n', '\r');
                return new Paragraph(new Run(text))
                {
                    FontFamily = Theme.Mono,
                    FontSize = size * 0.9,
                    Background = Theme.PanelRaised,
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, size * 0.6),
                    LineHeight = size * 1.35,
                };
            }
            case ThematicBreakBlock:
                return new Paragraph { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, size * 0.4, 0, size * 0.4), FontSize = 2 };
            case Markdig.Extensions.Tables.Table table:
                return RenderTable(table, size);
            case LinkReferenceDefinitionGroup:
                return null;
            case LeafBlock leaf when leaf.Inline != null:
            {
                var p = new Paragraph();
                AddInlines(p.Inlines, leaf.Inline);
                return p;
            }
            case LeafBlock leaf:
                return new Paragraph(new Run(leaf.Lines.ToString()));
            case ContainerBlock container:
            {
                var section = new Section();
                foreach (var child in container)
                {
                    var rendered = RenderBlock(child, size);
                    if (rendered != null) section.Blocks.Add(rendered);
                }
                return section;
            }
        }
        return null;
    }

    private static Block RenderTable(Markdig.Extensions.Tables.Table table, double size)
    {
        var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, size * 0.6), BorderBrush = Theme.Line, BorderThickness = new Thickness(1) };
        var columns = table.ColumnDefinitions?.Count ?? 0;
        if (columns == 0) columns = table.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(1).Max();
        for (var i = 0; i < columns; i++) t.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in table.OfType<Markdig.Extensions.Tables.TableRow>())
        {
            var tr = new TableRow();
            if (row.IsHeader) tr.FontWeight = FontWeights.SemiBold;
            foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
            {
                var tc = new TableCell { Padding = new Thickness(8, 5, 8, 5), BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 1, 1) };
                foreach (var child in cell)
                {
                    var rendered = RenderBlock(child, size);
                    if (rendered is Paragraph p) p.Margin = new Thickness(0);
                    if (rendered != null) tc.Blocks.Add(rendered);
                }
                tr.Cells.Add(tc);
            }
            group.Rows.Add(tr);
        }
        t.RowGroups.Add(group);
        return t;
    }

    private static void AddInlines(InlineCollection target, ContainerInline container)
    {
        if (container == null) return;
        foreach (var inline in container) AddInline(target, inline);
    }

    private static void AddInline(InlineCollection target, Markdig.Syntax.Inlines.Inline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                target.Add(new Run(literal.Content.ToString()));
                break;
            case EmphasisInline emphasis:
            {
                Span span = emphasis.DelimiterChar == '~'
                    ? new Span { TextDecorations = TextDecorations.Strikethrough }
                    : emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                AddInlines(span.Inlines, emphasis);
                target.Add(span);
                break;
            }
            case CodeInline code:
                target.Add(new Run(code.Content) { FontFamily = Theme.Mono, Background = Theme.PanelRaised, FontSize = 12.5 });
                break;
            case LinkInline link when link.IsImage:
            {
                var alt = new Span { Foreground = Theme.Muted };
                AddInlines(alt.Inlines, link);
                target.Add(alt);
                break;
            }
            case LinkInline link:
            {
                var url = link.Url ?? "";
                if (IsSafeUrl(url))
                {
                    var h = new Hyperlink { Foreground = Theme.Accent, ToolTip = url };
                    AddInlines(h.Inlines, link);
                    if (h.Inlines.Count == 0) h.Inlines.Add(new Run(url));
                    h.Click += (_, _) => OpenUrl(url);
                    target.Add(h);
                }
                else
                {
                    var span = new Span();
                    AddInlines(span.Inlines, link);
                    target.Add(span);
                }
                break;
            }
            case AutolinkInline auto:
                if (IsSafeUrl(auto.Url))
                {
                    var h = new Hyperlink(new Run(auto.Url)) { Foreground = Theme.Accent };
                    h.Click += (_, _) => OpenUrl(auto.Url);
                    target.Add(h);
                }
                else target.Add(new Run(auto.Url));
                break;
            case LineBreakInline lineBreak:
                target.Add(lineBreak.IsHard ? new LineBreak() : new Run(" "));
                break;
            case HtmlEntityInline entity:
                target.Add(new Run(entity.Transcoded.ToString()));
                break;
            case HtmlInline html:
                target.Add(new Run(html.Tag));
                break;
            case ContainerInline nested:
                AddInlines(target, nested);
                break;
        }
    }

    /// <summary>Compact rendering for the speech bubble: inline emphasis, list bullets, headings bold.</summary>
    public static void FillInlines(InlineCollection target, string markdown)
    {
        target.Clear();
        var parsed = Markdig.Markdown.Parse(markdown ?? "", Pipeline);
        var first = true;
        foreach (var block in parsed) AppendCompact(target, block, ref first, "");
    }

    private static void AppendCompact(InlineCollection target, Markdig.Syntax.Block block, ref bool first, string prefix)
    {
        void Break(ref bool f) { if (!f) target.Add(new LineBreak()); f = false; }
        switch (block)
        {
            case HeadingBlock heading:
            {
                Break(ref first);
                var bold = new Bold();
                AddInlines(bold.Inlines, heading.Inline);
                target.Add(bold);
                break;
            }
            case ParagraphBlock paragraph:
                Break(ref first);
                if (prefix.Length > 0) target.Add(new Run(prefix));
                AddInlines(target, paragraph.Inline);
                break;
            case ListBlock list:
            {
                var n = 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var marker = list.IsOrdered ? $"{n++}. " : "•  ";
                    var firstChild = true;
                    foreach (var child in item)
                    {
                        AppendCompact(target, child, ref first, firstChild ? marker : "   ");
                        firstChild = false;
                    }
                }
                break;
            }
            case FencedCodeBlock or CodeBlock:
                Break(ref first);
                target.Add(new Run(((LeafBlock)block).Lines.ToString().TrimEnd()) { FontFamily = Theme.Mono, FontSize = 12 });
                break;
            case QuoteBlock quote:
                foreach (var child in quote) AppendCompact(target, child, ref first, "› ");
                break;
            case ContainerBlock container:
                foreach (var child in container) AppendCompact(target, child, ref first, prefix);
                break;
            case LeafBlock leaf when leaf.Inline != null:
                Break(ref first);
                AddInlines(target, leaf.Inline);
                break;
        }
    }

    public static bool IsSafeUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    public static void OpenUrl(string url)
    {
        if (!IsSafeUrl(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Core.Log.Warn("Could not open link: " + ex.GetType().Name); }
    }

    /// <summary>Plain text for copy (keeps Markdown characters the model produced).</summary>
    public static string PlainText(string markdown) => (markdown ?? "").Trim();
}
