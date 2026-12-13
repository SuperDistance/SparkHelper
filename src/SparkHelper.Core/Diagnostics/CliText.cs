namespace SparkHelper.Core.Diagnostics;

/// <summary>Text helpers for the command line: the nearest command to a mistyped one, and one command's part of the help.</summary>
public static class CliText
{
    /// <summary>
    /// The command the user most likely meant, or null when nothing is close. A prefix counts ("sus" → "sustained");
    /// otherwise at most two edits for words of five letters or more and one edit for shorter words.
    /// </summary>
    public static string? Suggest(string input, IEnumerable<string> commands)
    {
        input = input.Trim().ToLowerInvariant();
        if (input.Length == 0) return null;
        var all = commands.ToList();
        if (input.Length >= 3 && all.Where(c => c.StartsWith(input, StringComparison.Ordinal)).ToList() is [var only]) return only;
        int allowed = input.Length >= 5 ? 2 : 1;
        var best = all.Select(c => (Command: c, Distance: Distance(input, c))).OrderBy(x => x.Distance).ThenBy(x => x.Command, StringComparer.Ordinal).First();
        return best.Distance <= allowed ? best.Command : null;
    }

    /// <summary>
    /// The lines of <paramref name="help"/> for one command: every "  spark &lt;command&gt; …" line and the indented
    /// lines that continue it. Empty when the help has no such command.
    /// </summary>
    public static IReadOnlyList<string> Section(string help, string command)
    {
        var lines = new List<string>();
        bool inside = false;
        foreach (string raw in help.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            bool starts = line.StartsWith("  spark ", StringComparison.Ordinal);
            if (starts)
            {
                string rest = line["  spark ".Length..];
                int end = rest.IndexOfAny([' ', '\t']);
                string name = end < 0 ? rest : rest[..end];
                inside = string.Equals(name, command, StringComparison.OrdinalIgnoreCase);
            }
            else if (line.Length == 0 || !line.StartsWith("   ", StringComparison.Ordinal)) inside = false;
            if (inside) lines.Add(line);
        }
        return lines;
    }

    static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previous[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                // A swap of two neighbouring letters ("staus") counts as one edit.
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) current[j] = Math.Min(current[j], previous[j - 1]);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
