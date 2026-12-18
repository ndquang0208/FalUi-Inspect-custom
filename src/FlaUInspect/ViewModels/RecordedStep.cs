using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Input;
using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUInspect.Core;
using FlaUInspect.Core.Extensions;

namespace FlaUInspect.ViewModels;

public class RecordedStep : ObservableObject {
    public const string NoneText = "(none)";

    private bool _detailsRequested;

    public RecordedStep(
        int stepNumber,
        ElementViewModel element,
        int? treeDepth = null,
        XPathSiblingCache? siblingCache = null,
        string? automationIdWarning = null,
        string? nameWarning = null) {
        _stepNumber = stepNumber;
        Element = element;
        TreeDepth = treeDepth;

        ControlTypeStr = element.ControlType.ToString();
        ElementName = string.IsNullOrEmpty(element.Name) ? NoneText : element.Name;
        Label = element.ControlType == ControlType.Window ? "Window Element" : "Element";
        ShortLabel = FormatNodeLabel(element);
        HelpText = ReadHelpText(element);

        var ancestors = BuildAncestorChain(element);
        var path = BuildPathFromFirstWindow(element, ancestors);

        WindowLocator = FindLocatorForType(ancestors, ControlType.Window,
            vm => !string.IsNullOrEmpty(vm.AutomationId)
                ? $"Window[@AutomationId='{vm.AutomationId}']"
                : !string.IsNullOrEmpty(vm.Name)
                    ? $"Window[@Name='{vm.Name}']"
                    : "Window");

        // UIA has no separate Dialog control type; treat innermost Window (when >1 exist) as dialog
        DialogLocator = FindDialogLocator(ancestors);
        ElementPath = path.Count > 0
            ? string.Join(" > ", path.Select(FormatNodeLabel))
            : NoneText;

        AutomationIdLocator = string.IsNullOrEmpty(element.AutomationId)
            ? "(none)"
            : $"By.AutomationId(\"{element.AutomationId}\")";

        NameLocator = string.IsNullOrEmpty(element.Name)
            ? "(none)"
            : $"By.Name(\"{element.Name}\")";

        AutomationIdWarning = automationIdWarning;
        NameWarning = nameWarning;

        XPathLocator = XPathBuilder.GenerateXPath(path, siblingCache);

        CopyAutomationIdCommand = new RelayCommand(_ => {
            if (AutomationIdLocator != "(none)")
                ClipboardHelper.TrySetText(AutomationIdLocator);
        });
        CopyNameCommand = new RelayCommand(_ => {
            if (NameLocator != "(none)")
                ClipboardHelper.TrySetText(NameLocator);
        });
        CopyXPathCommand = new RelayCommand(_ => {
            if (!string.IsNullOrEmpty(XPathLocator) && XPathLocator != "(none)")
                ClipboardHelper.TrySetText(XPathLocator);
        });
        CopyHelpTextCommand = new RelayCommand(_ => {
            if (HasHelpText)
                ClipboardHelper.TrySetText(HelpText);
        });
        CopyAllCommand = new RelayCommand(_ => {
            LoadDetailsNow();
            ClipboardHelper.TrySetText(BuildSummaryText());
        });
        DeleteCommand = new RelayCommand(_ => DeleteAction?.Invoke());
    }

    private int _stepNumber;
    public int StepNumber {
        get => _stepNumber;
        set {
            if (SetProperty(ref _stepNumber, value)) {
                OnPropertyChanged(nameof(HeaderText));
            }
        }
    }

    /// <summary>Depth relative to the capture root for WIN / WIN+D steps; null for REC / AUTO.</summary>
    public int? TreeDepth { get; }
    public bool IsIndented => TreeDepth > 0;

    public ElementViewModel Element { get; }
    public string ControlTypeStr { get; }
    public string ElementName { get; }
    public string Label { get; }
    public string ShortLabel { get; }

    public string HeaderText => TreeDepth.HasValue
        ? $"#{StepNumber}  {Label}  |  {ControlTypeStr}  |  \"{ElementName}\""
        : $"{Label}  |  {ControlTypeStr}  |  \"{ElementName}\"";

