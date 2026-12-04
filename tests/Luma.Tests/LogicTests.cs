using Luma.App;
using Luma.Ask;
using Luma.Core;
using Luma.Providers;
using Luma.UI;

namespace Luma.Tests;

public class StreamRevealTests
{
    [Fact]
    public void Reveals_progressively_and_catches_up_when_complete()
    {
        var r = new StreamReveal();
        r.Append("Hello there, this is Luma speaking.");
        Assert.True(r.Tick(50));
        Assert.InRange(r.Shown, 1, r.Length - 1);
        r.SourceComplete = true;
        for (var i = 0; i < 40 && !r.Caught; i++) r.Tick(33);
        Assert.True(r.Caught);
        Assert.Equal("Hello there, this is Luma speaking.", r.Visible);
    }

    [Fact]
    public void Never_splits_a_surrogate_pair()
    {
        var r = new StreamReveal();
        r.Append("ab😀cd");
        for (var i = 0; i < 200 && !r.Caught; i++)
        {
            r.Tick(5);
            if (r.Shown > 0 && r.Shown < r.Length) Assert.False(char.IsHighSurrogate(r.Visible[^1]));
        }
    }

    [Fact]
    public void Instant_mode_shows_everything_at_once()
    {
        var r = new StreamReveal { Instant = true };
        r.Append("Reduced motion");
        Assert.True(r.Caught);
    }
}

public class ActionLineParserTests
{
    [Fact]
    public void Strips_the_action_line_and_reports_the_label()
    {
        var p = new ActionLineParser(expectAction: true);
        Assert.Equal("", p.Feed("ACTION: Summ"));
        var rest = p.Feed("ary\nThe text says three things.");
        Assert.Equal("Summary", p.Label);
        Assert.Equal("The text says three things.", rest);
        Assert.Equal(" More.", p.Feed(" More."));
    }

    [Fact]
    public void Passes_text_through_when_there_is_no_action_line()
    {
        var p = new ActionLineParser(expectAction: true);
        var text = p.Feed("Here is the answer\nwith two lines");
        Assert.Equal("Here is the answer\nwith two lines", text);
        Assert.Null(p.Label);
    }
}

public class KeyPoolTests
{
    private static readonly List<ProviderKeyInfo> Keys = new()
    {
        new ProviderKeyInfo { Id = "a", Label = "Gemini key 1" },
        new ProviderKeyInfo { Id = "b", Label = "Gemini key 2" },
    };

    private static bool Exists(string _) => true;

    [Fact]
    public void A_rate_limit_pauses_the_whole_pool_when_keys_share_a_project()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var pool = new KeyPool(ProviderId.Gemini) { Clock = () => now };
        Assert.Equal("a", pool.Acquire(Keys, null, Exists).KeyId);
        pool.ReportRateLimited("a", TimeSpan.FromSeconds(40));
        var ex = Assert.Throws<ProviderException>(() => pool.Acquire(Keys, null, Exists));
        Assert.Equal(ProviderFailure.AllKeysUnavailable, ex.Failure);
        Assert.Contains("rate limited", ex.Message);
        now = now.AddSeconds(41);
        Assert.Equal("a", pool.Acquire(Keys, null, Exists).KeyId);
    }

    [Fact]
    public void Separate_projects_fail_over_to_another_healthy_key()
    {
        var pool = new KeyPool(ProviderId.Gemini) { KeysAreSeparateProjects = true };
        pool.ReportRateLimited("a", TimeSpan.FromMinutes(5));
        Assert.Equal("b", pool.Acquire(Keys, "a", Exists).KeyId);
    }

    [Fact]
    public void Rejected_keys_are_skipped_and_all_rejected_is_reported_clearly()
    {
        var pool = new KeyPool(ProviderId.Gemini);
        pool.ReportInvalid("a", "API key not valid");
        Assert.Equal("b", pool.Acquire(Keys, "a", Exists).KeyId);
        pool.ReportInvalid("b", "API key not valid");
        var ex = Assert.Throws<ProviderException>(() => pool.Acquire(Keys, null, Exists));
        Assert.Contains("rejected", ex.Message);
    }

    [Fact]
    public void Retry_after_is_capped_and_defaults_when_missing()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var pool = new KeyPool(ProviderId.Gemini) { Clock = () => now, KeysAreSeparateProjects = true };
        pool.ReportRateLimited("a", TimeSpan.FromHours(5));
        var status = pool.Status(Keys[0], preferred: false, exists: true);
        Assert.Equal(now.AddMinutes(30), status.Until);
        pool.ReportRateLimited("b", null);
        Assert.Equal(now.AddSeconds(30), pool.Status(Keys[1], false, true).Until);
    }

    [Fact]
    public void No_keys_means_a_clear_add_a_key_message()
    {
        var pool = new KeyPool(ProviderId.Gemini);
        var ex = Assert.Throws<ProviderException>(() => pool.Acquire(new List<ProviderKeyInfo>(), null, Exists));
        Assert.Equal(ProviderFailure.NoKey, ex.Failure);
    }
}

