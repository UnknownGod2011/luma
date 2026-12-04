namespace Luma.Pet;

/// <summary>Sustained states. Rows/frames/timings come from the original luma.js ROWS table.</summary>
public enum PetState { Idle, Sleep, Listening, Thinking, Speaking, Sad, Exhausted, Working, Error }

/// <summary>One-shot actions from luma.js (wave, jump, celebrate, shimmer, dance) plus Luma moods.</summary>
public enum PetAction { None, Wave, Jump, Celebrate, Shimmer, Dance, Surprise, Stretch, HeadTilt }

public readonly record struct DancePose(double Beat, double X, double Angle, double Left, double Right,
    double FootLeft, double FootRight, double ToeLeft, double ToeRight, int Frame, string Phase);

/// <summary>Everything the renderer needs for one frame. Pure data.</summary>
public readonly record struct PetPose(int Row, int Frame, double Dx, double Dy, double Rotate, double ScaleX, double ScaleY,
    double Opacity, double Glow, DancePose? Dance, bool Tears, double Shimmer);

/// <summary>
/// Faithful port of the original Luma web renderer's state/animation mapping (luma.js render()
/// and crystal-dance.js dancePose()), extended with energy-driven mood. No WPF types here so it
/// can be unit tested; the view only draws what this returns.
/// </summary>
public sealed class LumaMotion
{
    // luma.js: const ROWS={idle:[0,6,120],right:[1,8,100],left:[2,8,100],wave:[3,4,180],jump:[4,5,140],
    //   error:[5,8,170],waiting:[6,6,190],loading:[7,6,160],review:[8,6,160]};
    public static readonly (int Row, int Frames, int Ms) Idle = (0, 6, 120), Right = (1, 8, 100), Left = (2, 8, 100),
        WaveRow = (3, 4, 180), JumpRow = (4, 5, 140), ErrorRow = (5, 8, 170), Waiting = (6, 6, 190), Loading = (7, 6, 160), Review = (8, 6, 160);

    public const double BeatMs = 60000.0 / 112;
    public const double DanceDuration = 32 * BeatMs;

    private double _actionStart;
    private double _actionDuration;
    private PetAction _action;
    private int _gaze;
    private int _pendingGaze;
    private double _gazeAt;
    private double _pointerAt = -10000;

    public double Time { get; private set; }
    public PetState State { get; set; } = PetState.Idle;
    public PetAction Action => _action;
    public bool Reduced { get; set; }
    /// <summary>0..100 energy. Drives saturation (by the view), glow, speed and droop.</summary>
    public double Energy { get; set; } = 100;
    public bool Draining { get; set; }
    public bool Studying { get; set; }
    /// <summary>Walking direction while moving: +1 right, -1 left, 0 not moving. Run uses a faster cadence.</summary>
    public int Walking { get; set; }
    public bool Running { get; set; }
    public bool Dragging { get; set; }

    public bool ActionActive => _action != PetAction.None;

    public void Advance(double dtMs)
    {
        dtMs = Math.Clamp(dtMs, 0, 50);
        Time += dtMs * SpeedFactor;
        if (_action != PetAction.None && Time - _actionStart >= _actionDuration)
            _action = PetAction.None;
        if (Time - _gazeAt > 220)
        {
            _gaze = _pendingGaze;
            _gazeAt = Time;
        }
    }

    /// <summary>Weary motion: low energy slows the clock (never below 60% speed).</summary>
    public double SpeedFactor => Reduced ? 1 : 0.6 + 0.4 * Math.Clamp(Energy / 100.0, 0, 1);

    /// <summary>luma.js onPointer: 16 clockwise gaze directions starting at up, 22.5° steps.</summary>
    public void LookAt(double dx, double dy)
    {
        var deg = Math.Atan2(dx, -dy) * 180 / Math.PI;
        _pendingGaze = (int)Math.Round((deg + 360) / 22.5) % 16;
        _pointerAt = Time;
    }