    public string WindowLocator { get; }
    public string DialogLocator { get; }
    public string ElementPath { get; }
    public string AutomationIdLocator { get; }
    public string NameLocator { get; }
    public string? AutomationIdWarning { get; }
    public bool HasAutomationIdWarning => !string.IsNullOrEmpty(AutomationIdWarning);
    public string? NameWarning { get; }
    public bool HasNameWarning => !string.IsNullOrEmpty(NameWarning);
    public string XPathLocator { get; }

    /// <summary>The UIA HelpText property of the element ("(none)" when the element exposes none).</summary>
    public string HelpText { get; }
    public bool HasHelpText => HelpText != NoneText;

    /// <summary>
    ///     Full detail snapshot, same groups as the Details tab. REC / AUTO fill it in the background right after
    ///     the step is added; WIN+D fills it during the capture pass, before the step ever reaches the UI.
    /// </summary>
    public ObservableCollection<RecordedDetailGroup> DetailGroups { get; } = [];

    /// <summary>
    ///     Whether this step shows a Details expander at all (false for plain WIN). Assign before the step is added
    ///     to a bound collection — it has no change notification.
    /// </summary>
    public bool SupportsDetails { get; set; }

    public bool HasDetails {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    public bool IsLoadingDetails {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    public bool IsDetailsExpanded {
        get => GetProperty<bool>();
        set {
            if (SetProperty(value) && value) {
                EnsureDetailsLoaded();
            }
        }
    }

    /// <summary>True once a snapshot has actually been stored, even an empty one.</summary>
    public bool AreDetailsLoaded {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    /// <summary>A step whose details a copy command still has to fill in before it can emit a complete card.</summary>
    public bool NeedsDetailsLoad => SupportsDetails && !AreDetailsLoaded && DetailsProvider != null;

    /// <summary>
    ///     Set by <c>ProcessViewModel.AddStep</c>. Pure UIA read with no VM state mutation, so it is safe to call
    ///     from any thread — that is what lets a bulk copy fill in lazy steps off the UI thread.
    /// </summary>
    public Func<List<RecordedDetailGroup>>? DetailsProvider { get; set; }

    public Action? DeleteAction { get; set; }

    /// <summary>Reads the snapshot without touching bound state. Callable from a background thread.</summary>
    public List<RecordedDetailGroup> ReadDetails() {
        return DetailsProvider?.Invoke() ?? [];
    }

    /// <summary>
    ///     Kicks off the read in the background, at most once per step. Used by the REC / AUTO path, where the
    ///     recording callback must return immediately. No-ops for a step whose snapshot is already stored.
    /// </summary>
    public void EnsureDetailsLoaded() {
        if (_detailsRequested || !SupportsDetails || DetailsProvider == null) {
            return;
        }
        _detailsRequested = true;
        IsLoadingDetails = true;

        Func<List<RecordedDetailGroup>> provider = DetailsProvider;
        Task.Run(() => {
            List<RecordedDetailGroup> groups = provider();
            System.Windows.Application.Current.Dispatcher.Invoke(() => SetDetailGroups(groups));
        });
    }

    /// <summary>
    ///     Blocking read on the calling (UI) thread, for the per-step Copy All button — copying a card must not
    ///     silently drop its details just because the user never expanded it. One element is cheap enough.
    /// </summary>
    public void LoadDetailsNow() {
        if (!NeedsDetailsLoad) {
            return;
        }
        SetDetailGroups(ReadDetails());
    }

    public ICommand CopyAutomationIdCommand { get; }
    public ICommand CopyNameCommand { get; }
    public ICommand CopyXPathCommand { get; }
    public ICommand CopyHelpTextCommand { get; }
    public ICommand CopyAllCommand { get; }
    public ICommand DeleteCommand { get; }

    /// <summary>Replaces the detail snapshot. Must be called on the UI thread.</summary>
    public void SetDetailGroups(IEnumerable<RecordedDetailGroup> groups) {
        DetailGroups.Clear();
        foreach (RecordedDetailGroup group in groups) {
            DetailGroups.Add(group);
        }
        _detailsRequested = true;
        AreDetailsLoaded = true;
        HasDetails = DetailGroups.Count > 0;
        IsLoadingDetails = false;
    }

    /// <summary>Single source of truth for the clipboard format, used by both per-step and bulk copy.</summary>
    public string BuildSummaryText() {
        var sb = new StringBuilder();
        sb.AppendLine(HeaderText);
        sb.AppendLine($"Window  : {WindowLocator}");
        sb.AppendLine($"Dialog  : {DialogLocator}");
        sb.AppendLine($"Path    : {ElementPath}");
        sb.AppendLine($"HelpText: {HelpText}");
        sb.AppendLine($"[1] AutomationId : {AutomationIdLocator}");
        if (HasAutomationIdWarning) {
            sb.AppendLine($"                   ! {AutomationIdWarning}");
        }
        sb.AppendLine($"[2] Name         : {NameLocator}");
        if (HasNameWarning) {
            sb.AppendLine($"                   ! {NameWarning}");
        }
        sb.AppendLine($"[3] XPath        : {XPathLocator}");

        if (DetailGroups.Count > 0) {
            sb.AppendLine("--- Details ---");
            foreach (RecordedDetailGroup group in DetailGroups) {
                sb.AppendLine($"[{group.Name}]");
                foreach (PatternItem item in group.Items) {
                    sb.AppendLine($"  {item.Key,-28}: {item.Value}");
                }
            }
        }

        return sb.ToString();
    }

    public static string FormatNodeLabel(ElementViewModel node) {
        var sb = new StringBuilder(node.ControlType.ToString());
        if (!string.IsNullOrEmpty(node.Name)) {
            sb.Append(" \"").Append(node.Name).Append('"');
        }
        if (!string.IsNullOrEmpty(node.AutomationId)) {
            sb.Append(" [").Append(node.AutomationId).Append(']');
        }
        return sb.ToString();
    }

    private static string ReadHelpText(ElementViewModel element) {
        if (element.AutomationElement == null) {
            return NoneText;
        }

        try {
            using (CacheRequest.ForceNoCache()) {
                return element.AutomationElement.Properties.HelpText.TryGetValue(out string? help) && !string.IsNullOrWhiteSpace(help)
                    ? help.NormalizeString().Trim()
                    : NoneText;
            }
        } catch {
            return NoneText;
        }
    }

    private static List<ElementViewModel> BuildAncestorChain(ElementViewModel element) {
        var ancestors = new List<ElementViewModel>();
        var current = element.Parent;
        while (current != null) {
            ancestors.Insert(0, current);
            current = current.Parent;
        }
        return ancestors;
    }

    private static string FindLocatorForType(List<ElementViewModel> ancestors, ControlType type, Func<ElementViewModel, string> formatter) {
        var found = ancestors.FirstOrDefault(a => a.ControlType == type);
        return found != null ? formatter(found) : "(none)";
    }

    private static string FindDialogLocator(List<ElementViewModel> ancestors) {
        var windows = ancestors.Where(a => a.ControlType == ControlType.Window).ToList();
        if (windows.Count < 2) return "(none)";
        var dialog = windows[windows.Count - 1];
        return !string.IsNullOrEmpty(dialog.Name)
            ? $"Dialog[@Name='{dialog.Name}']"
            : !string.IsNullOrEmpty(dialog.AutomationId)
                ? $"Dialog[@AutomationId='{dialog.AutomationId}']"
                : "(none)";
    }

    private static List<ElementViewModel> BuildPathFromFirstWindow(ElementViewModel element, List<ElementViewModel> ancestors) {
        var path = new List<ElementViewModel>(ancestors.Count + 1);
        path.AddRange(ancestors);
        path.Add(element);

        int windowIdx = path.FindIndex(vm => vm.ControlType == ControlType.Window);
        if (windowIdx > 0) {
            path.RemoveRange(0, windowIdx);
        }
        return path;
    }
}
