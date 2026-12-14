using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Ids;

namespace BIMinFormation.Core.Fill
{
    /// <summary>
    /// What a field expects, to help filling it (plan, I.16 V3): the SI unit the IDS reads the value in, the range, the size
    /// and the pattern the .ids restrict it to. <see cref="Short"/> is the line under the field name; <see cref="Lines"/> the
    /// tooltip of the value.
    /// </summary>
    public sealed class ValueHint
    {
        /// <summary>One line for the field column (e.g. "Esperado: em m (SI), de 0.8 a 2.5"); <c>null</c> = nothing to say.</summary>
        public string? Short { get; }

        /// <summary>The whole explanation, one item a line, for the tooltip.</summary>
        public IReadOnlyList<string> Lines { get; }

        /// <summary>The SI unit of the value (<c>m</c>, <c>m²</c>, <c>rad</c>…); <c>null</c> = no unit.</summary>
        public string? Unit { get; }

        private ValueHint(string? shortText, IReadOnlyList<string> lines, string? unit)
        {
            Short = shortText;
            Lines = lines;
            Unit = unit;
        }

        /// <param name="dataType">IFC type of the value (<c>IfcLengthMeasure</c>…), from the .ids or the schema.</param>
        /// <param name="values">The values the .ids give (simple value or restriction); empty = any value.</param>
        /// <param name="positive">The value has to be greater than zero (positive measure of the standard set).</param>
        /// <param name="si">The window takes and shows the value in SI (a requirement, or a length override in metres); false =
        /// in the project units (a Revit parameter written as Revit shows it): no SI unit is announced.</param>
        public static ValueHint For(string? dataType, IEnumerable<IdsValue>? values, bool positive = false, bool si = true)
        {
            var parts = new List<string>();
            var lines = new List<string>();
            var restrictions = (values ?? Enumerable.Empty<IdsValue>()).ToList();
            var kind = IfcDataTypes.Classify(dataType);
            string? unit = si && kind is IfcValueKind.Real or IfcValueKind.Integer ? UnitInput.SiUnit(dataType) : null;
            string measure = (dataType ?? "").ToUpperInvariant();

            if (unit != null)
            {
                parts.Add(Tr.T("em ") + unit + " (SI)");
                string? accepted = UnitInput.Accepted(dataType);
                lines.Add(Tr.T("Unidade: ") + unit + Tr.T(" (SI: o .ids confere o valor no SI, qualquer que seja a unidade do projeto)."));
                if (accepted != null) lines.Add(Tr.T("Pode digitar com a unidade, convertida ao sair da célula: ") + accepted + Tr.T(" (ex.: 200 mm)."));
            }

            // range: the bounds of every restriction, then the positive measure and the normalised ratio of the schema
            // every specification has to pass, so the range is the intersection of all of them (plan, I.17 R4-05)
            var bounded = restrictions.OfType<RestrictionValue>().Where(r => r.HasBounds).ToList();
            string? range = Intersect(bounded, unit, out bool empty);
            if (empty)
            {
                lines.Add(Tr.T("As fichas pedem intervalos que não se cruzam: ")
                          + string.Join("; ", bounded.Select(r => Range(r.MinInclusive, r.MinExclusive, r.MaxInclusive, r.MaxExclusive, unit))) + ".");
            }

            if (range == null && (positive || IfcDataTypes.IsPositiveMeasure(dataType)))
            {
                range = Tr.T("maior que 0");
            }

            if (range == null && measure.Contains("NORMALISEDRATIO"))
            {
                range = Tr.T("de 0 a 1 (0.5 = 50%)");
            }

            if (range != null)
            {
                parts.Add(range);
                lines.Add(Tr.T("Intervalo: ") + range + ".");
            }

            // the size too is the intersection of every restriction (an exact length counts as minimum and maximum)
            var sized = restrictions.OfType<RestrictionValue>().Where(r => r.HasLengths).ToList();
            if (sized.Count > 0)
            {
                int? minLength = null, maxLength = null;
                foreach (var r in sized)
                {
                    foreach (string? text in new[] { r.Length, r.MinLength })
                    {
                        if (int.TryParse(text, out int n) && (minLength == null || n > minLength)) minLength = n;
                    }

                    foreach (string? text in new[] { r.Length, r.MaxLength })
                    {
                        if (int.TryParse(text, out int n) && (maxLength == null || n < maxLength)) maxLength = n;
                    }
                }

                string size = minLength != null && maxLength != null && minLength > maxLength
                    ? Tr.T("as fichas pedem tamanhos que não se cruzam")
                    : Size(minLength != null && minLength == maxLength ? minLength.ToString() : null,
                        minLength != null && minLength != maxLength ? minLength.ToString() : null, maxLength != null && minLength != maxLength ? maxLength.ToString() : null);
                parts.Add(size);
                lines.Add(Tr.T("Tamanho: ") + size + ".");
            }

            foreach (var value in restrictions)
            {
                switch (value)
                {
                    case SimpleValue simple:
                        parts.Add(Tr.T("exige ") + simple.Text);
                        lines.Add(Tr.T("O .ids exige exatamente: ") + simple.Text + Tr.T(" (maiúsculas e minúsculas contam)."));
                        break;
                    case RestrictionValue restriction when restriction.ClosedList() is { } list:
                        lines.Add(Tr.T("Valores aceitos: ") + string.Join(", ", list) + ".");
                        break;
                    case RestrictionValue restriction when restriction.Patterns.Count > 0:
                        string pattern = string.Join(" | ", restriction.Patterns);
                        parts.Add(pattern.Length <= 30 ? Tr.T("formato ") + pattern : Tr.T("formato do .ids (ver dica)"));
                        lines.Add(Tr.T("Formato (expressão regular do .ids): ") + pattern);
                        break;
                }
            }

            if (kind == IfcValueKind.Real && unit == null && si) lines.Add(Tr.T("Número com ponto ou vírgula decimal."));
            if (kind == IfcValueKind.Integer) lines.Add(Tr.T("Número inteiro."));

            return new ValueHint(parts.Count > 0 ? Tr.T("Esperado: ") + string.Join(", ", parts) : null, lines, unit);
        }