public class SettingsTests
{
    [Fact]
    public void New_installs_default_to_extra_small()
    {
        var s = new LumaSettings();
        s.Normalize();
        Assert.Equal(PetSize.ExtraSmall, s.Pet.Size);
        Assert.Equal(56.0, s.Pet.Width);
    }

    [Fact]
    public void An_explicit_size_choice_is_preserved()
    {
        var s = new LumaSettings();
        s.Pet.Size = PetSize.Large;
        s.Pet.SizeChosen = true;
        s.Normalize();
        Assert.Equal(PetSize.Large, s.Pet.Size);
        s.Pet.CustomWidth = 73;
        s.Normalize();
        Assert.Equal(73.0, s.Pet.Width);
        s.Pet.CustomWidth = 9999;
        s.Normalize();
        Assert.Equal(PetSettings.MaxWidth, s.Pet.Width);
    }

    [Fact]
    public void Jarvis_runs_routine_actions_by_default_and_an_explicit_choice_sticks()
    {
        var fresh = new LumaSettings();
        fresh.Normalize();
        Assert.Equal(KeyboardWtf.Services.JarvisPermissionMode.AutoExecute, fresh.Engine.JarvisPermissionMode);

        var upgraded = new LumaSettings { Version = 1 };
        upgraded.Engine.JarvisPermissionMode = KeyboardWtf.Services.JarvisPermissionMode.AlwaysAsk; // saved by an older build
        upgraded.Normalize();
        Assert.Equal(KeyboardWtf.Services.JarvisPermissionMode.AutoExecute, upgraded.Engine.JarvisPermissionMode);

        upgraded.Engine.JarvisPermissionMode = KeyboardWtf.Services.JarvisPermissionMode.AlwaysAsk; // chosen later on the Voice page
        upgraded.Normalize();
        Assert.Equal(KeyboardWtf.Services.JarvisPermissionMode.AlwaysAsk, upgraded.Engine.JarvisPermissionMode);
    }

    [Fact]
    public void The_removed_extra_large_size_becomes_large()
    {
        var s = new LumaSettings();
        s.Pet.Size = PetSize.ExtraLarge;
        s.Pet.SizeChosen = true;
        s.Normalize();
        Assert.Equal(PetSize.Large, s.Pet.Size);
        Assert.Equal(150.0, s.Pet.Width);
    }

    [Fact]
    public void A_previously_hidden_pet_comes_back_peeking_never_gone()
    {
        var s = new LumaSettings();
        s.Pet.Visible = false;
        s.Normalize();
        Assert.True(s.Pet.Visible);
        Assert.True(s.Pet.Peeking);
    }

    [Theory]
    [InlineData(50, PetSize.ExtraSmall)]
    [InlineData(90, PetSize.Small)]
    [InlineData(120, PetSize.Medium)]
    [InlineData(200, PetSize.Large)]
    public void Slider_widths_map_to_the_nearest_preset(double width, PetSize expected) => Assert.Equal(expected, LumaRuntime.NearestPreset(width));

    [Fact]
    public void Settings_round_trip_through_the_store()
    {
        var dir = Directory.CreateTempSubdirectory("luma-settings-").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            store.Load();
            store.Update("pet", x => { x.Pet.CustomWidth = 64; x.Pet.SizeChosen = true; x.Pet.WanderPaused = true; x.Pet.Peeking = true; x.Pet.PeekSide = PeekSide.Left; });
            store.SaveNow();
            var again = new SettingsStore(path);
            again.Load();
            Assert.Equal(64.0, again.Current.Pet.Width);
            Assert.True(again.Current.Pet.WanderPaused);
            Assert.True(again.Current.Pet.Peeking);
            Assert.Equal(PeekSide.Left, again.Current.Pet.PeekSide);
            Assert.DoesNotContain("AIza", File.ReadAllText(path)); // keys never live in settings
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class KeyEntryTests
{
    [Fact]
    public void Several_pasted_keys_become_separate_entries()
    {
        var keys = KeyEntryList.Split("key-one-1234567\r\nkey-two-1234567, 'key-three-12345'  key-four-1234567").ToList();
        Assert.Equal(new[] { "key-one-1234567", "key-two-1234567", "key-three-12345", "key-four-1234567" }, keys);
    }
}

public class AskHeuristicsTests
{
    [Theory]
    [InlineData("xterm-helper-textarea", "Terminal input", true)]
    [InlineData("TextBox", "Terminal 1, PowerShell", true)]
    [InlineData("Edit", "Text editor", false)]
    public void Terminal_inputs_are_recognized(string className, string name, bool expected) =>
        Assert.Equal(expected, SelectionCapture.IsTerminalElement(className, name));

    [Fact]
    public void Content_hints_spot_code_errors_and_foreign_text()
    {
        Assert.True(ContentHints.Classify("public class A {\n  return x;\n}\nconst y = 2;").HasFlag(ContentKind.Code));
        Assert.True(ContentHints.Classify("Traceback (most recent call last):\n  File \"a.py\", line 3").HasFlag(ContentKind.Error));
        Assert.True(ContentHints.Classify("これは日本語の文章です。今日はとても良い天気ですね。").HasFlag(ContentKind.Foreign));
        Assert.True(ContentHints.Classify("Could you send me the report by Friday?").HasFlag(ContentKind.Question));
    }
}
