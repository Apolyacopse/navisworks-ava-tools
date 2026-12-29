using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// A-Z order that reads numbers as numbers: "DN 15" &lt; "DN 20" &lt; "DN 100", "Angle 2" &lt; "Angle 10", "200x100" &lt; "1000x100".
    /// Text is split into runs of digits and of other characters; digit runs compare by value (then fewer leading zeros
    /// first), other runs case-insensitively; a digit run sorts before a text run; a shorter run list first; exact ties
    /// by ordinal comparison so the order is total and stable.
    /// </summary>
    public sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new NaturalComparer();

        public int Compare(string a, string b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                bool da = IsDigit(a[i]), db = IsDigit(b[j]);
                int si = i, sj = j;
                while (i < a.Length && IsDigit(a[i]) == da) i++;
                while (j < b.Length && IsDigit(b[j]) == db) j++;
                int c;
                if (da && db) c = CompareNumbers(a, si, i, b, sj, j);
                else if (da != db) c = da ? -1 : 1;
                else c = string.CompareOrdinal(a.Substring(si, i - si).ToLowerInvariant(), b.Substring(sj, j - sj).ToLowerInvariant());
                if (c != 0) return c;
            }
            if (i < a.Length) return 1;          // a has more runs
            if (j < b.Length) return -1;
            return string.CompareOrdinal(a, b);
        }

        private static bool IsDigit(char c) { return c >= '0' && c <= '9'; }

        /// <summary>Digit runs of any length, without overflow: value first (length after leading zeros, then digits), then fewer leading zeros.</summary>
        private static int CompareNumbers(string a, int s1, int e1, string b, int s2, int e2)
        {
            int z1 = s1, z2 = s2;
            while (z1 < e1 - 1 && a[z1] == '0') z1++;
            while (z2 < e2 - 1 && b[z2] == '0') z2++;
            int l1 = e1 - z1, l2 = e2 - z2;
            if (l1 != l2) return l1 < l2 ? -1 : 1;
            for (int k = 0; k < l1; k++)
                if (a[z1 + k] != b[z2 + k]) return a[z1 + k] < b[z2 + k] ? -1 : 1;
            int lz1 = e1 - s1, lz2 = e2 - s2;
            return lz1.CompareTo(lz2);
        }
    }
}
