# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build Commands

```bash
# Restore tools first (Cake build system)
dotnet tool restore

# Build
dotnet cake --target "Build"

# Build and run tests (default target)
dotnet cake --target "Test"

# Full package (build + test + pack)
dotnet cake --target "Package"

# Or use dotnet directly
dotnet build src/FlaUInspect.sln
dotnet run --project src/FlaUInspect
```

The project has four build configurations: `Debug`, `Release`, `UIA2`, `UIA3`. The `UIA2`/`UIA3` configs control which Windows UI Automation backend is compiled in via `#if AUTOMATION_UIA3` / `#elif AUTOMATION_UIA2` preprocessor symbols in `App.xaml.cs`. The executable output is at `src/FlaUInspect/bin/Debug/net8.0-windows10.0.19041.0/FlaUInspect.exe`.

There are no test projects — the `Test` Cake target just runs `dotnet test` and will find nothing.

## Code Style

`.editorconfig` enforces: opening braces on same line (`none`), no newline before `else`/`catch`/`finally`. Nullable reference types and implicit usings are enabled.

## Architecture

### Bootstrap

`App.xaml.cs` starts the DI container, loads `appsettings.json` via `JsonSettingsService<FlaUiAppSettings>`, configures `FlaUiAppOptions` (overlay factory delegates), applies the saved theme, then shows `StartupWindow`. Static accessors `App.Services`, `App.FlaUiAppOptions`, and `App.Logger` are used throughout.

### Two-Window Flow

1. **StartupWindow / StartupViewModel** — user picks a running process (list or mouse-click pick). On confirm, creates a `ProcessWindow` with a `ProcessViewModel` scoped to that process.
2. **ProcessWindow / ProcessViewModel** — the main inspector. When the ProcessWindow closes it calls `ClosingCommand` for cleanup then returns to StartupWindow.

### Element Tree (ProcessWindow)

The tree is a flat `ObservableCollection<ElementViewModel>` displayed in a `ListView` with indent-via-margin, **not** a `TreeView`. Expansion inserts children after the parent in the flat list; collapse removes descendants. `ElementViewModel.Level` drives indentation via `IndentConverter`.

`ElementToSelectChanged(AutomationElement, forceExpand)` is the central selection method — it walks from an element to root, expands ancestors in the flat list, then sets `SelectedItem`.

`ElementViewModel.XPath` is lazy-cached in `_xpathCache` (computed once via `Debug.GetXPathToElement`) because filter and locator code reads it many times per element.

### Initialize / Refresh Threading

`ProcessViewModel.Initialize()` runs from `Task.Run` (called by `StartupWindow.OpenProcessWindow` once, and by `RefreshCommand` thereafter). It is split into two phases:
1. **BG phase** — UIA calls (`GetDesktop` / `FromHandle` / `LoadChildren`) plus constructing a fresh `FocusTrackingMode` instance. Wrapped in try/catch; on failure it logs and returns without mutating UI.
2. **UI phase** (`Application.Current.Dispatcher.Invoke`) — stops the old `_focusTrackingMode` to prevent UIA handler accumulation across Refreshes, then swaps `Elements`, `ElementPatterns`, and `SelectedItem`, and fires `OnPropertyChanged`.

Any future addition to Initialize must respect this split — never touch WPF-bound state from the BG phase.

### Tree Search / Filter

Above the element `ListView` sits a search bar: a `ComboBox` bound to `ProcessViewModel.SearchScope` (`SearchScope` enum: `Name`, `AutomationId`, `XPath`) + a `TextBox` bound to `SearchText` + a clear button (`×`).

Filter does **not** run on every keystroke — only when the user presses Enter (`KeyBinding` → `ApplySearchCommand`) or clicks clear (`ClearSearchCommand`). This is intentional: `ApplySearchFilter` synchronously walks the UIA tree (`LoadChildren` recursion up to `maxDepth: 8`) to expand subtrees that contain matches, which would freeze the UI if triggered on every character.

`ApplySearchFilter` does three things:
1. `ExpandTreeForSearch` — recursively probes children via `LoadChildren` up to depth 8, expanding any branch whose subtree contains a match. Modifies the live `Elements` collection.
2. Sets `IsMatch` on every loaded element (drives a `DataTrigger` for bold + orange highlight).
3. Installs an `ICollectionView.Filter` on `Elements` that keeps an element if it matches, has a matching ancestor, or has a matching descendant in the loaded flat list.

