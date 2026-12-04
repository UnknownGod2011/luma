using System.Windows;
using Point = System.Windows.Point;

namespace Luma.Effects;

/// <summary>Presentation state only. Positions, cloth phase and fades never advance energy.</summary>
public sealed class HauntSim
{
    public bool Home { get; init; }
    public bool Reduced { get; set; }
    public Rect Anchor { get; set; }
    public Size Bounds { get; set; }
    public double Energy { get; set; } = 100;
    public bool Draining { get; set; }
    public bool Restoring { get; set; }
    public bool StudyGlow { get; set; }
    public int DesiredGhosts { get; set; } = 1;
    public Point LeftSource { get; set; }
    public Point RightSource { get; set; }
    public double Time { get; private set; }
    public double Scene { get; private set; }
    public double Study { get; private set; }
    public double[] Presence { get; } = new double[3];
    public bool Active => Draining || StudyGlow || Scene > 0 || Study > 0;

    public void Advance(double dtMs)
    {
        double dt = Math.Clamp(dtMs, 0, 100) / 1000;
        if (!Reduced) Time += dt;
        Scene = Approach(Scene, Draining, dt * (Draining ? .95 : .65));
        Study = Approach(Study, StudyGlow, dt);
        var cast = Draining ? (Home ? (DesiredGhosts > 1 ? 3 : 2) : 1) : 0;
        for (int i = 0; i < Presence.Length; i++)
            Presence[i] = Approach(Presence[i], i < cast, dt * (Draining ? 1.1 - i * .15 : .9));
    }

    private static double Approach(double value, bool on, double step) =>
        on ? Math.Min(1, value + step) : Math.Max(0, value - step);

    public readonly record struct Figure(Rect Body, double Tilt, Point Contact, double Phase);

    public Figure Place(int index)
    {
        bool reaper = index == 0 && Home;
        double t = Reduced ? 0 : Time;
        double phase = t * (.61 + .12 * index) + index * 2.15;
        double depth = Math.Sin(phase);
        double h = Home
            ? Math.Min(Math.Min(Bounds.Height * .49, Bounds.Width * .44), Anchor.Height * (reaper ? 1.14 : 1.07))
            : Anchor.Height * .49;
        if (index == 2) h *= .60;
        h *= .94 + .09 * depth;
        var cx = Anchor.X + Anchor.Width * .5;
        var cy = Anchor.Y + Anchor.Height * .5;
        double side = reaper ? -1 : 1;
        double orbit = Home ? Math.Min(Bounds.Width * .36, Anchor.Width * 1.12) : Anchor.Width * .55;
        double x = cx + (index == 2 ? .05 : side) * orbit + Math.Cos(phase) * orbit * .27;
        double y = cy - Anchor.Height * (index == 2 ? .96 : reaper ? .49 : .31)
            + depth * h * .19 - (1 - Presence[index]) * h * .12;
        double w = reaper ? h : h * .737;
        var margin = w * .53;
        x = Math.Clamp(x, margin, Math.Max(margin, Bounds.Width - margin));
        y = Math.Clamp(y, h * .5 + (Home ? 44 : 0), Math.Max(h * .5 + (Home ? 44 : 0), Bounds.Height - h * .52));
        if (!Reduced)
        {
            x += side * (1 - Presence[index]) * h * .63;
            y -= (1 - Presence[index]) * h * .21;
        }
        var body = new Rect(x - w / 2, y - h / 2, w, h);
        var tilt = side * (-8.0 - 5.2 * Math.Sin(phase * 1.3));
        // Texture-space landmarks: the jaws within each hood.
        var contact = new Point(body.X + w * (reaper ? .697 : .137), body.Y + h * (reaper ? .142 : .442));
        var transform = System.Windows.Media.Matrix.Identity;
        transform.RotateAt(tilt, x, y);
        return new Figure(body, tilt, transform.Transform(contact), phase);
    }
}
