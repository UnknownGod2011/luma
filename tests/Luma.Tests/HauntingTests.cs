using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Luma.Effects;
using Luma.Focus;
using Luma.Pet;

namespace Luma.Tests;

public class HauntingTests
{
    [Theory]
    [InlineData(0, 100, true, false)]
    [InlineData(6, 75, true, false)]
    [InlineData(12, 50, true, false)]
    [InlineData(18, 25, true, false)]
    [InlineData(25, 0, false, false)]
    [InlineData(38, 50, false, true)]
    public void Demo_projects_only_display_fields(double seconds, double percent, bool draining, bool restoring)
    {
        var actual = new FocusSnapshot(63, 63, EnergyTrend.Holding, false, false, Array.Empty<DetectedItem>(),
            true, 142, 1500, "Paused", false, "", false, false, true, true);
        var display = FocusEngine.PreviewAt(actual, seconds);
        Assert.Equal(actual with { DisplayEnergy = percent, DisplayDraining = draining,
            DisplayRestoring = restoring, Preview = true }, display);
    }

    [Fact]
    public void Zero_energy_rests_and_recovery_keeps_a_weary_expression()
    {
        var pet = new LumaMotion { Energy = 0, Studying = true };
        var still = pet.Pose();
        pet.Play(PetAction.Wave);
        for (int i = 0; i < 90; i++) pet.Advance(50);
        Assert.Equal(still, pet.Pose());
        Assert.False(still.Tears);
        pet.Energy = 12;
        Assert.Equal(PetState.Exhausted, pet.EffectiveState);
        pet.Energy = 45;
        Assert.Equal(PetState.Sad, pet.EffectiveState);
        pet.State = PetState.Listening;
        Assert.Equal(PetState.Listening, pet.EffectiveState);
    }

    [Fact]
    public void Reduced_motion_holds_the_figures_until_they_dissolve()
    {
        var sim = new HauntSim { Home = true, Draining = true, Reduced = true,
            Anchor = new Rect(200, 160, 200, 210), Bounds = new Size(600, 500) };
        for (int i = 0; i < 100; i++) sim.Advance(30);
        var held = sim.Place(1);
        sim.Advance(30);
        Assert.Equal(held, sim.Place(1));
        sim.Reduced = false;
        sim.Advance(30);
        Assert.NotEqual(held, sim.Place(1));
        sim.Draining = false;
        sim.Advance(30);
        Assert.InRange(sim.Presence[1], .01, .99);
        for (int i = 0; i < 100; i++) sim.Advance(30);
        Assert.False(sim.Active);
    }

    [Fact]
    public void Fill_uses_each_visible_frame_height_preserves_alpha_and_samples_coloured_facets()
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Initialize WPF's application pack URI resolver in the headless test host.
                Application.GetResourceStream(new Uri("/Luma;component/Assets/luma.ico", UriKind.Relative))?.Stream.Dispose();
                var atlas = LumaAtlas.Instance;
                var fill = new CrystalFill();
                foreach (var (row, frame) in new[] { (0, 0), (4, 2), (5, 3), (9, 4) })
                {
                    var original = Pixels(atlas.Frame(row, frame, false));
                    var grey = Pixels(atlas.Frame(row, frame, true));
                    var solid = Enumerable.Range(0, original.Length / 4).Where(i => original[i * 4 + 3] >= 32).ToArray();
                    int top = solid.First() / LumaAtlas.CellW, bottom = solid.Last() / LumaAtlas.CellW + 1;
                    foreach (double level in new[] { 1d, .75, .5, .25, .01, 0, .25, .5, 1 })
                    {
                        var actual = Pixels(fill.Frame(atlas, row, frame, level));
                        double boundary = bottom - (bottom - top) * level;
                        for (int i = 0; i < original.Length; i += 4)
                        {
                            Assert.Equal(original[i + 3], actual[i + 3]);
                            var y = i / (4 * LumaAtlas.CellW) + .5;
                            var expected = level == 0 || y < boundary - 2 ? grey : original;
                            if (level is 0 or 1) expected = level == 0 ? grey : original;
                            else if (Math.Abs(y - boundary) <= 2) continue;
                            if (!actual.AsSpan(i, 4).SequenceEqual(expected.AsSpan(i, 4)))
                                Assert.Fail($"Frame {row}/{frame}, fill {level}, pixel {i / 4}, boundary {boundary}, y {y}");
                        }
                        if (level > 0)
                        {
                            var point = fill.SourcePoint(-1);
                            Assert.True(original[((int)point.Y * LumaAtlas.CellW + (int)point.X) * 4 + 3] >= 32, $"Missing source at {point} on {row}/{frame}, fill {level}");
                        }
                    }
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var bytes = new byte[LumaAtlas.CellW * LumaAtlas.CellH * 4];
        bitmap.CopyPixels(bytes, LumaAtlas.CellW * 4, 0);
        return bytes;
    }
}
