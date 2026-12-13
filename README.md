# Mahakala

Mahakala is a cross-platform Solidity Dotnet IDE built around the idea of **Harmonic Duality**: a shared foundation expressed through both the Hindu and Buddhist traditions associated with Mahakala. The project's architecture, visual language, and documentation will carry that identity consistently.

## Core stack

- **Desktop UI:** Avalonia UI with Skia-based custom visuals and animation.
- **Editor:** AvaloniaEdit with TextMate syntax support and custom diagnostics and breakpoint markers.
- **Language services:** Roslyn and MSBuild workspaces for diagnostics, navigation, and completion, alongside build and test commands.
- **Runtime:** .NET 11, with .NET 10 as the fallback target if a dependency or platform does not support .NET 11.

## Current POC progress

The app now hosts AvaloniaEdit with TextMate, a first-party Solidity grammar contribution, and local file open/save through Avalonia's storage provider. Workspace/project discovery, compiler resolution and build diagnostics, the Extension Manager, conflict checks, Roslyn/MSBuild integration, and the final visual theme remain to be implemented.

The planned component boundaries, extension model, conflict and compiler resolution engines, POC flow, and implementation sequence are outlined in [docs/architecture.md](docs/architecture.md).

```text
Mahakala.slnx
extensions/
  Mahakala.Language.Solidity/    Solidity TextMate grammar and language metadata
scripts/                         Local build/run scripts
src/
  Mahakala.App/    Avalonia desktop application
```

## Build and run

```powershell
./scripts/build.ps1
./scripts/build.ps1 -Run
```

From Bash, including Cygwin:

```bash
bash ./scripts/build.sh
bash ./scripts/build.sh -run
```
