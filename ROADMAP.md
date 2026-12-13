# 🗺️ Mahakala Roadmap

Planned future milestones for **Mahakala IDE**. For shipped features and release history, see [**CHANGELOG.md**](CHANGELOG.md).

## 🔮 Planned Milestones

- [ ] **Full `MSBuildWorkspace` Cross-Project Semantic Graph**: Background solution-wide Roslyn compilation with live Solution-wide Error List and `Implement Interface` / `Extract Method` refactorings.
- [ ] **Interactive Inline Debugger Overlays**: Live variable values, Watch expressions, Call Stack tree, and conditional/hit-count breakpoints inside the editor while paused in `netcoredbg`.
- [ ] **Inline Test Gutter Execution**: Clickable `[Fact]` / `[Test]` gutter icons with live pass/fail badges and one-click single-test debug.
- [ ] **Lightweight Native Video Backdrop**: Replace `LibVLCSharp` on Windows with native `MediaFoundation` / DirectComposition to shrink release size by ~100+ MB.
- [ ] **Shared Roslyn Packaging & Multi-OS Releases**: Deduplicate `Microsoft.CodeAnalysis` across extensions and publish native Linux (`.AppImage`/`.tar.gz`) and macOS (`.dmg`) release artifacts in CI.
- [ ] **Extension Marketplace & Remote Containers**: Install third-party `.mhpkg` extensions directly from GitHub/NuGet and attach workspaces to Dev Containers / WSL / SSH hosts.
