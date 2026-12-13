# Changelog

All notable changes to **Mahakala** are documented in this file.

## [0.3.0] - 2026-12-13

### Added & Improved
- **Roslyn Quick Fixes, Signature Help & Symbol Indexing (`DotNetLanguageService`, `ExtensionContracts`)**:
  - Added `Ctrl+.` Lightbulb quick fixes (missing `using` directives, generate constructor from fields, file-scoped namespace conversion, sort & deduplicate `using`s).
  - Added `Ctrl+Shift+Space` Signature Help and solution-wide C# symbol indexing powering **Search Everywhere (`Ctrl+T`)** ([SearchEverywhereWindow.cs](src/Mahakala.App/Views/SearchEverywhereWindow.cs)).
- **Interactive Editor Gutter, Code Folding & Breadcrumbs (`DocumentEditorView.cs`)**:
  - Added `IdeEditorMargin` with clickable Breakpoint dots, `[Fact]`/`[Test]` indicators, and Git diff gutter bars (`+`/`~`/`-`).
  - Added `FoldingManager` brace folding, top Breadcrumb bar, auto-closing brackets/quotes, matching bracket & word occurrence highlighting, `Ctrl+=`/`Ctrl+-`/`Ctrl+0`/`Ctrl+MouseWheel` zoom, line/text utilities (`Ctrl+Shift+K` delete line, `Ctrl+J` join lines, sort/dedupe, trim whitespace, case transforms, tab/space conversion, whitespace markers, 120-column ruler), and Markdown `Ctrl+B`/`Ctrl+I` + word count.
- **Project Scaffolding, ASP.NET Endpoints Explorer & IDE QoL**:
  - Added **New .NET Project / Solution (`Ctrl+Shift+N`)** `dotnet new` template wizard ([NewProjectWindow.cs](src/Mahakala.App/Views/NewProjectWindow.cs)).
  - Added **ASP.NET Core Endpoints Explorer** (`Mahakala.Extensions.EndpointsExplorer`) scanning Minimal APIs and Controller HTTP routes.
  - Enhanced **Solution Explorer** with right-click Build/Clean/Open context menu and **Git Studio** with `Stash` / `Pop` actions.
  - Added persistent **Preferences / Settings (`Ctrl+,`)** ([SettingsService.cs](src/Mahakala.Core/SettingsService.cs), [SettingsWindow.cs](src/Mahakala.App/Views/SettingsWindow.cs)), `File -> Open Recent`, session restore, **Reopen Closed Tab (`Ctrl+Shift+T`)**, **Unsaved Changes Guard**, non-conflicting **AI Auto-Save Sync** (`AutoSaveAiEdits`), drag-and-drop files/folders, and **Zen / Focus Mode (`F11`)**.
- **Release Size Optimization & Documentation**:
  - Stripped `.pdb` debug symbols from Release payloads and enabled `EnableCompressionInSingleFile=true` on `Mahakala.Setup` in `scripts/package-release.ps1`.
  - Stylized `README.md` with tech badges and Mermaid UML architecture diagrams, and added `ROADMAP.md`.

## [0.2.1] - 2026-12-13

### Fixed & Hardened
- **File Explorer Tree Expansion (`FileTreeView.cs`)**: Removed noisy `FileSystemWatcher.Changed` (`LastWrite`) rebuilds and preserved `IsExpanded` folder state across refreshes so expanding subdirectories never retracts back to the root.
- **Cinematic Background Restore (`BackgroundBackdrop.cs`)**: Fixed the backdrop video window becoming see-through after minimizing and restoring/maximizing by pausing/resuming playback cleanly, ignoring minimized/tiny bounds, and re-syncing window bounds & Windows Z-order after restore transitions settle.
- **Antigravity (`agy acp`) Path Persistence & Setup (`AgyAcpClient.cs`, `AntigravityPanel.cs`, `DocumentationWindow.cs`)**: Persisted validated `agy` executable paths in config + `HKCU\Software\Mahakala\Antigravity`, only re-scanning `PATH` if the stored path is missing/invalid; added manual executable path picker + reload in both unconfigured and failure states, a minimizable Sign-In Guide, and matching instructions in `Help -> Documentation...`.
- **Survivable Encrypted Key Storage (`ProviderConfigStore.cs`, `LicenseService.cs`)**: Stored DPAPI-encrypted BYOK API keys in `HKCU\Software\Mahakala\ByokKeys` (with automatic migration from legacy `providers.dat`) alongside `HKCU\Software\Mahakala\License` so both license credentials and API keys survive uninstall, reinstall, and updates.

