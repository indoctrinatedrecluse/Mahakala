# Mahakala architecture

## Product shape

Mahakala is a desktop IDE host with a small, stable core and a set of first-party extensions. The host owns the workspace, editor shell, extension lifecycle, shared services, and user preferences. Extensions contribute language support and focused tools through explicit extension points.

The POC is a working vertical slice, not a themed product release. It should prove that a file can be opened, edited, analyzed by a language extension, built with a resolved compiler, and have diagnostics and build output reflected in the editor and workspace. The first release keeps the UI restrained. Cinematic backgrounds, custom visual effects, and the full visual theme come later; the POC should leave clear UI styling and rendering seams for them.

## High-level structure

```mermaid
flowchart TB
    User[User]
    Host[Mahakala desktop host<br/>Avalonia]
    Shell[Workspace shell<br/>documents, panels, commands]
    ExtMgr[Extension Manager<br/>catalog, lifecycle, capabilities]
    Conflict[Conflict Resolution Engine]
    Compiler[Compiler Resolution Engine]
    Contracts[Extension contracts and shared services]
    Lang[Language extension<br/>Solidity POC]
    Editor[AvaloniaEdit + TextMate]
    Render[Skia rendering seam]
    Build[Build and diagnostic pipeline]
    Tooling[solc + package / project paths]
    Roslyn[Roslyn / MSBuild integration<br/>.NET project support]

    User --> Host
    Host --> Shell
    Host --> ExtMgr
    Shell --> Editor
    Shell --> Render
    ExtMgr --> Conflict
    ExtMgr --> Compiler
    ExtMgr --> Contracts
    Contracts --> Lang
    Lang --> Build
    Editor --> Build
    Build --> Tooling
    Build --> Roslyn
    Build --> Shell
```

## Core projects and responsibilities

Keep project boundaries aligned with responsibilities. Begin with a few projects; split further when there is a real dependency or testing boundary to protect.

| Area | Responsibility |
| --- | --- |
| `Mahakala.App` | Avalonia entry point, dependency composition, application lifetime, and top-level windows. |
| `Mahakala.Core` | Workspace/document abstractions, commands, diagnostics, settings, and host-facing service interfaces. No Avalonia controls or language-specific compiler APIs. |
| `Mahakala.Extensions.Abstractions` | Versioned contracts that extensions implement and host services they may request. |
| `Mahakala.Extensions` | Extension catalog, discovery, dependency ordering, activation/deactivation, capability registration, conflict checks, and fault handling. |
| `Mahakala.Editor` | AvaloniaEdit document view, TextMate integration, editor commands, and diagnostic/breakpoint rendering hooks. |
| `Mahakala.Language.Solidity` | Solidity language contribution: file types, syntax configuration, diagnostics, compiler invocation/build integration, and Solidity-specific settings. |
| `Mahakala.Build` | Build request model, tool invocation, output parsing, cancellation, and normalized diagnostics. |
| `Mahakala.Platform` | File system, process launching, path handling, and OS integration behind interfaces. |

Roslyn and `MSBuildWorkspace` are used where the opened project is a .NET/C# project and for .NET build/test workflows. Solidity is handled through its language extension and the Solidity compiler toolchain. Both feed the same editor-facing document and diagnostic contracts; Roslyn is not used to parse Solidity.

The initial app may keep some of these responsibilities in fewer assemblies while the contracts and dependency direction are established. Avoid creating empty projects just to match the table.

## Dependency direction

```mermaid
flowchart LR
    App[App / Composition] --> Core[Core]
    App --> ExtHost[Extension Host]
    App --> Editor[Editor]
    ExtHost --> Contracts[Extension Contracts]
    ExtHost --> Core
    Editor --> Core
    Solidity[Solidity Extension] --> Contracts
    Solidity --> Core
    Solidity --> Build[Build Services]
    DotNet[.NET Project Extension] --> Contracts
    DotNet --> Roslyn[Roslyn / MSBuild]
```

Core contracts must not depend on concrete extensions. Extensions depend on the contracts and receive shared services through a restricted context. The app is the composition root: it constructs the host services, loads extensions, and connects registered capabilities to UI and workspace services.

## Workspace and editor flow

1. The workspace opens a file and assigns a stable document identity, URI/path, language id, and content version.
2. The editor binds to the workspace document. AvaloniaEdit owns interactive text editing; document changes are sent back through the workspace document service.
3. The language selector maps file names and project context to an available language extension. TextMate provides token coloring from that extension's grammar/configuration.
4. The extension can provide language services such as completion, hover, symbol navigation, formatting, and diagnostics. These are asynchronous requests keyed by document identity and version.
5. Results with stale document versions are discarded. Diagnostics are normalized in core and rendered through editor markers and the Problems view.
6. Build requests go through the build service. Output is parsed into the same diagnostic model, and build state/output is shown in the shell.

TextMate tokenization and semantic language services are separate. TextMate gives immediate syntax coloring; compiler or language-server diagnostics and symbol data arrive independently and can evolve without replacing the editor control.

## Extension system

The Extension Manager is an application service, not an ordinary UI extension. It owns extension discovery and lifecycle and exposes a manager view to the host. Extensions can contribute capabilities such as:

- language and project support;
- syntax definitions and snippets;
- commands, menus, and key bindings;
- panels and focused UI tools such as Git/GitHub studios;
- dialogs such as the custom file dialog and licensing modal;
- documentation providers and views.

Contributions should use named extension points rather than arbitrary edits to the host visual tree. The host owns global navigation, lifecycle, focus, and modal coordination. The initial POC needs only the extension manager service, one registered Solidity language extension, and enough diagnostics/build UI to demonstrate a full interaction. Other extension categories are future consumers of these contracts.

Each extension descriptor should declare a stable id, display name, version, contract/API compatibility range, capabilities, dependencies, and optional ordering constraints. The manager should expose states such as discovered, validated, active, disabled, and failed, with a useful reason for every rejected or failed activation.

### Conflict Resolution Engine

The conflict engine validates contributions before they become active. It checks overlapping registrations such as duplicate command ids, key chords, language/file associations, syntax scopes, snippet triggers, panel ids, and exclusive application services. Rules must be explicit and contribution types should define their own collision policy.

Resolution should be deterministic and explainable: report both contributors, the conflicting key/scope, the selected policy, and the outcome. Prefer rejecting the ambiguous contribution or disabling the conflicting extension over silently letting load order decide. Any intentional override must be declared, scoped, and visible to the user. This engine prevents registration/rule collisions; it does not decide which compiler parses a document.

### Compiler Resolution Engine

The compiler engine resolves tools and packages requested by language/project extensions. A request describes the language/tool id, supported version range, project context, and required capabilities. Resolution can consider project-local paths, configured paths, installed toolchains, package-manager caches, and explicitly approved downloads as those sources are implemented.

The result is a structured toolchain description: executable/package paths, selected version, source of the resolution, capabilities, and any diagnostics or unresolved requirements. Cache results against project and toolchain state, revalidate when configuration changes, and pass the result to the language/build extension rather than mutating global PATH. Extensions can then invoke the compiler through the shared process/build service.

Compiler resolution is distinct from conflict resolution: one finds usable toolchain inputs, the other arbitrates competing extension contributions. “Parsing overlaps” belongs to explicit language/file ownership and project-context selection rules, not compiler path lookup. If more than one language extension claims a file, the language selector should use declared specificity and project context or report an ambiguity rather than run multiple parsers implicitly.

## Build and language services

Expose a common build request and result model regardless of toolchain. A build request contains project/document context, target, configuration, and cancellation. A result contains exit status, elapsed time, structured output, and normalized diagnostics with source ranges. The UI does not parse compiler-specific text.

The build service launches tools without blocking the UI thread, streams output, supports cancellation, and records the exact resolved toolchain for reproducibility. The Solidity extension supplies the Solidity-specific invocation and output adapter. A .NET project integration supplies Roslyn/MSBuild diagnostics and `dotnet build`/`dotnet test` support. Later language extensions can use the same host services while retaining their own compiler adapters.

## UI and visual direction

Avalonia owns layout and application controls. AvaloniaEdit owns the text editing surface. Skia is a rendering capability for later custom backgrounds, textures, glows, and transitions; it should be introduced behind dedicated controls/renderers so it does not leak into workspace or language logic.

For the POC, prioritize a usable shell: explorer/workspace, editor tabs, editor, problems/build output, and status. Use simple styles and a restrained dark palette. The future cinematic theme can replace the visual layer while keeping commands, documents, panels, and extension contracts intact.

## POC acceptance path

The POC is complete when a user can:

1. Launch the desktop app and open a folder or Solidity file.
2. Edit and save the file in AvaloniaEdit with Solidity syntax coloring.
3. Receive language/build diagnostics in the editor and a shared Problems view.
4. Build using a compiler discovered or configured by the Compiler Resolution Engine, with streamed output and cancellation.
5. See the Solidity support loaded and its capabilities/status through the Extension Manager.
6. Get a clear conflict or ambiguity report if a deliberately conflicting test contribution is registered.

Roslyn/MSBuild support should be exercised with a small .NET project as a separate integration path, proving that the shared editor/build/diagnostic model supports another language/tooling family. It need not be the parser for the Solidity POC.

## Suggested implementation sequence

1. **Host foundation:** core document/diagnostic/build models, service composition, workspace shell, and stable extension contracts.
2. **Extension host:** descriptor validation, discovery of first-party extensions, lifecycle/status, capability registry, and deterministic conflict reports.
3. **Editor loop:** AvaloniaEdit documents, tabs/open/save, TextMate grammar wiring, versioned diagnostics, and Problems presentation.
4. **Compiler loop:** compiler requests and resolution result, process runner/cancellation, Solidity compiler adapter, build output and diagnostics.
5. **Second integration:** Roslyn/MSBuild path for a .NET project to validate shared services.
6. **Polish after proof:** richer extension panels, additional conflict policies, package/tool installation workflows, persistence, and eventually the cinematic theme and Skia effects.

Keep each stage runnable. The first end-to-end path should drive the abstractions: add only extension points needed by the Solidity slice and the near-term tools, then generalize from real collisions and workflows.
