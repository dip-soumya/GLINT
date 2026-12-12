# GLINT Roadmap

GLINT is a Windows AI companion that sits beside your cursor, sees your screen, talks with you by voice,
and actually knows you: your people, your dates, your projects, your habits.
Inspired by Hey Clicky (Mac); GLINT is Windows-first and goes further on memory and personality.

Milestones are ordering, not walls: every capability plugs into the same Core contracts.

## Principles
- **Voice first.** Everything that matters works by voice; text is the fallback.
- **Free to run.** Gemini free tier for everyday and screen questions; a local model (Ollama, on the user's RTX 5050 / 8 GB) for anything personal
  and as fallback when Gemini limits hit. Whisper and Windows TTS are local. Paid providers (Claude) stay optional behind `IChatModel`.
- **Personal stays local.** Gemini's free tier may use prompts to improve Google products, so venting, people/dates extraction and memory never go to it.
- **Private by default.** Memory, screen history and transcripts live on this PC, encrypted where personal.
  Anything that watches or listens is opt-in, has a visible indicator, a pause switch and an app blocklist.
- **You own your memory.** Everything GLINT knows is viewable, editable and deletable.
- **A friend, not a nanny.** Honest and sometimes blunt (tone is adjustable), never preachy.

## 0 — Foundation  ·  *done*
- [x] Modular solution: Core / Infrastructure / Presentation / App / Tests
- [x] Provider-agnostic `IChatModel`; Gemini adapter with SSE streaming, timeouts, bounded retries, error mapping
- [x] Conversation orchestration, bounded context, partial-reply persistence, cancellation
- [x] SQLite history with migrations; JSON settings; DPAPI-encrypted secrets
- [x] WinUI 3 shell: Mica main window, history sidebar, chat, settings, Markdown replies
- [x] Floating orb: 8 animated states, drag/click/menu, remembers position, true circle on Win11
- [x] Single instance, crash log, 62 tests, CI
- [ ] Verify by hand: orb drag/click/menu, a real chat round-trip
- [ ] AI conversation titles, regenerate reply, orb DPI-change handling

## A — Talk to it about your screen
*The Clicky core: hold a key, ask out loud, GLINT looks at what you're doing and answers by voice.*
- [x] Gemini (free tier) as default, screenshots as image parts
- [x] Ollama adapter (`IChatModel`) + `ModelRouter`: `local:<model>` goes local; Gemini failures before output (no key, 429, offline) fall back to the local model
- [x] Router: private (listener-mode) conversations go to the local model when one is set
- [x] `GLINT.Infrastructure.Windows` project
- [x] Global push-to-talk hotkey, default `Ctrl+Alt+G` (hold to talk, or tap / tap); configurable in Settings (Ctrl+Alt+Space clashed with the Claude app)
- [x] Mic level shown on the orb (core swells with your voice)
- [x] Speech-to-text: local Whisper `base.en` on CPU (`ISpeechToText`, swappable); model auto-downloads once
- [ ] Faster/more accurate STT: GPU runtime or `small.en` option
- [x] Text-to-speech: built-in Windows voices, spoken sentence-by-sentence while streaming (`ITextToSpeech`, swappable)
- [x] Barge-in: pressing the hotkey while GLINT talks interrupts it and starts listening
- [x] Active-window screenshot attached to each voice question (GDI capture of the composed screen, JPEG ≤ 1600 px); toggle in Settings
- [x] Orb hops next to the cursor while you talk, then returns home
- [x] Selected-text key (default `Ctrl+Alt+X`): copies the selection (clipboard restored), then you say what to do; silence = "explain this"
- [x] Starts with Windows (HKCU Run, `--background`), lives in the tray + orb; closing the window keeps GLINT running
- [x] No pauses between spoken sentences (trimmed Windows TTS trailing silence, small audio buffers)
- [ ] Selected-text answers that are rewrites: offer to paste the result back

## B — It knows you  ·  *done (2026-11-03)*
*Memory and voice reminders: the heart of GLINT.*
- [x] Memory store (SQLite): **people** (relationship, birthday, anniversary, notes), **events** (date, time), **facts** (projects, goals, preferences…)
- [x] Learns from normal conversation via a small JSON-mode call after each reply (same model as the chat, so nothing new is shared;
      ~1 s on flash-lite); "remember that…" / "forget that"; merges duplicates; resolves "this Friday"
- [x] Memories encrypted at rest: names, notes, relationships, categories and reminder texts are DPAPI-sealed per field
      (dates stay plain for scheduling; legacy plaintext rows still read)
- [ ] Encrypt chat history too (at least listener-mode conversations)
- [x] Listener-mode conversations learn on the same (local, when set) model they talk to
- [x] Memories in every conversation's system prompt (people, events from 3 days ago to 60 days ahead, facts, today's reminders)
- [x] "What GLINT knows about you" page (sidebar + tray): browse, forget, teach by typing; corrections by telling GLINT
- [x] Edit a memory in place on that page (validated per kind: MM-DD, YYYY-MM-DD, HH:mm)
- [x] Reminder scheduler (30 s tick, once-only across restarts): birthdays & anniversaries 9:00 on the day + 19:00 the day before;
      events 19:00 the day before, morning of (earlier for early events), and an hour before
