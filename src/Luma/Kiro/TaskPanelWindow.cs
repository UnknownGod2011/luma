using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Luma.Core;
using Luma.UI;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Luma.Kiro;

/// <summary>
/// The top-right glass panel for delegated Kiro jobs: real state, current step, streamed tool
/// activity, permission choices supplied by Kiro, and Cancel / Open folder. Hiding or
/// collapsing it never affects the job.
/// </summary>
public sealed class TaskPanelWindow : Window
{
    private readonly KiroSupervisor _kiro;
    private readonly Border _card = new();
    private readonly StackPanel _content = new();
    private readonly DispatcherTimer _clock;
    private string _jobId;
    private bool _collapsed;

    public TaskPanelWindow(KiroSupervisor kiro)
    {
        _kiro = kiro;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 392;
        Title = "Kiro task";
        FontFamily = Theme.Text;
        _card.Child = _content;
        _card.Padding = new Thickness(16, 13, 14, 14);
        _card.CornerRadius = new CornerRadius(16);
        _card.BorderThickness = new Thickness(1);
        _card.Margin = new Thickness(12);
        _card.Effect = Theme.SoftShadow(22, 0.36);
        Content = _card;
        SourceInitialized += (_, _) => Native.MakeOverlay(this, clickThrough: false, noActivate: true);
        SizeChanged += (_, _) => Position();
        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => { if (IsVisible) Render(); };
        _kiro.Changed += () => { if (IsVisible) Render(); };
    }

    public void ShowJob(string jobId, bool expand = true)
    {
        _jobId = jobId;
        if (expand) _collapsed = false;
        Render();
        if (!IsVisible) Show();
        _clock.Start();
        Position();
    }

    public void Toggle()
    {
        if (IsVisible) { Hide(); _clock.Stop(); }
        else ShowJob(_jobId ?? _kiro.Find(null)?.Id);
    }

    private void Position()
    {
        var cursor = Native.CursorPx();
        var monitor = Native.MonitorAt((int)cursor.X, (int)cursor.Y);
        var primary = Native.AllMonitors().FirstOrDefault(m => m.Bounds.Left == 0 && m.Bounds.Top == 0) ?? monitor;
        var work = primary.Work;
        var rect = Native.WindowRectPx(this);
        if (rect.Width <= 0) return;
        Native.MoveWindowPx(this, work.Right - rect.Width - (int)(8 * primary.Scale), work.Top + (int)(8 * primary.Scale));
    }

    private void Render()
    {
        var job = _kiro.Find(_jobId);
        _card.Background = Theme.Glass;
        _card.BorderBrush = Theme.Line;
        _content.Children.Clear();
        if (job == null) { Hide(); return; }

        var (stateText, stateBrush) = job.State switch
        {
            KiroJobState.Starting => ("Starting", Theme.LavenderBrush),
            KiroJobState.Running => ("Working", Theme.Accent),
            KiroJobState.NeedsPermission => ("Needs your OK", Theme.Accent),
            KiroJobState.Completed when job.Verified => ("Done", Theme.SuccessBrush),
            KiroJobState.Completed => ("Check the result", Theme.LavenderBrush),
            KiroJobState.Cancelled => ("Cancelled", Theme.Muted),
            KiroJobState.Interrupted => ("Connection lost", Theme.DangerBrush),
            _ => ("Failed", Theme.DangerBrush),
        };

        var header = new DockPanel { LastChildFill = true };
        var collapse = Theme.RoundButton(Theme.Glyph(_collapsed ? Theme.GlyphChevronDown : Theme.GlyphChevronUp, 10), _collapsed ? "Expand" : "Collapse", 26);
        collapse.Click += (_, _) => { _collapsed = !_collapsed; Render(); };
        var close = Theme.RoundButton(Theme.Glyph(Theme.GlyphClose, 10), "Hide panel (the job keeps running)", 26);
        close.Click += (_, _) => { Hide(); _clock.Stop(); };
        close.Margin = new Thickness(4, 0, 0, 0);
        var buttons = Kit.HStack(0, collapse, close);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = "\uE943", FontFamily = Theme.Icons, FontSize = 14, Foreground = Theme.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        titleStack.Children.Add(new TextBlock { Text = "Kiro", FontFamily = Theme.Display, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
        var pill = Kit.Pill(stateText, stateBrush, Theme.Hover);
        pill.Margin = new Thickness(10, 0, 0, 0);
        titleStack.Children.Add(pill);
        header.Children.Add(titleStack);
        _content.Children.Add(header);

        var title = Kit.Heading(job.Title, 15);
        title.Margin = new Thickness(0, 8, 0, 2);
        _content.Children.Add(title);
        var elapsed = job.Elapsed;
        var meta = Kit.Caption($"{(job.Active ? "Running for " : "Took ")}{(elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}h " : "")}{elapsed.Minutes}m {elapsed.Seconds:00}s{(string.IsNullOrWhiteSpace(job.Model) ? "" : " · " + job.Model)}");
        _content.Children.Add(meta);
        var where = Kit.Caption("Output: " + ShortPath(job.Workspace));
        where.ToolTip = job.Workspace;
        _content.Children.Add(where);
        if (_collapsed) return;

        if (job.Active && !string.IsNullOrWhiteSpace(job.CurrentStep))
        {
            var step = Kit.Body(job.CurrentStep, Theme.Ink, 13);
            step.Margin = new Thickness(0, 8, 0, 4);
            _content.Children.Add(step);
        }

        List<KiroActivity> activity;
        lock (job.Activity) activity = job.Activity.TakeLast(6).ToList();
        foreach (var a in activity)
        {
            var glyph = a.Status switch { "completed" => "\uE73E", "failed" => "\uE711", "waiting" => "\uE916", "in_progress" or "pending" => "\uE895", _ => "\uE946" };
            var brush = a.Status switch { "completed" => Theme.SuccessBrush, "failed" => Theme.DangerBrush, _ => Theme.Faint };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 10.5, Foreground = brush, Width = 18, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = a.Text, FontSize = 12.5, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 });
            _content.Children.Add(row);
        }