`ElementViewModel.Matches(query, scope)` is case-insensitive `Contains` against one of `Name` / `AutomationId` / `XPath` depending on scope.

**Known limitation:** the filter is bound to the current `Elements` instance. `Initialize` replaces `Elements` wholesale, so Refresh clears the filter — `SearchText` survives in the box but the UI shows the full tree until the user presses Enter again.

### Selection Modes

Hover and Focus are mutually exclusive radio buttons (`SetMode()` runs on every change). **Select is an independent `ToggleButton`, on by default**, that combines with either of them and with AUTO:

| Mode | Kind | Trigger | Mechanism |
|------|------|---------|-----------|
| `EnableHoverMode` | radio | Ctrl + mouse over target app | `HoverManager` (300ms timer, `FromPoint`) |
| `EnableFocusTrackingMode` | radio | Tab/focus in target app | `FocusTrackingMode` (UIA `FocusChangedEvent`) |
| `EnableHighLightSelectionMode` | toggle, default on | any change of `SelectedItem` | `UpdateSelectionHighlight` → `TrackSelectedItem` overlay |

`UpdateSelectionHighlight()` is the single place that decides whether the selection overlay is shown; Select is the only switch for it (Focus/AUTO no longer force it on). The Select setter calls it directly, not `SetMode()`, so toggling Select never restarts focus tracking. Search no longer flips Select on.

> ⚠️ **Select + Hover:** the overlay windows take part in hit testing — UIA `FromPoint` over a highlighted element returns the overlay (inspector process), which `HoverManager` ignores. Two guards keep Select from blocking Hover: a hover-driven selection (`_isHoverSelecting`) clears the selection overlay instead of drawing one, and `HoverManager.OwnProcessHit` lets `ProcessViewModel` dispose the overlay when a Ctrl-hover probe lands on it (`ElementOverlay.Covers`), so the next 300ms tick reaches the real element.

`IsAutoRecording` (AUTO button) starts focus tracking regardless of the radio selection and auto-appends every focused element to `RecordedSteps`.

### Recording Modes (REC / AUTO / WIN / WIN+D) — mutually exclusive

> ⚠️ **Important:** `IsRecording` (REC), `IsAutoRecording` (AUTO), `IsDialogCapturing` (WIN, was DLG), and `IsDialogCapturingWithDetails` (WIN+D) are **mutually exclusive**. Their setters in `ProcessViewModel` force the other three to `false` when one is enabled. Reason: enabling AUTO while REC was on previously caused REC's `Ctrl+Click` to appear broken because AUTO's focus-driven auto-record fired in parallel and the user couldn't tell whose step was being added. Adding a mode means adding it to all the other setters — there is no shared arbiter.

The toolbar button **CLR** was removed — use the **Clear All Steps** button inside the Locator/Window tabs instead. The **DLG** toggle was renamed to **WIN** (and the "Dialog" tab header → "Window") because there is no separate UIA Dialog control type; it captures any window-root subtree.

### Toggle button visual state

> ⚠️ The default WPF `ToggleButton` template has no checked-state visual. `Controls/ToggleButtons.xaml` now defines `Button.Checked.Background/Border/Foreground` (uses `AccentColor`, white text) and an `IsChecked=True` trigger on the template so REC / AUTO / WIN / WIN+D / TOP visibly highlight when active. Any new ribbon toggle must use `RibbonToggleButtonStyle` to inherit this.

### Hover scroll-into-view

`ProcessWindow.TreeOnSelectionChanged` first calls `ListView.ScrollIntoView(selected)` (virtualization-safe), then queues a background-priority `BringIntoView` once the container is realized. The earlier `ContainerFromItem` + `BringIntoView` alone failed silently when the selected element was outside the realized viewport — important for hover/focus tracking that selects deep elements off-screen.

### Recording & Locator Panel

`RecordedSteps` (`ObservableCollection<RecordedStep>`) is populated by:
- **Manual (REC):** `Ctrl+Click` on a tree item → `ProcessViewModel.RecordElement()`
- **Auto (AUTO):** every focus-change callback → `RecordElement(SelectedItem)`
- **Window capture (WIN / WIN+D):** `Ctrl+Click` a window root → `CaptureDialogTree()` enumerates the subtree into `DialogCapturedSteps` (the "Window" tab).

