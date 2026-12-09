using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SlimeHelper
{
    public enum DiffLineKind
    {
        Context,
        Added,
        Removed,
        HunkSeparator
    }

    public sealed record DiffLine(
        DiffLineKind Kind,
        int? OldLineNumber,
        int? NewLineNumber,
        string Text)
    {
        public string Prefix => Kind switch
        {
            DiffLineKind.Added => "+",
            DiffLineKind.Removed => "-",
            DiffLineKind.HunkSeparator => "…",
            _ => " "
        };

        public string LineNumberDisplay => Kind switch
        {
            DiffLineKind.HunkSeparator => "   ⋮",
            DiffLineKind.Added => $"    {NewLineNumber,4}",
            DiffLineKind.Removed => $"{OldLineNumber,4}    ",
            _ => $"{OldLineNumber,4} {NewLineNumber,4}"
        };
    }

    public sealed record FileDiffResult(
        string FilePath,
        int AddedCount,
        int RemovedCount,
        List<DiffLine> Lines)
    {
        public bool HasChanges => AddedCount > 0 || RemovedCount > 0;
        public string SummaryBadge => $"+{AddedCount} / -{RemovedCount}";
    }

    /// <summary>
    /// Zero-dependency LCS line diff engine producing color-ready unified diff hunks
    /// with line numbers and context windowing for code review cards and approval dialogs.
    /// </summary>
    public static class LineDiffEngine
    {
        private const int MaxLcsMatrixCells = 1_500_000;

        public static FileDiffResult ComputeDiff(string filePath, string? oldText, string? newText, int contextLines = 3, int maxOutputLines = 250)
        {
            string[] oldLines = SplitLines(oldText);
            string[] newLines = SplitLines(newText);

            // Trim identical prefix & suffix to shrink DP work
            int prefix = 0;
            while (prefix < oldLines.Length && prefix < newLines.Length &&
                   string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
            {
                prefix++;
            }

            int oldEnd = oldLines.Length - 1;
            int newEnd = newLines.Length - 1;
            while (oldEnd >= prefix && newEnd >= prefix &&
                   string.Equals(oldLines[oldEnd], newLines[newEnd], StringComparison.Ordinal))
            {
                oldEnd--;
                newEnd--;
            }

            var rawDiff = new List<DiffLine>();
            for (int i = 0; i < prefix; i++)
            {
                rawDiff.Add(new DiffLine(DiffLineKind.Context, i + 1, i + 1, oldLines[i]));
            }

            int midOldLen = Math.Max(0, oldEnd - prefix + 1);
            int midNewLen = Math.Max(0, newEnd - prefix + 1);

            if (midOldLen > 0 || midNewLen > 0)
            {
                if ((long)midOldLen * midNewLen <= MaxLcsMatrixCells)
                {
                    AppendLcsMiddle(rawDiff, oldLines, newLines, prefix, midOldLen, midNewLen);
                }
                else
                {
                    // Fallback for massive files: show removed block then added block
                    for (int i = 0; i < midOldLen; i++)
                        rawDiff.Add(new DiffLine(DiffLineKind.Removed, prefix + i + 1, null, oldLines[prefix + i]));
                    for (int j = 0; j < midNewLen; j++)
                        rawDiff.Add(new DiffLine(DiffLineKind.Added, null, prefix + j + 1, newLines[prefix + j]));
                }
            }

            int suffixCount = oldLines.Length - 1 - oldEnd;
            for (int s = 0; s < suffixCount; s++)
            {
                int oIdx = oldEnd + 1 + s;
                int nIdx = newEnd + 1 + s;
                rawDiff.Add(new DiffLine(DiffLineKind.Context, oIdx + 1, nIdx + 1, oldLines[oIdx]));
            }

            int added = rawDiff.Count(l => l.Kind == DiffLineKind.Added);
            int removed = rawDiff.Count(l => l.Kind == DiffLineKind.Removed);

            var windowed = ApplyContextWindow(rawDiff, Math.Max(0, contextLines), maxOutputLines);
            return new FileDiffResult(filePath ?? "", added, removed, windowed);
        }

        public static string FormatPlainDiff(FileDiffResult diff)
        {
            if (diff == null || !diff.HasChanges) return "(no changes)";
            var sb = new StringBuilder();
            sb.AppendLine($"--- {diff.FilePath} ({diff.SummaryBadge}) ---");
            foreach (var line in diff.Lines)
            {
                sb.AppendLine(line.Kind == DiffLineKind.HunkSeparator
                    ? "  ..."
                    : $"{line.Prefix} {line.Text}");
            }
            return sb.ToString().TrimEnd();
        }

        private static void AppendLcsMiddle(
            List<DiffLine> output,
            string[] oldLines,
            string[] newLines,
            int offset,
            int m,
            int n)
        {
            var dp = new int[m + 1, n + 1];
            for (int i = m - 1; i >= 0; i--)
            {
                for (int j = n - 1; j >= 0; j--)
                {
                    dp[i, j] = string.Equals(oldLines[offset + i], newLines[offset + j], StringComparison.Ordinal)
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int oi = 0, nj = 0;
            while (oi < m && nj < n)
            {
                if (string.Equals(oldLines[offset + oi], newLines[offset + nj], StringComparison.Ordinal))
                {
                    output.Add(new DiffLine(DiffLineKind.Context, offset + oi + 1, offset + nj + 1, oldLines[offset + oi]));
                    oi++;
                    nj++;
                }
                else if (dp[oi + 1, nj] >= dp[oi, nj + 1])
                {
                    output.Add(new DiffLine(DiffLineKind.Removed, offset + oi + 1, null, oldLines[offset + oi]));
                    oi++;
                }
                else
                {
                    output.Add(new DiffLine(DiffLineKind.Added, null, offset + nj + 1, newLines[offset + nj]));
                    nj++;
                }
            }

            while (oi < m)
            {
                output.Add(new DiffLine(DiffLineKind.Removed, offset + oi + 1, null, oldLines[offset + oi]));
                oi++;
            }
            while (nj < n)
            {
                output.Add(new DiffLine(DiffLineKind.Added, null, offset + nj + 1, newLines[offset + nj]));
                nj++;
            }
        }

        private static List<DiffLine> ApplyContextWindow(List<DiffLine> raw, int contextLines, int maxOutputLines)
        {
            var keep = new bool[raw.Count];
            for (int i = 0; i < raw.Count; i++)
            {
                if (raw[i].Kind is DiffLineKind.Added or DiffLineKind.Removed)
                {
                    int start = Math.Max(0, i - contextLines);
                    int end = Math.Min(raw.Count - 1, i + contextLines);
                    for (int k = start; k <= end; k++) keep[k] = true;
                }
            }

            var result = new List<DiffLine>();
            bool skipping = false;
            for (int i = 0; i < raw.Count; i++)
            {
                if (keep[i])
                {
                    if (skipping && result.Count > 0)
                    {
                        result.Add(new DiffLine(DiffLineKind.HunkSeparator, null, null, "..."));
                    }
                    skipping = false;
                    result.Add(raw[i]);
                    if (result.Count >= maxOutputLines)
                    {
                        result.Add(new DiffLine(DiffLineKind.HunkSeparator, null, null, "... [diff truncated]"));
                        break;
                    }
                }
                else
                {
                    skipping = true;
                }
            }

            return result;
        }

        private static string[] SplitLines(string? text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }
    }
}