        /// <summary>
        /// The range every restriction allows: the largest of the minimums and the smallest of the maximums (an exclusive bound
        /// wins a tie). <paramref name="empty"/>: the bounds do not cross (the first range is returned). Bounds that are not
        /// numbers keep the first restriction.
        /// </summary>
        private static string? Intersect(IReadOnlyList<RestrictionValue> bounded, string? unit, out bool empty)
        {
            empty = false;
            if (bounded.Count == 0) return null;
            var first = bounded[0];
            string First() => Range(first.MinInclusive, first.MinExclusive, first.MaxInclusive, first.MaxExclusive, unit);
            if (bounded.Count == 1) return First();
            string? lowText = null, highText = null;
            bool lowIn = true, highIn = true;
            double low = double.NegativeInfinity, high = double.PositiveInfinity;
            foreach (var r in bounded)
            {
                foreach (var (text, inclusive) in new[] { (r.MinInclusive, true), (r.MinExclusive, false) })
                {
                    if (text == null) continue;
                    if (!TryNumber(text, out double n)) return First();
                    if (n > low || n == low && !inclusive) { low = n; lowText = text; lowIn = inclusive; }
                }

                foreach (var (text, inclusive) in new[] { (r.MaxInclusive, true), (r.MaxExclusive, false) })
                {
                    if (text == null) continue;
                    if (!TryNumber(text, out double n)) return First();
                    if (n < high || n == high && !inclusive) { high = n; highText = text; highIn = inclusive; }
                }
            }

            if (low > high || low == high && !(lowIn && highIn))
            {
                empty = true;
                return First();
            }

            return Range(lowText != null && lowIn ? lowText : null, lowText != null && !lowIn ? lowText : null,
                highText != null && highIn ? highText : null, highText != null && !highIn ? highText : null, unit);
        }

        private static bool TryNumber(string text, out double number) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number);

        /// <summary>"de 0.8 a 2.5 m", "≥ 0.8 m", "&lt; 3 m".</summary>
        private static string Range(string? minInclusive, string? minExclusive, string? maxInclusive, string? maxExclusive, string? unit)
        {
            string suffix = unit != null ? " " + unit : "";
            string? low = minInclusive ?? minExclusive;
            string? high = maxInclusive ?? maxExclusive;
            bool lowIn = minInclusive != null, highIn = maxInclusive != null;
            if (low != null && high != null)
            {
                return lowIn && highIn
                    ? Tr.T("de ") + low + Tr.T(" a ") + high + suffix
                    : (lowIn ? "≥ " : "> ") + low + Tr.T(" e ") + (highIn ? "≤ " : "< ") + high + suffix;
            }

            return low != null ? (lowIn ? "≥ " : "> ") + low + suffix : (highIn ? "≤ " : "< ") + high + suffix;
        }

        /// <summary>"10 caracteres", "até 50 caracteres", "de 3 a 10 caracteres".</summary>
        private static string Size(string? length, string? minLength, string? maxLength)
        {
            string characters = Tr.T(" caracteres");
            if (length != null) return length + characters;
            if (minLength != null && maxLength != null)
            {
                return Tr.T("de ") + minLength + Tr.T(" a ") + maxLength + characters;
            }

            return maxLength != null ? Tr.T("até ") + maxLength + characters
                : Tr.T("ao menos ") + minLength + characters;
        }
    }
}
