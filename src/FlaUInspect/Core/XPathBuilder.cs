using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUInspect.ViewModels;

namespace FlaUInspect.Core;

internal sealed record XPathSiblingInfo(
    ControlType ControlType,
    string RawAutomationId,
    string RawName,
    int[]? RuntimeId,
    AutomationElement? AutomationElement,
    ElementViewModel? ViewModel);

/// <summary>
///     Caches sibling lists and computed XPath segments across a single capture pass (or a single recorded step).
///     For nodes inside a WIN capture subtree, siblings come directly from the preloaded <c>LoadChildren()</c> map
///     with zero extra UIA calls. For ancestors above the capture root (and for REC/AUTO), each parent level is
///     queried once via <c>FindAllChildren()</c> with a <see cref="CacheRequest" />.
/// </summary>
public sealed class XPathSiblingCache {
    private readonly IReadOnlyDictionary<ElementViewModel, List<ElementViewModel>>? _preloadedChildren;
    private readonly Dictionary<ElementViewModel, IReadOnlyList<XPathSiblingInfo>> _siblingsByParent =
        new (ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ElementViewModel, string> _segmentCache =
        new (ReferenceEqualityComparer.Instance);
    private IReadOnlyList<XPathSiblingInfo>? _nullParentSiblings;
    private bool _nullParentLoaded;

    public XPathSiblingCache(IReadOnlyDictionary<ElementViewModel, List<ElementViewModel>>? preloadedChildren = null) {
        _preloadedChildren = preloadedChildren;
    }

    internal bool TryGetSegment(ElementViewModel node, out string segment) {
        return _segmentCache.TryGetValue(node, out segment!);
    }

    internal void SetSegment(ElementViewModel node, string segment) {
        _segmentCache[node] = segment;
    }

    internal IReadOnlyList<XPathSiblingInfo>? GetSiblings(ElementViewModel node) {
        if (node.Parent != null) {
            if (_siblingsByParent.TryGetValue(node.Parent, out IReadOnlyList<XPathSiblingInfo>? cached)) {
                return cached;
            }

            IReadOnlyList<XPathSiblingInfo> loaded;
            if (_preloadedChildren != null && _preloadedChildren.TryGetValue(node.Parent, out List<ElementViewModel>? children)) {
                loaded = MapViewModels(children);
            } else if (node.Parent.AutomationElement != null) {
                loaded = LoadSiblingsFromUia(node.Parent.AutomationElement);
            } else {
                loaded = [];
            }

            _siblingsByParent[node.Parent] = loaded;
            return loaded;
        }

        // Top-level element with no ElementViewModel parent (e.g., attached main window or top-level popup):
        // resolve its real UIA parent (Desktop) once and cache its children.
        if (!_nullParentLoaded) {
            _nullParentLoaded = true;
            AutomationElement? uiaParent = TryGetUiaParent(node.AutomationElement);
            _nullParentSiblings = uiaParent != null ? LoadSiblingsFromUia(uiaParent) : null;
        }
        return _nullParentSiblings;
    }

    private static List<XPathSiblingInfo> MapViewModels(List<ElementViewModel> children) {
        var result = new List<XPathSiblingInfo>(children.Count);
        foreach (ElementViewModel child in children) {
            result.Add(new XPathSiblingInfo(
                child.ControlType,
                child.RawAutomationId,
                child.RawName,
                RuntimeId: null,
                child.AutomationElement,
                child));
        }
        return result;
    }

    private static AutomationElement? TryGetUiaParent(AutomationElement? element) {
        if (element == null) {
            return null;
        }
        try {
            using (CacheRequest.ForceNoCache()) {
                return element.Automation.TreeWalkerFactory.GetControlViewWalker().GetParent(element);
            }
        } catch {
            return null;
        }
    }

    private static List<XPathSiblingInfo> LoadSiblingsFromUia(AutomationElement parentAe) {
        var result = new List<XPathSiblingInfo>();
        try {
            var props = parentAe.Automation.PropertyLibrary.Element;
            // ControlView filter matches AutomationElementXPathNavigator (which uses GetControlViewWalker).
            // Without TreeFilter, FlaUI's CacheRequest defaults to TrueCondition (RawView), which would
            // include non-control elements and shift positional [k] indices.
            var cacheRequest = new CacheRequest {
                TreeScope = TreeScope.Element,
                AutomationElementMode = AutomationElementMode.Full,
                TreeFilter = new PropertyCondition(props.IsControlElement, true)
            };
            cacheRequest.Add(props.ControlType);
            cacheRequest.Add(props.AutomationId);
            cacheRequest.Add(props.Name);
            cacheRequest.Add(props.RuntimeId);

            using (cacheRequest.Activate()) {
                AutomationElement[] children = parentAe.FindAllChildren();
                foreach (AutomationElement child in children) {
                    ControlType ct = child.Properties.ControlType.TryGetValue(out ControlType ctVal)
                        ? ctVal
                        : ControlType.Custom;
                    string aid = child.Properties.AutomationId.TryGetValue(out string? aidVal) && aidVal != null
                        ? aidVal
                        : string.Empty;
                    string name = child.Properties.Name.TryGetValue(out string? nameVal) && nameVal != null
                        ? nameVal
                        : string.Empty;
                    int[]? runtimeId = child.Properties.RuntimeId.TryGetValue(out int[]? ridVal)
                        ? ridVal
                        : null;
                    result.Add(new XPathSiblingInfo(ct, aid, name, runtimeId, child, ViewModel: null));
                }
            }
        } catch {
            // ignored
        }
        return result;
    }
}

public static class XPathBuilder {
    public static string GenerateXPath(IReadOnlyList<ElementViewModel> path, XPathSiblingCache? cache = null) {
        if (path.Count == 0) {
            return RecordedStep.NoneText;
        }

        XPathSiblingCache effectiveCache = cache ?? new XPathSiblingCache();
        var sb = new StringBuilder();
        foreach (ElementViewModel node in path) {
            sb.Append('/');
            if (!effectiveCache.TryGetSegment(node, out string segment)) {
                segment = BuildSegment(node, effectiveCache);
                effectiveCache.SetSegment(node, segment);
            }
            sb.Append(segment);
        }

        return sb.Length > 0 ? sb.ToString() : RecordedStep.NoneText;
    }

