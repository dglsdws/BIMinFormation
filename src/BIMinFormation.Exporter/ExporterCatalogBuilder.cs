using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BIMinFormation.Exporter
{
    /// <summary>
    /// Builds the exporter catalog text from a Revit installation. Used by the command-line generator (which reads the
    /// enums from the DLL metadata) and by the plugin inside Revit (which reads them by reflection), so the catalog matches
    /// the version in use (e.g. 2023.1 exports IFC 4.3, 2023.0 does not).
    /// </summary>
    public static class ExporterCatalogBuilder
    {
        public const string InstanceParametersFile = "IFC Shared Parameters-RevitIFCBuiltIn_ALL.txt";
        public const string TypeParametersFile = "IFC Shared Parameters-RevitIFCBuiltIn-Type_ALL.txt";

        public static List<string> Lines(string year, string exporterVersion, IEnumerable<string> ifcVersions,
            IEnumerable<string> propertyTypes, string revitFolder, string? exporterFolder = null)
        {
            // the files of the exporter in use: an updated one (IFC for Revit, ApplicationPlugins bundle) brings its own
            // shared parameters and certified lists (26.5.20.12 of 18/12/2026: type parameters and certified list differ from
            // the ones of Revit 2026); the schema files stay in the Revit folder
            string Support(string name) =>
                exporterFolder != null && File.Exists(Path.Combine(exporterFolder, name)) ? Path.Combine(exporterFolder, name) : Path.Combine(revitFolder, name);
            var lines = new List<string>
            {
                "# Catálogo do exportador IFC do Revit " + year
                + " gerado por tools/exporter-catalog a partir da instalação. Não editar.",
                "EXPORTER\t" + year + "\t" + exporterVersion,
            };
            lines.AddRange(ifcVersions.Select(v => "IFCVERSION\t" + v));

            foreach (string file in Directory.GetFiles(revitFolder, "*.txexp").Select(f => Path.GetFileNameWithoutExtension(f))
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                // IFC4X3_RC4_22.12_16 → IFC4X3_RC4
                int last = file.LastIndexOf('_');
                int cut = last > 0 ? file.LastIndexOf('_', last - 1) : -1;
                lines.Add("SCHEMAFILE\t" + (cut > 0 ? file.Substring(0, cut) : file));
            }

            lines.AddRange(propertyTypes.Select(t => "PROPERTYTYPE\t" + t));
            AddSharedParameters(lines, Support(InstanceParametersFile), "I");
            AddSharedParameters(lines, Support(TypeParametersFile), "T");
            // the certified lists by view: the exporter only writes the sets of the list (ExporterCatalog.WritesInExportView).
            // Read here too, not only by tools/exporter-catalog: the plugin builds the catalog inside Revit from this method,
            // and without the lists the IFC4 export of 12/12/2026 still left Pset_DoorWindowGlazingType out
            AddCertified(lines, Support(CertifiedFile));
            return lines;
        }

        public const string CertifiedFile = "IFCCertifiedEntitiesAndPSets.json";

        /// <summary>
        /// <c>IFCCertifiedEntitiesAndPSets.json</c>: an object of views (<c>IFC4DTV</c>…), each with <c>Version</c> and the
        /// lists of entities and sets (23.0: "Entity List"/"PropertySet List"; 23.4+: "EntityList"/"PropertySetList"). Read
        /// without a JSON library (this assembly targets netstandard2.0 and runs inside every Revit): strings, objects and
        /// arrays of strings are all the file has. A file that does not read leaves the lists out (= every set is written).
        /// </summary>
        public static void AddCertified(List<string> lines, string path)
        {
            if (!File.Exists(path)) return;
            var found = new List<string>();
            try
            {
                var tokens = JsonTokens(File.ReadAllText(path)).ToList();
                int depth = 0;
                string? view = null, key = null;
                for (int i = 0; i < tokens.Count; i++)
                {
                    var (kind, text) = tokens[i];
                    switch (kind)
                    {
                        case '{':
                            depth++;
                            if (depth == 2) view = key;
                            key = null;
                            break;
                        case '}':
                            depth--;
                            key = null;
                            break;
                        case '[':
                            for (i++; i < tokens.Count && tokens[i].Kind != ']'; i++)
                            {
                                if (tokens[i].Kind != 's' || depth != 2 || view == null || key == null) continue;
                                string compact = key.Replace(" ", "");
                                if (compact == "EntityList") found.Add("MVDENTITY\t" + view + "\t" + tokens[i].Text);
                                else if (compact == "PropertySetList") found.Add("MVDPSET\t" + view + "\t" + tokens[i].Text);
                            }

                            key = null;
                            break;
                        case 's':
                            if (i + 1 < tokens.Count && tokens[i + 1].Kind == ':') key = text;
                            else if (depth == 2 && view != null && key == "Version") found.Add("MVD\t" + view + "\t" + text);
                            break;
                    }
                }
            }
            catch (Exception)
            {
                return; // not the expected file: no lists
            }

            // per view, in the file's order: the MVD line (Version or "-"), then the entities and the sets in ordinal order
            foreach (string view in found.Select(l => l.Split('\t')[1]).Distinct(StringComparer.Ordinal).ToList())
            {
                lines.Add(found.FirstOrDefault(l => l.StartsWith("MVD\t" + view + "\t", StringComparison.Ordinal)) ?? "MVD\t" + view + "\t-");
                foreach (string kind in new[] { "MVDENTITY\t", "MVDPSET\t" })
                {
                    lines.AddRange(found.Where(l => l.StartsWith(kind + view + "\t", StringComparison.Ordinal))
                        .Select(l => l.Split('\t')[2]).OrderBy(n => n, StringComparer.Ordinal).Select(n => kind + view + "\t" + n));
                }
            }
        }

        /// <summary>Tokens of a JSON text: <c>{ } [ ] : ,</c> and strings (<c>s</c>, unescaped); other values are skipped.</summary>
        private static IEnumerable<(char Kind, string Text)> JsonTokens(string json)
        {
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '{' || c == '}' || c == '[' || c == ']' || c == ':' || c == ',')
                {
                    yield return (c, "");
                }
                else if (c == '"')
                {
                    var text = new System.Text.StringBuilder();
                    for (i++; i < json.Length && json[i] != '"'; i++)
                    {
                        if (json[i] == '\\' && i + 1 < json.Length)
                        {
                            i++;
                            char e = json[i];
                            if (e == 'u' && i + 4 < json.Length)
                            {
                                text.Append((char)Convert.ToInt32(json.Substring(i + 1, 4), 16));
                                i += 4;
                            }
                            else text.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e);
                        }
                        else text.Append(json[i]);
                    }

                    yield return ('s', text.ToString());
                }
            }
        }

        public static string Text(IEnumerable<string> lines) => string.Join("\n", lines) + "\n";

        /// <summary>
        /// Revit shared parameter file: GROUP id name; PARAM guid name type category group visible description. The name is
        /// <c>Pset.Property</c> (with <c>[Type]</c> in the type file) and the description carries the IFC type.
        /// </summary>
        private static void AddSharedParameters(List<string> lines, string path, string scope)
        {
            if (!File.Exists(path))
            {
                return;
            }

            var groups = new Dictionary<string, string>(StringComparer.Ordinal);
            var rows = new List<string>();
            foreach (string raw in File.ReadLines(path))
            {
                string[] f = raw.Split('\t');
                if (f[0] == "GROUP" && f.Length >= 3)
                {
                    groups[f[1]] = f[2];
                }
                else if (f[0] == "PARAM" && f.Length >= 8)
                {
                    string group = groups.TryGetValue(f[5], out var g) ? g : "";
                    string name = f[2];
                    if (name.EndsWith("[Type]", StringComparison.Ordinal))
                    {
                        name = name.Substring(0, name.Length - "[Type]".Length);
                    }

                    string property = name.StartsWith(group + ".", StringComparison.Ordinal) ? name.Substring(group.Length + 1) : name;
                    rows.Add(string.Join("\t", "PARAM", scope, group, property, f[3], f[7].Trim().Length == 0 ? "-" : f[7].Trim()));
                }
            }

            lines.AddRange(rows.Distinct().OrderBy(r => r, StringComparer.Ordinal));
        }
    }
}