## [0.2.0] - 2026-12-13

### Added & Improved
- **Solution & Build Workflows (`SolutionWorkspaceService`, `MainWindow`)**:
  - Added `File -> Open Solution / Workspace...` (`Ctrl+Alt+O`) supporting `.slnx`, `.sln`, `.csproj`, `.fsproj`, and `.vbproj` with automatic startup project detection and status-bar indicator.
  - Expanded the **Build** menu (`Build`, `Rebuild`, `Clean`, `Cancel`, `Run Without Debugging` `Ctrl+F5`, `Start Debugging` `F5`, `Stop` `Shift+F5`) and added top-bar quick action buttons (`Build`, `Run`, `Debug`, `Preview`, `Stop`).
- **UI Preview Suite (`AvaloniaPreview`, `WebPreview`, `WpfPreview`, `HotReload`)**:
  - Upgraded **AXAML Live Preview** with auto-refresh, viewport presets (`Desktop`, `Tablet`, `Mobile`, `Responsive Fit`), zoom slider, and workspace `bin/` assembly resolution.
  - Added **Web, Blazor & HTML Live Preview** (`Avalonia.Controls.WebView`) for live `localhost` ASP.NET/Blazor/Vite apps, static HTML, and dark-mode Markdown.
  - Added **WPF Out-of-Process XAML Previewer** (`Mahakala.WpfPreviewer` + `Mahakala.Extensions.WpfPreview`) rendering WPF `.xaml` offscreen on Windows.
  - Added `View -> UI Previews` submenu, `Preview` toolbar button, and smart one-time-per-stack notification prompts when opening `.axaml`, `.xaml`, `.html`, `.razor`, `.cshtml`, `.md`, Web, or MAUI projects.
- **Notification System, Documentation & Shortcuts**:
  - Added `NotificationService`, bottom-right toast overlay, and `NotificationCenterWindow` (`🔔` bell in status bar) wired to Extension Manager, Compiler Resolver, Solution/Build, and global exception safety hooks.
  - Added searchable `Help -> Documentation...` and `Help -> Keyboard Shortcuts...` modals, plus `Ctrl+P` Quick Open, `Ctrl+G` Go to Line, `Ctrl+/` Line Comment, `Ctrl+D` Duplicate Line, and `Alt+Up/Down` Move Line.
- **10 New IDE & Studio Extensions (32 Active Total)**:
  - `SolutionExplorer`, `RoslynRefactor` (complexity/metrics & quick fixes), `NuGetAudit` (`dotnet list package --vulnerable|--outdated|--deprecated`), `LaunchProfiles` (`launchSettings.json` & `dotnet user-secrets`), `CoverageBench` (`XPlat Code Coverage` Cobertura & `[Benchmark]`), `GitBlameDiff`, `PortMonitor`, `DevToolbox`, `DockerStudio`, and `EnvSecrets`.
- **Avalonia 12.2.1 Ecosystem, Responsive Docking & Verbose Build Scripts**:
  - Integrated `Avalonia.Controls.DataGrid`, `Avalonia.Controls.ColorPicker`, and `Avalonia.Controls.WebView`; added automatic bottom-panel expansion when all editor documents close (`IdeDockFactory`).
  - Enhanced `scripts/build.ps1` and `scripts/build.sh` with `-Configuration`, `-SkipTests`, `-SkipBuild`, `-Clean`, `-Restore`, `-Publish`, and `-VerboseLog`.

## [0.1.1] - 2026-12-13

