# LauncherX

### Project site: https://clickphase.vercel.app/launcherx

## Overview
* LauncherX - Modern app launcher for Windows
* LauncherX is a Windows Program used to conveniently access all of your most-used files, folders, websites.
* LauncherX is compatible with Windows 11 and Windows 10 (down to build 17763 / version 1809).
## Features
* Adding websites, files and folders (including support for dragging and dropping of files and folders from File Explorer)
* Grouping websites, files and folders together
* Light and Dark mode
* Customisable icon sizes
* Customisable header text 
* Ability to reorder items
* Ability to search through your items
* Automatic updates
* Fluent visual appearance that fits Windows 11's design language (Mica backdrop only available on Windows 11, but Acrylic backdrop is available as a fallback on Windows 10)

![Dark Mode](https://github.com/user-attachments/assets/d8d0e25e-b69e-48b7-b360-e94207d5bed5)

![Light Mode](https://github.com/user-attachments/assets/0ab6ad8f-4415-4167-9ffb-4f674a663b88)
## Minimum System Requirements
* Windows 11 and Windows 10 (down to build 17763 / version 1809)
* 300MB of free disk space
## Compiling the code
* To compile LauncherX, clone this repository, then open the LauncherX.sln file in Visual Studio.
* Build all of the projects (including the WinFormsClassLibrary project), then run the "LauncherX (Unpackaged)" build configuration.\
  ![Visual Studio Screenshot](https://github.com/user-attachments/assets/ca206224-71d9-4410-b7c7-e96d9718fe78)
* LauncherX is now based on the WindowsAppSDK framework with WinUI 3, so to view more detailed build instructions, please head here: https://learn.microsoft.com/en-us/windows/apps/get-started/start-here

### Offline build on this machine
`build.ps1` pins the portable .NET SDK, a writable NuGet package folder and TEMP inside the
repo (the user profile is not writable for the toolchain here), then builds:

```powershell
.\build.ps1                     # Debug x64
.\build.ps1 -Configuration Release
.\build.ps1 -Target Rebuild -Run
```

`nuget.config` points at the offline package feed `G:\4.Pishniyaz\02-NuGet-Packages`; both that
path and the SDK path in `build.ps1` must be updated if the prerequisites move again.

### Diagnostics
Set `LAUNCHERX_DIAG=1` before launching to get a startup/motion report in
`%APPDATA%\LauncherX\logs\startup.log` (and `<app>\diag\startup.log` when %APPDATA% is not
writable). It records the resolved data paths, every skipped item (null/JSON/icon failures),
drag preview/commit events and folder open/close animations — the cases that used to fail
silently.

### Motion architecture (drag & drop)
`Classes/Motion.cs` is the single source of truth for the rhythm (`TapMs` / `QuickMs` / `MoveMs` /
`SurfaceMs`), the storyboard helpers used outside the drag, and the **spring engine** that drives
everything inside it:

* `Motion.StepSpring` is a damped-spring integrator (semi-implicit Euler, sub-stepped).
* `Motion.SpringShiftTo(element, x, y, omega, zeta, delayMs)` glides a card container from its
  **current position and velocity** to the target, so a re-target mid-flight bends the path and an
  interrupted reflow settles instead of restarting. One `CompositionTarget.Rendering` subscription
  ticks every re-flowing card; a card can be held back for a beat (`delayMs`) — that is the
  reflow **wave**.
* Constants: card reflow `ω=24, ζ=0.78`, wave `14 ms` per slot capped at 4 slots, deck follow
  `τ=12 ms`, tilt spring `ω=15, ζ=0.58` (`-2.2°` hold, `+0.012°/px·s`, clamp `±6.5°`), lift spring
  `ω=22, ζ=0.55` (`0.88 → 1.065`, `1.03` over a folder), trail `12 ms` per stack depth (max
  `24 px`), landing `ω=24, ζ=0.66` (~4 % overshoot).
* The design notes (with the full phase table) live in `preview/drag-drop-motion-notes.md`; an
  interactive HTML twin (live vs. "classic" motion, tuning sliders) is
  `preview/drag-drop-motion.html`.

The drag gesture is **custom**, not the ListView's built-in reorder:
* Windows blocks the app's UI thread for the entire duration of a native drag loop (dispatcher
  timers, `CompositionTarget.Rendering` and background callbacks all stop), so a XAML drag
  visual gets one pointer sample and then freezes. That was the "the icon locks and does not
  follow the mouse" bug.
* The session is pointer-driven and long-press gated (`MainWindow.DragSession.cs`,
  `Classes/GlobalMouseHook.cs`): the deck follows the cursor, the neighbours re-flow live
  (`SlotMotion.ShiftToOrder` — translation only, the collection is never mutated mid-gesture),
  and the drop commits the order once, glides every card home with the card spring and lands the
  deck on the new slot (`DragGhostLayer.PlayLandAsync` → spring + slight overshoot) while the real
  card takes over with a settle pop (`Motion.SettlePop`).
* The drop target is a dashed **socket pad per slot** (`DragGhostLayer.SetInsertion`), which
  glides between slots and breathes — not a thin bar.
* Dropping onto a folder **collects** the deck into the card: the arc into the folder, the
  folder's gulp (squash & stretch, `PlayGroupLandingPulse`) and the card count update. While the
  pointer rests on a folder the drop preview is suspended (the folder is tested at its natural
  slot, so the gap cannot push it away from under the cursor) and a breathing halo ring is drawn
  over the deck. Dropping on a card's centre still opens the "create a folder" dialog;
  ESC/right-click returns the deck home with the landing spring.
* Folder cards expand from their own rectangle and shrink back into it on close (FLIP in
  `GridViewTileGroup.AnimateGroupDialogOpen` / `AnimateGroupDialogCloseAsync`).

Offline build note: `build.ps1` and `nuget.config` point at the prerequisite kit under
`G:\2.Pishniyaz` (portable SDK `01-DotNet-SDK`, offline feed `02-NuGet-Packages`).

### GitHub Actions build & release
`.github/workflows/release.yml` builds the launcher for every architecture the upstream releases
ship — **x86, x64 and arm64** — on `windows-latest` with the .NET 10 SDK (self-contained publish,
no trimming), wraps each output with Inno Setup (`Setup/LauncherX.iss`) into
`LauncherX_<version>_<arch>_Setup.exe` and publishes the three installers as a GitHub Release.

* Every push to `master` (or a manual *Run workflow*) creates/updates the release tagged
  `v<version>` (version is read from `LauncherXWinUI.csproj`, currently `4.0.0` → `v4.0.0`).
* Pushing a `v*` tag builds and attaches the installers to that tag's release.

`build.ps1`, `nuget.config` and `Directory.Build.targets` are local to this machine (they point at
the offline prerequisite kit) and are git-ignored; CI restores packages from nuget.org instead.

## Privacy Policy
* LauncherX's privacy policy can be viewed here: [PRIVACYPOLICY.md](https://github.com/Apollo199999999/LauncherX/blob/master/PRIVACYPOLICY.md)
## Licensing
* LauncherX is licensed under the MIT License. To view the license, visit [LICENSE.TXT](https://github.com/Apollo199999999/LauncherX/blob/master/LICENSE.txt)
* LauncherX incorporates material from third parties. You can view their respective licenses here: [NOTICE.TXT](https://github.com/Apollo199999999/LauncherX/blob/master/NOTICE.txt)

Copyright © 2020-present ClickPhase
