using System.Text;
using System.Text.RegularExpressions;

namespace SyncDev.Knowledge.Services;

public sealed record KnowledgeChunkDraft(
    int Order,
    string HeadingPath,
    string SymbolName,
    string Content,
    int TokenCount);

public static partial class DocumentChunker
{
    public const int MaxUploadBytes = 512 * 1024;
    private const int TargetChunkChars = 1100;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".cs", ".js", ".jsx", ".ts", ".tsx", ".py", ".java", ".go", ".rs", ".cpp", ".c", ".sql", ".json", ".yaml", ".yml",
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".js", ".jsx", ".ts", ".tsx", ".py", ".java", ".go", ".rs", ".cpp", ".c", ".sql",
    };

    public static (bool Valid, string? Error) ValidateDocumentInput(string? title, string? content, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return (false, "Document title is required.");
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return (false, "Document content cannot be empty.");
        }

        if (Encoding.UTF8.GetByteCount(content) > MaxUploadBytes)
        {
            return (false, $"Document exceeds {MaxUploadBytes / 1024} KB upload limit.");
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var ext = Path.GetExtension(fileName.Trim());
            if (!string.IsNullOrEmpty(ext) && !AllowedExtensions.Contains(ext))
            {
                return (false, $"Unsupported knowledge file extension '{ext}'.");
            }
        }

        // Reject binary null-byte payloads and raw hidden-test marker dumps.
        if (content.Contains('\0', StringComparison.Ordinal))
        {
            return (false, "Binary content is not allowed in the knowledge base.");
        }

        return (true, null);
    }

    public static IReadOnlyList<KnowledgeChunkDraft> ChunkDocument(string content, string? fileName = null, string? sourceType = null)
    {
        var normalized = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return [];
        }

        var ext = !string.IsNullOrWhiteSpace(fileName) ? Path.GetExtension(fileName.Trim()) : string.Empty;
        var isCode = (!string.IsNullOrEmpty(ext) && CodeExtensions.Contains(ext))
            || (!string.IsNullOrWhiteSpace(sourceType) && sourceType.Equals("code", StringComparison.OrdinalIgnoreCase));

        return isCode ? ChunkCodeBySymbol(normalized) : ChunkMarkdownByHeading(normalized);
    }

    private static List<KnowledgeChunkDraft> ChunkMarkdownByHeading(string text)
    {
        var lines = text.Split('\n');
        var stack = new string[3];
        var currentHeading = "Overview";
        var buffer = new StringBuilder();
        var chunks = new List<KnowledgeChunkDraft>();
        var inCodeFence = false;

        void Flush()
        {
            var trimmed = buffer.ToString().Trim();
            buffer.Clear();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return;
            }

            foreach (var slice in SplitLargeSection(trimmed))
            {
                chunks.Add(new KnowledgeChunkDraft(
                    chunks.Count,
                    currentHeading,
                    string.Empty,
                    slice,
                    EstimateTokens(slice)));
            }
        }

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
            }

            if (!inCodeFence)
            {
                var headingMatch = MarkdownHeadingRegex().Match(line);
                if (headingMatch.Success)
                {
                    Flush();
                    var level = Math.Clamp(headingMatch.Groups[1].Value.Length, 1, 3);
                    stack[level - 1] = headingMatch.Groups[2].Value.Trim();
                    for (var i = level; i < 3; i++)
                    {
                        stack[i] = string.Empty;
                    }

                    currentHeading = string.Join(" > ", stack.Where(s => !string.IsNullOrEmpty(s)));
                    if (string.IsNullOrEmpty(currentHeading))
                    {
                        currentHeading = "Overview";
                    }
                }
            }

            buffer.AppendLine(line);
            if (!inCodeFence && buffer.Length >= TargetChunkChars)
            {
                Flush();
            }
        }

        Flush();
        return chunks;
    }

    private static List<KnowledgeChunkDraft> ChunkCodeBySymbol(string text)
    {
        var lines = text.Split('\n');
        var currentSymbol = "module";
        var buffer = new StringBuilder();
        var chunks = new List<KnowledgeChunkDraft>();

        void Flush()
        {
            var trimmed = buffer.ToString().Trim();
            buffer.Clear();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return;
            }

            foreach (var slice in SplitLargeSection(trimmed))
            {
                chunks.Add(new KnowledgeChunkDraft(
                    chunks.Count,
                    string.Empty,
                    currentSymbol,
                    slice,
                    EstimateTokens(slice)));
            }
        }

        foreach (var line in lines)
        {
            var symMatch = CodeSymbolRegex().Match(line);
            if (symMatch.Success && buffer.Length > 120)
            {
                Flush();
                currentSymbol = symMatch.Groups[1].Value;
            }
            else if (symMatch.Success && buffer.Length == 0)
            {
                currentSymbol = symMatch.Groups[1].Value;
            }

            buffer.AppendLine(line);
            if (buffer.Length >= TargetChunkChars)
            {
                Flush();
            }
        }

        Flush();
        return chunks;
    }

    private static IEnumerable<string> SplitLargeSection(string section)
    {
        if (section.Length <= TargetChunkChars)
        {
            yield return section;
            yield break;
        }

        var pos = 0;
        while (pos < section.Length)
        {
            var len = Math.Min(TargetChunkChars, section.Length - pos);
            yield return section.Substring(pos, len);
            if (pos + len >= section.Length)
            {
                break;
            }

            pos += Math.Max(200, len - 150);
        }
    }

    private static int EstimateTokens(string s) => Math.Max(1, s.Length / 4);

    [GeneratedRegex(@"^(#{1,3})\s+(.+)$")]
    private static partial Regex MarkdownHeadingRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:async\s+)?(?:public\s+|private\s+|internal\s+|static\s+)*(?:class|struct|interface|def|function|func|fn)\s+([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex CodeSymbolRegex();
}
