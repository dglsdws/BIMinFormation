using System;
using System.Linq;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// IfcBoolean and IfcLogical lines (plan, I.25 A2 item 6): shown as Sim/Não (Desconhecido), written as
    /// true/false/unknown, the value the .ids compares. One place for the grid, the paste and the writing (report of
    /// 14/12/2026, 4.2 item 5).
    /// </summary>
    internal static class LogicalText
    {
        /// <summary>
        /// A line of IfcBoolean or IfcLogical: by its data type, also when the .ids fixes one value (<c>true</c> only; report
        /// of 14/12/2026, EC-03); without a data type, by its list (true and false).
        /// </summary>
        public static bool IsLogical(FieldItem item)
        {
            string? dataType = item.Cell?.DataType ?? item.DataType;
            if (IfcDataTypes.Classify(dataType) == IfcValueKind.Boolean) return true;
            return dataType == null && item.Choices is { Count: >= 2 } choices
                                    && choices.All(c => c is "true" or "false" or "unknown")
                                    && choices.Contains("true") && choices.Contains("false");
        }

        /// <summary>The value as the window shows it (true → Sim).</summary>
        public static string Shown(string value) => value switch
        {
            "true" => Tr.T("Sim"),
            "false" => Tr.T("Não"),
            "unknown" => Tr.T("Desconhecido"),
            _ => value,
        };

        /// <summary>
        /// The value as written, from what was typed or chosen: Sim/Não/Desconhecido in the language of the window, and
        /// sim/yes, não/no, true/false in any case; anything else as it is.
        /// </summary>
        public static string Written(string text)
        {
            string trimmed = text.Trim();
            if (trimmed == Tr.T("Sim") || Is(trimmed, "sim", "yes", "true")) return "true";
            if (trimmed == Tr.T("Não") || Is(trimmed, "não", "nao", "no", "false")) return "false";
            if (trimmed == Tr.T("Desconhecido") || Is(trimmed, "desconhecido", "unknown")) return "unknown";
            return text;
        }

        private static bool Is(string text, params string[] words) =>
            words.Any(w => string.Equals(text, w, StringComparison.OrdinalIgnoreCase));
    }
}
