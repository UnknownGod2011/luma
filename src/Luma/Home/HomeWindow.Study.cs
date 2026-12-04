using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Luma.Focus;
using Luma.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Luma.Home;

/// <summary>
/// Study: the running session with explicit Start / Pause / Resume / End, plus local history
/// (focused time per day, completed sessions, streak, what pulled you away, recent sessions).
/// Every number is measured by Luma's focus loop on this PC; nothing is estimated or uploaded.
/// </summary>
public sealed partial class HomeWindow
{
    private FrameworkElement StudyPage()
    {
        var history = _rt.Focus.History;

        // ---- right now
        var state = Kit.Heading("", 16);
        var detail = Kit.Body("", Theme.Muted, 13);
        var fill = new Border { CornerRadius = new CornerRadius(4), Height = 8, HorizontalAlignment = HorizontalAlignment.Left, Background = Theme.Accent };
        var bar = new Grid { Height = 8, Margin = new Thickness(0, 10, 0, 6) };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Theme.Hover });
        bar.Children.Add(fill);
        var sessionNote = Kit.Caption("");
        var primary = Theme.TextButton("Start Study", primary: true, glyph: "\uE7E8", height: 36);
        primary.Click += (_, _) => { _rt.StudyPrimaryAction(); System.Windows.Input.Keyboard.ClearFocus(); };
        var end = Theme.TextButton("End Study", glyph: "\uE71A", height: 36);
        end.Click += (_, _) => { _rt.EndStudy(); System.Windows.Input.Keyboard.ClearFocus(); };
        var controls = Kit.HStack(10, primary, end);
        controls.Margin = new Thickness(0, 8, 0, 0);

        // ---- tiles
        TextBlock Big() => new() { FontFamily = Theme.Display, FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink };
        var today = Big(); var week = Big(); var completed = Big(); var streak = Big();
        var todaySub = Kit.Caption(""); var weekSub = Kit.Caption(""); var completedSub = Kit.Caption(""); var streakSub = Kit.Caption("");
        Border Tile(string caption, TextBlock value, TextBlock sub) => Kit.Card(Kit.VStack(2, Kit.Caption(caption), value, sub), 16);
        var tiles = new UniformGrid4(Tile("TODAY", today, todaySub), Tile("LAST 7 DAYS", week, weekSub), Tile("COMPLETED", completed, completedSub), Tile("STREAK", streak, streakSub));

        // ---- chart, distractions, sessions
        var chart = new Grid { Height = 150, Margin = new Thickness(0, 8, 0, 0) };
        var chartNote = Kit.Caption("");
        var pulls = new StackPanel();
        var sessions = new StackPanel();
        var renderedVersion = -1;
        var lastListRender = DateTime.MinValue;

        void Refresh()
        {
            var f = _rt.Focus.Snapshot;
            if (f == null) return;
            if (!f.Studying)
            {
                state.Text = "No session running";
                detail.Text = $"Sessions are {_rt.Store.Current.Focus.StudyMinutes} minutes (change it in Focus & Distractions). Only distraction-free time counts, and it brings Luma's glow back at the same pace it was lost.";
                bar.Visibility = Visibility.Collapsed;
                sessionNote.Text = "";
                end.Visibility = Visibility.Collapsed;
                SetButtonText(primary, "Start Study");
            }
            else
            {
                var focused = TimeSpan.FromSeconds(f.StudyQualifiedSeconds);
                state.Text = f.StudyPaused ? "Paused" : f.Trend == EnergyTrend.Draining ? "Waiting for distractions to close" : "Studying";
                detail.Text = $"{Clock(focused)} focused of {Math.Round(f.StudyTargetSeconds / 60)} minutes";
                bar.Visibility = Visibility.Visible;
                fill.Width = f.StudyTargetSeconds > 0 ? Math.Max(0, bar.ActualWidth * Math.Min(1, f.StudyQualifiedSeconds / f.StudyTargetSeconds)) : 0;
                var current = history.Current;
                var extra = current == null ? "" : $" · distracted {Minutes(current.DistractedSeconds)} · paused {Minutes(current.PausedSeconds)}";
                sessionNote.Text = (string.IsNullOrWhiteSpace(f.StudyNote) ? "" : f.StudyNote) + extra;
                end.Visibility = Visibility.Visible;
                SetButtonText(primary, f.StudyPaused ? "Resume Study" : "Pause Study");
            }

            var t = history.TodaySummary();
            var w = history.WeekSummary();
            today.Text = Minutes(t.FocusedSeconds);
            todaySub.Text = $"focused · {Minutes(t.DrainSeconds)} distracted";
            week.Text = Minutes(w.FocusedSeconds);
            weekSub.Text = $"focused · {w.SessionsStarted} session{(w.SessionsStarted == 1 ? "" : "s")} started";
            completed.Text = w.SessionsCompleted.ToString();
            completedSub.Text = "sessions in 7 days";
            var s = history.Streak();
            streak.Text = s == 1 ? "1 day" : $"{s} days";
            streakSub.Text = "in a row with a completed session";

            // Lists and the chart change slowly: rebuild them every few seconds, or when history changes.
            if (renderedVersion == history.Version && DateTime.UtcNow - lastListRender < TimeSpan.FromSeconds(5)) return;
            renderedVersion = history.Version;
            lastListRender = DateTime.UtcNow;
            RenderChart(chart, history.LastDays(7), chartNote);

            pulls.Children.Clear();
            var top = history.TopDistractions(7, 6);
            if (top.Count == 0) pulls.Children.Add(Kit.Body("Nothing drained Luma in the last 7 days.", Theme.Muted));
            var max = top.Count == 0 ? 1 : Math.Max(1, top.Max(p => p.Seconds));
            foreach (var (name, seconds) in top)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                row.Children.Add(new TextBlock { Text = name, Foreground = Theme.Ink, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.Hover });
                var portion = new Border { CornerRadius = new CornerRadius(3), Background = Theme.LavenderBrush, HorizontalAlignment = HorizontalAlignment.Left };
                track.SizeChanged += (_, _) => portion.Width = track.ActualWidth * seconds / max;
                track.Children.Add(portion);
                Grid.SetColumn(track, 1);
                row.Children.Add(track);
                var value = new TextBlock { Text = Minutes(seconds), Foreground = Theme.Muted, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(value, 2);
                row.Children.Add(value);
                pulls.Children.Add(row);
            }

            sessions.Children.Clear();
            var recent = history.Sessions.Reverse().Take(10).ToList();
            if (recent.Count == 0) sessions.Children.Add(Kit.Body("No sessions yet. Press Start Study when you're ready.", Theme.Muted));
            foreach (var r in recent)
            {
                var (label, brush) = r.Outcome switch
                {
                    null => ("Running", Theme.Accent),
                    "completed" => ("Completed", Theme.SuccessBrush),
                    "interrupted" => ("Interrupted", Theme.Muted),
                    _ => ("Ended early", Theme.Muted),
                };
                var restored = r.EnergyEnd - r.EnergyStart;
                var when = r.StartedUtc.ToLocalTime();
                var line = Kit.Row($"{when:ddd d MMM, HH:mm} · {Minutes(r.FocusedSeconds)} of {Math.Round(r.TargetSeconds / 60)} min",
                    $"Distracted {Minutes(r.DistractedSeconds)} · paused {Minutes(r.PausedSeconds)} · glow {(restored >= 0 ? "+" : "")}{Math.Round(restored)}%" +
                    (r.Distractions.Count > 0 ? " · " + string.Join(", ", r.Distractions.OrderByDescending(d => d.Value).Take(2).Select(d => d.Key)) : ""),
                    Kit.Pill(label, brush, Theme.Hover));
                line.Margin = new Thickness(0, 4, 0, 4);
                sessions.Children.Add(line);
            }
        }

        var clear = Action("Clear history", () =>
        {
            if (System.Windows.MessageBox.Show(this, "Delete Luma's study history on this PC? The running session (if any) keeps going.", "Luma",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            history.Clear(keepCurrent: true);
            renderedVersion = -1;
            Refresh();
        });

        Refresh();
        _refresh = Refresh;
        return Page("Study", "Your focus sessions and what pulled you away. Measured by Luma on this PC: locked or sleeping time is never counted, and nothing here is uploaded.",
            Section("Right now", null, state, detail, bar, sessionNote, controls),
            tiles,
            Section("Last 7 days", "Focused minutes per day (blue) and time a distraction was draining Luma (lavender).", chart, chartNote),
            Section("What pulled you away", "Your configured distractions, by how long they were open while draining Luma (7 days).", pulls),
            Section("Recent sessions", null, sessions, Kit.HStack(10, clear)));
    }

    private static void RenderChart(Grid chart, IReadOnlyList<(DateTime Day, double FocusedSeconds, double DrainSeconds)> days, TextBlock note)
    {
        chart.Children.Clear();
        chart.ColumnDefinitions.Clear();
        var max = Math.Max(60, days.Max(d => Math.Max(d.FocusedSeconds, d.DrainSeconds)));
        const double plot = 104;
        for (var i = 0; i < days.Count; i++)
        {
            chart.ColumnDefinitions.Add(new ColumnDefinition());
            var (day, focused, drain) = days[i];
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            column.Children.Add(new TextBlock { Text = focused >= 60 ? $"{Math.Round(focused / 60)}m" : "", FontSize = 11, Foreground = Theme.Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3) });
            var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Height = plot, HorizontalAlignment = HorizontalAlignment.Center };
            bars.Children.Add(new Border { Width = 18, Height = Math.Max(2, plot * focused / max), CornerRadius = new CornerRadius(4, 4, 1, 1), Background = Theme.Accent, VerticalAlignment = VerticalAlignment.Bottom, Opacity = focused > 0 ? 1 : 0.25 });
            bars.Children.Add(new Border { Width = 7, Height = Math.Max(2, plot * drain / max), CornerRadius = new CornerRadius(3, 3, 1, 1), Background = Theme.LavenderBrush, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 0, 0), Opacity = drain > 0 ? 0.9 : 0.2 });
            column.Children.Add(bars);
            column.Children.Add(new TextBlock { Text = i == days.Count - 1 ? "Today" : day.ToString("ddd"), FontSize = 11.5, Foreground = i == days.Count - 1 ? Theme.Ink : Theme.Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            Grid.SetColumn(column, i);
            chart.Children.Add(column);
        }
        var total = days.Sum(d => d.FocusedSeconds);
        note.Text = total < 1 ? "No focused time recorded in the last 7 days yet." : $"{Minutes(total)} focused in total.";
    }

    private static string Minutes(double seconds)
    {
        var m = (int)Math.Floor(seconds / 60);
        if (m < 60) return $"{m} min";
        return $"{m / 60}h {m % 60:00}m";
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>Four equal tiles in a row with gaps.</summary>
    private sealed class UniformGrid4 : Grid
    {
        public UniformGrid4(params UIElement[] tiles)
        {
            Margin = new Thickness(0, 0, 0, 14);
            for (var i = 0; i < tiles.Length; i++)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                if (tiles[i] is FrameworkElement fe) fe.Margin = new Thickness(i == 0 ? 0 : 6, 0, i == tiles.Length - 1 ? 0 : 6, 0);
                SetColumn(tiles[i], i);
                Children.Add(tiles[i]);
            }
        }
    }
}
