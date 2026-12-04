# Inside Luma

Luma is a single-instance .NET 8 Windows application. The WPF interface and WinForms tray share one process. Win32 interop handles global shortcuts, overlay activation, per-monitor positioning and window inspection. `LumaRuntime` wires services to the UI and keeps a conversation, an Ask request, a Study session and a coding job independently cancellable. See the [application overview](../README.md#architecture) and [runtime](../src/Luma/App/LumaRuntime.cs).

## Talk

“Open Calculator” passes through a live conversation. Gemini can request a named tool, the tool executes locally under its action policy, and its result goes back to Gemini. Transcripts and audio arrive as separate streams, so Luma can show text beside the pet while it speaks.

```mermaid
sequenceDiagram
    actor User
    participant Voice as VoiceController
    participant Live as Gemini Live session
    participant Tools as Local tool router
    participant UI as Bubble and audio output
    User->>Voice: Start Talk by shortcut or microphone button
    Voice->>Live: Connect with a Gemini key and selected model
    User->>Live: Speak or send a typed turn via Luma
    opt The turn requests an action
        Live->>Tools: Named function and arguments
        Tools->>Tools: Route action and apply its permission policy
        Tools-->>Live: Tool result or approval status
    end
    Live-->>UI: Reply audio and transcript events
    User->>Voice: End conversation
```

The session can run in typing mode without opening the microphone. The router handles ordinary desktop actions, browser-specific operations and Luma-hosted tools such as Study and Kiro. The response bubble shows progress as the voice controller receives transcript and tool events. [Voice controller](../src/Luma/Talk/VoiceController.cs) · [Live session](../src/Luma/Engine/Services/GeminiLiveConversationService.cs) · [Tool router](../src/Luma/Engine/Services/JarvisToolRouter.cs)

## Ask

The cursor button keeps the source application in front. The capture code queries Windows UI Automation and uses a guarded clipboard copy when appropriate. It checks the clipboard sequence number before accepting a result. Terminal selections use UI Automation because sending <kbd>Ctrl</kbd> + <kbd>C</kbd> there can interrupt a running command.

```mermaid
flowchart TD
    key["Ask shortcut or pet cursor"] --> capture["Read current selection"]
    capture --> found{"Selection available?"}
    found -->|Yes| content["Selected text or image"]
    found -->|No, snipping enabled| snip["User selects a screen region"]
    snip --> content
    browser["Browser Helper context menu"] --> content
    content --> mode{"Ask mode"}
    mode -->|Smart| stream["Provider streams an answer"]
    mode -->|Guided| choice["User picks a chip or custom instruction"]
    choice --> stream
    stream --> bubble["Temporary bubble"]
    bubble --> panel["Expand for Markdown and follow-ups"]
```

Cancelling the snip ends the request before the capture or provider call. Smart mode sends content and local classification hints together. The first streamed line identifies the action, such as **Translation** or **Code help**. Guided mode reuses the captured selection for the user’s chosen instruction. **Insert** is available for successful text answers while the source window still exists. [Capture](../src/Luma/Ask/SelectionCapture.cs) · [Ask controller](../src/Luma/Ask/AskController.cs) · [Result presentation](../src/Luma/App/LumaRuntime.Surfaces.cs)

## Focus

The focus clock samples local window identities and optional Browser Helper hostnames once per second. `EnergyModel` advances one persisted energy value using observed elapsed time. Multiple distractions do not multiply the drain rate. A missing browser report freezes progress when the engine cannot establish whether a monitored site is open.

```mermaid
flowchart TD
    windows["Visible app windows and foreground identity"] --> monitor["DistractionMonitor"]
    helper["Optional tab-hostname reports"] --> monitor
    monitor --> engine["FocusEngine and EnergyModel"]
    study["Study state, lock and suspend events"] --> engine
    engine --> history["Local energy and Study history"]
    engine --> snapshot["FocusSnapshot"]
    preview["Labelled 50-second demo"] -. display fields only .-> snapshot
    snapshot --> home["Home stage, cloaked figures and soul ribbons"]
    snapshot --> desktop["Desktop pet and compact overlay"]
    snapshot --> fill["Per-frame visible bounds and colour boundary"]
    fill --> home
    fill --> desktop
```

At 25% energy, the lower quarter of the visible crystal retains its original colour. The renderer blends a narrow boundary into a luminance copy of the same frame while preserving its alpha channel. The ribbon samples an opaque facet in the remaining colour and follows a moving point at the hooded figure’s mouth. Study moves the same boundary back upward as energy returns. [Timing rules](../src/Luma/Focus/EnergyModel.cs) · [Focus engine](../src/Luma/Focus/FocusEngine.cs) · [Crystal fill](../src/Luma/Pet/CrystalFill.cs) · [Soul ribbon](../src/Luma/Effects/SoulRibbon.cs)

## Kiro delegation

The connection check creates an ACP session without submitting a task. A real delegation starts a `kiro-cli acp --agent-engine=v3` process in its own workspace and exchanges newline-delimited JSON-RPC messages over standard input and output. Luma displays tool updates, permission choices and the final files in the task panel.

```mermaid
sequenceDiagram
    actor User
    participant Luma as KiroSupervisor
    participant CLI as Kiro CLI
    participant Panel as Task panel
    participant Disk as Job workspace
    User->>Luma: Delegate a coding brief
    Luma->>Disk: Create workspace
    Luma->>CLI: Initialize, create session and send prompt
    CLI-->>Luma: Session updates and tool activity
    Luma-->>Panel: Show progress
    opt Kiro requests permission
        CLI-->>Panel: Options relayed by supervisor
        User->>Panel: Choose an option
        Panel-->>CLI: Supervisor returns choice
    end
    alt User cancels
        User->>Luma: Cancel job
        Luma->>CLI: Request cancellation and close the owned process
    else Kiro finishes
        CLI-->>Luma: Prompt response and stop reason
        Luma->>Disk: Inspect output files and expected content
        Luma-->>Panel: Report outcome and artifacts
    end
```

For an ordinary completed job, Luma can confirm that the workspace contains output. A job with a declared expected file and text receives a stronger check. The tiny test, for example, inspects the visible text of `index.html`. Those checks establish what is on disk. Evaluating a larger program’s correctness still requires running it. [CLI detection](../src/Luma/Kiro/KiroDetector.cs) · [ACP transport](../src/Luma/Kiro/AcpClient.cs) · [Supervisor and verification](../src/Luma/Kiro/KiroSupervisor.cs)
