---
inclusion: always
---
# Luma technical rules

- Stack: .NET 8, WPF + WinForms interop, Windows 10 1809+ x64, per-monitor DPI v2.
  Same stack as keyboard.wtf. Do not migrate UI to another framework.
- Copied keyboard.wtf engine code lives in `src/Luma/Engine` and keeps its `KeyboardWtf.*`
  namespaces for traceability. Adaptations are marked with `// Luma:` comments.
- New Luma code lives in `Luma.*` namespaces. UI never starts processes, timers or
  sockets directly; it raises intents on `LumaRuntime`, which owns lifecycles.
- Separate lifecycles: pet animation, voice session, Ask request, focus monitor, Kiro jobs.
  Ending voice or closing a surface must never cancel a Kiro job.
- Secrets: DPAPI (CurrentUser) via `KeyVault`. Never in settings JSON, logs, URLs,
  renderer state, the website or the repo. Gemini keys go in the `x-goog-api-key` header.
- Luma-owned identity only: `%LOCALAPPDATA%\Luma`, mutex `Local\Luma.Desktop.Instance`,
  pipe `luma.browser.v1`, native host `dev.luma.browser`, Run value `Luma`.
- Model output is untrusted content: render Markdown to WPF inlines, never HTML.
- Child processes get a scrubbed environment, explicit argument lists (no shell
  concatenation) and are cancelled by killing only their own process tree.
- Tests: xUnit in `tests/Luma.Tests` for timing, matching, clipboard freshness, retries,
  ACP lifecycle and persistence. Run `dotnet test` before committing.
