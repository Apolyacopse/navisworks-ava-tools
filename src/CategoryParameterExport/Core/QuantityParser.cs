using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>Result of parsing a displayed value such as "2,455 m".</summary>
    public struct ParsedQuantity
    {
        /// <summary>The number exactly as displayed (only its text form becomes numeric).</summary>
        public double Number;

        /// <summary>Unit suffix as displayed ("m", "mm", "m²"...); empty for a bare number.</summary>
        public string Unit;

        public QuantityKind Kind;

        /// <summary>Multiplier from the displayed unit to the SI base unit (m, m², m³).</summary>
        public double ToSiFactor;

        /// <summary>Digits after the decimal separator in the displayed text.</summary>
        public int Decimals;

        public bool IsBare { get { return string.IsNullOrEmpty(Unit); } }
        public double Si { get { return Number * ToSiFactor; } }
    }

    /// <summary>
    /// Parses Navisworks display strings. Culture-tolerant: "2,455", "2.455",
    /// "1.234,5" and "1,234.5" are all read correctly. Anything it does not
    /// recognise returns false and the value stays verbatim text.
    /// </summary>
    public static class QuantityParser
    {
        // Revit stores geometry internally in decimal feet. Used only for the
        // disclosed bare-number assumption (see ExportOptions.AssumeBareNumbersAreFeet).
        public const double FeetToMeters = 0.3048;
        public const double SqFeetToSqMeters = 0.09290304;
        public const double CuFeetToCuMeters = 0.028316846592;

        private static readonly Regex Pattern = new Regex(
            @"^\s*(?<num>[-+−]?(\d[\d   ]*)?\d(?:[.,]\d+)*(?:[.,]\d+)?)\s*(?<unit>[^\d\s].*?)?\s*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Dictionary<string, KeyValuePair<QuantityKind, double>> Units = BuildUnits();

        private static Dictionary<string, KeyValuePair<QuantityKind, double>> BuildUnits()
        {
            var d = new Dictionary<string, KeyValuePair<QuantityKind, double>>(StringComparer.Ordinal);
            Action<QuantityKind, double, string[]> add = (k, f, names) =>
            {
                foreach (var n in names) d[n] = new KeyValuePair<QuantityKind, double>(k, f);
            };
            add(QuantityKind.Length, 0.001, new[] { "mm" });
            add(QuantityKind.Length, 0.01, new[] { "cm" });
            add(QuantityKind.Length, 1.0, new[] { "m" });
            add(QuantityKind.Length, 1000.0, new[] { "km" });
            add(QuantityKind.Length, 0.3048, new[] { "ft", "'" });
            add(QuantityKind.Length, 0.0254, new[] { "in", "\"" });
            add(QuantityKind.Length, 0.9144, new[] { "yd" });

            add(QuantityKind.Area, 1e-6, new[] { "mm²", "mm2", "sq mm" });
            add(QuantityKind.Area, 1e-4, new[] { "cm²", "cm2", "sq cm" });
            add(QuantityKind.Area, 1.0, new[] { "m²", "m2", "sq m" });
            add(QuantityKind.Area, SqFeetToSqMeters, new[] { "ft²", "ft2", "sq ft", "SF" });
            add(QuantityKind.Area, 0.00064516, new[] { "in²", "in2", "sq in" });

            add(QuantityKind.Volume, 1e-9, new[] { "mm³", "mm3", "cu mm" });
            add(QuantityKind.Volume, 1e-6, new[] { "cm³", "cm3", "cu cm" });
            add(QuantityKind.Volume, 1.0, new[] { "m³", "m3", "cu m" });
            add(QuantityKind.Volume, CuFeetToCuMeters, new[] { "ft³", "ft3", "cu ft", "CF" });
            add(QuantityKind.Volume, 1.6387064e-5, new[] { "in³", "in3", "cu in" });

            // Angles: "SI" here means degrees (only used by the display-vs-raw cross-check).
            add(QuantityKind.Angle, 1.0, new[] { "°", "deg" });
            add(QuantityKind.Angle, 180.0 / Math.PI, new[] { "rad" });
            return d;
        }

        /// <summary>Base-unit label written into a converted column header.</summary>
        public static string SiUnitLabel(QuantityKind kind)
        {
            switch (kind)
            {
                case QuantityKind.Length: return "m";
                case QuantityKind.Area: return "m²";
                case QuantityKind.Volume: return "m³";
                case QuantityKind.Angle: return "°";
                default: return string.Empty;
            }
        }

        /// <summary>Factor applied to a bare number under the Revit-internal-feet assumption.</summary>
        public static double BareFeetFactor(QuantityKind kind)
        {
            switch (kind)
            {
                case QuantityKind.Length: return FeetToMeters;
                case QuantityKind.Area: return SqFeetToSqMeters;
                case QuantityKind.Volume: return CuFeetToCuMeters;
                default: return 1.0;
            }
        }

        /// <summary>
        /// Cheap test for display alignment only (never for values): a number, optionally signed, with digit-group
        /// separators, optionally followed by a recognised unit or '%' - "1493937", "-2001120", "3,300 m", "12.5 %".
        /// </summary>
        public static bool LooksNumeric(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 40) return false;
            string s = text.Trim();
            if (s.Length == 0) return false;
            int i = 0, digits = 0;
            if (s[0] == '-' || s[0] == '+' || s[0] == '\u2212') i++;
            for (; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') digits++;
                else if (c == '.' || c == ',' || c == ' ' || c == '\u00A0' || c == '\u202F') continue;
                else break;
            }
            if (digits == 0) return false;
            if (i == s.Length) return true;
            string unit = s.Substring(i).Trim();
            return unit == "%" || Units.ContainsKey(unit);
        }

        public static bool TryParse(string text, out ParsedQuantity result)
        {
            result = new ParsedQuantity();
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = Pattern.Match(text);
            if (!m.Success) return false;

            string unit = m.Groups["unit"].Success ? m.Groups["unit"].Value.Trim() : string.Empty;
            QuantityKind kind = QuantityKind.None;
            double factor = 1.0;
            if (unit.Length > 0)
            {
                KeyValuePair<QuantityKind, double> u;
                if (!Units.TryGetValue(unit, out u)) return false; // unrecognised suffix -> stay text
                kind = u.Key;
                factor = u.Value;
            }

            int decimals;
            double number;
            if (!TryParseNumber(m.Groups["num"].Value, out number, out decimals)) return false;

            result.Number = number;
            result.Unit = unit;
            result.Kind = kind;
            result.ToSiFactor = factor;
            result.Decimals = decimals;
            return true;
        }

        /// <summary>Culture-tolerant number parse; see class remarks.</summary>
        public static bool TryParseNumber(string raw, out double value, out int decimals)
        {
            value = 0;
            decimals = 0;
            if (raw == null) return false;
            string s = raw.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace('−', '-');
            if (s.Length == 0) return false;

            int lastDot = s.LastIndexOf('.');
            int lastComma = s.LastIndexOf(',');
            char? dec = null;
            if (lastDot >= 0 && lastComma >= 0)
            {
                dec = lastDot > lastComma ? '.' : ',';
            }
            else if (lastDot >= 0 || lastComma >= 0)
            {
                char c = lastDot >= 0 ? '.' : ',';
                int count = 0;
                foreach (char ch in s) if (ch == c) count++;
                if (count == 1) dec = c; // single separator = decimal separator
            }

            var sb = new System.Text.StringBuilder(s.Length);
            bool afterDec = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '.' || ch == ',')
                {
                    if (dec.HasValue && ch == dec.Value && i == (dec.Value == '.' ? lastDot : lastComma))
                    {
                        sb.Append('.');
                        afterDec = true;
                    }
                    // otherwise a group separator: drop it
                    continue;
                }
                if (afterDec && char.IsDigit(ch)) decimals++;
                sb.Append(ch);
            }
            return double.TryParse(sb.ToString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value);
        }
    }
}