    public void Play(PetAction action)
    {
        if (action == PetAction.None) { _action = PetAction.None; return; }
        if (Reduced && action is PetAction.Dance or PetAction.Shimmer) return;
        _action = action;
        _actionStart = Time;
        _actionDuration = action switch
        {
            PetAction.Jump => 800,
            PetAction.Wave => 1500,
            PetAction.Celebrate => 2200,
            PetAction.Shimmer => 1300,
            PetAction.Dance => DanceDuration,
            PetAction.Surprise => 650,
            PetAction.Stretch => 1700,
            PetAction.HeadTilt => 1400,
            _ => 1200,
        };
    }

    public PetPose Pose()
    {
        int row = 0, frame = 0;
        double scaleX = 1, scaleY = 1, opacity = 1, dy = 0, dx = 0, rotate = 0, shimmer = -1;
        DancePose? dance = null;
        var energy = Math.Clamp(Energy / 100.0, 0, 1);
        if (energy == 0 && State is PetState.Idle or PetState.Sleep)
            return new PetPose(ErrorRow.Row, 3, 0, 5, -3, 1, .92, 1, 0, null, false, -1);

        var t = Time;
        var idlePhase = t % 5600;
        var blink = idlePhase > 4200 && idlePhase < 4920;

        // Sustained state (luma.js: sleep / ROWS[state] / idle with blink+gaze+bob).
        switch (EffectiveState)
        {
            case PetState.Sleep:
                row = 0; frame = 2;
                scaleX = scaleY = Reduced ? 1 : 0.96 + Math.Sin(t / 1500) * 0.018;
                opacity = 0.78;
                break;
            case PetState.Exhausted:
                row = ErrorRow.Row;
                frame = Reduced ? 3 : 3 + (int)(t / 1250) % 2; // the closed/sad-eye frames, slowly
                scaleY = 0.95; dy = 3; rotate = -2.5;
                break;
            case PetState.Sad:
                row = ErrorRow.Row;
                frame = Energy >= 60 ? 1 : Reduced ? 2 : ((int)(t / 1100) % 5 == 4 ? 5 : 2);
                scaleY = 0.975; dy = 1.5;
                break;
            case PetState.Listening:
                (row, frame) = Loop(Waiting, t);
                break;
            case PetState.Thinking:
            case PetState.Working:
                (row, frame) = Loop(Loading, t);
                break;
            case PetState.Speaking:
                (row, frame) = Loop(Review, t);
                break;
            case PetState.Error:
                (row, frame) = Loop(ErrorRow, t);
                break;
            default:
                if (!Reduced)
                {
                    if (blink)
                    {
                        frame = Math.Clamp((int)((idlePhase - 4200) / 120), 0, 5);
                    }
                    else
                    {
                        var dir = t - _pointerAt < 2400 ? _gaze : (int)Math.Round(Math.Sin(t / 2100) * 2 + 4) % 16;
                        row = 9 + dir / 8;
                        frame = dir % 8;
                    }
                    dy = Math.Sin(t / 1500) * 1.8 * (0.5 + 0.5 * energy);
                    rotate = Math.Sin(t / 1900) * 0.65;
                }
                break;
        }

        // Walking/dragging (luma.js: row 1 right / row 2 left, 100 ms; peek run uses 95 ms).
        if (Walking != 0 && !Reduced)
        {
            row = Walking > 0 ? Right.Row : Left.Row;
            frame = (int)(t / (Running ? 70 : Right.Ms)) % 8;
            dy = 0; rotate = 0;
            scaleX = scaleY = 1;
        }

        // One-shot actions (luma.js render(): jump, wave, celebrate, shimmer, dance) and Luma moods.
        if (_action != PetAction.None)
        {
            var p = Math.Clamp((t - _actionStart) / _actionDuration, 0, 1);
            switch (_action)
            {
                case PetAction.Jump:
                    row = JumpRow.Row; frame = Reduced ? 0 : Math.Min(4, (int)(p * 5)); dy = 0; rotate = 0;
                    break;
                case PetAction.Wave:
                    row = WaveRow.Row; frame = Reduced ? 0 : (int)(p * 8) % 4;
                    break;
                case PetAction.Celebrate when !Reduced:
                    if (p < .38) { row = JumpRow.Row; frame = Math.Min(4, (int)(p / .38 * 5)); dy = 0; rotate = 0; }
                    else
                    {
                        row = WaveRow.Row; frame = Math.Min(3, (int)((p - .38) / .62 * 4));
                        dy = Math.Sin((p - .38) / .62 * Math.PI) * -2;
                        rotate = Math.Sin((p - .38) / .62 * Math.PI * 2) * 1.5;
                    }
                    break;
                case PetAction.Shimmer:
                    shimmer = p;
                    break;
                case PetAction.Surprise:
                    row = JumpRow.Row; frame = p < .5 ? 1 : 0; dy = -Math.Sin(p * Math.PI) * 4;
                    scaleX = 1 + Math.Sin(p * Math.PI) * 0.03;
                    break;
                case PetAction.Stretch when !Reduced:
                    row = 0; frame = 0;
                    scaleY = 1 + Math.Sin(p * Math.PI) * 0.06; scaleX = 1 - Math.Sin(p * Math.PI) * 0.03;
                    break;
                case PetAction.HeadTilt when !Reduced:
                    row = p < .5 ? 9 : 10; frame = p < .5 ? 2 : 6;
                    rotate = Math.Sin(p * Math.PI) * 6;
                    break;
                case PetAction.Dance when !Reduced:
                    var pose = DancePoseAt(t - _actionStart);
                    dance = pose;
                    row = 0; frame = pose.Frame;
                    dx = pose.X; dy = 0; rotate = pose.Angle; scaleX = scaleY = 1;
                    break;
            }
        }

        // Energy mood: droop and dim (expression changes are the Sad/Exhausted states above).
        if (Walking == 0 && dance == null)
        {
            var droop = 1 - energy;
            scaleY *= 1 - droop * 0.035;
            dy += droop * 2.5;
        }
        var glow = (0.05 + 0.13 * energy) * (Reduced ? 1 : 0.85 + Math.Sin(t / 1800) * 0.15);
        if (_action == PetAction.Celebrate && !Reduced)
        {
            var p = Math.Clamp((t - _actionStart) / _actionDuration, 0, 1);
            glow += Math.Pow(Math.Sin(p * Math.PI), 2) * 0.12;
        }
        var tears = Energy < 44 && !Reduced && Walking == 0 && dance == null && EffectiveState is PetState.Sad or PetState.Exhausted;
        return new PetPose(row, frame, dx, dy, rotate, scaleX, scaleY, opacity, glow, dance, tears, shimmer);
    }

