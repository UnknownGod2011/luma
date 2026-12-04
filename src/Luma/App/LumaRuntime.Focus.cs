using System.Text.Json;
using KeyboardWtf.Services;
using Luma.Core;
using Luma.Focus;
using Luma.Pet;

namespace Luma.App;

/// <summary>Focus wiring: one energy value drives the pet, the desktop haunting, Home and nudges.</summary>
public sealed partial class LumaRuntime
{
    private DateTime _lastNudgeUtc = DateTime.MinValue;
    private int _nudgeIndex;

    private static readonly string[] Nudges =
    {
        "Let's close {0} and get your glow back.",
        "I feel a little faint… maybe close {0}?",
        "The ghosts found {0}. Want to send them away?",
        "Whenever you're ready, close {0} and we'll focus together.",
    };

    private void OnFocusChanged(FocusSnapshot snap)
    {
        if (snap == null) return;
        var pet = Store.Current.Pet;
        Pet?.SetEnergy(snap.DisplayEnergy, snap.DisplayDraining, snap.StudyActive, pet.Effects);
        _effects?.SetState(snap.DisplayEnergy, snap.DisplayDraining, snap.DisplayRestoring, Math.Max(1, snap.Causes.Count), pet.ReducedMotion, snap.StudyActive && !snap.Preview);
        MaybeNudge(snap);
        FocusChanged?.Invoke(snap);
        if (_studyItem != null)
        {
            _studyItem.Text = !snap.Studying ? "Start Study" : snap.StudyPaused ? "Resume Study" : "Pause Study";
            _studyEndItem.Visible = snap.Studying;
        }
        if (_tray != null)
        {
            var text = $"Luma · glow {Math.Round(snap.Energy)}%" + (snap.Studying ? " · studying" : snap.Trend == EnergyTrend.Draining ? " · draining" : "");
            if (_tray.Text != text) _tray.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    private void OnDrainStarted(FocusSnapshot _) => _lastNudgeUtc = DateTime.UtcNow - NudgeInterval() + TimeSpan.FromSeconds(20);

    private TimeSpan NudgeInterval() => Store.Current.Focus.Nudges switch
    {
        NudgeFrequency.Normal => TimeSpan.FromMinutes(8),
        NudgeFrequency.Rare => TimeSpan.FromMinutes(20),
        _ => TimeSpan.MaxValue,
    };

    private void MaybeNudge(FocusSnapshot snap)
    {
        if (snap.Preview || snap.Trend != EnergyTrend.Draining || snap.Causes.Count == 0) return;
        var interval = NudgeInterval();
        if (interval == TimeSpan.MaxValue || DateTime.UtcNow - _lastNudgeUtc < interval) return;
        // Never interrupt speech, an answer, or anything the user is doing with Luma.
        if (Voice.Active || Ask.Busy || _bubble?.IsOpen == true || !(Pet?.IsShownOnDesktop ?? false) || Store.Current.Pet.Peeking) return;
        _lastNudgeUtc = DateTime.UtcNow;
        var cause = snap.Causes[0].Display;
        Notice("Luma", string.Format(Nudges[_nudgeIndex++ % Nudges.Length], cause), "info", 7000);
    }

    private void OnStudyCompleted()
    {
        Dispatch(() =>
        {
            Pet?.Play(PetAction.Celebrate);
            Notice("Study complete", $"{Store.Current.Focus.StudyMinutes} focused minutes. Thank you for my glow!", "done", 4500);
            RaiseStatus();
        });
    }

    private async Task<Dictionary<string, object>> HostToolAsync(string name, JsonElement args, CancellationToken token)
    {
        if (name == "luma_focus") return await _ui.InvokeAsync(() => FocusTool(args));
        return await KiroToolAsync(name, args, token);
    }

    private Dictionary<string, object> FocusTool(JsonElement args)
    {
        var action = (JarvisToolRouter.GetString(args, "action") ?? "status").ToLowerInvariant();
        switch (action)
        {
            case "start_study":
                if (Focus.Snapshot?.Studying != true)
                {
                    var minutes = int.TryParse(JarvisToolRouter.GetString(args, "minutes"), out var m) ? m : (int?)null;
                    Focus.StartStudy(minutes is > 0 and <= 240 ? minutes : null);
                    Pet?.Play(PetAction.Wave);
                }
                break;
            case "end_study":
                Focus.EndStudy();
                break;
            case "pause_study":
                Focus.PauseStudy();
                break;
            case "resume_study":
                Focus.ResumeStudy();
                break;
        }
        var s = Focus.Snapshot;
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["energy_percent"] = Math.Round(s?.Energy ?? 100),
            ["trend"] = s?.Trend.ToString().ToLowerInvariant() ?? "holding",
            ["studying"] = s?.Studying ?? false,
            ["study_focused_minutes"] = Math.Floor((s?.StudyQualifiedSeconds ?? 0) / 60),
            ["study_target_minutes"] = Math.Round((s?.StudyTargetSeconds ?? 0) / 60),
            ["draining_because"] = s?.Causes.Select(c => c.Display).ToArray() ?? Array.Empty<string>(),
            ["note"] = s?.StudyNote ?? "",
            ["message"] = action switch
            {
                "start_study" => "Study mode started. Only distraction-free time restores Luma's glow.",
                "end_study" => "Study mode ended.",
                _ => "Focus status read.",
            },
        };
    }
}