`RecordedStep` computes all locators once in its constructor from the element's `Parent` chain (available because tree expansion sets `ElementViewModel.Parent`). Every card also includes a **`Path :`** breadcrumb from the first `Window` down (`RecordedStep.ElementPath`, formatted via `FormatNodeLabel`).

**Unique XPath (`Core/XPathBuilder.cs`):** walks from the first `Window` down and disambiguates each segment among ControlView siblings of the same `ControlType` in priority order, stopping at the first predicate matching exactly 1 sibling:
1. `@AutomationId`
2. `@AutomationId and @Name`
3. `@Name`
4. No predicate (only when sole sibling of its `ControlType`)

If still ambiguous, appends `[k]` (1-based position among siblings matching the narrowest available predicate; `[1]` is kept whenever >1 sibling of that `ControlType` exists). String literals use `'...'`, `"..."` when containing `'`, or `concat(...)` when containing both. Comparisons use un-normalized `ElementViewModel.RawName` / `RawAutomationId`, and `@Name` is skipped when the raw name contains a newline.

**Sibling lookup performance (`XPathSiblingCache`):**
- Within a WIN/WIN+D capture subtree, `CollectSubtree` builds a `parent -> children` map from `LoadChildren()`, and `XPathSiblingCache` resolves subtree siblings by `ElementViewModel` reference with zero extra UIA calls (and caches segments across shared ancestors).
- For ancestors above the capture root (including Desktop for top-level windows) and for REC/AUTO, each parent level is queried once via `FindAllChildren()` under a `CacheRequest` (`TreeScope.Element`, `AutomationElementMode.Full`, `TreeFilter = IsControlElement == true`) caching `ControlType`, `AutomationId`, `Name`, and `RuntimeId`, matching self by `RuntimeId` before falling back to `AutomationElement.Equals`.

**Window tab tree hierarchy & clipboard:**
- `RecordedStep.TreeDepth` holds depth relative to the capture root for WIN/WIN+D (`null` for REC/AUTO). `RecordedStepTemplate` indents each card 16 px per level via `IndentConverter` (null-safe) and draws a left vertical guide line when `TreeDepth > 0`.
- Card header (`RecordedStep.HeaderText`) is **`Label  |  ControlType  |  "Name"`** for REC/AUTO, and **`#N  Label  |  ControlType  |  "Name"`** for WIN/WIN+D (where `N` is `StepNumber`, updated on delete). `Label` = `"Window Element"` when `ControlType == Window`, else `"Element"`.
- In WIN/WIN+D, `CaptureDialogTree` also counts `AutomationId` / `Name` occurrences across the captured subtree and attaches non-unique warnings (`AutomationIdWarning`, `NameWarning`) on separate lines under each locator so the per-locator Copy buttons still copy clean `By.*(...)` strings.
- `StepTreeFormatter.BuildTreeDiagram` reconstructs a box-drawing (`├─`, `└─`, `│`) tree diagram numbered `#N` from the remaining pre-order steps and their `TreeDepth` (safe after card deletions). The Window tab's **Copy Tree** button (`CopyDialogTreeCommand`) copies only this diagram; **Copy All Steps** (`CopyAllDialogStepsCommand`) prepends it before the cards.
- **Export MD (`Core/Exporters/WindowCaptureMarkdownExporter.cs`):** the Window tab's **Export MD** button (`ExportDialogMarkdownCommand`) prompts with `SaveFileDialog`, fills in any pending details (`EnsurePendingDetailsLoadedAsync`), and writes a UTF-8 `.md` file containing metadata, the fenced tree diagram, per-element locator tables (with non-unique warnings in a separate `Note` column), and collapsible `<details>` blocks for WIN+D detail snapshots.
- `RecordedStep.BuildSummaryText()` remains the single clipboard format used by both the per-step `CopyAllCommand` and the bulk `CopyAllStepsCommand` / `CopyAllDialogStepsCommand` — change card text layout there, not in `ProcessViewModel.CopyStepsToClipboardAsync`.

**HelpText (all modes):** every card shows a `Help    :` row read from `element.Properties.HelpText` in the `RecordedStep` constructor (`"(none)"` when absent). `HasHelpText` gates the row's Copy button. This is the property WIN-captured cards rely on, but REC/AUTO cards get it too.

