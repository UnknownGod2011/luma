# Luma requirements (EARS)

## R1 Living pet
1. WHEN Luma starts THE app SHALL show the original animated crystal pet in a small,
   transparent, topmost, non-activating window inside a monitor work area.
2. WHILE idle THE pet SHALL breathe/hover, blink, follow the cursor with the 16 gaze poses
   and occasionally wander, wave, jump, dance or sleep, at the configured frequency.
3. WHEN the user presses, drags, hovers the controls, or invokes Talk/Ask THE pet SHALL stop
   wandering immediately and attend to the user; idle behavior SHALL resume afterwards.
4. Transparent pixels and decorative ghosts SHALL pass clicks through; the pet, controls,
   bubbles and panels SHALL stay interactive. Animation SHALL never take keyboard focus.
5. Hovering Luma SHALL reveal a glass row: microphone, Ask/cursor, speaker mute, settings,
   with tooltips, pressed/hover states, and keyboard equivalents.
6. Position SHALL persist and be re-clamped on monitor/DPI/taskbar changes.

## R2 Shortcuts
1. Exactly two configurable global shortcuts: Talk (default Ctrl+Alt+Q) and Ask
   (default Ctrl+Alt+L), with conflict detection and visible active/failed state.
2. Microphone button and Talk shortcut share one handler; cursor button, Ask shortcut and
   the browser "Ask Luma" menu share one selection pipeline.

## R3 Talk
1. Talk SHALL reuse the keyboard.wtf Gemini Live engine, tools, confirmations and
   cancellation; show listening, transcript, tool progress and a streamed answer bubble.
2. Typed input SHALL work without a microphone; OpenAI/Claude use text + tools and an
   explicit STT/TTS path. Stop SHALL release microphone/audio and cancel the turn only.

## R4 Ask
1. Ask SHALL capture the external selection (UIA, browser helper, then guarded Ctrl+C with
   clipboard freshness and conditional restore) before showing any activating surface.
2. WHEN no selection exists THE app SHALL open a cancellable snip overlay; a cancelled snip
   SHALL do nothing and SHALL NOT touch the clipboard.
3. Smart mode SHALL infer one action and stream the answer; Guided mode SHALL offer chips
   plus Custom over the same preserved content. Results offer explicit Copy/Insert only.

## R5 Providers
1. Gemini, OpenAI and Anthropic adapters with labelled multi-key pools, DPAPI storage,
   test/enable/remove, Retry-After cooldowns, invalid-key disabling, no rotation abuse,
   live-session key affinity and separate capability flags.

## R6 Kiro
1. Detect kiro-cli path, version, ACP support, login and workspace root; show states.
2. Delegated jobs SHALL run under a supervisor independent of voice/bubbles/Home, with a
   durable record, unique workspace, ACP permissions, real streamed activity, and cancel
   that stops only the owned process tree. Interrupted jobs are reconciled, never replayed.

## R7 Focus
1. One persisted energy E in [0,100]; r = 100 / fullDrainSeconds. Distraction open → E -= r·dt;
   none + Study → E += r·dt; none + no Study → hold. Drain wins; no multiplication.
2. Distractions = configured apps (any window, minimized included) and domains in any tab of
   a connected browser. Unknown browser state freezes accounting unless a known item drains.
3. Sleep/lock pause accounting; restarts never fabricate elapsed time.
4. Visuals (desaturation, glow, expression, ghosts, threads) derive from the same E.

## R8 Home, onboarding, website, installer — see design.md §8–§10.
