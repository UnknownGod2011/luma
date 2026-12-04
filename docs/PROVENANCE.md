# Provenance

Luma was built for Kiroween 2026 on top of earlier work by the same author, Tanush Shah.

| Source | What Luma uses | Where it lives |
|---|---|---|
| Luma crystal pet (September 2026) | The original 1536×2288 atlas, unchanged (lossless PNG copy, pixels verified) and the web renderer | `src/Luma/Assets/luma-atlas.png`, `assets/luma-pet/`, `website/luma/` |
| keyboard.wtf Desktop v1.3 (commit 877cf74) | The Jarvis assistant engine: Gemini Live, tools, automation, browser helper | `src/Luma/Engine` (namespaces kept as `KeyboardWtf.*`, changes marked `// Luma:`) |
| keyboard.wtf upgrade worktree | `ClipboardHelper.cs`; pet, Go/Ask and Kiro detection code as read-only references | `src/Luma/Engine/Helpers`; historical design references retained locally |
| Cursivis | Ideas for selection capture and content classification (no code copied) | `src/Luma/Ask` |

The historical import manifest in `docs/provenance/imported-files.json` records the original
source paths and checksums. Some entries describe development references that are outside
the public build. Engine adaptations include separate Luma identities, typed Live sessions,
output selection, model routing and the optional browser helper.
