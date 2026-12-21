using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUInspect.Core;
using FlaUInspect.Core.Exporters;
using FlaUInspect.Core.Logger;
using FlaUInspect.Models;
using Microsoft.Win32;

namespace FlaUInspect.ViewModels;

public class ProcessViewModel : ObservableObject {

    private readonly AutomationBase _automation;
    private readonly InternalLogger _logger;
    private readonly int _processId;
    private readonly ITreeWalker _treeWalker;
    private readonly IntPtr _windowHandle;
    private ObservableCollection<ElementPatternItem>? _elementPatterns;
    private FocusTrackingMode? _focusTrackingMode;
    private PatternItemsFactory? _patternItemsFactory;
    private AutomationElement? _rootElement;
    private ElementOverlay _trackHighlighterOverlay;
    private readonly System.Windows.Threading.DispatcherTimer _targetAliveTimer;
    private IntPtr _trackedWindowHandle;
    private IntPtr _trackedRootWindowHandle;
    private readonly List<ElementViewModel> _matches = [];
    private int _matchIndex = -1;
    private bool _isHoverSelecting;
    private int _patternReadVersion;
    private readonly Dictionary<int, string> _foreignProcessNames = [];

    public ProcessViewModel(AutomationBase automation, int processId, IntPtr mainWindowHandle, InternalLogger logger) {
        _logger = logger;
        _automation = automation;
        _processId = processId;
        _windowHandle = mainWindowHandle;

        _trackHighlighterOverlay = CreateTrackHighlighterOverlay();
        _targetAliveTimer = new System.Windows.Threading.DispatcherTimer {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _targetAliveTimer.Tick += (_, _) => CheckTargetAlive();
        _targetAliveTimer.Start();

        // Select is not one of the exclusive radio modes: it starts on and runs alongside Hover / Focus / AUTO.
        EnableHighLightSelectionMode = true;
        HoverManager.OwnProcessHit += OnHoverHitOwnProcess;

        WindowTitle = ResolveWindowTitle(processId, mainWindowHandle);

        HoverManager.AddListener(_windowHandle,
                                 x => {
                                     if (EnableHoverMode) {
                                         _isHoverSelecting = true;
                                         try {
                                             ElementToSelectChanged(x);
                                         } finally {
                                             _isHoverSelecting = false;
                                         }
                                     }
                                 });
        HoverManager.Disable(_windowHandle);

        _treeWalker = _automation.TreeWalkerFactory.GetControlViewWalker();

        Elements = [];

        RefreshCommand = new AsyncRelayCommand(async () => await Task.Run(Initialize));
        CaptureSelectedItemCommand = new RelayCommand(_ => {
            if (SelectedItem?.AutomationElement == null) {
                return;
            }
            try {
                using Bitmap capturedImage = SelectedItem.AutomationElement.Capture();
                SaveFileDialog saveDialog = new () {
                    Filter = "Png file (*.png)|*.png"
                };

                if (saveDialog.ShowDialog() == true) {
                    capturedImage.Save(saveDialog.FileName, ImageFormat.Png);
                }
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }
        });

        CurrentElementSaveStateCommand = new RelayCommand(_ => {
            if (SelectedItem?.AutomationElement == null) {
                return;
            }

            try {
                ITreeExporter exporter = new XmlTreeExporter(EnableXPath);
                string exportedTree = exporter.Export(SelectedItem);

                if (ClipboardHelper.TrySetText(exportedTree)) {
                    CopiedNotificationCurrentElementSaveStateRequested?.Invoke();
                }
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }
        });

        ClosingCommand = new RelayCommand(_ => {
            _targetAliveTimer.Stop();
            HoverManager.Disable(_windowHandle);
            HoverManager.RemoveListener(_windowHandle);
            HoverManager.ClearOverlay();
            HoverManager.OwnProcessHit -= OnHoverHitOwnProcess;
            _trackHighlighterOverlay?.Dispose();
            _trackedWindowHandle = IntPtr.Zero;
            _trackedRootWindowHandle = IntPtr.Zero;
            _focusTrackingMode?.Stop();
            _focusTrackingMode = null;
        });

        CopyDetailsToClipboardCommand = new RelayCommand(_ => {
            if (SelectedItem?.AutomationElement == null) {
                return;
            }

            try {
                IElementDetailsExporter detailsExporter = new XmlElementDetailsExporter();
                string details = detailsExporter.Export(ElementPatterns);

                if (ClipboardHelper.TrySetText(details)) {
                    CopiedNotificationRequested?.Invoke();
                }
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }
        });

        ClearRecordingCommand = new RelayCommand(_ => RecordedSteps.Clear());

        ApplySearchCommand = new AsyncRelayCommand(async () => {
            if (IsSearching) return;
            IsSearching = true;
            try {
                await Task.Run(RunSearchOnBackground);
            } finally {
                IsSearching = false;
            }
        });

        NextMatchCommand = new RelayCommand(_ => GoToMatch(+1));
        PreviousMatchCommand = new RelayCommand(_ => GoToMatch(-1));

        CopyAllStepsCommand = new AsyncRelayCommand(() => CopyStepsToClipboardAsync(RecordedSteps, includeTreeHeader: false));

        ClearDialogCaptureCommand = new RelayCommand(_ => DialogCapturedSteps.Clear());
        CopyAllDialogStepsCommand = new AsyncRelayCommand(() => CopyStepsToClipboardAsync(DialogCapturedSteps, includeTreeHeader: true));
        CopyDialogTreeCommand = new RelayCommand(_ => {
            if (DialogCapturedSteps.Count == 0) return;
            ClipboardHelper.TrySetText(StepTreeFormatter.BuildTreeDiagram(DialogCapturedSteps));
        });
        ExportDialogMarkdownCommand = new AsyncRelayCommand(ExportDialogMarkdownAsync);
    }

    /// <summary>
    ///     Fills in any detail snapshot that is still missing on <paramref name="list" /> before copying or exporting.
    /// </summary>
    private async Task EnsurePendingDetailsLoadedAsync(IReadOnlyList<RecordedStep> list) {
        List<RecordedStep> pending = list.Where(step => step.NeedsDetailsLoad).ToList();
        if (pending.Count == 0) {
            return;
        }

        IsPreparingCopy = true;
        try {
            await Task.Run(() => {
                foreach (RecordedStep step in pending) {
                    List<RecordedDetailGroup> groups = step.ReadDetails();
                    System.Windows.Application.Current.Dispatcher.Invoke(() => step.SetDetailGroups(groups));
                }
            });
        } finally {
            IsPreparingCopy = false;
        }
    }

    /// <summary>
    ///     Copies every step, filling in any detail snapshot that is still missing first. Without that pass a step
    ///     whose card the user never opened would be copied without its details, so the clipboard silently held
    ///     less than the panel showed.
    /// </summary>
    private async Task CopyStepsToClipboardAsync(IEnumerable<RecordedStep> steps, bool includeTreeHeader) {
        var list = steps.ToList();
        if (list.Count == 0) return;

        await EnsurePendingDetailsLoadedAsync(list);

        var sb = new StringBuilder();
        if (includeTreeHeader) {
            sb.Append(StepTreeFormatter.BuildTreeDiagram(list));
            sb.AppendLine();
        }
        foreach (RecordedStep step in list) {
            sb.Append(step.BuildSummaryText());
            sb.AppendLine();
        }
        ClipboardHelper.TrySetText(sb.ToString());
    }

    private async Task ExportDialogMarkdownAsync() {
        List<RecordedStep> list = DialogCapturedSteps.ToList();
        if (list.Count == 0) {
            return;
        }

        SaveFileDialog saveDialog = new () {
            Filter = "Markdown file (*.md)|*.md|All files (*.*)|*.*",
            DefaultExt = ".md",
            FileName = WindowCaptureMarkdownExporter.BuildDefaultFileName(list[0])
        };

        if (saveDialog.ShowDialog() != true) {
            return;
        }

        try {
            await EnsurePendingDetailsLoadedAsync(list);
            string markdown = WindowCaptureMarkdownExporter.Export(list, WindowTitle);
            await File.WriteAllTextAsync(saveDialog.FileName, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            StatusText = $"Exported {list.Count} elements to {Path.GetFileName(saveDialog.FileName)}";
            _logger?.LogInformation($"Exported Window capture ({list.Count} elements) to markdown: {saveDialog.FileName}");
        } catch (Exception ex) {
            _logger?.LogError($"ExportDialogMarkdown failed: {ex.Message}");
            StatusText = $"Export failed: {ex.Message}";
        }
    }

    public string? WindowTitle { get; }


    public bool EnableXPath {
        get => GetProperty<bool>();
        set => SetProperty(value);
    }

    public ObservableCollection<ElementViewModel> Elements { get; private set; }
    public ObservableCollection<ElementViewModel>? FlatNodes {
        get => GetProperty<ObservableCollection<ElementViewModel>>();
        private set => SetProperty(value);
    }

    public IEnumerable<ElementPatternItem> ElementPatterns {
        get => _elementPatterns ?? Enumerable.Empty<ElementPatternItem>();
        private set => SetProperty(ref _elementPatterns, value as ObservableCollection<ElementPatternItem>);
    }

    public ElementViewModel? SelectedItem {
        get => GetProperty<ElementViewModel>();
        set {
            if (SetProperty(value)) {
                UpdateSelectionHighlight();
                if (value != null) {
                    int readVersion = Interlocked.Increment(ref _patternReadVersion);
                    Task.Run(() => ReadPatternsForSelectedItem(value.AutomationElement, readVersion));
                }
            }
        }
    }

    public bool EnableHoverMode {
        get => GetProperty<bool>();
        set {
            SetProperty(value);
            SetMode();
        }
    }

    /// <summary>
    ///     Select: highlight the selected element in the target app. An independent toggle (on by default), not part
    ///     of the Hover / Focus radio group, so it does not go through <see cref="SetMode" /> and never restarts focus
    ///     tracking.
    /// </summary>
    public bool EnableHighLightSelectionMode {
        get => GetProperty<bool>();
        set {
            if (SetProperty(value)) {
                UpdateSelectionHighlight();
            }
        }
    }

    public ICommand ClosingCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand CaptureSelectedItemCommand { get; }
    public ICommand CurrentElementSaveStateCommand { get; }
    public ICommand CopyDetailsToClipboardCommand { get; }
    public ICommand ClearRecordingCommand { get; }
    public ICommand CopyAllStepsCommand { get; }
    public ICommand ClearDialogCaptureCommand { get; }
    public ICommand CopyAllDialogStepsCommand { get; }
    public ICommand CopyDialogTreeCommand { get; }
    public ICommand ExportDialogMarkdownCommand { get; }
    public ICommand ApplySearchCommand { get; }
    public ICommand NextMatchCommand { get; }
    public ICommand PreviousMatchCommand { get; }

    public string MatchCountText {
        get => GetProperty<string>() ?? string.Empty;
        private set => SetProperty(value);
    }

    /// <summary>Status line under the tree; set when a hovered / focused element cannot be selected.</summary>
    public string? StatusText {
        get => GetProperty<string>();
        private set => SetProperty(value);
    }

    public bool HasMatches {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    public bool IsSearching {
        get => GetProperty<bool>();
        set => SetProperty(value);
    }

    public bool IsAlwaysOnTop {
        get => GetProperty<bool>();
        set => SetProperty(value);
    }

    public string? SearchText {
        get => GetProperty<string>();
        set => SetProperty(value);
    }

    public SearchScope SearchScope {
        get => GetProperty<SearchScope>();
        set => SetProperty(value);
    }

    public SearchMode SearchMode {
        get => GetProperty<SearchMode>();
        set => SetProperty(value);
    }

    public IReadOnlyList<SearchMode> SearchModes { get; } = new[] {
        SearchMode.Contains,
        SearchMode.Exact,
        SearchMode.StartsWith,
        SearchMode.EndsWith
    };

    public IReadOnlyList<SearchScope> SearchScopes { get; } = new[] {
        SearchScope.Name,
        SearchScope.AutomationId,
        SearchScope.XPath
    };

    public bool IsRecording {
        get => GetProperty<bool>();
        set {
            if (SetProperty(value) && value) {
                IsAutoRecording = false;
                IsDialogCapturing = false;
                IsDialogCapturingWithDetails = false;
            }
        }
    }

    public bool IsAutoRecording {
        get => GetProperty<bool>();
        set {
            bool changed = SetProperty(value);
            if (changed && value) {
                IsRecording = false;
                IsDialogCapturing = false;
                IsDialogCapturingWithDetails = false;
            }
            if (changed) {
                SetMode();
            }
        }
    }

    public bool IsDialogCapturing {
        get => GetProperty<bool>();
        set {
            if (SetProperty(value) && value) {
                IsRecording = false;
                IsAutoRecording = false;
                IsDialogCapturingWithDetails = false;
            }
        }
    }

    /// <summary>
    ///     WIN-detail: same subtree capture as <see cref="IsDialogCapturing" />, but each captured step also gets a
    ///     Details expander that reads its pattern snapshot lazily, the first time the user opens it.
    /// </summary>
    public bool IsDialogCapturingWithDetails {
        get => GetProperty<bool>();
        set {
            if (SetProperty(value) && value) {
                IsRecording = false;
                IsAutoRecording = false;
                IsDialogCapturing = false;
            }
        }
    }

    public bool IsCapturingDialog {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    /// <summary>"142 / 380" while a window capture runs, empty otherwise.</summary>
    public string CaptureProgressText {
        get => GetProperty<string>() ?? string.Empty;
        private set => SetProperty(value);
    }

    /// <summary>True while a copy command is filling in detail snapshots it found missing.</summary>
    public bool IsPreparingCopy {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    public ObservableCollection<RecordedStep> RecordedSteps { get; } = [];
    public ObservableCollection<RecordedStep> DialogCapturedSteps { get; } = [];

    public void RecordElement(ElementViewModel element) {
        AddStep(RecordedSteps, element, withDetails: true);
    }

    private void AddStep(ObservableCollection<RecordedStep> target, ElementViewModel element, bool withDetails) {
        AddStep(target, new RecordedStep(target.Count + 1, element), withDetails);
    }

    /// <summary>
    ///     Appends an already-built step. The <see cref="RecordedStep" /> constructor does several UIA reads
    ///     (sibling index, HelpText), so window capture builds its steps on the background thread and only calls
    ///     this on the UI thread.
    /// </summary>
    private void AddStep(ObservableCollection<RecordedStep> target, RecordedStep step, bool withDetails) {
        step.StepNumber = target.Count + 1;
        step.SupportsDetails = withDetails;
        step.DetailsProvider = () => BuildDetailGroups(step.Element.AutomationElement);
        step.DeleteAction = () => {
            target.Remove(step);
            for (int i = 0; i < target.Count; i++)
                target[i].StepNumber = i + 1;
        };
        target.Add(step);

        // No-ops when the caller already stored a snapshot (window capture reads its details up front).
        if (withDetails) {
            step.EnsureDetailsLoaded();
        }
    }

    /// <summary>
    ///     Reads the same detail groups the Details tab shows. Pure UIA work with no bound-state mutation, so it is
    ///     safe to call from a background thread — which every caller does, because reflecting over every supported
    ///     pattern is slow enough to stall AUTO recording otherwise.
    /// </summary>
    private List<RecordedDetailGroup> BuildDetailGroups(AutomationElement? element) {
        PatternItemsFactory? factory = _patternItemsFactory;
        if (element == null || factory == null) {
            return [];
        }

        try {
            HashSet<PatternId> supportedPatterns = [.. element.GetSupportedPatterns()];
            IDictionary<string, PatternItem[]> patternItems = factory.CreatePatternItemsForElement(element, supportedPatterns);

            return patternItems
                .Where(kvp => kvp.Value.Length > 0)
                .Select(kvp => new RecordedDetailGroup(kvp.Key, kvp.Value))
                .ToList();
        } catch (Exception e) {
            _logger?.LogError($"BuildDetailGroups failed: {e.Message}");
            return [];
        }
    }

    public void CaptureDialogTree(ElementViewModel root) {
        if (root?.AutomationElement == null || IsCapturingDialog) return;

        bool withDetails = IsDialogCapturingWithDetails;
        IsCapturingDialog = true;
        CaptureProgressText = string.Empty;

        Task.Run(() => {
            try {
                var collected = new List<(ElementViewModel Element, int Depth)>();
                var childrenByParent = new Dictionary<ElementViewModel, List<ElementViewModel>>(ReferenceEqualityComparer.Instance);
                CollectSubtree(root, collected, childrenByParent, depth: 0, maxDepth: 50);

                var aidTypes = new Dictionary<string, List<ControlType>>(StringComparer.Ordinal);
                var nameTypes = new Dictionary<string, List<ControlType>>(StringComparer.Ordinal);
                foreach ((ElementViewModel el, _) in collected) {
                    if (!string.IsNullOrEmpty(el.AutomationId)) {
                        if (!aidTypes.TryGetValue(el.AutomationId, out List<ControlType>? list)) {
                            list = [];
                            aidTypes[el.AutomationId] = list;
                        }
                        list.Add(el.ControlType);
                    }
                    if (!string.IsNullOrEmpty(el.Name)) {
                        if (!nameTypes.TryGetValue(el.Name, out List<ControlType>? list)) {
                            list = [];
                            nameTypes[el.Name] = list;
                        }
                        list.Add(el.ControlType);
                    }
                }

                var siblingCache = new XPathSiblingCache(childrenByParent);

                // Everything here -- locators, HelpText and (for WIN+D) the whole detail snapshot -- is read before
                // any step reaches the UI, so the cards arrive complete and Copy All Steps is never partial. The
                // steps are not bound to anything yet, which is what makes SetDetailGroups safe off the UI thread.
                var steps = new List<RecordedStep>(collected.Count);
                for (int i = 0; i < collected.Count; i++) {
                    (ElementViewModel el, int depth) = collected[i];
                    string? aidWarning = FormatDuplicateWarning(el.AutomationId, aidTypes);
                    string? nameWarning = FormatDuplicateWarning(el.Name, nameTypes);
                    var step = new RecordedStep(0, el, depth, siblingCache, aidWarning, nameWarning);
                    if (withDetails) {
                        step.SupportsDetails = true;
                        step.SetDetailGroups(BuildDetailGroups(el.AutomationElement));
                    }
                    steps.Add(step);
                    ReportCaptureProgress(i + 1, collected.Count);
                }

                System.Windows.Application.Current.Dispatcher.Invoke(() => {
                    foreach (RecordedStep step in steps) {
                        AddStep(DialogCapturedSteps, step, withDetails);
                    }
                });
            } catch (Exception ex) {
                _logger?.LogError($"CaptureDialogTree failed: {ex.Message}");
            } finally {
                System.Windows.Application.Current.Dispatcher.Invoke(() => {
                    IsCapturingDialog = false;
                    CaptureProgressText = string.Empty;
                });
            }
        });
    }

    private static string? FormatDuplicateWarning(string value, Dictionary<string, List<ControlType>> occurrences) {
        if (string.IsNullOrEmpty(value)
            || !occurrences.TryGetValue(value, out List<ControlType>? types)
            || types.Count <= 1) {
            return null;
        }

        List<ControlType> distinctTypes = types.Distinct().ToList();
        string typeSummary = distinctTypes.Count <= 4
            ? string.Join(", ", distinctTypes)
            : string.Join(", ", distinctTypes.Take(3)) + ", ...";
        return $"Not unique in subtree (\u00d7{types.Count}: {typeSummary})";
    }

    /// <summary>
    ///     Throttled so a large subtree does not flood the dispatcher with text updates. A WIN+D capture can take
    ///     tens of seconds, so the user needs to see it moving rather than guess whether the app hung.
    /// </summary>
    private void ReportCaptureProgress(int done, int total) {
        if (done != total && done % 10 != 0) {
            return;
        }
        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            new Action(() => CaptureProgressText = $"{done} / {total}"));
    }

    private static void CollectSubtree(
        ElementViewModel node,
        List<(ElementViewModel Element, int Depth)> result,
        Dictionary<ElementViewModel, List<ElementViewModel>> childrenByParent,
        int depth,
        int maxDepth) {
        if (node == null || depth > maxDepth) return;
        result.Add((node, depth));
        if (depth == maxDepth) return;
        List<ElementViewModel> children;
        try {
            children = node.LoadChildren();
        } catch {
            return;
        }
        childrenByParent[node] = children;
        foreach (ElementViewModel c in children) {
            CollectSubtree(c, result, childrenByParent, depth + 1, maxDepth);
        }
    }

    public void CopyElementTreeToClipboard(ElementViewModel elementViewModel) {
        if (elementViewModel?.AutomationElement == null) return;

        try {
            ElementTreeNode node = BuildElementTree(elementViewModel.AutomationElement);
            string json = JsonSerializer.Serialize(node, new JsonSerializerOptions { WriteIndented = true });
            System.Windows.Application.Current.Dispatcher.Invoke(() => ClipboardHelper.TrySetText(json));
        } catch (Exception e) {
            _logger?.LogError(e.ToString());
        }
    }

    private ElementTreeNode BuildElementTree(AutomationElement element, int depth = 0) {
        if (depth > 50)
            return new ElementTreeNode("", "", "", "", []);

        string ct = element.Properties.ControlType.TryGetValue(out ControlType ctVal) ? ctVal.ToString() : "";
        string aid = element.Properties.AutomationId.ValueOrDefault ?? "";
        string name = element.Properties.Name.ValueOrDefault ?? "";
        string cls = element.Properties.ClassName.ValueOrDefault ?? "";

        var children = new List<ElementTreeNode>();
        try {
            ITreeWalker walker = _automation.TreeWalkerFactory.GetRawViewWalker();
            using (CacheRequest.ForceNoCache()) {
                AutomationElement? child = walker.GetFirstChild(element);
                while (child != null) {
                    children.Add(BuildElementTree(child, depth + 1));
                    child = walker.GetNextSibling(child);
                }
            }
        } catch {
            // ignored
        }

        return new ElementTreeNode(ct, aid, name, cls, children);
    }

    private record ElementTreeNode(
        [property: JsonPropertyName("controlType")] string ControlType,
        [property: JsonPropertyName("automationId")] string AutomationId,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("className")] string ClassName,
        [property: JsonPropertyName("children")] List<ElementTreeNode> Children
    );

    public bool EnableFocusTrackingMode {
        get => GetProperty<bool>();
        set {
            SetProperty(value);
            SetMode();
        }
    }

    private static ElementOverlay CreateTrackHighlighterOverlay() {
        return App.FlaUiAppOptions.SelectionOverlay() ?? App.FlaUiAppOptions.DefaultOverlay()!;
    }

    private IntPtr ResolveElementWindowHandle(ElementViewModel item) {
        ElementViewModel? current = item;
        while (current != null) {
            try {
                if (current.AutomationElement != null
                    && current.AutomationElement.Properties.NativeWindowHandle.TryGetValue(out IntPtr hwnd)
                    && hwnd != IntPtr.Zero) {
                    return hwnd;
                }
            } catch {
                // ignored
            }
            current = current.Parent;
        }

        return _windowHandle;
    }

    private void CheckTargetAlive() {
        if (_trackHighlighterOverlay?.IsVisible != true) {
            return;
        }

        if ((_processId > 0 && !HoverManager.IsProcessAlive(_processId))
            || (_windowHandle != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(_windowHandle))
            || (_trackedWindowHandle != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(_trackedWindowHandle))
            || (_trackedRootWindowHandle != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(_trackedRootWindowHandle))) {
            _trackHighlighterOverlay.Dispose();
            _trackedWindowHandle = IntPtr.Zero;
            _trackedRootWindowHandle = IntPtr.Zero;
        }
    }

    private void TrackSelectedItem(ElementViewModel item) {
        if (item.AutomationElement != null) {
            _trackHighlighterOverlay?.Dispose();
            _trackedWindowHandle = IntPtr.Zero;
            _trackedRootWindowHandle = IntPtr.Zero;

            if ((_processId > 0 && !HoverManager.IsProcessAlive(_processId))
                || (_windowHandle != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(_windowHandle))) {
                return;
            }

            IntPtr elementHwnd = ResolveElementWindowHandle(item);
            IntPtr rootHwnd = HoverManager.GetRootWindow(elementHwnd);
            if ((elementHwnd != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(elementHwnd))
                || (rootHwnd != IntPtr.Zero && !HoverManager.IsWindowAliveAndVisible(rootHwnd))) {
                return;
            }

            _trackHighlighterOverlay = CreateTrackHighlighterOverlay();

            try {
                _trackHighlighterOverlay.Show(item.AutomationElement.Properties.BoundingRectangle.Value);
                _trackedWindowHandle = elementHwnd;
                _trackedRootWindowHandle = rootHwnd;
            } catch {
                _trackHighlighterOverlay?.Dispose();
                _trackedWindowHandle = IntPtr.Zero;
                _trackedRootWindowHandle = IntPtr.Zero;
            }
        }
    }

    private void SetMode() {
        HoverManager.Disable(_windowHandle);
        _focusTrackingMode?.Stop();

        // Auto-recording always needs focus tracking, regardless of the radio selection
        if (EnableFocusTrackingMode || IsAutoRecording) {
            _focusTrackingMode?.Start();
        }

        if (EnableHoverMode) {
            HoverManager.SetAutomation(_automation);
            HoverManager.Enable(_windowHandle);
        }

        UpdateSelectionHighlight();
    }

    /// <summary>
    ///     Shows the selection overlay on <see cref="SelectedItem" /> while Select is on. A selection made by Ctrl-hover
    ///     gets none: HoverManager already draws its own overlay there, and the selection overlay stacked on top would
    ///     be what the next hover probe hits.
    /// </summary>
    private void UpdateSelectionHighlight() {
        _trackHighlighterOverlay?.Dispose();
        _trackedWindowHandle = IntPtr.Zero;
        _trackedRootWindowHandle = IntPtr.Zero;

        if (!_isHoverSelecting) {
            HoverManager.ClearOverlay();
        }

        if (EnableHighLightSelectionMode && !_isHoverSelecting && SelectedItem != null) {
            TrackSelectedItem(SelectedItem);
        }
    }

    private void OnHoverHitOwnProcess(System.Drawing.Point screenPoint) {
        if (_trackHighlighterOverlay?.Covers(screenPoint) == true) {
            _trackHighlighterOverlay.Dispose();
        }
    }

    public event Action? CopiedNotificationCurrentElementSaveStateRequested;
    public event Action CopiedNotificationRequested;

    private string ResolveWindowTitle(int processId, IntPtr mainWindowHandle) {
        if (processId == 0) {
            return "Process: [0] 'Desktop'";
        }

        string windowName = "N/A";
        try {
            if (HoverManager.IsProcessAlive(processId)
                && (mainWindowHandle == IntPtr.Zero || HoverManager.IsWindowOpen(mainWindowHandle))) {
                AutomationElement? element = _automation.FromHandle(mainWindowHandle);
                if (element != null && element.Properties.Name.TryGetValue(out string? name) && !string.IsNullOrEmpty(name)) {
                    windowName = name;
                }
            }
        } catch {
            // ignored
        }

        return $"Process: [{processId}] '{windowName}'";
    }

    private bool IsTargetClosed() {
        if (_processId > 0 && !HoverManager.IsProcessAlive(_processId)) {
            return true;
        }

        if (_windowHandle != IntPtr.Zero && !HoverManager.IsWindowOpen(_windowHandle)) {
            return true;
        }

        return false;
    }

    private void HandleTargetClosedOnRefresh() {
        _logger?.LogInformation($"Target app closed (pid {_processId}, hwnd 0x{_windowHandle.ToInt64():X}); closing DOM window and refreshing main window.");

        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) {
            return;
        }

        dispatcher.Invoke(() => {
            System.Windows.Window? domWindow = System.Windows.Application.Current.Windows
                .OfType<System.Windows.Window>()
                .FirstOrDefault(w => ReferenceEquals(w.DataContext, this));
            domWindow?.Close();

            if (System.Windows.Application.Current.MainWindow is Views.StartupWindow startupWindow) {
                startupWindow.Show();
                if (startupWindow.WindowState == WindowState.Minimized) {
                    startupWindow.WindowState = WindowState.Normal;
                }
                startupWindow.Activate();

                if (startupWindow.DataContext is StartupViewModel startupViewModel) {
                    _ = startupViewModel.Init();
                }
            }
        });
    }

    public void Initialize() {
        _logger?.LogInformation($"Load tree (open / Refresh): pid {_processId}, hwnd 0x{_windowHandle.ToInt64():X}");
        if (IsTargetClosed()) {
            HandleTargetClosedOnRefresh();
            return;
        }

        PatternItemsFactory patternItemsFactory = new (_automation);

        AutomationElement? rootElement;
        List<ElementViewModel> topChildren;
        try {
            rootElement = _windowHandle == IntPtr.Zero
                ? _automation.GetDesktop()
                : _automation.FromHandle(_windowHandle);

            if (rootElement == null || (_windowHandle != IntPtr.Zero && !IsAlive(rootElement))) {
                HandleTargetClosedOnRefresh();
                return;
            }

            ElementViewModel desktopViewModel = new (rootElement, null, 0, _logger);
            topChildren = desktopViewModel.LoadChildren();
        } catch (Exception ex) {
            _logger?.LogError($"Initialize UIA load failed: {ex.Message}");
            if (IsTargetClosed() || _windowHandle != IntPtr.Zero) {
                HandleTargetClosedOnRefresh();
            }
            return;
        }

        if (IsTargetClosed()) {
            HandleTargetClosedOnRefresh();
            return;
        }

        FocusTrackingMode newFocusTracker = new (_automation,
            x => {
                if (EnableFocusTrackingMode || IsAutoRecording) {
                    ElementToSelectChanged(x);
                    if (IsAutoRecording && SelectedItem != null) {
                        RecordElement(SelectedItem);
                    }
                }
            });

        System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current.Dispatcher;
        dispatcher.Invoke(() => {
            _patternItemsFactory = patternItemsFactory;
            _rootElement = rootElement;

            _focusTrackingMode?.Stop();
            _focusTrackingMode = newFocusTracker;

            Elements = new ObservableCollection<ElementViewModel>(topChildren);
            EnableHoverMode = false;
            ElementPatterns = GetDefaultPatternList();
            SelectedItem = Elements.Count == 0 ? null : Elements[0];

            OnPropertyChanged(nameof(Elements));
            OnPropertyChanged(nameof(ElementPatterns));
        });
        _logger?.LogInformation($"Load tree done: {topChildren.Count} top-level elements");
    }

    private void RunSearchOnBackground() {
        string? query = SearchText;
        SearchScope scope = SearchScope;
        SearchMode mode = SearchMode;
        bool hasQuery = !string.IsNullOrWhiteSpace(query);
        System.Windows.Threading.Dispatcher dispatcher = System.Windows.Application.Current.Dispatcher;

        if (hasQuery && query!.Length >= 2) {
            List<ElementViewModel> snapshot = dispatcher.Invoke(() => Elements.ToList());
            foreach (ElementViewModel vm in snapshot) {
                ExpandSubtreeForSearchBg(vm, query, scope, mode, maxDepth: 8, currentDepth: 0, dispatcher);
            }
        }

        dispatcher.Invoke(() => {
            _matches.Clear();
            foreach (ElementViewModel vm in Elements) {
                vm.IsMatch = hasQuery && vm.Matches(query!, scope, mode);
                if (vm.IsMatch) _matches.Add(vm);
            }
            if (hasQuery && _matches.Count > 0) {
                _matchIndex = 0;
                SelectedItem = _matches[0];
                HasMatches = true;
                MatchCountText = $"1 / {_matches.Count}";
            } else {
                _matchIndex = -1;
                HasMatches = false;
                MatchCountText = hasQuery ? "0 / 0" : string.Empty;
            }
        });
    }

    private void GoToMatch(int direction) {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex + direction + _matches.Count) % _matches.Count;
        SelectedItem = _matches[_matchIndex];
        MatchCountText = $"{_matchIndex + 1} / {_matches.Count}";
    }

    private void ExpandSubtreeForSearchBg(ElementViewModel vm, string query, SearchScope scope, SearchMode mode, int maxDepth, int currentDepth, System.Windows.Threading.Dispatcher dispatcher) {
        if (currentDepth >= maxDepth || vm.AutomationElement == null) return;

        List<ElementViewModel> children;
        try {
            children = vm.LoadChildren();
        } catch {
            return;
        }
        if (children.Count == 0) return;

        if (!SubtreeContainsMatch(children, query, scope, mode, maxDepth - currentDepth - 1)) return;

        dispatcher.Invoke(() => {
            if (!vm.IsExpanded) {
                vm.IsExpanded = true;
                ExpandElement(vm);
            }
        });

        List<ElementViewModel> directChildren = dispatcher.Invoke(() => {
            List<ElementViewModel> result = [];
            int parentIdx = Elements.IndexOf(vm);
            if (parentIdx < 0) return result;
            for (int i = parentIdx + 1; i < Elements.Count; i++) {
                ElementViewModel cur = Elements[i];
                if (cur.Level <= vm.Level) break;
                if (cur.Level == vm.Level + 1) result.Add(cur);
            }
            return result;
        });

        foreach (ElementViewModel c in directChildren) {
            ExpandSubtreeForSearchBg(c, query, scope, mode, maxDepth, currentDepth + 1, dispatcher);
        }
    }

    private static bool SubtreeContainsMatch(List<ElementViewModel> children, string query, SearchScope scope, SearchMode mode, int remainingDepth) {
        if (remainingDepth < 0) return false;
        foreach (ElementViewModel c in children) {
            if (c.Matches(query, scope, mode)) return true;
            if (remainingDepth == 0) continue;
            try {
                List<ElementViewModel> grand = c.LoadChildren();
                if (SubtreeContainsMatch(grand, query, scope, mode, remainingDepth - 1)) return true;
            } catch {
                // ignored
            }
        }
        return false;
    }

    public void ElementToSelectChanged(AutomationElement? obj, bool forceExpand = false) {
        AutomationElement? requested = obj;

        // The element, then its ancestors up to (not including) the attached root window. Walked whatever process
        // each one reports: content under the attached main window can belong to another pid (a cross-process child
        // window), and stopping at the first foreign pid used to drop such hits without selecting anything.
        List<AutomationElement> chain = [];
        bool reachedRoot = false;

        try {
            while (obj != null) {
                if (obj.Equals(_rootElement)) {
                    reachedRoot = true;
                    break;
                }

                // Break on circular relationship (should not happen?)
                if (chain.Contains(obj)) {
                    break;
                }

                chain.Add(obj);

                if (forceExpand) {
                    break;
                }

                try {
                    obj = _treeWalker.GetParent(obj);
                } catch (Exception ex) {
                    _logger?.LogError($"Exception: {ex.Message}");
                    break;
                }
            }
        } catch (Exception ex) {
            _logger?.LogError($"Exception: {ex.Message}");
        }

        // Under the attached root, and for a node the tree itself expands, the whole chain is selectable. Elsewhere
        // keep the run of attached-process elements nearest the element: the element itself, or its closest ancestor
        // in the attached process (popups and other top-level windows of the process sit directly under the desktop).
        int first = 0;
        int last = chain.Count;
        if (!reachedRoot && !forceExpand) {
            first = chain.FindIndex(e => GetProcessIdOrZero(e) == _processId);
            last = first < 0 ? 0 : first + 1;
            while (first >= 0 && last < chain.Count && GetProcessIdOrZero(chain[last]) == _processId) {
                last++;
            }
            first = Math.Max(first, 0);
        }

        Stack<AutomationElement> pathToRoot = new (chain.GetRange(first, last - first));

        if (requested != null && !forceExpand) {
            int requestedPid = GetProcessIdOrZero(requested);
            if (pathToRoot.Count > 0) {
                StatusText = null;
                if (_processId > 0 && requestedPid != _processId) {
                    _logger?.LogDebug(first == 0
                        ? $"Element of process {requestedPid} is inside the attached main window; selecting it."
                        : $"Element of process {requestedPid} is outside the attached window; selecting its nearest ancestor of process {_processId}: {HoverManager.DescribeElement(chain[first])}");
                }
            } else if (reachedRoot) {
                _logger?.LogDebug("Element is the attached main window itself, which has no node in the tree; nothing selected.");
            } else if (chain.Count > 0) {
                ReportForeignElement(requestedPid);
            }
        }

        if (!forceExpand && pathToRoot.Count > 0) {
            EnsureTopLevelRoot(pathToRoot.Peek());
        }

        IEnumerable<ElementViewModel> viewModels = Elements;
        ElementViewModel? nextElementVm = null;
        ElementViewModel? parentVm = null;
        ElementViewModel? lastFoundVm = null;

        while (pathToRoot.Count > 0) {
            AutomationElement elementOnPath = pathToRoot.Pop();
            nextElementVm = FindElement(viewModels, elementOnPath);

            // If parentVm is already an interactive leaf control (e.g. Button) and elementOnPath is an inner
            // RawView graphic/text part not present in ControlView, keep parentVm selected.
            if (nextElementVm == null && parentVm != null && HoverManager.IsLeafInteractiveControl(parentVm.ControlType)) {
                nextElementVm = parentVm;
                break;
            }

            // Parent was expanded before this element existed (popup/dropdown/floating button appeared later): reload its children.
            if (nextElementVm == null && parentVm is { IsExpanded: true }) {
                CollapseElement(parentVm);
                ExpandElement(parentVm);
                nextElementVm = FindElement(viewModels, elementOnPath);
            }

            // If elementOnPath is a custom RawView control (IsControlElement=false) inside a container parentVm,
            // insert it dynamically under parentVm so it can still be inspected and selected.
            if (nextElementVm == null && parentVm != null) {
                nextElementVm = InsertRawChildElement(parentVm, elementOnPath);
            }

            if (nextElementVm == null) {
                break;
            }

            lastFoundVm = nextElementVm;
            parentVm = nextElementVm;

            if (forceExpand || !nextElementVm.IsExpanded) {
                if (pathToRoot.Count != 0) {
                    nextElementVm.IsExpanded = true;
                }
                ExpandElement(nextElementVm);

                if (forceExpand) {
                    break;
                }
            }
        }

        SelectedItem = nextElementVm ?? lastFoundVm;

        if (_isHoverSelecting) {
            _logger?.LogDebug(SelectedItem == null ? "Hover selected nothing" : $"Hover selected {HoverManager.DescribeElement(SelectedItem.AutomationElement)}");
        }
    }

    private static int GetProcessIdOrZero(AutomationElement element) {
        try {
            return element.Properties.ProcessId.TryGetValue(out int pid) ? pid : 0;
        } catch {
            return 0;
        }
    }

    /// <summary>
    ///     The element and every ancestor belong to other processes, so the tree of the attached process has no node
    ///     for it. Warns once per process in log.txt and says so in the status line on every hit.
    /// </summary>
    private void ReportForeignElement(int pid) {
        if (!_foreignProcessNames.TryGetValue(pid, out string? name)) {
            name = "unknown";
            try {
                using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid);
                name = process.ProcessName;
            } catch {
                // Exited, or no access.
            }

            _foreignProcessNames[pid] = name;
            _logger?.LogWarning($"Ignored element from process {name} ({pid}): inspector is attached to process {_processId}.");
        }

        StatusText = $"Element belongs to {name} ({pid}) - open that process";
    }

