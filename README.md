# GLINT

**Guided Layer for Intelligent Navigation & Tasks** — *Your screen, understood.*

A Windows-first AI desktop companion built with C#, .NET 10 and WinUI 3. Phase 1 gives a native Mica-styled chat app with streaming Gemini responses, local conversation history, encrypted API-key storage and a floating animated orb that reflects what GLINT is doing.

See [ARCHITECTURE.md](ARCHITECTURE.md) and [ROADMAP.md](ROADMAP.md).

## Requirements (Windows)
- Windows 10 1809+ (Windows 11 recommended for Mica)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- A Gemini API key from [Google AI Studio](https://aistudio.google.com/apikey)

Visual Studio is not required; VS Code + C# Dev Kit works.

## Run
```bash
dotnet run --project src/GLINT.App
```
Open **Settings**, paste your key, press **Save & test connection**, and start chatting.

## Test
```bash
dotnet test --project tests/GLINT.Tests
```

## Layout
```
src/GLINT.Core            domain + contracts + orchestration (no OS / provider code)
src/GLINT.Infrastructure  Gemini, SQLite, settings, DPAPI secrets, DI
src/GLINT.Presentation    ViewModels (testable anywhere)
src/GLINT.App             WinUI 3 shell, orb, views
tests/GLINT.Tests         xUnit v3
```

## Privacy
Everything is stored locally in `%LOCALAPPDATA%\GLINT`. The API key is encrypted with Windows DPAPI for your user account. Messages are sent only to the configured AI provider.
