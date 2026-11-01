# GLINT Roadmap

Phases are ordering, not walls: each capability plugs into the same Core contracts.

## Phase 1 — Foundation  ·  *in progress*
- [x] Modular solution: Core / Infrastructure / Presentation / App / Tests
- [x] Provider-agnostic `IChatModel`; Gemini adapter with SSE streaming, timeouts, bounded retries, error mapping
- [x] Conversation orchestration with bounded context window, partial-reply persistence, cancellation
- [x] SQLite conversation history with migrations
- [x] Settings (JSON, atomic) + API key encrypted with DPAPI
- [x] Shared `AssistantActivity` state driving UI
- [x] WinUI 3 shell: Mica main window, sidebar history, chat view, settings view
- [x] Floating orb with 8 animated states, drag/click/context menu
- [x] Single-instance app, crash log
- [x] 62 automated tests; CI for Linux tests + Windows app build
- [ ] **Verify on Windows**: first build/run, visual polish pass
- [x] Native Markdown rendering for replies (headings, lists, quotes, code blocks with copy, tables, links)
- [x] Copy reply action
- [x] Conversation rename
- [x] Orb remembers its position (validated against connected monitors)
- [ ] AI-generated conversation titles
- [ ] Regenerate reply
- [ ] Orb: smooth anti-aliased edges (layered window), DPI change handling

## Phase 2 — Screen Intelligence
- [ ] `GLINT.Infrastructure.Windows` project
- [ ] Global hotkey (RegisterHotKey) — e.g. `Win+Shift+G` summon, push-to-ask
- [ ] Windows.Graphics.Capture: active window / region picker, visible capture indicator
- [ ] `IScreenContextProvider` → `ImagePart` + UI Automation tree summary in the request
- [ ] File & PDF understanding (drag-drop into chat)
- [ ] Overlay window for highlights, arrows, step guidance

## Phase 3 — Desktop Control
- [ ] Permission broker: independent grants (capture, UIA, input, files, mic, browser), persisted, revocable, checked inside executors
- [ ] Emergency stop hotkey: cancels all privileged operations and blocks new ones
- [ ] Tool registry: typed JSON-schema inputs/outputs, risk class, timeout, cancellation
- [ ] Gemini function calling ↔ tool executor loop with execution limits
- [ ] UI Automation tools → keyboard/mouse (SendInput) → visual targeting fallback
- [ ] Approval gates for sensitive actions; configurable autonomy levels

## Phase 4 — Personal Memory
- [ ] `memories` table (category, origin, consent, retention), review/edit/delete UI
- [ ] Explicit "remember this" + user-approved extraction; relevance retrieval
- [ ] Important dates, reminders, Windows notifications
- [ ] Personality modes (witty friend, thoughtful companion, accountability partner, adaptive)
- [ ] Morning brief / catch-up

## Phase 5 — Voice & Agents
- [ ] Voice module (push-to-talk, Gemini Live or alternative), dictation into other apps, captions
- [ ] Background task orchestration with progress, retries, cancellation
- [ ] Browser automation

## Phase 6 — Ecosystem
- [ ] MCP client integrations, specialised agents, workspace management, notification intelligence