    private ElementViewModel? InsertRawChildElement(ElementViewModel parentVm, AutomationElement rawChild) {
        int parentIndex = Elements.IndexOf(parentVm);
        if (parentIndex < 0) {
            return null;
        }

        parentVm.IsExpanded = true;
        ElementViewModel rawVm = new (rawChild, parentVm, parentVm.Level + 1, _logger);
        int insertIndex = parentIndex + 1;
        while (insertIndex < Elements.Count && IsDescendantOf(Elements[insertIndex], parentVm)) {
            insertIndex++;
        }

        Elements.Insert(insertIndex, rawVm);
        return rawVm;
    }

    // Popups, drop-downs and dialogs are separate top-level windows of the process, so they are not under
    // _rootElement and were never loaded into Elements. Add them as extra Level 0 roots (the main window's
    // children are Level 1) so hover / focus / AUTO can select them. Roots whose window is gone are pruned.
    private void EnsureTopLevelRoot(AutomationElement topLevel) {
        if (FindElement(Elements, topLevel) != null) {
            return;
        }

        for (int i = Elements.Count - 1; i >= 0; i--) {
            ElementViewModel root = Elements[i];

            if (root.Level == 0 && root.Parent == null && !IsAlive(root.AutomationElement)) {
                CollapseElement(root);
                Elements.Remove(root);
            }
        }

        Elements.Add(new ElementViewModel(topLevel, null, 0, _logger));
    }

