namespace Metashare.Core.Catalog;

/// <summary>How closely two names match, strongest first.</summary>
public enum NameMatchStrength
{
    /// <summary>The same spelling ignoring case and spacing.</summary>
    Exact,

    /// <summary>The same after removing accents and folding common umlaut spellings.</summary>
    Normalized,

    /// <summary>A minor typo: a small edit distance between the matching keys.</summary>
    Similar,
}

/// <summary>The best match between two sets of names: which name on each side matched and how strongly.</summary>
public sealed record NameMatch(string Name, string MatchedName, NameMatchStrength Strength);

/// <summary>
/// The shared name matching rules for duplicate checks now and search later. They compare primary and alternative
/// names and titles on both sides, ignore case, accents, and common umlaut spellings, and tolerate minor typos. The
/// SQL side preselects candidates with the same <see cref="NameNormalizer.MatchKey"/> or trigram similarity, and
/// these rules decide.
/// </summary>
public static class NameMatching
{
    /// <summary>The edit distance tolerated for a key of this length: none up to 4 characters, 1 up to 8, then 2.</summary>
    public static int AllowedDistance(int length) => length switch
    {
        <= 4 => 0,
        <= 8 => 1,
        _ => 2,
    };

    /// <summary>How two single names match, or null when they do not.</summary>
    public static NameMatchStrength? Compare(string a, string b)
    {
        if (NameNormalizer.CaseKey(a) is { Length: > 0 } caseA && caseA == NameNormalizer.CaseKey(b))
        {
            return NameMatchStrength.Exact;
        }
        var keyA = NameNormalizer.MatchKey(a);
        var keyB = NameNormalizer.MatchKey(b);
        if (keyA.Length == 0 || keyB.Length == 0)
        {
            return null;
        }
        if (keyA == keyB)
        {
            return NameMatchStrength.Normalized;
        }
        // Typos are measured on the folded keys with and without the umlaut step, so a typo next to an "ae", "oe", or
        // "ue" is not counted twice.
        return IsTypo(keyA, keyB) || IsTypo(NameNormalizer.Normalize(a), NameNormalizer.Normalize(b)) ? NameMatchStrength.Similar : null;
    }

    private static bool IsTypo(string a, string b)
    {
        var allowed = AllowedDistance(Math.Min(a.Length, b.Length));
        return allowed > 0 && Math.Abs(a.Length - b.Length) <= allowed && Distance(a, b, allowed) <= allowed;
    }

    /// <summary>The strongest match between any name of <paramref name="names"/> and any of <paramref name="candidates"/>, or null.</summary>
    public static NameMatch? Best(IEnumerable<string> names, IEnumerable<string> candidates)
    {
        NameMatch? best = null;
        var others = candidates.ToList();
        foreach (var name in names)
        {
            foreach (var candidate in others)
            {
                if (Compare(name, candidate) is { } strength && (best is null || strength < best.Strength))
                {
                    best = new NameMatch(name, candidate, strength);
                    if (strength == NameMatchStrength.Exact)
                    {
                        return best;
                    }
                }
            }
        }
        return best;
    }

    /// <summary>
    /// The optimal string alignment distance (Levenshtein with adjacent transpositions), stopping early once it
    /// exceeds <paramref name="limit"/>.
    /// </summary>
    public static int Distance(string a, string b, int limit = int.MaxValue)
    {
        var previous2 = new int[b.Length + 1];
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var rowMinimum = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    value = Math.Min(value, previous2[j - 2] + 1);
                }
                current[j] = value;
                rowMinimum = Math.Min(rowMinimum, value);
            }
            if (rowMinimum > limit)
            {
                return rowMinimum;
            }
            (previous2, previous, current) = (previous, current, previous2);
        }
        return previous[b.Length];
    }
}
