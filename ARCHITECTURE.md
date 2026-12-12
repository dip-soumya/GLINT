# GLINT Architecture

> Guided Layer for Intelligent Navigation & Tasks — *Your screen, understood.*

This document records **what** the architecture is and **why**. Update it whenever a decision changes.

## 1. Shape: a modular monolith

```
GLINT.App  ──►  GLINT.Presentation  ──►  GLINT.Core  ◄──  GLINT.Infrastructure
   │                                                         ▲
   └───────────────────── composition root (DI) ─────────────┘
GLINT.Tests ──► Core, Infrastructure, Presentation
```

| Project | Target | Responsibility | May depend on |
|---|---|---|---|
| `GLINT.Core` | `net10.0` | Domain models, contracts (`IChatModel`, `IConversationStore`, `ISettingsStore`, `ISecretStore`, `IAssistantActivity`), orchestration (`ConversationService`), persona. **No Windows, no Gemini, no SQLite.** | `Logging.Abstractions` only |
| `GLINT.Infrastructure` | `net10.0` | Implementations: Gemini REST adapter, SQLite store, JSON settings, DPAPI secret store, DI wiring (`AddGlint`). | Core |
| `GLINT.Infrastructure.Windows` | `net10.0-windows10.0.19041.0` | Windows-only adapters: NAudio microphone, local Whisper STT (Whisper.net, CPU), GLINT's voice (Kokoro-82M via sherpa-onnx 1.x on the CPU, Windows TTS as fallback), active-window capture (GDI + WinRT JPEG), `AddGlintWindows`. | Infrastructure |
| `GLINT.Presentation` | `net10.0` | MVVM ViewModels (CommunityToolkit.Mvvm). UI-framework-agnostic. | Core |
| `GLINT.App` | `net10.0-windows10.0.19041.0` | WinUI 3 shell: windows, views, orb, theme, Win32 interop (incl. push-to-talk hotkey), lifecycle. Thin. | Presentation, Infrastructure(.Windows) |
| `GLINT.Tests` | `net10.0` | xUnit v3 on Microsoft.Testing.Platform. Unit + SQLite integration + fake-HTTP tests. | all but App |

### Decisions that refine the original proposal
1. **Added `GLINT.Presentation`.** ViewModels in a plain `net10.0` library can be unit-tested on any OS and in CI without a Windows UI thread. The App keeps Views only. (Proposal had ViewModels inside App.)
2. **`GLINT.App/Shell/` instead of `Windows/`.** A `GLINT.App.Windows` namespace shadows the WinRT `Windows.*` namespaces inside the app and breaks compilation in subtle ways.
3. **Phase 2 adds `GLINT.Infrastructure.Windows`** (`net10.0-windows`) for Graphics Capture, UI Automation and `SendInput`. Keeping OS interop out of `GLINT.Infrastructure` lets the bulk of the code stay cross-platform-testable.
4. **No EF Core.** Microsoft.Data.Sqlite with hand-written SQL: fewer dependencies, predictable queries, trivial startup cost. Revisit only if the schema grows complex.
5. **No Gemini SDK.** The REST surface we need is small; owning it gives exact control of streaming, timeouts, retry rules and error mapping, and keeps the provider swappable.
6. **Unpackaged, self-contained Windows App SDK.** `dotnet run` works from VS Code with no MSIX install/deploy step. MSIX packaging can be added for distribution later.

## 2. Runtime flow (Phase 1)

```
User types ─► ChatViewModel.SendCommand ─► ConversationService.StreamReplyAsync
                                              1. validate input (non-empty, ≤ 32k chars)
                                              2. persist user turn (SQLite)
                                              3. load newest 40 turns, trim to 60k chars,   ◄ context
                                                 merge same-role runs, start on a user turn
                                              4. build system instruction (persona + time)
                                              5. IChatModel.StreamAsync  ──► Gemini SSE     ◄ reasoning
                                              6. yield deltas ─► UI (bubble grows live)
                                              7. persist reply (Complete | Interrupted)
                                              8. IAssistantActivity: Thinking→Responding→Completed/Error/Idle
                                                                         └─► orb animates
```

