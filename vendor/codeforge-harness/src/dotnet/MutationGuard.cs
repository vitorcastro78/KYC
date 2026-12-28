using System.Text.RegularExpressions;

namespace Kortexio.CodeForge.Harness;

public static class MutationGuard
{
    public const int ReadWholeFileMaxChars = 100_000;

    public static bool IsTestFilePath(string? pathArg)
    {
        var p = (pathArg ?? "").Replace('\\', '/');
        return Regex.IsMatch(p, @"/tests?/", RegexOptions.IgnoreCase)
            || Regex.IsMatch(p, @"\.(tests?|spec)\.[^.]+$", RegexOptions.IgnoreCase)
            || Regex.IsMatch(p, @"[\\/][^/]*Tests?[\\/]", RegexOptions.IgnoreCase)
            || Regex.IsMatch(p, @"[\\/][^/]*Test\.[^/]+$", RegexOptions.IgnoreCase);
    }

    public static bool IsAssertionLine(string trimmed)
    {
        if (string.IsNullOrEmpty(trimmed) || Regex.IsMatch(trimmed, @"^(\/\/|#(?!\[)|\*|<!--|--|;)")) return false;
        return Regex.IsMatch(trimmed, @"\bassert\w*!?\s*[(.]", RegexOptions.IgnoreCase)
            || Regex.IsMatch(trimmed, @"^assert\s+\S")
            || Regex.IsMatch(trimmed, @"\bexpect\s*\(")
            || Regex.IsMatch(trimmed, @"\bt\.(?:Error|Errorf|Fatal|Fatalf)\s*\(")
            || Regex.IsMatch(trimmed, @"\.\s*(?:should|must)\w*\b", RegexOptions.IgnoreCase);
    }

    public static List<string> MissingAssertions(string before, string after)
    {
        static Dictionary<string, int> Counts(string text)
        {
            var map = new Dictionary<string, int>();
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var trimmed = line.Trim();
                if (!IsAssertionLine(trimmed)) continue;
                map[trimmed] = map.GetValueOrDefault(trimmed) + 1;
            }
            return map;
        }
        var prior = Counts(before);
        var next = Counts(after);
        var missing = new List<string>();
        foreach (var (line, count) in prior)
        {
            var gone = count - next.GetValueOrDefault(line);
            for (var i = 0; i < gone; i++) missing.Add(line);
        }
        return missing;
    }

    public static string? ExistingTestMutationRefusal(bool enabled, string tool, string path, bool existedAtTurnStart)
    {
        if (!enabled || (tool != "delete" && tool != "rename")) return null;
        if (!IsTestFilePath(path) && !IsTestFilePath("/" + path.Replace('\\', '/'))) return null;
        if (!existedAtTurnStart) return null;
        return $"Not applied: {path} is a test file that existed before this turn, and its tests are part of the spec. Keep the file. Fix the source so its tests pass; you may add tests to it or follow a rename you made in the source.";
    }

    public static string? AssertionEditRefusal(string path, List<string> missing)
    {
        if (missing.Count == 0) return null;
        var shown = string.Join("\n", missing.Take(4).Select(l => $"  {l}"));
        var more = missing.Count > 4 ? $"\n  …{missing.Count - 4} more" : "";
        return $"Not applied: {path} already existed, and an assertion changed or disappeared:\n{shown}{more}\nExisting assertions stay. Fix the source so they pass, or add a new test. Do not change assertions to make the suite pass.";
    }

    public static string FormatRead(string path, string text, int? startLine = null, int? limit = null)
    {
        if (text.StartsWith('\ufeff')) text = text[1..];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var total = lines.Length;
        var explicitRange = startLine is not null || limit is not null;
        if (text.Length <= ReadWholeFileMaxChars && !explicitRange)
        {
            var body = string.Join("\n", lines.Select((line, i) => $"{(i + 1).ToString().PadLeft(4)}|{line}"));
            return $"FILE {path} lines 1-{total}/{total}\n{body}\n\n(end of file — {total} lines)";
        }
        if (!explicitRange)
        {
            return string.Join("\n", new[]
            {
                $"FILE {path} exceeds the read cap ({text.Length} characters, {total} lines; cap {ReadWholeFileMaxChars}).",
                "The body was not returned.",
                "Call retrieve or search for a symbol, or call read again with startLine and limit for one range.",
            });
        }
        var start = Math.Max(1, startLine ?? 1);
        var take = Math.Max(1, limit ?? total);
        var from = Math.Min(lines.Length, start - 1);
        var slice = lines.Skip(from).Take(take).ToArray();
        var bodyRange = string.Join("\n", slice.Select((line, i) => $"{(from + i + 1).ToString().PadLeft(4)}|{line}"));
        var shownEnd = from + slice.Length;
        var shownStart = slice.Length > 0 ? from + 1 : start;
        var tail = shownEnd >= total ? $"\n\n(end of file — {total} lines)" : $"\n\n(lines {shownStart}-{shownEnd} of {total})";
        return $"FILE {path} lines {shownStart}-{shownEnd}/{total}\n{bodyRange}{tail}";
    }

    public static string? ApplyEditPreview(string before, string old, string neu, bool replaceAll)
    {
        if (string.IsNullOrEmpty(old) || !before.Contains(old)) return null;
        if (replaceAll) return before.Replace(old, neu);
        var idx = before.IndexOf(old, StringComparison.Ordinal);
        return idx < 0 ? null : before[..idx] + neu + before[(idx + old.Length)..];
    }
}