    private static bool IsAlive(AutomationElement? element) {
        if (element == null) {
            return false;
        }

        try {
            return element.Properties.ProcessId.TryGetValue(out _);
        } catch {
            return false;
        }
    }

    private ElementViewModel? FindElement(IEnumerable<ElementViewModel> viewModels, AutomationElement element) {
        return viewModels.FirstOrDefault(el => {
            if (el?.AutomationElement == null) {
                return false;
            }

            try {
                return el.AutomationElement.Equals(element);
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }

            return false;
        });
    }

    private ObservableCollection<ElementPatternItem> GetDefaultPatternList() {
        return new ObservableCollection<ElementPatternItem>(new[] {
                                                                    new ElementPatternItem("Identification", PatternItemsFactory.Identification, true, true),
                                                                    new ElementPatternItem("Details", PatternItemsFactory.Details, true, true),
                                                                    new ElementPatternItem("Pattern Support", PatternItemsFactory.PatternSupport, true, true)
                                                                }
                                                                .Concat(
                                                                    (_automation?.PatternLibrary.AllForCurrentFramework ?? [])
                                                                    .Select(x => {
                                                                        ElementPatternItem patternItem = new (x.Name, x.Name) {
                                                                            IsVisible = true
                                                                        };
                                                                        return patternItem;
                                                                    })));
    }


