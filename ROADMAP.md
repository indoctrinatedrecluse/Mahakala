# 🗺️ Mahakala Roadmap

This document tracks everything **implemented to date** in Mahakala IDE alongside **planned future milestones**.

---

## ✅ Implemented Features (Up to v0.2.1+)

### 🏛️ Core Shell, Editor & Text QoL
- [x] **Avalonia 12.2.1 + `Dock.Avalonia` Shell** with responsive auto-collapsing document dock, Zen/Focus mode (`F11`), and drag-and-drop file/folder opening.
- [x] **Cinematic Harmonic Duality Backdrop** powered by hardware-accelerated `LibVLCSharp` looping video (`mahakala-bg.mp4`), still-image fallback (`mahakala-bg.png`), solid obsidian mode, and adjustable scrim dimming.
- [x] **`AvaloniaEdit` + `TextMateSharp` Editor** with code folding, breadcrumb bar, bracket-pair & word-occurrence highlighting, auto-closing brackets/quotes, zoom (`Ctrl+=`/`Ctrl+-`/`Ctrl+0`/`Ctrl+Wheel`), and multi-mode Find & Replace (`Ctrl+F` / `Ctrl+H` / `F3`).
- [x] **Line & Prose Utilities**: Delete Line (`Ctrl+Shift+K`), Join Lines (`Ctrl+J`), Sort Lines, Deduplicate, Trim Trailing Whitespace, Case Transforms (`UPPER`, `lower`, `Title`, `camelCase`, `snake_case`), Tab/Space conversion, Whitespace markers, 120-column ruler, and Markdown `Ctrl+B`/`Ctrl+I` + live word count.
- [x] **Workspace & Session QoL**: Unsaved changes guard, Reopen Closed Tab (`Ctrl+Shift+T`), `File -> Open Recent`, session restore on startup, persistent Settings (`Ctrl+,`), and a **Notification System** (toasts + Notification Center bell).
- [x] **Command Palette & Help Modals**: `Ctrl+Shift+P` / `F1` Command Palette, `Ctrl+P` Quick Open, `Ctrl+T` Search Everywhere, `Ctrl+G` Go to Line, searchable **Documentation** and **Keyboard Shortcuts** modals.

### 🔷 .NET, C#, Solidity & Polyglot Tooling
- [x] **Solution & Project Support**: `File -> Open Solution / Workspace...` (`Ctrl+Alt+O`) for `.slnx`, `.sln`, `.csproj`, `.fsproj`, `.vbproj`, Build/Rebuild/Clean/Run (`Ctrl+F5`)/Debug (`F5`)/Stop (`Shift+F5`), and `dotnet new` Project Scaffolding Wizard (`Ctrl+Shift+N`).
- [x] **Roslyn & MSBuild Language Service**: Completion, hover docs, Go to Definition (`F12`), Find All References (`Shift+F12`), Rename (`F2`), Formatting (`Shift+Alt+F`), Signature Help (`Ctrl+Shift+Space`), Quick-Fix Lightbulb (`Ctrl+.`), and solution-wide symbol indexing.
- [x] **Editor Margin**: Clickable Breakpoints (`F9`), `[Fact]`/`[Test]` indicators, and Git diff gutter bars.
- [x] **Polyglot & Solidity Packs**: Solidity (`solc --standard-json`), C#, F#, VB.NET, Razor/Blazor, Python, Java, C/C++, Go, Rust, TypeScript, JavaScript, Zig, Dart, Ruby, PowerShell, Bash, Markdown, SQL, JSON, YAML, XML/AXAML, HTML/CSS, TOML, Dockerfile, and Protobuf.
- [x] **Plugin Host & Engines**: Isolated `AssemblyLoadContext` extension host, Dependency & Conflict Resolution Engine, Compiler/Toolchain Resolver, and Extension Manager UI.

### 🧩 33 First-Party Extensions
- [x] **AI Studios**: **BYOK AI Chat** (`Microsoft.Extensions.AI` + DPAPI Registry key vault + dynamic model querying) and **Antigravity (`agy acp`)** with `@file` context, Markdown streaming, diff summaries, workspace-isolated history, and non-conflicting AI auto-save sync.
- [x] **UI Previews**: **AXAML Live Preview** (auto-refresh, zoom, device frames, project `bin/` resolution), **Web/Blazor/HTML/Markdown Live Preview** (`Avalonia.Controls.WebView`), and **WPF Out-of-Process XAML Previewer** (`Mahakala.WpfPreviewer`).
- [x] **.NET & Dev Studios**: `SolutionExplorer`, `RoslynRefactor`, `NuGetAudit`, `LaunchProfiles`, `CoverageBench`, `GitBlameDiff`, `EndpointsExplorer`, `Debugger` (DAP), `TestExplorer`, `Decompiler`, `HotReload`, `DataStudio`, `Profiler`, `ProjectEditor`, `Navigation`, `PackageManager`, `MergeTool`, `ApiClient`, `SnippetStudio`, `ThemeStudio`, `PortMonitor`, `DevToolbox`, `DockerStudio`, `EnvSecrets`, `ToolchainHealth`, and `WorkspaceSearch`.
- [x] **Git, GitHub CLI & ConPTY**: Visual Git staging/branching/stash/pop, Commit & Branch Graph, GitHub Workflows/PRs (`gh`), and multi-profile ConPTY terminal (`pwsh`, `powershell`, `cmd`, `cygwin`, `git-bash`, `wsl`).

### 🔐 Licensing, Packaging & Auto-Updater
- [x] **Licensor Integration**: 60-day Trial, `USER`, `DEV`, and `ADMIN` tiers with HWID binding, DPAPI Windows Registry persistence, ascending badges, and live studio gating.
- [x] **Theme-Consistent Installer & Auto-Updater**: `Mahakala.Setup.exe` (custom install path, Desktop/Start/Taskbar pin, launch-after-install, `mahakala-bg.png` backdrop, Roman numeral animation), Portable ZIP, and in-app GitHub Releases auto-updater.

---

## 🔮 Planned Future Features

- [ ] **Full `MSBuildWorkspace` Cross-Project Semantic Graph**: Background solution-wide Roslyn compilation with live Solution-wide Error List and `Implement Interface` / `Extract Method` refactorings.
- [ ] **Interactive Inline Debugger Overlays**: Live variable values, Watch expressions, Call Stack tree, and conditional/hit-count breakpoints inside the editor while paused in `netcoredbg`.
- [ ] **Inline Test Gutter Execution**: Clickable `[Fact]` / `[Test]` gutter icons with live pass/fail badges and one-click single-test debug.
- [ ] **Lightweight Native Video Backdrop**: Replace `LibVLCSharp` on Windows with native `MediaFoundation` / DirectComposition (or hardware-decoded swapchain) to shrink release size by ~100+ MB.
- [ ] **Shared Roslyn Packaging & Multi-OS Releases**: Deduplicate `Microsoft.CodeAnalysis` across extensions and publish native Linux (`.AppImage`/`.tar.gz`) and macOS (`.dmg`) release artifacts in CI.
- [ ] **Extension Marketplace & Remote Containers**: Install third-party `.mhpkg` extensions directly from GitHub/NuGet and attach workspaces to Dev Containers / WSL / SSH hosts.
