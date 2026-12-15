<div align="center">

<img src="src/Mahakala.App/Assets/mahakala.png" alt="Mahakala Logo" width="110" />

# 🔱 MAHAKALA IDE

**A Cross-Platform .NET, Solidity & Polyglot IDE forged in Obsidian & Gold.**

[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-12.2.1-8B44AC?style=for-the-badge)](https://avaloniaui.net/)
[![Roslyn](https://img.shields.io/badge/Roslyn-5.12.0-0078D4?style=for-the-badge&logo=csharp&logoColor=white)](https://github.com/dotnet/roslyn)
[![Solidity](https://img.shields.io/badge/Solidity-solc-363636?style=for-the-badge&logo=solidity&logoColor=white)](https://soliditylang.org/)
[![LibVLCSharp](https://img.shields.io/badge/Backdrop-LibVLCSharp-FF8800?style=for-the-badge)](https://code.videolan.org/videolan/LibVLCSharp)
[![Release](https://img.shields.io/badge/Release-v0.3.0-4EC9B0?style=for-the-badge)](CHANGELOG.md)
[![License](https://img.shields.io/badge/License-Proprietary-D5A65A?style=for-the-badge)](LICENSE)

*Where **Harmonic Duality** unites creation and destruction into a single extensible developer sanctuary.*

</div>

---

## 📜 Brief & Purpose

**Mahakala** is a native, cross-platform IDE built around **Harmonic Duality** — uniting the Hindu and Buddhist traditions of Mahakala in its visual identity while bringing **.NET / C#**, **Solidity**, **polyglot toolchains**, **live UI previews**, and **agentic AI studios** together across **33 modular extensions** in one fast, non-Electron shell.

> See [**CHANGELOG.md**](CHANGELOG.md) for shipped features and [**ROADMAP.md**](ROADMAP.md) for upcoming milestones.

---

## 🛠️ Tech Stack

| Layer | Technologies |
| :--- | :--- |
| **UI & Docking** | `Avalonia UI 12.2.1`, `Dock.Avalonia 12.2.0`, `Avalonia.Controls.DataGrid`, `ColorPicker`, `WebView` |
| **Code Editor** | `AvaloniaEdit 12.0.0`, `TextMateSharp` grammars, `FoldingManager`, breadcrumbs, bracket/occurrence & gutter renderers |
| **Compilers & Analysis** | `Microsoft.CodeAnalysis` (Roslyn `5.12.0`), `MSBuild`, `ICSharpCode.Decompiler`, `solc`, polyglot CLI toolchains |
| **Terminal & VCS** | Windows `ConPTY` / POSIX PTY (`pwsh`, `cmd`, `cygwin`, `git-bash`, `wsl`), `git` (status/graph/stash/blame) & `gh` CLI |
| **AI & Agents** | `Microsoft.Extensions.AI` (BYOK: OpenAI, Gemini, Claude, DeepSeek, OpenRouter, Ollama) & `agy acp` with auto-save sync |
| **Backdrop & Security** | `LibVLCSharp.Avalonia`, Windows DPAPI + `HKCU` Registry vaults (`License`, `ByokKeys`, `Settings`), `Licensor` REST API |
| **Runtime** | `.NET 11` (`net11.0` / `net11.0-windows` for out-of-process WPF XAML rendering) |

---

## 🏗️ Architecture

### High-Level Component Diagram

```mermaid
flowchart TB
    subgraph Shell["🖥️ Mahakala.App (Avalonia 12 + Dock.Avalonia)"]
        MW["MainWindow, Menus & Modals\n(Search Everywhere, Scaffolding, Docs)"]
        ED["DocumentEditorView\n(AvaloniaEdit, Folding, Gutter, Ctrl+.)"]
        TERM["ConPTY TerminalHostView"]
        GIT["Git & GitHub Studio"]
        NOTIF["Notification Toast & Center"]
        BG["BackgroundController\n(LibVLCSharp / Still / Solid)"]
    end

    subgraph Core["⚙️ Mahakala.Core & Contracts"]
        CMD["CommandRegistry"]
        SLN["SolutionWorkspaceService\n(.sln / .slnx / .*proj)"]
        COMP["CompilerResolver"]
        PROC["ProcessRunner"]
        LIC["LicenseService\n(DPAPI + Registry)"]
        UPD["UpdateService\n(GitHub Releases)"]
        SET["SettingsService"]
    end

    subgraph Host["🧩 Mahakala.ExtensionHost"]
        EM["ExtensionManager\n(AssemblyLoadContext Isolation)"]
        CONF["ConflictResolutionEngine"]
    end

    subgraph Ext["📦 33 Modular Extensions"]
        LANG["Language Packs\n(.NET/Roslyn, Solidity, Polyglot)"]
        PREV["UI Previewers\n(AXAML, WebView, WPF Out-of-Proc)"]
        AI["AI Studios\n(BYOK Chat, Antigravity ACP)"]
        STUDIO[".NET & Dev Studios\n(Debugger, Decompiler, NuGet Audit, Endpoints, Docker, ...)"]
    end

    MW --> ED & TERM & GIT & NOTIF & BG
    MW --> CMD & SLN & LIC & UPD & SET
    EM --> CONF
    EM --> LANG & PREV & AI & STUDIO
    EXT_CTX["IWorkspaceHostContext"] <--> MW
    EM --> EXT_CTX
    COMP --> PROC
```

### Extension Host & Capability Lifecycle

```mermaid
sequenceDiagram
    participant App as Mahakala.App
    participant Host as ExtensionManager
    participant Engine as ConflictResolutionEngine
    participant Ext as IMahakalaExtension

    App->>Host: RefreshAsync()
    Host->>Host: Discover & validate extension.json
    Host->>Host: Topological dependency sort
    Host->>Ext: Load in isolated AssemblyLoadContext
    Ext->>Host: Register Language / Build / Service / Panel / Command
    Host->>Engine: TryRegister(claims, overrides)
    alt Conflict Detected
        Engine-->>Host: ConflictReport (Reject / Override)
    else Clean Activation
        Host-->>App: ExtensionManagerSnapshot (Active)
    end
```

---

## ⚖️ License

All rights are reserved under the proprietary license in [**LICENSE**](LICENSE).  
Modification, redistribution, or commercial sale requires prior written permission from **Abhishek Mitra** (`abmitra1999@gmail.com`).

---

<div align="center">

*Made with ❤️ by [**indoctrinatedrecluse**](https://github.com/indoctrinatedrecluse/)*

</div>
