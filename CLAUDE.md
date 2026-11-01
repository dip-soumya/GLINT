# GLINT — notes for Claude Code sessions

Windows-first AI desktop companion (C# / .NET 10 / WinUI 3 / Gemini / SQLite). Read ARCHITECTURE.md and ROADMAP.md first.

## Status
- Phase 1 code complete; Core/Infrastructure/Presentation verified by 62 tests on Linux.
- `src/GLINT.App` (WinUI 3) has NEVER been XAML-compiled or launched yet — first job on Windows is
  `dotnet build src/GLINT.App -p:Platform=x64`, fix any XAML compiler errors, then `dotnet run --project src/GLINT.App`.
- Commits so far carry the wrong author email; rewrite to the owner's identity before pushing to GitHub.

## Commands
- Test: `dotnet test --project tests/GLINT.Tests` (Microsoft.Testing.Platform runner, set in global.json)
- Run app: `dotnet run --project src/GLINT.App` (unpackaged, self-contained Windows App SDK)

## Rules
- Core must not reference Windows, Gemini or SQLite types. ViewModels live in GLINT.Presentation (net10.0, testable).
- App namespace for windows is `GLINT.App.Shell` (never `GLINT.App.Windows` — it shadows WinRT `Windows.*`).
- Libraries build with TreatWarningsAsErrors; use [LoggerMessage] logging; never log secrets or message content.
- The user prefers efficient code and concise responses.