- [x] Voice delivery + tray notification; away from the PC (idle 5 min) → notification now, voice when back; quiet hours 23–8
- [x] Quiet hours, morning brief and nightly recap configurable in Settings
- [ ] Individual reminder times configurable
- [x] Wishes in your style: the prompt carries ~12 of the user's own short messages; spoken drafts go on "> " lines and are
      copied to the clipboard ("it's copied")
- [x] Gift ideas: 19:00 three days before a birthday ("Want some gift ideas?"); three ideas at different budgets, local currency
- [x] Mock interviews: the evening-before reminder for an interview offers one ("just say yes"); one question per turn
      (intro → behavioural/STAR → role-specific → situational), one line of feedback each, scorecard /10 after five.
      Uses the company/role from memory or a job description you paste (or select + Ctrl+Alt+X)
- [x] Morning brief (9–12, first time you're at the PC, only when something's coming up; folds in today's birthday/event
      reminders) and nightly recap (21–23: today's topics, open promises, tomorrow). Facts gathered in code, worded by the
      model, plain template if the model fails
- [x] Listener mode: "can I just vent", "I need to rant", "just listen"… switches the conversation to private (🔒 neutral title);
      reflect + validate, at most one gentle question, no fixes unless asked; "done venting" switches back. Uses the local
      model when one is set (chat and learning), otherwise Gemini with a one-time heads-up. Check-ins on hard things later;
      crisis guidance (stay present, Tele-MANAS 14416 in India) only when self-harm/danger comes up
- [x] Sleep nudge: once a night, only while you're actively at the PC (so it may speak in quiet hours): firm from 00:30 if an
      event is before 13:00 that day, gentle from 02:00 otherwise; toggle in Settings

## C — Point, guide and keep you locked in  ·  *done (2026-11-03)*
*GLINT shows you where things are and keeps you honest.*
- [x] Point & guide: the model writes `[[point:Y,X:label]]` (0–1000, Gemini's native convention) against the screenshot;
      GLINT maps it to screen pixels and draws numbered glowing rings + labels on a click-through, capture-excluded
      layered overlay while it speaks; cleared on the next press. Verified live: rings landed on the right sidebar items
- [ ] UI Automation tree summary sent with screenshots for even more precise pointing
- [x] One key for the screen: the talk key always sends a screenshot of the monitor in use; holding it and saying nothing =
      "explain the error/problem on my screen, or what to do next" (the separate Ctrl+Alt+E key was folded into Ctrl+Alt+G)
- [x] Focus sessions: "lock in until 6", "focus on X for 90 minutes", "pomodoro" (parsed in code, exact); orb ring is the
      timer; celebrates by voice at the end; "stop focus" ends it; the model is told so it confirms naturally
- [x] Lock-in nudges: during a session, 2 min on a distraction (editable list of window titles / apps, checked locally)
      → spoken call-out, at most every 5 min; tone Gentle / Friendly / No filter ("Lock tf in.")
- [x] Project partner: persona ties help to the project's goal/stack from memory and flags clearly better approaches once
- [x] Living orb: dozes (dims) when you've been away 10 min or late at night, perks up when addressed, walks over to your
      cursor before speaking up with a reminder
- [x] Game mode: fullscreen game/video/presentation (shell notification state) → reminders wait and the orb hides; keys still work
- [x] File & PDF drop into chat: images and PDFs go to the model as blobs (Gemini reads PDFs natively), code/text files
      inline; removable chips; history notes what was attached

## D — Act on the PC  ·  *in progress (2026-11-06)*
*GLINT does things for you, with your approval.*
- [x] Ask by voice ("open Word and write my leave letter", "download this", "close Spotify"): the chat model hands a
      self-contained task to the computer agent with `[[do:…]]`; the agent loops screenshot → JSON actions → execute → check
- [x] Actions: click/scroll/drag by screen point, type, keys, focus/close windows by title, open apps/sites/files/folders, wait, read/write files incl. Word .docx (no Office needed), download, PowerShell
- [x] Instant open: "open Spotify / YouTube / my Downloads" → `[[open: …]]`, launched at once (no agent loop), voice and
      typed chat; apps resolved by name from the Start menu list (`Get-StartApps`, cached), so Store apps work too
- [x] Approvals: commands, downloads and replacing files need a Yes in a topmost popup ("No" default; the loop waits, so it can't
      approve itself); never types passwords/OTPs/card details; asks before buying, sending, posting or deleting
- [x] Stop: pressing the talk key mid-task stops it (and doesn't start listening); 30-step / 8-minute limits
- [x] Safety: blind Alt+F4/Alt+Tab refused (closed the wrong windows in testing); screen/file/web text is data, not instructions
- [x] Setting "Let GLINT control this PC" (on by default); chat window tells you to ask by voice
- [x] Texts and emails: the chat model writes the message (in the user's voice) and hands it over; WhatsApp opens on the chat
      with the text typed in (`whatsapp://send`, or search by name when there's no number), email opens as a draft in the default
      mail app or Gmail (setting). GLINT reads it back and sends only after the user says yes (a second, confirmed task)
- [x] Verified live (flash-lite): Notepad typing, Word doc created + opened + closed (~10 s), Calculator by mouse clicks (~19 s)
- [x] Exact clicks: the front window's controls (UI Automation, ~40–300 ms) are listed each step and clicked by id, with the
      name checked against the id; points remain for anything unlisted. Verified live: Calculator, Notepad, a web page in Chrome
- [x] Separate model for actions (Settings → Voice; empty = chat model). Lite models click exactly but plan sloppily (digits
      in the wrong order); gemini-3.5-flash got it right first time but took ~58 s on the free tier, so the default stays lite
- [x] No unchecked finishes: "done"/"ask" sent with actions costs one more look at the screen (lite once reported a correct
      sum the screen didn't show)
- [x] Media: [[media: play/pause/next/previous/volume/mute]] through Windows' media sessions (exact, instant, says what's
      playing); named songs go to the hands via spotify:search:; the hands see what's playing and have a media action
- [x] Do, don't point: a "do X" request answered with only a pointer or a claim is handed to the hands anyway
- [x] Learning: lessons the user teaches (memory kind Lesson, always followed) and tips GLINT's hands learn from finished
      tasks, fed into every reply and every task; visible and deletable on the Memory page
- [ ] Show progress in the chat window too; act from typed chat
- [ ] Permission broker with per-capability grants (input, files, commands, browser), persisted and revocable
- [ ] Teach mode by demonstration: watch the user do a workflow once (record clicks/keys), then repeat it on request

## E — Deep memory
*GLINT remembers what you've seen and spots your patterns.*
- [ ] Screen memory (opt-in): periodic local snapshots + Windows OCR, encrypted timeline,
      "what was that repo I saw Tuesday?"; pause switch, app blocklist (banking, private chats never captured), retention limit
- [x] File search: "find the DBMS PDF my professor sent" → `[[find: dbms | pdf]]` → Windows Search index (names + text, PDFs
      included, ~15–400 ms; name scan of the user's folders if the index is off) → best match opened, the rest kept in the
      conversation for "no, the other one"; the agent has a `find` action too. Verified live on the owner's files
- [ ] Smarter file search: meaning, not just words (local embeddings via Ollama), "the one my professor sent" via mail metadata
- [ ] Pattern insights: when you're most productive, late-night habits, deadline stress ("you always vent Sunday nights before a deadline")
- [ ] Monthly "Wrapped": focus time, projects shipped, best days
- [ ] Inside jokes: remembers funny moments and brings them back

## F — Beyond the PC
- [x] Web search for current info ($0): DuckDuckGo results + the top pages read locally, answered by Gemini with sources
- [x] Live weather: [[weather: city]] → Open-Meteo (free, no key, non-commercial use): now + 3 days; "Your city" setting
- [ ] Phone reach via a Telegram bot: reminders when you're away, vent from your phone
- [ ] Full offline mode (everything on the local model)
- [ ] Optional paid providers: Claude adapter (official Anthropic SDK)
- [ ] Wake word ("Hey GLINT")
- [x] GLINT's own voice (2026-12-11): Kokoro-82M (Apache-2.0; best open model in TTS Arena's blind votes, 2nd/45 on WER and
      3rd on UTMOS in the Open TTS Leaderboard) via sherpa-onnx in-process on the CPU, voice "Heart" (af_heart), picker in
      Settings, Windows voice as fallback. OmniVoice was tried first and dropped: long lines came out garbled, ~2 s/sentence
- [ ] Voice pack download from Settings (today the model is fetched by hand into %LOCALAPPDATA%\GLINT\voice)
- [ ] Premium / custom voices (ElevenLabs, Azure) and cloud STT options
- [ ] Dictation into any app
- [ ] Background agents for long jobs with progress, retries, cancellation; browser automation
- [ ] MCP integrations (calendar, mail, notes) and notification intelligence
