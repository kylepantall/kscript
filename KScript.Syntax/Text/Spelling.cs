using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one "did you mean" picker. Runtime errors, the editor's diagnostics and quick fixes, and the markup checks
    /// all suggest a name with it, so a typo gets the same suggestion wherever it is reported.
    /// </summary>
    public static class Spelling
    {
        /// <summary>
        /// The candidate closest to <paramref name="name"/> when it is close enough to suggest (at most one edit in
        /// three letters, from one to three), ignoring case; null when none is, or when <paramref name="name"/> is
        /// itself a candidate as written.
        /// </summary>
        public static string Closest(string name, IEnumerable<string> candidates)
        {
            if (string.IsNullOrEmpty(name) || candidates == null) return null;
            int limit = Math.Max(1, Math.Min(3, name.Length / 3));
            string lower = name.ToLowerInvariant();
            string best = null;
            int bestDistance = int.MaxValue;
            foreach (string candidate in candidates.Where(c => c != null).Distinct(StringComparer.Ordinal))
            {
                if (string.Equals(candidate, name, StringComparison.Ordinal)) continue;
                int d = Distance(lower, candidate.ToLowerInvariant());
                if (d <= limit && d < bestDistance)
                {
                    best = candidate;
                    bestDistance = d;
                }
            }
            return best;
        }

        /// <summary>Damerau-Levenshtein (optimal string alignment) distance, so swapped letters ("ehco") count as one edit.</summary>
        public static int Distance(string a, string b)
        {
            int[,] d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                        d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
            return d[a.Length, b.Length];
        }
    }
}