    /// <summary>Activity outranks mood; mood outranks idle. Dragging is handled by Walking.</summary>
    public PetState EffectiveState
    {
        get
        {
            if (State is not PetState.Idle and not PetState.Sleep) return State;
            if (Energy < 18) return PetState.Exhausted;
            if (Energy < 60 || Draining && Energy < 85) return PetState.Sad;
            return State;
        }
    }

    private static (int Row, int Frame) Loop((int Row, int Frames, int Ms) spec, double t) =>
        (spec.Row, (int)(t / spec.Ms) % spec.Frames);

    // ---- crystal-dance.js port: "pop-performance choreography: planted contacts, moonwalk and sharp holds" ----
    private static readonly double[][] Keys =
    {
        new[] {0d,0,0,0,0}, new[] {.8,0,0,0,0}, new[] {1.1,0,-8,15,-25}, new[] {1.75,0,-8,15,-25},
        new[] {2.1,0,5,-8,-30}, new[] {2.75,0,5,-8,-30}, new[] {3.2,0,-6,12,-12}, new[] {4d,0,-6,12,-12},
        new[] {12d,-64,-6,12,-12}, new[] {13d,-57,9,-18,24}, new[] {14d,-44,-9,25,-12},
        new[] {15d,-28,9,-14,25}, new[] {16d,-14,-9,25,-14}, new[] {17d,0,4,-8,12}, new[] {18d,0,0,0,0},
        new[] {19d,0,-28,13,-22}, new[] {20.5,0,-28,13,-22}, new[] {22d,0,0,0,0},
        new[] {22.4,7,13,-22,28}, new[] {23d,7,13,-22,28}, new[] {23.4,-7,-13,28,-22}, new[] {24d,-7,-13,28,-22},
        new[] {24.4,5,10,-14,22}, new[] {25d,5,10,-14,22}, new[] {26d,0,0,0,0},
        new[] {26.35,0,-11,30,36}, new[] {29d,0,-11,30,36}, new[] {30d,0,-5,12,-18}, new[] {32d,0,0,0,0},
    };

