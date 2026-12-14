using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Services
{
    /// <summary>A field copied (plan, I.11 F4): the key of the panel (group + IFC name), not the Revit parameter.</summary>
    internal sealed class ClipField
    {
        public string Key { get; set; } = "";
        public string Group { get; set; } = "";
        public string Ifc { get; set; } = "";
        public string Value { get; set; } = "";

        /// <summary>Name and Tag identify the element: out of Paste, unchecked in Paste special (decision of 10/12/2026).</summary>
        public bool Identifies { get; set; }

        /// <summary>An IfcBoolean or IfcLogical line: shown as Sim/Não in the paste, as in the grid (plan, I.25 A2 item 6).</summary>
        public bool Logical { get; set; }
    }

    /// <summary>
    /// The clipboard of the plugin (plan, I.11 F4): the values filled in an item, kept while Revit is open and shared by the
    /// three tabs of the Data window. The paste reads this one; the Windows clipboard gets a text copy.
    /// </summary>
    internal sealed class FieldClipboard
    {
        public static FieldClipboard? Current { get; set; }

        public List<ClipField> Fields { get; } = new List<ClipField>();

        /// <summary>The classification copied with the fields (Elements only); <c>null</c> = none.</summary>
        public string? Entity { get; set; }

        public string? Predefined { get; set; }

        /// <summary>What was copied (e.g. "Parede básica [123]"), for the messages.</summary>
        public string Source { get; set; } = "";

        public bool HasClassification => Entity != null;

        /// <summary>The fields as text (group, field, value), for a spreadsheet or an e-mail.</summary>
        public string ToText() =>
            (Entity != null ? Tr.T("Classificação") + "\t" + Entity + (Predefined != null ? "/" + Predefined : "") + "\n" : "")
            + string.Join("\n", Fields.Select(f => f.Group + "\t" + f.Ifc + "\t" + f.Value.Replace("\n", " ")));
    }

    internal enum PasteOutcome
    {
        Pasted,
        Skipped,
        Same,
    }

    /// <summary>What happens to one field copied in one destination.</summary>
    internal sealed class PasteLine
    {
        public ClipField Field { get; set; } = null!;

        /// <summary>The line of the destination; <c>null</c> when the destination does not have the field.</summary>
        public FieldItem? Item { get; set; }

        public PasteOutcome Outcome { get; set; }

        /// <summary>Why the field was skipped.</summary>
        public string? Reason { get; set; }

        /// <summary>
        /// Skipped only because the destination does not have the field now: a classification or an identity pasted with it
        /// may bring it (I.14 R3-06; the Drywall Tipo_Placa).
        /// </summary>
        public bool Missing { get; set; }
    }

    /// <summary>Copy and paste of the fields of an item (plan, I.11 F4).</summary>
    internal static class FieldPaste
    {
        private static string Lines(string? text) => FieldService.Lines(text);

        /// <summary>
        /// The values filled in the item shown: only values (several elements: only the common ones), not what is read-only,
        /// what the exporter writes by itself and was not unlocked, nor a linked value (the link is a rule of the profile).
        /// </summary>
        /// <param name="shown">The text of each line on screen (typed or from the model).</param>
        /// <param name="unlocked">The line was unlocked in this item (double click).</param>
        public static FieldClipboard Copy(FieldView view, Func<FieldItem, string> shown, Func<FieldItem, bool> unlocked, string source)
        {
            var clip = new FieldClipboard { Source = source };
            foreach (var item in view.Items)
            {
                if (item.Mixed || item.ReadOnly != null || IsLinked(item)) continue;
                if (item.Locked != null && !unlocked(item)) continue;
                string value = Lines(shown(item));
                if (value.Trim().Length == 0) continue;
                if (clip.Fields.Any(f => f.Key == item.Key)) continue;
                clip.Fields.Add(new ClipField
                {
                    Key = item.Key,
                    Group = item.Group,
                    Ifc = item.Ifc,
                    Value = value,
                    Identifies = item.GroupKey == "\u0001" + Core.Fields.FieldGroup.Attributes && (item.Ifc == "Name" || item.Ifc == "Tag"),
                    Logical = LogicalText.IsLogical(item),
                });
            }

            return clip;
        }

        /// <summary>A line whose value comes from a link (F3): never written by a paste.</summary>
        public static bool IsLinked(FieldItem item) => item.LinkedTo != null || item.Cell != null && (item.Cell.Linked || item.Cell.Link != null);

        /// <summary>
        /// What each field copied does in a destination: pasted, skipped with the reason, or the same value. Never over a
        /// locked field (user note of 10/12/2026): read-only, written by the exporter and not unlocked in this item, structure,
        /// "not exported", linked; the paste never unlocks.
        /// </summary>
        /// <param name="shown">The text of each line of the destination now.</param>
        /// <param name="unlocked">The line was unlocked in the destination (double click there).</param>
        /// <param name="names">Name and Tag go too (Paste special, when checked).</param>
        public static List<PasteLine> Plan(FieldView view, FieldClipboard clip, Func<FieldItem, string> shown, Func<FieldItem, bool> unlocked,
            bool names = false)
        {
            // a model group locks only what Revit does not let vary by group instance: that line is read-only (I.14 R3-05)
            var byKey = view.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var lines = new List<PasteLine>();
            foreach (var field in clip.Fields)
            {
                var line = new PasteLine { Field = field };
                lines.Add(line);
                if (!byKey.TryGetValue(field.Key, out var item))
                {
                    line.Outcome = PasteOutcome.Skipped;
                    line.Reason = Tr.T("não existe no ") + view.Entity;
                    line.Missing = true;
                    continue;
                }

                line.Item = item;
                string? reason = field.Identifies && !names ? Tr.T("Name e Tag identificam o elemento (só pelo Colar especial)")
                    : item.ReadOnly != null ? Tr.T("só leitura: ") + item.ReadOnly
                    : item.Locked != null && !unlocked(item) ? Tr.T("escrito pelo exportador (travado neste item)")
                    : IsLinked(item) ? Tr.T("vinculado a um parâmetro do Revit")
                    : Refused(item, field.Value);
                if (reason != null)
                {
                    line.Outcome = PasteOutcome.Skipped;
                    line.Reason = reason;
                    continue;
                }

                line.Outcome = Lines(shown(item)) == field.Value ? PasteOutcome.Same : PasteOutcome.Pasted;
            }

            return lines;
        }

        /// <summary>
        /// The value does not fit the destination (I.14 R3-04): outside the list (of the .ids, the schema enumeration, true/false
        /// of a boolean, the identities), not a number, a fraction in an integer, or refused by the requirement of the
        /// destination (pattern, range, positive, prohibited), with the message the line would show.
        /// </summary>
        private static string? Refused(FieldItem item, string value)
        {
            string dataType = item.Cell?.DataType ?? item.DataType ?? "";
            bool logical = string.Equals(dataType, "IfcBoolean", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(dataType, "IfcLogical", StringComparison.OrdinalIgnoreCase);
            var choices = item.Choices;
            if (choices != null && choices.Count > 0
                && !choices.Contains(logical ? value.Trim() : value, logical ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                return Tr.T("valor fora do que este destino aceita");
            }

            string text = value.Trim().Replace(',', '.');
            bool number = Rules.ValueMatcher.TryParseNumber(text, out _); // finite, no "NaN" nor "Infinity" (EC-02)
            if (item.Spec == "length" && !number) return Tr.T("tipo de dado incompatível (comprimento, em metros)");
            var kind = IfcDataTypes.Classify(dataType);
            if (kind == IfcValueKind.Integer && !long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return Tr.T("tipo de dado incompatível (inteiro)");
            }

            if (kind == IfcValueKind.Real && !number) return Tr.T("tipo de dado incompatível (número)");
            return FieldService.Refusal(item, value);
        }

        /// <summary>"12 colados, 3 pulados, 2 iguais".</summary>
        public static string Summary(IReadOnlyCollection<PasteLine> lines)
        {
            int pasted = lines.Count(l => l.Outcome == PasteOutcome.Pasted);
            int skipped = lines.Count(l => l.Outcome == PasteOutcome.Skipped);
            int same = lines.Count(l => l.Outcome == PasteOutcome.Same);
            return pasted + Tr.T(" colado(s)") + ", " + skipped + Tr.T(" pulado(s)") + (same > 0 ? ", " + same + Tr.T(" igual(is)") : "");
        }

        /// <summary>The fields skipped and why, one per line.</summary>
        public static string Skipped(IEnumerable<PasteLine> lines) =>
            string.Join("\n", lines.Where(l => l.Outcome == PasteOutcome.Skipped).Select(l => l.Field.Group + " · " + l.Field.Ifc + ": " + l.Reason));
    }
}
