using System.Text;
using FlaUInspect.ViewModels;

namespace FlaUInspect.Core;

/// <summary>
///     Builds the box-drawing tree summary for Window-captured steps from their pre-order list and
///     <see cref="RecordedStep.TreeDepth" />, handling arbitrary deleted cards cleanly.
/// </summary>
public static class StepTreeFormatter {
    private sealed class TreeNode(RecordedStep step, int depth) {
        public RecordedStep Step { get; } = step;
        public int Depth { get; } = depth;
        public List<TreeNode> Children { get; } = [];
    }

    public static string BuildTreeDiagram(IReadOnlyList<RecordedStep> steps) {
        if (steps.Count == 0) {
            return string.Empty;
        }

        var roots = new List<TreeNode>();
        var stack = new Stack<TreeNode>();

        foreach (RecordedStep step in steps) {
            int depth = step.TreeDepth ?? 0;
            var node = new TreeNode(step, depth);

            while (stack.Count > 0 && stack.Peek().Depth >= depth) {
                stack.Pop();
            }

            // If an intermediate node was deleted, avoid attaching its surviving children under an unrelated earlier sibling.
            if (step.Element != null) {
                while (stack.Count > 0
                       && stack.Peek().Step.Element != null
                       && !IsDescendantOf(step.Element, stack.Peek().Step.Element!)) {
                    stack.Pop();
                }
            }

            if (stack.Count == 0) {
                roots.Add(node);
            } else {
                stack.Peek().Children.Add(node);
            }

            stack.Push(node);
        }

        int maxStepNumber = steps.Max(s => s.StepNumber);
        int numberColWidth = Math.Max(4, $"#{maxStepNumber}".Length + 1);

        var sb = new StringBuilder();
        string countText = steps.Count == 1 ? "1 element" : $"{steps.Count} elements";
        sb.AppendLine($"=== Tree: {steps[0].ShortLabel} ({countText}) ===");

        foreach (TreeNode root in roots) {
            AppendNode(sb, root, string.Empty, isRoot: true, isLast: true, numberColWidth);
        }

        return sb.ToString();
    }

    private static void AppendNode(
        StringBuilder sb,
        TreeNode node,
        string indentPrefix,
        bool isRoot,
        bool isLast,
        int numberColWidth) {
        string numCol = $"#{node.Step.StepNumber}".PadRight(numberColWidth);
        if (isRoot) {
            sb.Append(numCol).AppendLine(node.Step.ShortLabel);
            for (int i = 0; i < node.Children.Count; i++) {
                AppendNode(sb, node.Children[i], string.Empty, isRoot: false, isLast: i == node.Children.Count - 1, numberColWidth);
            }
        } else {
            string connector = isLast ? "└─ " : "├─ ";
            sb.Append(numCol).Append(indentPrefix).Append(connector).AppendLine(node.Step.ShortLabel);
            string childIndent = indentPrefix + (isLast ? "   " : "│  ");
            for (int i = 0; i < node.Children.Count; i++) {
                AppendNode(sb, node.Children[i], childIndent, isRoot: false, isLast: i == node.Children.Count - 1, numberColWidth);
            }
        }
    }

    private static bool IsDescendantOf(ElementViewModel node, ElementViewModel candidateAncestor) {
        ElementViewModel? current = node.Parent;
        while (current != null) {
            if (ReferenceEquals(current, candidateAncestor)) {
                return true;
            }
            current = current.Parent;
        }
        return false;
    }
}