    /// <summary>
    ///     Runs on a background task, one per selection change — with Ctrl+hover that is every 300 ms, so several can be
    ///     in flight at once and finish out of order. <paramref name="readVersion" /> drops every read that a newer
    ///     selection has superseded; otherwise a slow read for an older element landed last and the Details tab showed
    ///     the wrong element. The UIA reads stay on the background thread; only the result is applied on the UI thread.
    /// </summary>
    private void ReadPatternsForSelectedItem(AutomationElement? selectedItemAutomationElement, int readVersion) {
        if (selectedItemAutomationElement == null || readVersion != Volatile.Read(ref _patternReadVersion)) {
            return;
        }

        PatternItemsFactory? factory = _patternItemsFactory;
        if (factory == null) {
            return;
        }

        HashSet<PatternId> supportedPatterns;
        IDictionary<string, PatternItem[]> patternItemsForElement;
        try {
            supportedPatterns = [.. selectedItemAutomationElement.GetSupportedPatterns()];
            patternItemsForElement = factory.CreatePatternItemsForElement(selectedItemAutomationElement, supportedPatterns);
        } catch (Exception e) {
            _logger?.LogError(e.ToString());
            return;
        }

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => {
            if (readVersion != _patternReadVersion) {
                return;
            }

            foreach (ElementPatternItem elementPattern in ElementPatterns) {
                elementPattern.IsVisible = elementPattern.PatternIdName == PatternItemsFactory.Identification
                                           || elementPattern.PatternIdName == PatternItemsFactory.Details
                                           || elementPattern.PatternIdName == PatternItemsFactory.PatternSupport
                                           || supportedPatterns.Any(x => x.Name.Equals(elementPattern.PatternIdName));


                elementPattern.Children = patternItemsForElement.TryGetValue(elementPattern.PatternIdName, out PatternItem[]? children)
                    ? new ObservableCollection<PatternItem>(children)
                    : [];

                if (!elementPattern.Children.Any()) {
                    elementPattern.IsVisible = false;
                }
            }
        }));
    }

    public void ExpandElement(ElementViewModel sender) {
        List<ElementViewModel> children = sender.LoadChildren();
        children.Reverse();

        int senderIndex = Elements.IndexOf(sender);

        if (senderIndex < 0) {
            return;
        }

        foreach (ElementViewModel child in children) {
            Elements.Insert(senderIndex + 1, child);
        }
    }

    public void CollapseElement(ElementViewModel sender) {
        int senderIndex = Elements.IndexOf(sender);

        if (senderIndex < 0) {
            return;
        }

        var removeCount = 0;

        for (int i = senderIndex + 1; i < Elements.Count; i++) {
            if (IsDescendantOf(Elements[i], sender)) {
                removeCount++;
            } else {
                break;
            }
        }

        for (var i = 0; i < removeCount; i++) {
            Elements.RemoveAt(senderIndex + 1);
        }
    }

    private bool IsDescendantOf(ElementViewModel? node, ElementViewModel? parent) {
        if (node == null || parent == null) {
            return false;
        }
        ElementViewModel? p = node.Parent;

        while (p != null) {
            if (p == parent)
                return true;
            p = p.Parent;
        }
        return false;
    }
}