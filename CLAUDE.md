# GLINT — notes for Claude Code sessions

Windows-first AI desktop companion (C# / .NET 10 / WinUI 3 / SQLite), inspired by Hey Clicky. Read ARCHITECTURE.md and ROADMAP.md first.
Direction: voice-first, deep personal memory, $0 to run — Gemini free tier + local Ollama model (personal data stays local); Claude optional later. Next up: ROADMAP milestone A.

## Status
- Phase 1 code complete; Core/Infrastructure/Presentation verified by 62 tests on Linux.
- `src/GLINT.App` builds clean (0 warnings) and launches on Windows 11 with .NET SDK 10.0.403; 62 tests pass on Windows.
  Orb window needed Win32 fixes (popup style, no min track size, no DWM border) to render as a true circle.
  Not yet exercised by hand: sending a chat with a real Gemini key, orb drag/click/menu.
- Milestone A voice loop works end to end on the owner's PC (Ctrl+Alt+G → Whisper → Gemini/Ollama with screenshot → Windows TTS),
  confirmed by the user with their real mic and Gemini key; 93 tests pass. ~2.5 s from releasing the key to the first spoken word.
  Default model is gemini-flash-lite-latest: the full flash alias took 30–110 s to first token on the free tier.
  Not yet verified: orb hop-to-cursor and screenshots in real use (the user had both toggles off), Ollama fallback (Ollama not installed).
- Milestone A rest done: tray icon + close-to-tray, start with Windows, selected-text key (Ctrl+Alt+X, verified live on Notepad
  incl. clipboard restore), mic level on the orb, no gaps between sentences; 96 tests pass. Tray icon/menu and autostart not yet
  clicked through by hand. Remaining A items are optional extras (GPU/small.en STT, paste-back for rewrites).
- Milestone B foundation: Core/Memory (MemoryService learn + context, ReminderPlanner/ReminderService), SqliteMemoryStore (schema v2),
  Memory page; 124 tests pass. Extraction verified live against Gemini on a temp DB. A real reminder fired in the running app on 2026-11-03 (event-hour, logged as spoken;
  test data and the temporary quiet-hours override were removed afterwards).
- B part 2: morning brief + nightly recap (DailyBriefings, folded into ReminderService), gift-ideas reminder, wishes in the
  user's style (style samples in the prompt, "> " draft lines → clipboard), Settings for brief/recap/quiet hours; 135 tests pass.
  Brief and styled wish verified live against Gemini on a temp DB.
- Milestone B complete (2026-11-03): listener mode (ListenerMode regex, conversations.private, schema v3, local routing),
  sleep nudge (bypasses quiet hours only when the user is active), mock interviews (persona protocol + interview offer),
  memory edit dialog, DPAPI field encryption (FieldCipher) for memories; 153 tests pass. Listener + mock interview verified live
  against Gemini on temp DBs. Not yet seen in the real app: a sleep nudge (user was away), brief/recap at their real times.
- Milestone C complete (2026-11-03): pointing (PointMarkers + PointerRenderer + App/Shell/PointerOverlay, capture-excluded
  layered window), screen key Ctrl+Alt+E, focus sessions (Core/Focus: FocusIntent, FocusService) with orb timer ring and
  lock-in nudges, game mode (WindowsForegroundWatcher via SHQueryUserNotificationState), dozing orb, file/PDF drop; 174 tests.
  Verified live: Gemini pointing accuracy (rendered to PNG), screen key → reply with pointer → overlay shown, PDF read by Gemini.
  Not yet seen by hand: focus ring + nudge in the real app, game-mode hiding, a drag-and-drop in the chat window.
- Milestone D started (2026-11-06): screen key removed (Ctrl+Alt+G does screen questions; silence = explain the screen);
  Core/Agent (TaskMarker, ComputerAgent, IComputer, IActionApproval) + Infrastructure.Windows/Control (WindowsComputer,
  WordDocument, MessageBoxApproval); Gemini mid-stream errors now surface instead of truncating replies; 183 tests.
  Verified live via a scratch harness (real Gemini + SendInput): Notepad, Word .docx, Calculator. Not yet tried by voice in the app.
  Live testing showed blind Alt+F4 closing unrelated windows; it's now refused in favour of close-by-title.
  Texts/emails (MessageLinks: whatsapp://send, mailto/Gmail compose; read back, send only after "yes"); 185 tests. Not tried live
  (didn't want to touch the owner's real chats or mailbox).
  Instant open ([[open: X]] → Opener, Start-menu app matching via AppNames, also from typed chat); 195 tests. Verified live:
  flash-lite writes the markers (~1 s) and Calculator launches by AppID. The running app's process is named "GLINT".
  Settings gotcha (fixed): the source-generated JSON reader set missing init properties to false/0, so AllowControl
  (added later) loaded as false on the owner's PC; JsonSettingsStore now lays saved keys over the defaults.
  Free-tier 503 "high demand" reached the user as "AI service unavailable": ModelRouter now tries GlintSettings.BackupModels
  (gemini-3.1-flash-lite, then gemini-3.5-flash) before the local model. 2.x Gemini models are retired for new users.
  Live bug (fixed): the model nested [[point:]] inside [[do:]], which cut the task at the pointer (chat clicked, text never
  typed); TaskMarker ignores inner pointers and the chunker handles nesting. Texts/emails now take one command; the agent
  sends only when the task says "the user confirmed sending".
  Exact clicks: UiTree (Interop.UIAutomationClient) lists the front window's controls each agent step; the model clicks by id
  + label (label wins on mismatch); 198 tests. Verified live on Calculator/Notepad/Chrome; WhatsApp not tried (owner's chats).
  GlintSettings.ActionModel (null = Model) picks the agent's model; "done"/"ask" alongside actions forces one more screenshot
  before finishing; 199 tests. Settings picker not yet clicked through by hand.
- Milestone E started (2026-11-06): file search ([[find: words | kind]] → FileIndex over the Windows Search index, OLE DB;
  Opener opens the best match and notes the rest; agent "find" action); 208 tests. Searches and Gemini's markers verified live
  on the owner's files.
  Live bug (fixed): "open my resume" got a made-up [[open: C:\…\Desktop\Resume.pdf]] and the missing path was read out.
  Now an [[open:]] that fails becomes a file search (FileQuery.FromTarget), paths are never spoken, the persona may only use
  paths seen in the conversation, the user's own file (their name in it) wins, and content-only matches ask "which one?";
  215 tests. Verified live: Gemini reply → Opener opened the owner's resume PDF.
  Live bug (fixed): flash-lite twice answered "Open the last COA PDF." with just "Opening it." (no marker; not reproducible
  in 12 harness runs). Opener now takes the user's request: an "open/launch X" whose reply claims to open without any
  marker opens X from the user's words (app, else file search). "last/latest/newest" ranks the newest file first; 220 tests.
  Verified live: the replayed request opened COA_Questions.pdf.
- GLINT's own voice (2026-12-11): KokoroTextToSpeech (sherpa-onnx **1.13.8**, Kokoro v1.0 multi-lang model in
  %LOCALAPPDATA%\GLINT\voice\kokoro-multi-lang-v1_0, voice af_heart chosen by the owner), next sentence made while the current
  plays (ITextToSpeech.Prepare), Windows voice as fallback; 220 tests. Verified live: real class played 3 lines on the owner's PC.
  Gotchas: sherpa-onnx 2.x silently skips words missing from Kokoro's lexicon ("opened", "minutes") — stay on 1.x, which
  falls back to espeak-ng; espeak calls British English "en", not "en-gb". OmniVoice (k2-fsa) was tried and dropped
  (garbled long lines, ~2 s/sentence, CC-BY-NC); its venv and model were deleted on 2026-12-11 at the owner's request.
- Media + learning (2026-12-11): live bug — "open Spotify and play music" got only [[open:]], then two replies only
  *pointed* at Play. Now: [[media: play|pause|next|previous|volume up|volume down|mute]] → IMediaControl (WindowsMedia:
  Windows' system media sessions, exact play/pause, reads "White Ferrari by Frank Ocean"); Opener waits for a just-opened
  player; TaskMarker.Implied hands "do X" requests answered with only a pointer/claim to the agent; TaskMarker.NamedPlay turns
  "play <song>" answered with a plain resume into a spotify:search: task. Agent: sees a "Media:" line each step, has a
  "media" action, may only finish a play task when it's playing; waits for the opened window instead of 1.5 s; Settle 400 ms.
  UiTree retries once when a Chromium app returns 0 controls (Spotify: 0, then 108) and drops same-name/same-spot duplicates.
  Learning: MemoryKind.Lesson (extracted from what the user teaches; listed first in the persona context; shown on the Memory
  page) + agent "learned" tips saved after a finished task (category "learned", capped at 60), fed into every agent run;
  241 tests. Verified live: media read/play/pause on the owner's Spotify; agent played "Blinding Lights" via search (19 s,
  Gemini 6–12 s/step that run). Not yet heard in the app by voice.
- Awareness (2026-12-12): live bug — [[open: spotify.com/search/…]] used the web player (not signed in), the hands pressed
  play behind a login wall and claimed success, and every step was spoken. Now: installed apps (Get-StartApps) go to the
  persona (ReplyOptions.Apps) and the agent; AppLinks rewrites spotify.com / web.whatsapp.com to the app; the agent is told
  what windows appeared/went since its last step and when a sign-in screen shows (ComputerAgent.Awareness); a play task
  can't finish until IMediaControl reports playing (2 strikes → failed); per-step "say" removed (the reply names the main
  activity; only approvals and the result are spoken); persona/agent ask when unsure. UiTree adds "near …" context to
  bare-named buttons (Spotify's top result is a lone "Play"); music tasks pick the best-fitting result, not the top slot.
  250 tests. Verified live: "play some relaxing music on Spotify" → app search → "Soothing Relaxation", confirmed playing, 8.7 s.
- Web search (2026-12-12): Gemini's Google Search grounding is "Not available" on free keys (paid only: 5,000/month then
  $14/1,000), so GLINT searches itself: [[search: query]] in a reply → IWebSearch (Infrastructure/Web/DuckDuckGoSearch: the
  html.duckduckgo.com results page, ads skipped, top 3 pages read and trimmed to the lines about the query) → a second Gemini
  call with the results in the same streamed reply ("Let me check." then the answer). Chat replies get a Sources line; spoken
  ones name the site. Off in private (listener) conversations; setting WebSearch (on). Queries/pages never logged; 256 tests.
  Verified live: Kolkata weather (9 s), last F1 race (4.8 s), "17 × 23" answered without searching (1 s).
  Weather (2026-12-13): [[weather: city]] → IWeather (Infrastructure/Web/OpenMeteoWeather: geocoding, then current + 3-day
  forecast, WMO codes in words, halves round up) through the same look-up step; GlintSettings.HomeCity ("They live in …" in
  the persona); 258 tests. Verified live: Kolkata now/tomorrow (33% rain, as the API said) and Delhi, ~2 s each.
  Data gotcha: GLINT started from a Claude Code shell writes its data to the Claude app's package copy
  (%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\GLINT), not %LOCALAPPDATA%\GLINT. Launch it (and write
  anything under %LOCALAPPDATA%) through the terminal tool (outside the sandbox), using a .ps1 for anything scripted.
- Cursor companion (2026-12-13): GLINT now appears as a small four-point sparkle riding beside the mouse pointer (default;
  GlintSettings.Companion = Cursor | Orb). App/Shell/CompanionCursor: click-through, no-activate, topmost, capture-excluded
  layered Win32 window, 16 ms timer, eases after the pointer (flips above/left near edges), flies to [[point:]] targets with
  the label and back, mirrors IAssistantActivity (listening bars from the mic, thinking orbit, speaking ripple, acting
  spinner, amber approval, green done, red problem), focus ring, dims when dozing, hides for fullscreen games, ~20 fps at
  rest (~0.3% CPU). Drawing in Infrastructure.Windows/Screen/CompanionRenderer (renderable to PNG). The orb window stays
  alive hidden (hotkeys and the tray hang off its handle); 259 tests. Verified live: window styles, capture exclusion and
  position next to the pointer. Not yet seen by hand: the fly-to-point animation during a voice reply.
- UI redesign "Aurora" (2026-12-13): Themes/Glint.xaml is the design system (midnight surfaces over Mica, blue→indigo→violet
  aurora gradient, pill/ghost/outline/action-card button templates, keycaps, chips); Components/GlintMark (animated sparkle),
  Components/SettingCard (icon + title + description + control). Sidebar with search + "5m/Mon" times + profile card; home
  screen with time-of-day greeting, talk-key keycaps and six one-click action cards; GLINT replies without bubbles beside its
  mark; glass composer that glows on focus, with an attach button; Settings as grouped cards + floating save bar; Memory with
  stat tiles, teach bar and colour-coded cards; 259 tests. Verified by screenshots (PrintWindow) of all pages in the running app.
  WinUI gotchas: CornerRadius larger than half the height gives ellipses, not pills (use half the real height); a custom
  control needs a Foreground setter or editable ComboBoxes inside it inherit black; an editable ComboBox doesn't draw Text set
  before it loaded (SettingsView selects the item after load).
- Hearing setup (2026-12-13): live bug — the owner's real data folder lacked ggml-base.en.bin (a download stalled at
  25 MB), so every voice request said "setting up my hearing" and then blocked on the download. Now Infrastructure/Net/
  ResumableDownload resumes "<file>.part" with HTTP Range, retries drops and 30 s stalls, and checks the size; Whisper
  shares one background load; ISpeechToText.SetupProgress lets VoiceAssistant say "Still setting up my hearing: 42% done"
  without waiting, then "All set, I can hear you now" when it finishes; 269 tests. Verified live: resumed the last ~1 MB
  from Hugging Face, byte-identical to the good model.
