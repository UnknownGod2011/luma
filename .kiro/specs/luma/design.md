# Luma design

## 1. Process and windows
One single-instance process (`Local\Luma.Desktop.Instance`). `LumaRuntime` is the composition
root and the only owner of lifecycles. Windows:

| Window | Activation | Hit testing | Purpose |
| --- | --- | --- | --- |
| PetWindow | never (WS_EX_NOACTIVATE) | per-pixel alpha | sprite, tears, hover control row |
| EffectsWindow (owner of PetWindow) | never | fully click-through (WS_EX_TRANSPARENT) | ghosts, threads, particles |
| BubbleWindow | never | per-pixel | compact streamed speech bubble |
| ResultPanelWindow | on demand | normal | long answers, follow-ups, Copy/Insert |
| TaskPanelWindow | never unless clicked into | normal | Kiro jobs, top-right |
| SnipOverlayWindow | yes (modal capture) | normal | deliberate region selection |
| GuidedChipsWindow | never | per-pixel | Guided action chips |
| HomeWindow | normal | normal | Home, settings pages, onboarding |

## 2. State and events
`LumaRuntime` exposes `PetIntent` (attend, celebrate, think, listen, speak, sad) and state
streams: `VoiceState`, `AskState`, `FocusSnapshot`, `JobsChanged`. Pet behavior priority:
drag/capture > voice/ask/task feedback > energy mood > idle wandering.

## 3. Engine reuse
`src/Luma/Engine` = keyboard.wtf v1.3 Jarvis engine (Gemini Live, JarvisAutomationService
tools, BrowserAutomationV2, timers, memory, app/file resolvers). Adapters:
- `EngineSettings` (copied SettingsService trimmed) persists inside Luma settings.
- Live key/model come from `ProviderHub` (session lease → affinity) and use the
  `x-goog-api-key` header. Model choice: gemini-3.8-live (proven default),
  gemini-4-live (newest, offered after a key/model probe), gemini-3.1-flash-live-preview.
- Engine UI phases (`KeyboardWtfState.SetUi`) are forwarded to `VoiceState` events.

## 4. Ask pipeline
Capture order: browser helper selection → UIA TextPattern → guarded Ctrl+C (sentinel,
sequence-number freshness, ≤3 bounded re-sends, restore only if the clipboard is still ours).
No selection → snip overlay (Luma surfaces hidden/excluded). Smart: local hints
(Cursivis-style classifier) + one streaming call whose first line declares the action.
Guided: chips from GoGuided action set + Custom; same captured content reused.

## 5. Providers
`KeyVault` (DPAPI blob per key), `KeyPool` per provider (preferred → healthy → cooldown;
401/403 disable, 429 honours Retry-After, 5xx bounded retry before any tool side effect).
Adapters: Gemini (generateContent SSE, Live), OpenAI (Chat Completions stream + tools,
transcription, speech), Anthropic (Messages stream + tools). Capabilities tracked per model.

## 6. Kiro
`KiroDetector` (path, `--version`, `whoami --format json`), `AcpClient` (JSON-RPC 2.0 NDJSON
over stdio, `kiro-cli acp --agent-engine=v3`), `KiroJobSupervisor` (durable job.json,
workspace `Documents\Luma\Workspaces\<id>`, permission requests surfaced from `options[]`,
`session/cancel` then owned-tree kill, turn settled by the `session/prompt` response).

## 7. Focus
`DistractionMonitor` (EnumWindows + WinEvent hook triggers, process image path / package
family; extension tab hostnames). `EnergyModel` is a pure function used by `FocusEngine`
on a 1 s timer that pauses on lock/suspend. Persist every 15 s and on transitions.

## 8. Home and onboarding
Sidebar: Home, Appearance, Voice & Shortcuts, Ask Luma, Focus & Distractions, Models & Keys,
Kiro, Privacy & Advanced. Onboarding drives the real PetWindow (enlarged, anchored to Home).

## 9. Browser helper
MV3 extension (from keyboard.wtf helper v2) with Luma identity, `contextMenus` "Ask Luma"
for selection/image, tab hostname reports for focus, and the existing automation protocol.

## 10. Packaging
Self-contained single-file publish → Inno Setup per-user installer (Luma AppId, Run value,
uninstall). GitHub Release asset + SHA-256; Vercel site `/download` redirects to it.
