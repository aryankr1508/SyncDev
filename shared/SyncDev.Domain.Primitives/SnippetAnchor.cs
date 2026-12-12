namespace SyncDev.Domain.Primitives;

public sealed record EditHunk(
    string FilePath,
    int StartLine,
    int EndLine,
    string OriginalSnippet,
    string ReplacementSnippet,
    string Reason);

public sealed record HunkApplyResult(
    bool Applied,
    bool IsStale,
    string UpdatedCode,
    int? AnchoredStartLine,
    string? Error);

public static class SnippetAnchor
{
    public static HunkApplyResult TryApplyHunks(string sourceCode, IReadOnlyList<EditHunk> hunks)
    {
        ArgumentNullException.ThrowIfNull(hunks);
        var working = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        int? firstAnchoredLine = null;

        foreach (var hunk in hunks)
        {
            if (string.IsNullOrEmpty(hunk.OriginalSnippet))
            {
                return new HunkApplyResult(false, true, working, null, "Hunk is missing originalSnippet anchor.");
            }

            var target = hunk.OriginalSnippet.Replace("\r\n", "\n", StringComparison.Ordinal);
            var matchIndex = FindBestAnchorIndex(working, target, hunk.StartLine);
            if (matchIndex < 0)
            {
                return new HunkApplyResult(
                    false,
                    true,
                    working,
                    null,
                    "Target snippet has changed since proposal generation and could not be anchored.");
            }

            var anchoredLine = working[..matchIndex].Count(c => c == '\n') + 1;
            firstAnchoredLine ??= anchoredLine;

            var replacement = (hunk.ReplacementSnippet ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
            working = string.Concat(
                working.AsSpan(0, matchIndex),
                replacement,
                working.AsSpan(matchIndex + target.Length));
        }

        return new HunkApplyResult(true, false, working, firstAnchoredLine, null);
    }

    private static int FindBestAnchorIndex(string code, string snippet, int preferredLine)
    {
        var indices = new List<int>();
        var pos = 0;
        while (pos <= code.Length - snippet.Length)
        {
            var found = code.IndexOf(snippet, pos, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            indices.Add(found);
            pos = found + 1;
        }

        if (indices.Count == 0)
        {
            return -1;
        }

        if (indices.Count == 1 || preferredLine <= 0)
        {
            return indices[0];
        }

        // Disambiguate repeated snippets using nearest 1-based line number distance.
        var bestIdx = indices[0];
        var bestDistance = int.MaxValue;
        foreach (var candidateIdx in indices)
        {
            var candidateLine = code[..candidateIdx].Count(c => c == '\n') + 1;
            var distance = Math.Abs(candidateLine - preferredLine);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIdx = candidateIdx;
            }
        }

        return bestIdx;
    }
}