Voice (milestone A) reuses the same pipeline:

```
Talk key, default Ctrl+Alt+G (PushToTalk, RegisterHotKey + key-up polling; hold, or tap/tap)
Selected-text key, default Ctrl+Alt+X: same, plus SelectionGrabber (SendInput Ctrl+C, read + restore clipboard) feeding the selection in
  └─► VoiceAssistant.BeginListening: barge-in (cancel current turn; mid-task it only stops the task), screenshot of the
        monitor in use, mic on, orb → Listening (hops to cursor)
  └─► EndListeningAsync: mic off → Whisper (local; no words = "explain my screen") →
        ConversationService.StreamReplyAsync(ReplyOptions{Images, Spoken, CanAct})
        └─► SentenceChunker ─► channel ─► ITextToSpeech, one sentence at a time while the reply still streams
        └─► reply ends with [[do: task]] → ComputerAgent (below), progress and result spoken on the same channel
```

Acting on the PC (milestone D): the chat model decides *whether* to act and writes a self-contained task in a
`[[do:…]]` marker (`TaskMarker`); `ComputerAgent` decides *how*. Each step it captures the screen, lists open windows
(`IComputer.Windows`) and the front window's controls (`IComputer.ElementsAsync`: UI Automation via `UiTree`, one cached
`FindAll`, ~40–300 ms, capped at 150, numbered in the prompt), and asks the model (JSON mode, temperature 0.2) for up to 8
actions plus a status (continue/done/ask/failed), using `GlintSettings.ActionModel` when set; it executes them through
`IComputer` and feeds a bounded log back next step. "done"/"ask" in the same reply as actions don't end the task: the
model must confirm them on the next screenshot.
Actions: click / type-into / scroll a listed control by id (its middle; the model's "label" is checked against the name and
wins when they disagree, since small models misread ids), click / scroll / drag at `[y,x]` 0–1000 points for anything
unlisted (mapped by `ScreenShot.Map`), type, key, focus/close a window by title (blind
Alt+F4/Alt+Tab are refused), open (URL, path, known folder, or an app by name from the Start menu list), wait, read/write files (`.docx` via
`WordDocument`, no Office needed), download, run PowerShell. Commands, downloads and replacing a file go through
`IActionApproval` (a topmost Yes/No box, "No" default) while the loop waits, so the agent can't approve itself. Limits:
30 steps, 8 minutes; transient model errors retry the step. `WindowsComputer` implements `IComputer` with SendInput
(paced typing, a short pause after shortcuts), EnumWindows and the shell; the orb and pointers are excluded from capture.
File search also skips the agent: `[[find: words | kind]]` (`FileQuery`, words sanitised to letters/digits/.-_) →
`IComputer.FindFilesAsync` → `FileIndex` (Windows Search via OLE DB, all words then all-but-one; a name scan of the known
folders when the index is unavailable) → `Opener` opens the best match, says where it was, and saves the other matches as a
note so the next turn can `[[open:]]` one by path. Paths are never logged or spoken. An `[[open:]]` that fails (a
made-up path, "my resume") becomes a search via `FileQuery.FromTarget`; a file with the user's name and every word in its
name is preferred; when only file contents match and there are several, GLINT asks which one instead of opening.
`Opener` also gets the user's request: when it's "open/launch X" and the reply says it's opening but carries no marker
(the model sometimes forgets), X is opened from the user's own words. "last/latest/newest" (`FileQuery.Newest`) puts the
newest match first.
Plain opening skips the agent: the reply writes `[[open: Spotify]]` and `Opener` calls `IComputer.OpenAsync` right away
(voice and typed chat; a miss is said out loud). Spoken app names are matched to Start menu apps by `AppNames`
(exact, prefix, words, initials) and launched through `shell:AppsFolder`.