- One home (2026-12-13): everything GLINT keeps on the owner's PC is in %LOCALAPPDATA%\GLINT (settings, glint.db, secrets,
  models\ Whisper, voice\ Kokoro; glint-before-merge.db is the pre-merge backup). The Claude-side package copy was merged
  into it (23 chats, 6 memories) and recycled, as were %USERPROFILE%\.glint, the old bin\Debug build and an unrelated
  Python "GLINT Pet" in Downloads. Start menu shortcut "GLINT" points at bin\x64\Debug\...\GLINT.exe.
- Published (2026-12-13): public repo github.com/dip-soumya/GLINT (no license: all rights reserved), with
  docs/GLINT-Brochure.pdf (made from docs/brochure/glint-brochure.html via Edge headless --print-to-pdf) and a product README.
  Commits use "Soumyadip Das" + the GitHub no-reply email (set in this repo's git config); history was rewritten once
  before the first push. gh needed the "workflow" scope to push .github/workflows/ci.yml.

## Commands
- Test: `dotnet test --project tests/GLINT.Tests` (Microsoft.Testing.Platform runner, set in global.json)
- Run app: `dotnet run --project src/GLINT.App -p:Platform=x64` (unpackaged, self-contained Windows App SDK)
- Data (settings, db, secrets, Whisper model): `%LOCALAPPDATA%\GLINT`

## Rules
- Core must not reference Windows, Gemini or SQLite types. ViewModels live in GLINT.Presentation (net10.0, testable).
- App namespace for windows is `GLINT.App.Shell` (never `GLINT.App.Windows` — it shadows WinRT `Windows.*`).
- Libraries build with TreatWarningsAsErrors; use [LoggerMessage] logging; never log secrets or message content.
- The user prefers efficient code and concise responses.