    public static string EscapeXPathLiteral(string value) {
        if (!value.Contains('\'')) {
            return $"'{value}'";
        }
        if (!value.Contains('"')) {
            return $"\"{value}\"";
        }

        string[] parts = value.Split('\'');
        var tokens = new List<string>(parts.Length * 2 - 1);
        for (int i = 0; i < parts.Length; i++) {
            if (parts[i].Length > 0) {
                tokens.Add($"'{parts[i]}'");
            }
            if (i < parts.Length - 1) {
                tokens.Add("\"'\"");
            }
        }
        return $"concat({string.Join(", ", tokens)})";
    }

    private static string BuildSegment(ElementViewModel node, XPathSiblingCache cache) {
        IReadOnlyList<XPathSiblingInfo>? siblings = cache.GetSiblings(node);
        int selfIndex = siblings is { Count: > 0 } ? FindSelfIndex(node, siblings) : -1;

        if (siblings == null || selfIndex < 0) {
            return BuildFallbackSegment(node);
        }

        XPathSiblingInfo self = siblings[selfIndex];
        ControlType targetCt = EffectiveControlType(self.ControlType);
        string ctName = targetCt.ToString();
        string rawId = self.RawAutomationId;
        string rawName = self.RawName;

        var sameType = new List<XPathSiblingInfo>();
        int selfInSameType = -1;
        for (int i = 0; i < siblings.Count; i++) {
            if (EffectiveControlType(siblings[i].ControlType) == targetCt) {
                if (i == selfIndex) {
                    selfInSameType = sameType.Count;
                }
                sameType.Add(siblings[i]);
            }
        }

        bool canUseId = !string.IsNullOrEmpty(rawId) && !ContainsNewline(rawId);
        bool canUseName = !string.IsNullOrEmpty(rawName) && !ContainsNewline(rawName);

        // Priority 1: @AutomationId
        if (canUseId) {
            (int count, _) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawAutomationId, rawId, StringComparison.Ordinal));
            if (count == 1) {
                return $"{ctName}[@AutomationId={EscapeXPathLiteral(rawId)}]";
            }
        }