Memory (milestone B): after each completed reply `ConversationService` calls `IPersonalMemory.Learn(userText)`;
`MemoryService` asks the same model for JSON changes (`GenerationOptions.JsonOutput`) and applies them to `IMemoryStore`
(SQLite `memories`). `BuildContextAsync` puts people, near events and facts into every system instruction.
`ReminderService` (30 s loop) asks the pure `ReminderPlanner` what's due, records each key in `reminders_sent`, and
delivers through `IReminderDelivery` (the App: voice via `VoiceAssistant.TryAnnounceAsync` + tray balloon).
The same loop runs `DailyBriefings` (morning brief / nightly recap: facts gathered in code, worded by the model) and the
sleep nudge. Listener mode is a per-conversation `private` flag set by `ListenerMode` phrase detection; private turns use
`local:<LocalModel>` when configured. Memory text fields are sealed with DPAPI via `FieldCipher` (prefix `dpapi:`).

Point & guide (milestone C): `IScreenCapture` returns a `ScreenShot` (image + screen rect). With a screenshot attached the
persona lets the model write `[[point:Y,X:label]]` markers (0–1000); `VoiceAssistant` parses them as the reply streams
(`PointMarkers`), maps them to physical pixels and raises `PointRequested`; the App draws them with `PointerRenderer`
(System.Drawing) on `PointerOverlay`, a Win32 layered, click-through, `WDA_EXCLUDEFROMCAPTURE` window. Markers are stripped
from speech and from chat history display. `FocusService` (15 s loop) owns focus sessions and lock-in nudges, reading the
foreground window through `IForegroundWatcher`; the same watcher's fullscreen flag drives game mode.

`IChatModel` is a `ModelRouter`: Gemini (free tier) by default; `local:<name>` models go to Ollama; and when Gemini fails
*before any output* (no key, 429, offline, 5xx) the request is retried on `GlintSettings.LocalModel` if one is set.

Target pipeline from the product brief, and where each stage lands:

| Stage | Phase | Location |
|---|---|---|
| Context collection | 1 (history) → 2 (screen) → 4 (memory) | `Core/Context` providers feeding `ConversationService` |
| Permission validation | 3 | `Core/Permissions` broker, enforced inside tool execution |
| AI reasoning | 1 | `IChatModel` |
| Tool selection/execution | 3 | `Core/Tools` registry; model *requests*, GLINT validates + executes |
| Result processing / response | 1 | `ConversationService` |

**Invariant for Phase 3+:** the model never touches the machine. It may only emit structured tool-call requests; the executor validates the schema, asks the permission broker (which also enforces revocation and the emergency stop), applies timeouts/cancellation, and returns structured results.

## 3. AI provider abstraction

```csharp
public interface IChatModel {
    string ProviderName { get; }
    IAsyncEnumerable<ChatStreamChunk> StreamAsync(ChatRequest request, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);   // also validates the key
}
```
* Messages are lists of `ContentPart` (`TextPart`, `ImagePart`) — images already map to Gemini `inlineData`, ready for Phase 2 screenshots.
* All failures become `AiProviderException(Kind)` with a UI-safe `UserMessage`. Kinds: MissingApiKey, Authentication, RateLimited, InvalidRequest, ContentBlocked, Unavailable, Network, Timeout, Unknown.

