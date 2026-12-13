# Changelog

All notable changes to **Mahakala** are documented in this file.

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