        // Priority 2: @AutomationId and @Name
        if (canUseId && canUseName) {
            (int count, _) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawAutomationId, rawId, StringComparison.Ordinal)
                     && string.Equals(s.RawName, rawName, StringComparison.Ordinal));
            if (count == 1) {
                return $"{ctName}[@AutomationId={EscapeXPathLiteral(rawId)} and @Name={EscapeXPathLiteral(rawName)}]";
            }
        }

        // Priority 3: @Name
        if (canUseName) {
            (int count, _) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawName, rawName, StringComparison.Ordinal));
            if (count == 1) {
                return $"{ctName}[@Name={EscapeXPathLiteral(rawName)}]";
            }
        }

        // Priority 4: no predicate (only when this is the sole sibling of its ControlType)
        if (sameType.Count == 1) {
            return ctName;
        }

        // Still ambiguous among siblings: disambiguate with [k] among siblings matching the narrowest predicate
        if (canUseId && canUseName) {
            (_, int pos) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawAutomationId, rawId, StringComparison.Ordinal)
                     && string.Equals(s.RawName, rawName, StringComparison.Ordinal));
            return $"{ctName}[@AutomationId={EscapeXPathLiteral(rawId)} and @Name={EscapeXPathLiteral(rawName)}][{pos}]";
        }

        if (canUseId) {
            (_, int pos) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawAutomationId, rawId, StringComparison.Ordinal));
            return $"{ctName}[@AutomationId={EscapeXPathLiteral(rawId)}][{pos}]";
        }

        if (canUseName) {
            (_, int pos) = MatchStats(sameType, selfInSameType,
                s => string.Equals(s.RawName, rawName, StringComparison.Ordinal));
            return $"{ctName}[@Name={EscapeXPathLiteral(rawName)}][{pos}]";
        }

        return $"{ctName}[{selfInSameType + 1}]";
    }

    private static string BuildFallbackSegment(ElementViewModel node) {
        string ctName = EffectiveControlType(node.ControlType).ToString();
        if (!string.IsNullOrEmpty(node.RawAutomationId) && !ContainsNewline(node.RawAutomationId)) {
            return $"{ctName}[@AutomationId={EscapeXPathLiteral(node.RawAutomationId)}]";
        }
        if (!string.IsNullOrEmpty(node.RawName) && !ContainsNewline(node.RawName)) {
            return $"{ctName}[@Name={EscapeXPathLiteral(node.RawName)}]";
        }
        return ctName;
    }

    private static int FindSelfIndex(ElementViewModel node, IReadOnlyList<XPathSiblingInfo> siblings) {
        // Preloaded subtree path: identify by ElementViewModel reference with zero UIA calls.
        for (int i = 0; i < siblings.Count; i++) {
            if (ReferenceEquals(siblings[i].ViewModel, node)) {
                return i;
            }
        }

        if (node.AutomationElement == null) {
            return -1;
        }

        // UIA-loaded sibling path: compare cached RuntimeId first to avoid cross-process Equals calls.
        int[]? targetRuntimeId = TryReadRuntimeId(node.AutomationElement);
        if (targetRuntimeId is { Length: > 0 }) {
            for (int i = 0; i < siblings.Count; i++) {
                int[]? sibRid = siblings[i].RuntimeId;
                if (sibRid is { Length: > 0 } && targetRuntimeId.AsSpan().SequenceEqual(sibRid)) {
                    return i;
                }
            }
        }

        // Fallback to AutomationElement.Equals only when RuntimeId is unavailable or did not match.
        ControlType targetCt = EffectiveControlType(node.ControlType);
        for (int i = 0; i < siblings.Count; i++) {
            AutomationElement? sibAe = siblings[i].AutomationElement;
            if (sibAe == null || EffectiveControlType(siblings[i].ControlType) != targetCt) {
                continue;
            }
            try {
                if (sibAe.Equals(node.AutomationElement)) {
                    return i;
                }
            } catch {
                // ignored
            }
        }

        return -1;
    }

    private static int[]? TryReadRuntimeId(AutomationElement element) {
        try {
            using (CacheRequest.ForceNoCache()) {
                return element.Properties.RuntimeId.TryGetValue(out int[]? rid) ? rid : null;
            }
        } catch {
            return null;
        }
    }

    private static (int Count, int Position) MatchStats(
        List<XPathSiblingInfo> sameType,
        int selfInSameType,
        Func<XPathSiblingInfo, bool> predicate) {
        int count = 0;
        int position = 0;
        for (int i = 0; i < sameType.Count; i++) {
            if (predicate(sameType[i])) {
                count++;
                if (i == selfInSameType) {
                    position = count;
                }
            }
        }
        return (count, position);
    }

    private static ControlType EffectiveControlType(ControlType ct) {
        return ct == ControlType.Unknown ? ControlType.Custom : ct;
    }

    private static bool ContainsNewline(string value) {
        return value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0;
    }
}