        if (job.Permission is { } permission)
        {
            var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            box.Children.Add(Kit.Body("Kiro wants to: " + permission.Title, Theme.Ink, 13));
            var choices = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (id, name, kind) in permission.Options)
            {
                var b = Theme.TextButton(name, primary: kind.StartsWith("allow", StringComparison.Ordinal), height: 32);
                b.Margin = new Thickness(0, 0, 8, 6);
                var captured = id;
                b.Click += (_, _) => _kiro.Answer(job.Id, captured);
                choices.Children.Add(b);
            }
            box.Children.Add(choices);
            _content.Children.Add(Kit.Card(box, 12, Theme.Hover));
        }

        var message = job.Active ? job.LiveMessage : job.Summary;
        if (!string.IsNullOrWhiteSpace(message))
        {
            var tail = message.Trim();
            if (tail.Length > 360) tail = "…" + tail[^360..];
            var text = Kit.Body(tail, Theme.Ink, 12.5);
            text.Margin = new Thickness(0, 10, 0, 0);
            text.MaxHeight = 140;
            _content.Children.Add(text);
        }
        if (!string.IsNullOrWhiteSpace(job.Error))
        {
            var error = Kit.Body(job.Error, Theme.DangerBrush, 12.5);
            error.Margin = new Thickness(0, 8, 0, 0);
            _content.Children.Add(error);
        }
        if (!job.Active && !string.IsNullOrWhiteSpace(job.Note))
        {
            var note = Kit.Body(job.Note, job.Verified ? Theme.SuccessBrush : Theme.Muted, 12.5);
            note.Margin = new Thickness(0, 8, 0, 0);
            _content.Children.Add(note);
        }
        if (!job.Active && job.Outputs.Count > 0)
            _content.Children.Add(Kit.Caption("In the folder: " + string.Join(", ", job.Outputs)));

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var open = Theme.TextButton("Open folder", glyph: Theme.GlyphFolder, height: 32);
        open.Margin = new Thickness(0, 0, 8, 0);
        open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { job.Workspace }, UseShellExecute = false }); } catch { } };
        actions.Children.Add(open);
        if (job.Active)
        {
            var cancel = Theme.TextButton("Cancel job", glyph: Theme.GlyphStop, height: 32);
            cancel.Click += async (_, _) => { cancel.IsEnabled = false; await _kiro.CancelAsync(job.Id); };
            actions.Children.Add(cancel);
        }
        var others = _kiro.Jobs.Count(j => j.Active && j.Id != job.Id);
        if (others > 0) _content.Children.Add(Kit.Caption($"{others} more job{(others == 1 ? "" : "s")} running — see Luma → Kiro."));
        _content.Children.Add(actions);
    }

    private static string ShortPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var shown = path.StartsWith(docs, StringComparison.OrdinalIgnoreCase) ? "Documents" + path[docs.Length..] : path;
        return shown.Length <= 52 ? shown : "…" + shown[^50..];
    }
}
