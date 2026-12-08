# SecureApp — AI Project Context

## Purpose

SecureApp is a .NET MAUI application for secure team communication and work tools. The solution includes a shared domain layer, local encrypted persistence, a multi-platform client, an Android WireGuard integration, and a companion ASP.NET Core relay server.

## Solution layout

- `SecureApp.slnx` — solution entry point.
- `src/SecureApp.Domain` — shared entities, value objects, policies, enums, repository and service contracts.
- `src/SecureApp.Data` — SQLCipher/SQLite persistence, repositories, cryptography, import and data services.
- `src/SecureApp.Presentation` — .NET MAUI application, XAML pages, view models and platform-specific integrations. Targets .NET 10; Android is configured for arm64, Windows uses the unpackaged WinUI target.
- `src/SecureApp.WireGuard.Android` — Android-specific WireGuard tunnel integration.
- `relay/SecureApp.Relay` — ASP.NET Core .NET 10 relay/API and associated server-side functionality. It references the shared Domain project.
- `relay/ops` — relay deployment and operations files.
- `plans` — design proposals, implementation plans, backups and historical handoffs.

The solution also includes a shared `SecureApp.Domain` target and a separate Android WireGuard project. Check project references and target frameworks in the `.csproj` files before changing build or deployment assumptions.

## Technical facts observed in the repository

- Nullable reference types and implicit usings are enabled in the inspected projects.
- Data-layer packages include BouncyCastle.Cryptography and SQLitePCLRaw SQLCipher; spreadsheet import uses ExcelDataReader.
- The presentation project uses MAUI XAML source generation (`MauiXamlInflator=SourceGen`).
- The presentation project version currently declares display version `0.1.62` and Android version code `168`; change these only as part of an explicitly scoped release task.
- The project contains features including chats, contacts, library/documents, notifications, duty scheduling, logbook, CMS, identity, WireGuard transport, and Home AI. Verify implementation in source before relying on older roadmap descriptions.

## Working conventions

- Read this file and `AI_HANDOFF.md` before work; inspect the current Git branch and working tree before editing.
- Treat existing user changes as owned work. Do not discard, reset, or overwrite them.
- Keep architectural decisions in the relevant design/plan document and summarize task-specific decisions in `AI_HANDOFF.md`.
- Do not commit unless the user explicitly authorizes it. Claude Code is the only agent authorized to create commits under the collaboration rules in `CLAUDE.md`.
- Do not assume plans and historical handoffs describe current code. Confirm with the repository.
- Run builds/tests appropriate to a task when requested or needed to verify implementation; report exactly what ran and its outcome.

## Useful references

- `DEVELOPMENT_PLAN.md` — broad historical roadmap and implementation notes; portions may be stale.
- `KNOWN_ISSUES.md` and `CHANGELOG.md` — issue/release history; verify current status in code.
- `plans/handoffs/` — session-specific historical handoffs.
- `relay/ops/README.md` — relay deployment operations.