    private static double Clamp01(double v) => Math.Max(0, Math.Min(1, v));
    private static double Smooth(double v) { v = Clamp01(v); return v * v * (3 - 2 * v); }
    private static double Mix(double a, double b, double t) => a + (b - a) * t;

    public static DancePose DancePoseAt(double ms)
    {
        var beat = Clamp01(ms / DanceDuration) * 32;
        var i = 1;
        while (i < Keys.Length - 1 && Keys[i][0] < beat) i++;
        var a = Keys[i - 1];
        var b = Keys[i];
        var raw = Clamp01((beat - a[0]) / (b[0] - a[0]));
        var t = beat >= 4 && beat <= 12 ? raw : Smooth(raw);
        double x = Mix(a[1], b[1], t), angle = Mix(a[2], b[2], t), left = Mix(a[3], b[3], t), right = Mix(a[4], b[4], t);
        double footLeft = 0, footRight = 0, toeLeft = 0, toeRight = 0;
        var phase = beat < 4 ? "Strike · hold · hit" : beat < 12 ? "Moonwalk" : beat < 18 ? "Heel-toe shuffle"
            : beat < 22 ? "The lean" : beat < 26 ? "Toe pivots" : beat < 30 ? "Signature freeze" : "Curtain call";
        if (beat >= 4 && beat < 12)
        {
            var u = (beat - 4) % 2 / 2;
            var e = Smooth((beat - 4) / .35) * (1 - Smooth((beat - 11.65) / .35));
            footLeft = Math.Sin(u * Math.PI * 2) * 7 * e;
            footRight = -footLeft;
            toeLeft = Math.Max(0, Math.Sin(u * Math.PI * 2)) * 12 * e;
            toeRight = Math.Max(0, -Math.Sin(u * Math.PI * 2)) * 12 * e;
            left += Math.Sin(u * Math.PI * 2) * 6 * e;
            right -= Math.Sin(u * Math.PI * 2) * 6 * e;
        }
        else if (beat >= 12 && beat < 18)
        {
            var e = Math.Sin((beat - 12) / 6 * Math.PI);
            footLeft = Math.Sin(beat * Math.PI) * 5 * e;
            footRight = -footLeft;
            toeLeft = Math.Max(0, Math.Sin(beat * Math.PI)) * 10 * e;
            toeRight = Math.Max(0, -Math.Sin(beat * Math.PI)) * 10 * e;
        }
        else if (beat >= 22 && beat < 26)
        {
            var e = Math.Sin((beat - 22) / 4 * Math.PI);
            toeLeft = Math.Max(0, angle) * e;
            toeRight = Math.Max(0, -angle) * e;
        }
        var blink = beat > 29.2 && beat < 29.7 ? (beat - 29.2) / .5 : -1;
        var frame = blink < 0 ? 0 : Math.Min(5, (int)(blink * 6));
        return new DancePose(beat, x, angle, left, right, footLeft, footRight, toeLeft, toeRight, frame, phase);
    }
}
