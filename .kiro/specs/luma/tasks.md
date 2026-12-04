# Luma implementation tasks

- [ ] 1. Isolated project with original pet and engine
  - [ ] 1.1 Import allowlist + provenance hashes (scripts/import-sources.ps1)
  - [ ] 1.2 Lossless atlas PNG (scripts/convert-atlas.py) and greyscale derivation at runtime
  - [ ] 1.3 Luma identity: app data, mutex, pipe, native host, Run value, AppId
  - [ ] 1.4 PetWindow + LumaAnimator (port of luma.js rows/timings/dance) + drag + hover row
- [ ] 2. Shortcuts, Talk, Ask, providers
  - [ ] 2.1 Two global shortcuts with conflict detection
  - [ ] 2.2 Engine adapter: Live session lifecycle → VoiceState → bubble
  - [ ] 2.3 KeyVault/KeyPool + Gemini/OpenAI/Anthropic text adapters with streaming
  - [ ] 2.4 Selection capture, snip overlay, Smart routing, result panel, Guided chips
- [ ] 3. Kiro supervisor (ACP) and top-right task panel
- [ ] 4. Focus: monitor, EnergyModel tests, effects (desaturation, ghosts, threads)
- [ ] 5. Home, settings pages, Luma-led onboarding
- [ ] 6. Installer, website, GitHub release, Vercel, verification report
