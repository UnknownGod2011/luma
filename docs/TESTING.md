# Testing

Run the automated suite before committing:

```powershell
dotnet test tests\Luma.Tests\Luma.Tests.csproj
```

75 tests, all passing on 4 Dec 2026. Two of them call Google's real API with a deliberately
fake key (`[Trait("Category","Live")]`); everything else runs offline.

## What is real and what is mocked

### Real (run against live services or the real desktop on Windows 11, 150% scaling)

| Check | Result |
|---|---|
| Ask on selected text (Ctrl+Alt+L) | Gemini `gemini-3.6-flash` answered in the bubble ("Explanation"); first token 1.6 s, total 2.1 s |
| Ask by clicking Luma's cursor icon | The other app stayed in the foreground and its selection was read (UI Automation) |
| Ask with nothing selected | Snip overlay opened; a dragged region got an "Image insight" answer from Gemini |
| Snip cancel | Esc closed the overlay and nothing was sent |
| Voice | Gemini Live connected on `gemini-3.8-live`; in the user's own voice test Jarvis ran `open_url` and `close_app` successfully |
| Invalid key | Google rejected a fake key (`API_KEY_INVALID`); Luma marked it "Rejected" |
| Key boxes | Pasting three keys into one box split them into three boxes; "Add another key" adds a box |
| Bottom and edges | Dragged to all four edges and corners: the visible crystal touched the work-area edge (bottom = taskbar top) every time |
| Icon row | Appears on hover, hides about 0.5 s after the pointer leaves, moves above Luma at the bottom edge and inward at side edges |
| Quick settings | Gear opens the popover beside Luma; XS/S/M/L presets and a 44–150 px slider resize Luma live |
| Hide / show | "Hide Luma" tucked Luma behind the right edge with 40 px showing; dragging it out restored it; "Show Luma" in Appearance returned it to its saved spot |
| Study vs bubble | With Study running, a bubble was shown and dismissed: Study kept running. A notice bubble faded on its own within 5 s |
| Defaults | Fresh settings: Extra Small, routine Jarvis actions run without asking |
| Installer | Silent per-user install to `%LOCALAPPDATA%\Programs\Luma`, Start menu shortcut, first launch opens onboarding |

### Mocked (unit tests and a fake `kiro-cli`)

`tests/FakeAcpAgent` stands in for `kiro-cli acp`. It proves Luma's protocol handling, not
Kiro's service.

- Kiro job completes only after Luma finds `index.html` showing "hi this is a test"
- "Done" without the file is reported as unverified
- Cancel stops that job; a permission request waits for the user's choice
- Lost connection → "Connection lost"; missing sign-in → clear message; signed-out CLI refused
- Connection test opens a session without sending a prompt and reads the account's models
- The chosen model is sent on `session/new`; the cheapest active model is picked (Haiku 5.5 at 0.06x)
- Key pool: shared-project cooldown, per-key failover, rejected keys, Retry-After cap, no-key message
- Energy: drain rate, drain beats study, same-rate restore, hold, lock/sleep pause, unknown-browser freeze
- Study history: sessions, day totals, restart recovery, streaks
- Error mapping: Gemini 400 `API_KEY_INVALID`, 429 with Retry-After, 5xx, unreachable network

## Not verified yet

- Live Kiro delegation: `kiro-cli` is installed (3.8.1) but signed out. Sign in from Luma → Kiro,
  press "Use the lowest-cost model", then "Run the tiny test".
- Kiro job surviving the end of a voice session: true by design (the supervisor is separate from
  the voice session) but not exercised live.
- Ask cancellation while an answer is streaming (Stop button) was not exercised live.
- Hardware microphone playback and clean-machine installation require separate verification.

## Release verification

The 1.0.0 Release suite passed all 75 tests. The final build answered a selected question and a separate screen snip through Gemini. The installer was installed over the existing per-user installation, and its executable matched the published application payload. Kiro CLI 3.8.1 was installed and signed out. The real Home recordings cover healthy, quarter-fill, lifeless and recovering states. Historical voice and desktop interaction checks are listed above.
