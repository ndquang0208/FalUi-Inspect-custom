using System.IO;
using System.Text;
using FlaUInspect.ViewModels;

namespace FlaUInspect.Core.Exporters;

/// <summary>
///     Exports Window-captured steps (<see cref="RecordedStep" />) into a structured Markdown document containing
///     the box-drawing tree diagram, per-element metadata/locators (with non-unique warnings in a separate column),
///     and collapsible detail snapshots when captured with WIN+D.
/// </summary>
public static class WindowCaptureMarkdownExporter {
    public static string Export(
        IReadOnlyList<RecordedStep> steps,
        string? windowTitle = null,
        DateTime? capturedAt = null) {
        if (steps.Count == 0) {
            return string.Empty;
        }

        DateTime timestamp = capturedAt ?? DateTime.Now;
        string rootLabel = steps[0].ShortLabel;
        var sb = new StringBuilder();

        sb.Append("# Window Capture: ").AppendLine(rootLabel);
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(windowTitle)) {
            sb.Append("- **Process**: ").AppendLine(FormatInlineCode(windowTitle));
        }
        sb.Append("- **Captured**: ").AppendLine(timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.Append("- **Elements**: ").Append(steps.Count).AppendLine();
        sb.AppendLine();

        // Tree diagram overview
        string treeDiagram = StepTreeFormatter.BuildTreeDiagram(steps).TrimEnd('\r', '\n');
        string fence = GetSafeFence(treeDiagram);
        sb.AppendLine("## Element Tree");
        sb.AppendLine();
        sb.Append(fence).AppendLine("text");
        sb.AppendLine(treeDiagram);
        sb.AppendLine(fence);
        sb.AppendLine();

        // Detailed per-element sections
        sb.AppendLine("## Elements");
        sb.AppendLine();

        for (int i = 0; i < steps.Count; i++) {
            RecordedStep step = steps[i];
            sb.Append("### ").AppendLine(step.HeaderText);
            sb.AppendLine();
            sb.Append("- **Window**: ").AppendLine(FormatInlineCode(step.WindowLocator));
            sb.Append("- **Dialog**: ").AppendLine(FormatInlineCode(step.DialogLocator));
            sb.Append("- **Path**: ").AppendLine(FormatInlineCode(step.ElementPath));
            sb.Append("- **HelpText**: ").AppendLine(FormatInlineCode(step.HelpText));
            sb.AppendLine();

            bool hasAnyWarning = step.HasAutomationIdWarning || step.HasNameWarning;
            if (hasAnyWarning) {
                sb.AppendLine("| Locator | Value | Note |");
                sb.AppendLine("| --- | --- | --- |");
                sb.Append("| AutomationId | ").Append(FormatTableCode(step.AutomationIdLocator))
                    .Append(" | ").Append(EscapeTableText(step.AutomationIdWarning ?? string.Empty)).AppendLine(" |");
                sb.Append("| Name | ").Append(FormatTableCode(step.NameLocator))
                    .Append(" | ").Append(EscapeTableText(step.NameWarning ?? string.Empty)).AppendLine(" |");
                sb.Append("| XPath | ").Append(FormatTableCode(step.XPathLocator)).AppendLine(" | |");
            } else {
                sb.AppendLine("| Locator | Value |");
                sb.AppendLine("| --- | --- |");
                sb.Append("| AutomationId | ").Append(FormatTableCode(step.AutomationIdLocator)).AppendLine(" |");
                sb.Append("| Name | ").Append(FormatTableCode(step.NameLocator)).AppendLine(" |");
                sb.Append("| XPath | ").Append(FormatTableCode(step.XPathLocator)).AppendLine(" |");
            }

            if (step.DetailGroups.Count > 0) {
                string groupCountText = step.DetailGroups.Count == 1
                    ? "1 group"
                    : $"{step.DetailGroups.Count} groups";
                sb.AppendLine();
                sb.AppendLine("<details>");
                sb.Append("<summary>Details (").Append(groupCountText).AppendLine(")</summary>");
                sb.AppendLine();

                foreach (RecordedDetailGroup group in step.DetailGroups) {
                    sb.Append("#### ").AppendLine(group.Name);
                    sb.AppendLine();
                    sb.AppendLine("| Property | Value |");
                    sb.AppendLine("| --- | --- |");
                    foreach (PatternItem item in group.Items) {
                        sb.Append("| ").Append(EscapeTableText(item.Key))
                            .Append(" | ").Append(FormatTableCode(item.Value ?? string.Empty)).AppendLine(" |");
                    }
                    sb.AppendLine();
                }

                sb.AppendLine("</details>");
            }

            if (i < steps.Count - 1) {
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static string BuildDefaultFileName(RecordedStep rootStep) {
        string raw = string.IsNullOrEmpty(rootStep.Element.Name)
            ? string.IsNullOrEmpty(rootStep.Element.AutomationId)
                ? rootStep.ControlTypeStr
                : $"{rootStep.ControlTypeStr}_{rootStep.Element.AutomationId}"
            : $"{rootStep.ControlTypeStr}_{rootStep.Element.Name}";

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        bool prevUnderscore = false;
        foreach (char ch in raw) {
            bool replace = char.IsWhiteSpace(ch) || Array.IndexOf(invalid, ch) >= 0;
            if (replace) {
                if (!prevUnderscore && sb.Length > 0) {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            } else {
                sb.Append(ch);
                prevUnderscore = false;
            }
        }

        string clean = sb.ToString().Trim('_');
        if (clean.Length > 64) {
            clean = clean[..64].TrimEnd('_');
        }
        return (string.IsNullOrEmpty(clean) ? "window_capture" : clean) + ".md";
    }

    private static string FormatInlineCode(string text) {
        string normalized = NormalizeLineBreaks(text);
        if (normalized.Length == 0) {
            return string.Empty;
        }
        int maxRun = GetLongestBacktickRun(normalized);
        string ticks = new ('`', maxRun + 1);
        bool needsSpacePad = normalized[0] == '`' || normalized[^1] == '`'
                             || (normalized[0] == ' ' && normalized[^1] == ' ' && normalized.Trim().Length > 0);
        return needsSpacePad ? $"{ticks} {normalized} {ticks}" : $"{ticks}{normalized}{ticks}";
    }

    private static string FormatTableCode(string text) {
        // In GFM tables, unescaped '|' splits columns even inside code spans.
        string escaped = NormalizeLineBreaks(text).Replace("|", "\\|");
        return FormatInlineCode(escaped);
    }

    private static string EscapeTableText(string text) {
        return NormalizeLineBreaks(text).Replace("|", "\\|");
    }

    private static string NormalizeLineBreaks(string text) {
        if (string.IsNullOrEmpty(text)) {
            return string.Empty;
        }
        return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
    }

    private static string GetSafeFence(string content) {
        int maxRun = GetLongestBacktickRun(content);
        return new string('`', Math.Max(3, maxRun + 1));
    }

    private static int GetLongestBacktickRun(string text) {
        int max = 0;
        int current = 0;
        foreach (char c in text) {
            if (c == '`') {
                current++;
                if (current > max) {
                    max = current;
                }
            } else {
                current = 0;
            }
        }
        return max;
    }
}
