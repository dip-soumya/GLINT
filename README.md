<div align="center">

# ✦ GLINT

**Your PC finally listens.**

*Guided Layer for Intelligent Navigation & Tasks*

Hold one key and say what you need. GLINT sees your screen, does the clicking, and remembers what matters to you.
It's a voice-first AI companion for Windows that costs **$0** to run.

**[📄 Read the brochure (PDF)](docs/GLINT-Brochure.pdf)**

![GLINT home screen](docs/screenshots/home.png)

</div>

## What it does

| | |
|---|---|
| 🎙️ **Talk from anywhere** | Hold <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>G</kbd> in any app and speak. Speech is recognised on your PC (Whisper), and GLINT answers in a natural voice that's also made on your PC (Kokoro). About 2.5 s from letting go of the key to the first spoken word. |
| 👁️ **Sees your screen** | Voice questions can include a screenshot: "what's this error?" just works. GLINT can fly its sparkle to the exact button and point at it. Select text anywhere and press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>X</kbd> to ask about it. |
| ✋ **Does the work** | Opens apps instantly, plays and controls music (Spotify and any media app), finds files by name or contents, types into Notepad and Word, and drafts emails and WhatsApp messages in your style. It sends only after you say yes, and anything risky asks first. |
| ✨ **Remembers you** | People, birthdays, interviews and projects, encrypted on your PC. You get spoken reminders, a morning brief, a nightly recap and gift ideas, and it learns when you teach it. |
| ⏱️ **Keeps you focused** | "Lock in until 6": a focus ring around the sparkle, and nudges when you drift. Game mode hides it during fullscreen games, and a sleep nudge arrives after midnight. |
| 🌐 **Knows what's happening** | Live web search (DuckDuckGo) and weather (Open-Meteo), with no extra keys. |
| 🔒 **Private by design** | Listener mode for venting (no web, local model when available), mock interviews, and DPAPI-encrypted API key and memories. |

<p align="center">
  <img src="docs/screenshots/chat.png" width="49%" alt="A conversation">
  <img src="docs/screenshots/memory.png" width="49%" alt="What GLINT knows">
</p>

## Get started

**You need:** Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and a free Gemini API key from [Google AI Studio](https://aistudio.google.com/apikey).

```powershell
git clone https://github.com/dip-soumya/GLINT.git
cd GLINT
dotnet run --project src/GLINT.App -p:Platform=x64
```

1. Open **Settings**, paste your key and press **Test connection**.
2. Hold <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>G</kbd> and say hello. The speech model downloads itself the first time.

**Optional extras**
- **GLINT's natural voice:** download `kokoro-multi-lang-v1_0.tar.bz2` from the [sherpa-onnx TTS models](https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models) and extract it to `%USERPROFILE%\.glint\voice\kokoro-multi-lang-v1_0`. Without it, GLINT uses the Windows voice.
- **Local AI:** install [Ollama](https://ollama.com/download), pull a model (e.g. `ollama pull gemma3:4b`) and enter it in Settings. It's used for private talks and whenever Gemini is unavailable.

## Run the tests

```powershell
dotnet test --project tests/GLINT.Tests
```

## How it's built

C# · .NET 10 · WinUI 3 · SQLite. See [ARCHITECTURE.md](ARCHITECTURE.md) and [ROADMAP.md](ROADMAP.md).

```
src/GLINT.Core                     domain, contracts, orchestration (no OS / provider code)
src/GLINT.Infrastructure           Gemini, Ollama, SQLite, settings, DPAPI secrets, web search, weather
src/GLINT.Infrastructure.Windows   microphone, Whisper, Kokoro voice, screen capture, UI Automation, input
src/GLINT.Presentation             ViewModels (testable anywhere)
src/GLINT.App                      WinUI 3 app, cursor companion, tray, hotkeys
tests/GLINT.Tests                  xUnit v3
```

## Privacy

Settings, conversations and memories live in `%LOCALAPPDATA%\GLINT`. The API key and memories are encrypted with Windows DPAPI for your account. Speech recognition and GLINT's voice run on your PC. Messages and screenshots go only to the AI model that answers, and only when you ask.

---

© Soumyadip Das. All rights reserved.
