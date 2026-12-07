using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace BIMinFormation.Ids
{
    /// <summary>
    /// Official Portuguese (pt-BR) names and definitions of the IFC 4.3 properties and classes in the buildingSMART Data
    /// Dictionary (bSDD), embedded (<c>Text/bsdd-pt-BR.txt</c>, made by <c>tools/bsdd_names.py</c>) so they work offline
    /// (user feedback of 07/12/2026). Only in the Portuguese interface: in English the IFC names are already the English
    /// ones. The IFC name stays in front: it is what goes in the IFC and what the .ids asks.
    /// </summary>
    public static class BsddNames
    {
        private const string IfcProperty = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/";

        private sealed class Data
        {
            public readonly Dictionary<string, (string Name, string Definition)> Properties = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Classes = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> ClassesUpper = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private static readonly Lazy<Data> Table = new Lazy<Data>(Load);

        private static readonly System.Text.RegularExpressions.Regex Links = new System.Text.RegularExpressions.Regex(@"\[\[([^\]]*)\]\]");

        /// <summary>Names in the table (tests).</summary>
        public static int PropertyCount => Table.Value.Properties.Count;

        public static int ClassCount => Table.Value.Classes.Count;

        /// <summary>
        /// The property is an IFC one: a standard set (<c>Pset_</c>, <c>Qto_</c>, <c>BaseQuantities</c>) or a bSDD IFC uri in
        /// the .ids. A property of an own set (Info_Group.Status) is not translated as if it were the IFC one.
        /// </summary>
        public static bool IsIfcProperty(string? propertySet, string? uri) =>
            (uri != null && uri.StartsWith(IfcProperty, StringComparison.OrdinalIgnoreCase))
            || (propertySet != null && (propertySet.StartsWith("Pset_", StringComparison.Ordinal) || propertySet.StartsWith("Qto_", StringComparison.Ordinal)
                                        || propertySet == "BaseQuantities"));

        /// <summary>Name in Portuguese of an IFC property, or <c>null</c> (English interface, not IFC or not translated).</summary>
        public static string? Property(string? propertySet, string? name, string? uri = null)
        {
            if (Tr.IsEnglish || name == null || !IsIfcProperty(propertySet, uri)) return null;
            return Table.Value.Properties.TryGetValue(name, out var entry) && entry.Name.Length > 0 ? entry.Name : null;
        }

        /// <summary>Definition in Portuguese of an IFC property, or <c>null</c>.</summary>
        public static string? Definition(string? propertySet, string? name, string? uri = null)
        {
            if (Tr.IsEnglish || name == null || !IsIfcProperty(propertySet, uri)) return null;
            return Table.Value.Properties.TryGetValue(name, out var entry) && entry.Definition.Length > 0 ? entry.Definition : null;
        }

        /// <summary>Name in Portuguese of an IFC class (entity, <c>IfcWallSTANDARD</c>, property set), or <c>null</c>.</summary>
        public static string? Class(string? code)
        {
            if (Tr.IsEnglish || string.IsNullOrEmpty(code)) return null;
            var classes = Table.Value.Classes;
            if (classes.TryGetValue(code!, out var name)) return name;
            // the .ids writes entities in upper case (IFCWALL)
            return Table.Value.ClassesUpper.TryGetValue(code!.ToUpperInvariant(), out name) ? name : null;
        }

        /// <summary>The IFC name followed by the Portuguese one: <c>IsExternal (É Exterior)</c>.</summary>
        public static string WithName(string text, string? translated) =>
            translated == null || string.Equals(text, translated, StringComparison.OrdinalIgnoreCase) ? text : text + " (" + translated + ")";

        private static Data Load()
        {
            var data = new Data();
            using var stream = typeof(BsddNames).GetTypeInfo().Assembly.GetManifestResourceStream("BIMinFormation.Ids.Text.bsdd-pt-BR.txt");
            if (stream == null) return data;
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var fields = line.Split('\t');
                if (fields.Length < 3) continue;
                // the bSDD writes links to other terms as [[Area]]: shown as plain text
                if (fields[0] == "prop")
                    data.Properties[fields[1]] = (Unescape(fields[2]), fields.Length > 3 ? Links.Replace(Unescape(fields[3]), "$1") : "");
                else if (fields[0] == "class" && fields[2].Length > 0)
                {
                    data.Classes[fields[1]] = Unescape(fields[2]);
                    data.ClassesUpper[fields[1].ToUpperInvariant()] = Unescape(fields[2]);
                }
            }

            return data;
        }

        private static string Unescape(string text)
        {
            if (text.IndexOf('\\') < 0) return text;
            var result = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char next = text[++i];
                    result.Append(next == 'n' ? '\n' : next);
                }
                else
                {
                    result.Append(text[i]);
                }
            }

            return result.ToString();
        }
    }
}
