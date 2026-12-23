namespace GlyphLedger.Infrastructure.Documents;

public static class ReadingAccuracy
{
    /// <summary>
    /// Share of characters the OCR engine got right: one minus the edits needed, over the length of the checked text.
    /// </summary>
    public static double? Measure(IReadOnlyCollection<(string Read, string Checked)> lines)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        var edits = lines.Sum(l => EditDistance(l.Read, l.Checked));
        var characters = lines.Sum(l => Math.Max(l.Read.Length, l.Checked.Length));
        return characters == 0 ? 1 : 1 - (double)edits / characters;
    }

    public static int EditDistance(string a, string b)
    {
        if (a == b)
        {
            return 0;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j], current[j - 1]) + 1);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