### Added & Improved
- **Help -> About Mahakala (`MainWindow.axaml.cs`)**: Added author attribution (**Abhishek Mitra / indoctrinatedrecluse**), clickable GitHub (`https://github.com/indoctrinatedrecluse/`) and Portfolio (`https://portfolio-flutter-78bcf.web.app/`) links, and full embedded `LICENSE` agreement viewer.
- **In-Editor & Workspace Find & Replace (`DocumentEditorView.cs`, `WorkspaceSearchExtension.cs`)**: Added `Ctrl+F` / `Ctrl+H` / `F3` in-editor Find & Replace bar with Match Case (`Aa`), Whole Word (`W`), Regex (`.*`), match counter, Replace, and Replace All; upgraded Workspace Search with Whole Word matching and `Replace All` across workspace files.
- **Command Palette & Repository Hygiene**: Registered `Find in Active Editor` (`Ctrl+F`), `Find & Replace in Active Editor` (`Ctrl+H`), and all new extension/language commands; added `.gitignore` for clean Git/GitHub Releases.

## [0.1.0] - 2026-12-13

### Added
- **Avalonia 12 + Dock.Avalonia IDE Shell & Cinematic Backdrop**:
  - Multi-tab `AvaloniaEdit` + `TextMateSharp` editor with transparent canvas compositing over hardware-accelerated `LibVLCSharp` looping background video (`mahakala-bg.mp4`) and still-image (`mahakala-bg.png`) fallback.
  - Full menu bar (`File`, `Edit`, `View`, `Build`, `Tools`, `Terminal`, `Help`), unified `CommandRegistry` & `Ctrl+Shift+P` / `F1` Command Palette, interactive `FileTreeView` with `FileSystemWatcher` + Git badges, and multi-profile ConPTY terminal (`PowerShell 7`, `Windows PowerShell`, `Command Prompt`, `Cygwin Bash`, `Git Bash`, `WSL`).
- **Sovereign Licensing & `Licensor` Integration (`LicenseService`, `LicenseWindow`, `LicenseBadgeControl`)**:
  - Integrated `Licensor` REST API (`/api/v1/license/activate`, `/validate`, `/deactivate`) with Windows `MachineGuid` HWID binding, DPAPI-encrypted Windows Registry persistence (`HKCU\Software\Mahakala\License`), 60-day evaluation trial, expiration lockout, `Help -> License...` modal with Reveal/Hide/Remove controls, ascending prestige badges (`TRIAL`, `USER`, `DEV`, `ADMIN`), and root `LICENSE` agreement.
  - Live license gating for UI Studios without reload, while keeping all language packs, syntax highlighting, snippets, Explorer, Terminal, and Build active in Trial mode.
- **20 First-Party Extensions**:
  - **Languages & Toolchains:** Solidity (`solc --standard-json`), .NET & C# (Roslyn completion, hover, go-to-definition, find references, rename, formatting, MSBuild), and Polyglot Language Pack (18+ languages including Rust, Go, Python, TypeScript, JavaScript, C/C++, Zig, Java, Dart, Ruby, PowerShell, Bash, SQL, JSON, YAML, Markdown, XML/AXAML, HTML/CSS).
  - **AI Studios:** BYOK AI Chat (`Microsoft.Extensions.AI` for OpenAI, OpenRouter, DeepSeek, Gemini, Anthropic, Ollama, Custom + DPAPI API Key Manager) and Antigravity (`agy acp` stdio client), both with `@file` context, Markdown parsing, reasoning/tool/summary bubbles, clickable diffs, and workspace-isolated history.
  - **IDE Studios:** Managed .NET Debugger (DAP), Visual Test Explorer (`.trx`), IL & C# Decompiler (`ICSharpCode.Decompiler`), `.NET` Run & Hot Reload, Database & EF Core Studio (`Microsoft.Data.Sqlite`), Live Performance & Memory Profiler, `.NET` Project & CPM Editor, Document Outline, Visual Merge Conflict Resolver, HTTP & REST Client, Snippet Studio, AXAML Live Previewer, Harmonic Duality Visual Studio, Package Finder & Installer (NuGet, npm, PyPI, crates.io), Workspace Search, and Toolchain & SDK Health.
- **Installer, Portable Packaging & Auto-Updater (`Mahakala.Installer`, `UpdateService`, `release.yml`)**:
  - Theme-consistent Avalonia Setup Wizard (`Mahakala.Setup.exe`) with animated Roman numerals, custom install directory, Desktop/Start Menu shortcuts, and launch-after-install.
  - Built-in Auto-Updater checking GitHub Releases on startup and via `Help -> Check for Updates...` with Markdown release notes, live download progress, and temp cleanup.
  - Tag-triggered (`v*`) GitHub Actions release workflow publishing Setup EXE and Portable ZIP.