**Detail snapshot:** `ProcessViewModel.BuildDetailGroups(element)` runs `PatternItemsFactory.CreatePatternItemsForElement` and returns `List<RecordedDetailGroup>` (group name + `PatternItem[]`), stored in `RecordedStep.DetailGroups` and rendered as a "Details" `Expander` in the card with the same groups as the Details tab. It is a *snapshot* — values are frozen at read time, unlike the live Details tab. `BuildDetailGroups` does pure UIA work and mutates no bound state, so it is callable from any thread; every caller uses that.

`RecordedStep.SupportsDetails` (a plain `bool`, set by `AddStep`) decides whether the card shows the expander at all. Two fill paths:

| Path | Used by | When the read happens |
|---|---|---|
| `EnsureDetailsLoaded()` — fire-and-forget `Task.Run`, marshals `SetDetailGroups` back via the dispatcher | REC / AUTO | Right after `AddStep`, because the `Ctrl+Click` / focus callback must return immediately |
| `SetDetailGroups(BuildDetailGroups(...))` called directly on the capture thread | WIN+D | During the capture pass, before the step is ever added to `DialogCapturedSteps` |

> ⚠️ **Details are never lazy.** An earlier WIN+D read its snapshot only when the user expanded a card, which meant *Copy All Steps* emitted details only for the cards that had been opened. Anything that defers the read must also make the copy commands fill in what is missing.

The WIN+D path is safe off the UI thread only because the step is not bound to anything yet — `SetDetailGroups` touches an `ObservableCollection`, so once a step is in `DialogCapturedSteps` it is UI-thread-only.

`CopyStepsToClipboardAsync` (both `CopyAllStepsCommand` and `CopyAllDialogStepsCommand`, now `AsyncRelayCommand`) still re-checks `step.NeedsDetailsLoad` and fills in any gap before building the text — a safety net for steps recorded before `_patternItemsFactory` existed. The per-step `CopyAllCommand` does the same synchronously via `LoadDetailsNow()`.

`IsCapturingDialog` + `CaptureProgressText` ("142 / 380", throttled to every 10th element by `ReportCaptureProgress`) drive the Window tab's progress row; a WIN+D capture of a large window takes tens of seconds and would otherwise look hung. `IsPreparingCopy` shows "reading details ..." during the copy fill-in pass.

> ⚠️ `SupportsDetails` has **no change notification** — `AddStep` assigns it before `target.Add(step)` so the expander's visibility binding sees the final value when the container is realized.

Because the `RecordedStep` constructor reads UIA properties (cached ancestor siblings and HelpText) and must not touch UI-bound state, `CaptureDialogTree` builds all `RecordedStep` instances on the background thread and only calls the `AddStep(target, step, withDetails)` overload inside `Dispatcher.Invoke`.

### Crash / freeze log (`log.txt`)

`Core/Logger/FileLog.cs` appends to `log.txt` **next to FlaUInspect.exe** (`AppContext.BaseDirectory`, which is the exe folder for the single-file release too), falling back to `%LOCALAPPDATA%\FlaUInspect\log.txt` when that folder is not writable. It rolls over to `log.old.txt` above 5 MB. Purpose: testers who unzip a release can send the file back.

- `App.StartFileLog()` (first thing in `OnStartup`) writes a session header (informational version incl. git SHA, exe build time, OS, .NET), hooks `DispatcherUnhandledException` / `AppDomain.UnhandledException` / `TaskScheduler.UnobservedTaskException`, and writes an "exited" line on `Exit`. The handlers **only log** — they do not set `Handled`, so crashes still close the app. A session with no "exited" line was killed or crashed.
- `FileLog.StartUiWatchdog` pings the dispatcher every 2 s and logs when the UI thread does not answer for 5 s, and again when it recovers. A hang leaves no exception, so this is the only trace of a freeze.
- Every `InternalLogger` message (`_logger.LogError(...)` etc.) is mirrored to the file. Breadcrumb `LogInformation` lines mark: process list load start/done, open process window, tree load (open / Refresh) start/done, folder button. A "start" without its "done" pinpoints where something hung.
- `InternalLogger.Log` only calls `string.Format` when there are args, and never lets a `FormatException` escape — callers pass raw exception text, which can contain braces, from inside `catch` blocks.
- Every `FileLog` member swallows its own failures. Keep log strings ASCII (no em dashes) so the file reads correctly in any viewer.