### Gemini adapter (`Infrastructure/AI/Gemini`)
* `POST v1beta/models/{model}:streamGenerateContent?alt=sse`, key in the `x-goog-api-key` **header** (never in the URL, so it can't leak into logs).
* System.Text.Json **source-generated** DTOs (no reflection; fast; trimming-safe).
* **Timeouts:** one linked `CancellationTokenSource` acts as a 30 s header timeout, then as a 60 s per-chunk idle watchdog. User cancellation is distinguished from timeouts.
* **Retries:** 429/5xx retried up to 2× with backoff (honours `Retry-After` ≤ 10 s) — *only before streaming starts*, so retries can never duplicate text.
* Model names are validated against `[A-Za-z0-9._-]` because they are interpolated into the URL path.
* Thought parts (`thought: true`) are filtered out; safety finish reasons are surfaced.
* Default model: `gemini-flash-lite-latest` (Google's moving alias; fast enough for voice on the free tier — the full `gemini-flash-latest` took ~110 s to first token when measured), changeable in Settings, where *Test connection* lists the models available to the key.

## 4. Storage

All data is local-first under `%LOCALAPPDATA%\GLINT\`:

| File | Content | Protection |
|---|---|---|
| `settings.json` | Non-secret preferences | Atomic write (temp + rename); corrupt file → defaults + `.bad` copy |
| `secrets/*.secret` | API keys | **DPAPI (CurrentUser)** + app entropy. Off-Windows the store refuses to persist rather than writing plaintext; `GEMINI_API_KEY` env var works as a developer fallback |
| `glint.db` | Conversations | SQLite, WAL, foreign keys on |
| `logs/crash.log` | Unhandled UI exceptions | No secrets are ever placed in exception messages |

### SQLite schema (v1, migrations via `PRAGMA user_version`, append-only)
```sql
conversations(id TEXT PK, title TEXT, created_at INTEGER, updated_at INTEGER)   -- ix on updated_at DESC
messages(id INTEGER PK, conversation_id TEXT FK→conversations ON DELETE CASCADE,
         role INTEGER, content TEXT, status INTEGER, created_at INTEGER)       -- ix (conversation_id, id)
```
* Timestamps are Unix ms; ids are UUIDv7 (time-ordered → index-friendly).
* "Newest N messages" uses the composite index backwards: `O(log n + N)`.
* Append = one transaction doing `UPDATE conversations.updated_at` + `INSERT … RETURNING id`.
* Phase 4 adds `memories` (category, content, origin, consent, created/updated, retention) as migration v2.

## 5. UI architecture (WinUI 3)

* **MVVM:** Views bind with compiled `x:Bind` (type-checked, no reflection). Tiny pure helpers in `Ui.cs` replace converter classes.
* **Threading:** ViewModels are driven from the UI thread and deliberately resume on it; infrastructure uses `ConfigureAwait(false)`. Events that can arrive off-thread (`ISettingsStore.Changed`, `IAssistantActivity.StateChanged`) are marshalled via `DispatcherQueue`.
* **Main window:** Mica backdrop, custom title bar, sidebar (new chat · history · settings), chat and settings views. Closing it hides GLINT into the orb; it quits only when the orb is hidden.
* **Orb:** a 68-DIP, always-on-top, borderless window clipped to a circle (`SetWindowRgn`), hidden from Alt-Tab. Visual states map 1:1 to `AssistantState` (Idle, Listening, Thinking, Responding, Executing, AwaitingApproval, Completed, Error). Click toggles the main window, drag moves, right-click opens a menu.
* **Single instance:** `AppInstance.FindOrRegisterForKey`; a second launch redirects activation and brings the running window forward.
* **Markdown:** `Presentation/Markdown/MarkdownParser` (pure, tested) turns replies into blocks; `App/Components/MarkdownView` renders them with native `RichTextBlock`s. Each block keeps its raw `Source`, so while streaming only blocks whose source changed are rebuilt, and renders are coalesced to ≤ 25 fps. Only absolute `http(s)` links become clickable.
* **Chat UX:** live streaming, Enter to send / Shift+Enter newline / Esc to stop, auto-follow unless the user scrolled up, partial replies kept and marked "Stopped", friendly error banner.

## 6. Testing strategy

* Core logic against fakes (`FakeChatModel`) — cancellation, failures, concurrency guard, history trimming.
* Infrastructure against **real SQLite** on temp files, and Gemini against a scripted `HttpMessageHandler` (SSE parsing, error mapping, retry bounds, idle timeout, header-only key).
* ViewModels end-to-end with fake model + real store.
* The WinUI layer is verified by the Windows CI job (`.github/workflows/ci.yml`) and manual runs.

## 7. Conventions

* `TreatWarningsAsErrors` + `AnalysisLevel=latest-recommended` for all libraries (the WinUI shell keeps warnings non-fatal because generated XAML code is not analyzer-clean).
* Central package versions in `Directory.Packages.props`; SDK pinned by `global.json`.
* Logging through source-generated `[LoggerMessage]` methods. Never log secrets or message content.
