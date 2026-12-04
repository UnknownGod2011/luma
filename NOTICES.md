# Notices

## Pre-existing work incorporated in Luma

Luma reuses earlier work by the same author (Tanush Shah). It was not created during
Kiroween; see `docs/PROVENANCE.md` for the file-by-file map.

- **Luma crystal pet artwork** (`assets/luma-pet/spritesheet.webp`, created 24 September
  2026) and its lossless PNG copy `src/Luma/Assets/luma-atlas.png`. The app icon is a
  scaled crop of idle frame 0. The greyscale "haunted" look is computed at runtime.
- **keyboard.wtf** (MIT, Copyright (c) 2026 Tanush Shah), commit
  `877cf745446668f8b3d7d81c77b596a881550aa1`: Jarvis engine (Gemini Live conversation,
  desktop/browser/file tools, permission policy, timers, memory, browser automation and
  Chrome helper). Kept in `src/Luma/Engine` with `KeyboardWtf.*` namespaces.
- **keyboard.wtf upgrade worktree** (same author): clipboard sequence helpers, the web
  pet renderer (`luma.js`, `crystal-dance.js`, `crystal-growth.js`) used by the website,
  and reference designs for selection capture, snip overlay and Kiro detection.
- **Cursivis** (`github.com/UnknownGod2011/MX--Cursivis`, commit `c5bdca0`, same author):
  selection sentinel/retry approach and Smart/Guided routing ideas.

## Haunting artwork

The two spectral figures and forest clearing in `src/Luma/Assets/Haunt` were generated for Luma. The crystal uses the original atlas credited above.

## Third-party components

| Component | License | Use |
| --- | --- | --- |
| .NET 8 runtime (Microsoft) | MIT | self-contained runtime |
| NAudio 2.2.1 (Mark Heath) | MIT | microphone capture and Live audio playback |
| System.Security.Cryptography.ProtectedData 8.0.0 (Microsoft) | MIT | DPAPI key storage |
| Markdig 0.38.0 (Alexandre Mutel) | BSD-2-Clause | Markdown parsing for safe native rendering |

Complete upstream licenses and runtime third-party notices accompany the installer in
`licenses/` and the source in `docs/licenses/`.

Gemini, OpenAI, Anthropic/Claude, Kiro, Chrome and Edge are trademarks of their owners.
Luma has no affiliation with them; it calls their public APIs with keys you provide.