### Stability guards (keep these when touching the code)

- **Clipboard:** never call `Clipboard.SetText` directly — use `ClipboardHelper.TrySetText` (UI thread). `SetText` throws `CLIPBRD_E_CANT_OPEN` whenever another process holds the clipboard (RDP, Teams, clipboard managers); from a button command that closed the app.
- **UIA timeouts:** every new `AutomationBase` goes through `AutomationTimeouts.Apply` (UIA3 only: 2 s connection / 5 s transaction instead of the 20 s default). Caps how long a hung target can freeze the UI-thread UIA calls.
- **`HoverManager` timer** is created with `Application.Current.Dispatcher` explicitly. Its static constructor runs on whatever thread touches the class first — that is a thread-pool thread (`StartupViewModel.Init` → `IsProcessAlive`), and a plain `new DispatcherTimer()` there never ticks, which made Ctrl+hover dead. Any static/background-created `DispatcherTimer` needs the same.
- **`FocusTrackingMode`:** `Start`/`Stop` only set the wanted state and queue `ApplyWantedState` on one serial task chain, so at most one UIA handler exists and a quick Stop after Start can no longer leak it (that leak caused duplicate AUTO steps and focus events after closing). `OnFocusChanged` drops events while not wanted.
- **Details tab:** `ReadPatternsForSelectedItem` carries a `_patternReadVersion`; reads superseded by a newer selection are dropped, and the result is applied on the UI thread via `BeginInvoke`. Without it a slow read for an older hover target overwrote the newer one.
- **Settings:** `JsonSettingsService.Load` falls back to defaults on an unreadable file; `App.CreateOverlayFactory` parses margin/color/mode once and falls back to `DefaultOverlay` on bad values (they used to be parsed inside the factory lambda and threw on every overlay creation).
- **Process list:** `StartupViewModel.Init` is "newest call wins" (`_initVersion`); the constructor sets `IsWindowedOnly` without its setter so startup loads the list once.

### MVVM Base

`ObservableObject` backs all properties via an internal `Dictionary<string, object?>` — no explicit backing fields needed. Use `GetProperty<T>()` / `SetProperty(value)` in property getters/setters. `SetProperty` returns `bool` (changed or not) for side-effect chaining.

Commands are `RelayCommand(Action<object?>)` or `AsyncRelayCommand`.

### Settings & Themes

`FlaUiAppSettings` (saved to `appsettings.json`) holds `Theme` and three `OverlaySettings`. The edit dialog pattern uses `Editable<T>` — an `Original`/`Current` wrapper with `IsDirty`, `Apply()`, and `Reset()`. `App.SetTheme()` swaps `LightTheme.xaml` / `DarkTheme.xaml` into `Application.Resources.MergedDictionaries` at runtime. All colors/brushes in XAML use `{DynamicResource ...Brush}` keys defined in those theme files.

### Overlays

`ElementOverlay` renders a highlight rectangle over a target element using FlaUI's native overlay forms. Three overlay instances exist: hover, selection, pick. Configured via `OverlaySettings` (size, margin, color, Fill/Border mode). Always `Dispose()` before re-creating.

### Patterns / Details Panel

`PatternItemsFactory` reflects all UIA patterns supported by the selected element and produces `PatternItem[]` grouped by `ElementPatternItem`. Special groups `Identification`, `Details`, and `PatternSupport` are always shown; UIA pattern groups are shown only when supported. `PatternItem` can hold an `Action` for executable patterns (invoked off the UI thread from `InvokePatternActionHandler`).

### Copy Element Tree (Feature 3)

Right-click a tree item → "Copy Element Tree". Traverses the subtree via `TreeWalkerFactory.GetRawViewWalker()` (depth-capped at 50) and serializes to indented JSON with `System.Text.Json`. Runs on a background `Task`; clipboard write is marshalled back via `Dispatcher.Invoke`.

### Icon Resources

Icons are path-based SVG-like XAML in `Resources/Icons.xaml`, `RibbonIcons.xaml`, `DetailsIcons.xaml`. Reference them as `{StaticResource SomeIconName}` inside a `<Viewbox><ContentControl Content="..."/></Viewbox>`. New ribbon buttons should follow the existing `RibbonButtonStyle` / `RibbonToggleButtonStyle` pattern.
