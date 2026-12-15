using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BIMinFormation.Ids;

namespace BIMinFormation.Exporter
{
    /// <summary>One property of the exporter's own Pset definitions (<c>PSET</c> line of the inventory, plan I.19 Z4).</summary>
    public sealed class ExporterPsetEntry
    {
        public ExporterPsetEntry(string propertySet, string property, IReadOnlyList<string> parameters, string? propertyType,
            string? calculator, IReadOnlyList<string> entities)
        {
            PropertySet = propertySet;
            Property = property;
            Parameters = parameters;
            PropertyType = propertyType;
            Calculator = calculator;
            Entities = entities;
        }

        public string PropertySet { get; }
        public string Property { get; }

        /// <summary>The Revit parameter names the exporter reads, in order (<c>Pset_X.Prop</c>, then <c>Prop</c>).</summary>
        public IReadOnlyList<string> Parameters { get; }

        /// <summary>The exporter's <c>PropertyType</c> (<c>Label</c>, <c>PositiveLength</c>…).</summary>
        public string? PropertyType { get; }

        /// <summary>The calculator class that fills the value when the parameter is empty (only one that exists in the code).</summary>
        public string? Calculator { get; }

        /// <summary>
        /// Whether <see cref="Calculator"/> writes a value on every occurrence whatever the model holds. Read in the revit-ifc
        /// code (Release_26 and Release_27): IsExternalCalculator falls back to the type function, the host and then false
        /// (CategoryUtil.IsElementExternal); ReferenceCalculator to the type name. The other calculators read a parameter
        /// or model data that may be empty: FireRatingCalculator reads the "Fire Rating" parameter and writes nothing without
        /// it (measured on Snowdon, 2026: 10 of 25 door types left without Pset_DoorCommon.FireRating; usage test of
        /// 15/12/2026). Neither writes on an element type.
        /// </summary>
        public bool CalculatorAlwaysWrites => Calculator is "IsExternalCalculator" or "ReferenceCalculator";

        /// <summary>
        /// Whether <see cref="Calculator"/> only reads parameters the plugin reads too, so an empty model means an empty IFC:
        /// FireRatingCalculator reads <c>Pset_X.FireRating</c>, <c>FireRating</c> and "Fire Rating" (revit-ifc Release_26 and
        /// Release_27), and the plugin reads those and the built-in (<see cref="ExporterBuiltIns"/>).
        /// </summary>
        public bool CalculatorOnlyReadsParameters => Calculator is "FireRatingCalculator";

        public IReadOnlyList<string> Entities { get; }
    }

    /// <summary>
    /// What the IFC exporter of a Revit version writes, read in the revit-ifc code (plan I.19, lots Z1 and Z3): the generated
    /// inventory <c>Catalog/exporter-map-&lt;year&gt;.txt</c> (tools/exporter-map). It says whether an attribute with no line in
    /// <see cref="AttributePaths"/> is written by some exporter function (not mapped yet) or by none (proven not written).
    /// </summary>
    public sealed class ExporterMap
    {
        private static readonly ConcurrentDictionary<int, ExporterMap?> Cache = new ConcurrentDictionary<int, ExporterMap?>();

        private readonly HashSet<string> _pairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _late = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, ExporterPsetEntry> _psets = new Dictionary<string, ExporterPsetEntry>(StringComparer.Ordinal);
        private readonly HashSet<string> _sets = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _preCreated = new Dictionary<string, string[]>(StringComparer.Ordinal);

        public int Year { get; private set; }

        /// <summary>The code read (e.g. <c>revit-ifc Release_27.x.x b8f596d… (IFC 27.4.0.30)</c>).</summary>
        public string Origin { get; private set; } = "";

        /// <summary>The revit-ifc branch of <see cref="Origin"/> (<c>Release_27.x.x</c>).</summary>
        public string Branch => Origin.Split(' ').FirstOrDefault(t => t.StartsWith("Release_", StringComparison.Ordinal)) ?? Origin;

        /// <summary>The inventory of the year, or <c>null</c> when there is none yet (the plugin keeps the old behavior).</summary>
        public static ExporterMap? For(int year) => Cache.GetOrAdd(year, Load);

        /// <summary>
        /// The exporter writes the attribute in the entity or in an ancestor of it (<paramref name="schema"/> <c>null</c>: the
        /// entity and <c>IfcRoot</c>), or the attribute is set somewhere outside the instance functions (a <c>LATE</c> line,
        /// whose entity only the code says): then it is not proven that it does not come out.
        /// </summary>
        public bool Writes(IfcSchemaCatalog? schema, string entity, string attribute)
        {
            if (_late.Contains(attribute)) return true;
            var ancestry = schema?.Entity(entity) != null
                ? schema.Ancestry(entity).Select(e => e.Name)
                : new[] { entity, "IfcRoot" };
            return ancestry.Any(name => _pairs.Contains(name + "." + attribute));
        }

        /// <summary>
        /// The exporter's own definition of a standard property in the schema's block (<c>ExporterInitializer_PsetDef</c>), or
        /// <c>null</c> when the exporter does not define it (plan I.19 Z4).
        /// </summary>
        public ExporterPsetEntry? Property(IfcSchemaCatalog schema, string propertySet, string property) =>
            _psets.TryGetValue(Block(schema.Version) + "\t" + propertySet + "\t" + property, out var entry) ? entry : null;

        /// <summary>
        /// The standard parameter of a property the exporter defines but Revit does not install (plan I.19 Z4): the name the
        /// exporter reads first (<c>Pset_X.Prop</c>) and the Revit type of its <c>PropertyType</c>; <c>null</c> when the
        /// exporter does not define it, reads no parameter for it or its type has no Revit spec.
        /// </summary>
        public StandardParameter? StandardParameter(IfcSchemaCatalog schema, ExporterCatalog exporter, string propertySet, string property)
        {
            var entry = Property(schema, propertySet, property);
            if (entry == null || entry.PropertyType == null
                || !entry.Parameters.Contains(propertySet + "." + property, StringComparer.Ordinal))
                return null;
            var type = DataTypeMap.Resolve(entry.PropertyType, exporter);
            if (!type.IsSupported) return null;
            return new StandardParameter(ParameterScope.Instance, propertySet, property, RevitDataType(type.RevitSpec!), null, type.PropertyType);
        }

        /// <summary>The installed parameter of a property, or the one the exporter's definition reads (plan I.19 Z4).</summary>
        public static StandardParameter? FindStandardParameter(IfcSchemaCatalog schema, ExporterCatalog exporter, string propertySet,
            string property) =>
            exporter.FindStandardParameter(propertySet, property, ParameterScope.Instance)
            ?? exporter.FindStandardParameter(propertySet, property, ParameterScope.Type)
            ?? For(exporter.Year)?.StandardParameter(schema, exporter, propertySet, property);

        /// <summary>
        /// Properties the exporter calculates by itself and joins to this standard set of the element type, after the parameter
        /// template has left out what was not asked for (revit-ifc <c>PreCreatedPsetProperties</c>, merged in
        /// <c>PropertyUtil</c>): with the set exported they come out even when no specification asks for them, and no export
        /// option takes them out (IFC 4.3 door and window panel). Empty when there are none.
        /// </summary>
        public IReadOnlyList<string> AddedToType(IfcSchemaCatalog schema, string propertySet) =>
            _preCreated.TryGetValue(Block(schema.Version) + "\t" + propertySet, out var properties) ? properties : Array.Empty<string>();

        /// <summary>The exporter defines this standard set in the schema's block (plan I.19 Z4).</summary>
        public bool HasPropertySet(IfcSchemaCatalog schema, string propertySet) => _sets.Contains(Block(schema.Version) + "\t" + propertySet);

        private static string Block(IfcSchemaVersion version) => version switch
        {
            IfcSchemaVersion.Ifc2X3 => "IFC2X3",
            IfcSchemaVersion.Ifc4 => "IFC4",
            _ => "IFC4X3",
        };

        /// <summary>The type name of the Revit shared parameter files for a spec (<c>Length</c> → <c>LENGTH</c>).</summary>
        private static string RevitDataType(string spec) => spec switch
        {
            "String.Text" => "TEXT",
            "Boolean.YesNo" => "YESNO",
            "Int.Integer" => "INTEGER",
            _ => spec.ToUpperInvariant(),
        };

        public static ExporterMap Parse(TextReader reader, int year)
        {
            var map = new ExporterMap { Year = year };
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith("# Origem: ", StringComparison.Ordinal))
                {
                    map.Origin = line.Substring("# Origem: ".Length).Trim();
                    continue;
                }

                if (line.Length == 0 || line[0] == '#') continue;
                string[] f = line.Split('\t');
                if (f[0] == "ATTR" && f.Length > 2) map._pairs.Add(f[1] + "." + f[2]);
                else if (f[0] == "LATE" && f.Length > 1) map._late.Add(f[1]);
                else if (f[0] == "PRECREATED" && f.Length > 3)
                {
                    // PRECREATED set properties schemas condition location
                    var blocks = f[3] == "-" ? new[] { "IFC2X3", "IFC4", "IFC4X3" } : f[3].Split(',');
                    foreach (string block in blocks) map._preCreated[block + "\t" + f[1]] = f[2].Split(',');
                }
                else if (f[0] == "PSET" && f.Length > 7)
                {
                    // PSET set property parameters PropertyType calculator entities schema
                    map._psets[f[7] + "\t" + f[1] + "\t" + f[2]] = new ExporterPsetEntry(f[1], f[2],
                        f[3] == "-" ? new string[0] : f[3].Split(','),
                        f[4] == "-" ? null : f[4],
                        f[5] == "-" ? null : f[5],
                        f[6] == "-" ? new string[0] : f[6].Split(','));
                    map._sets.Add(f[7] + "\t" + f[1]);
                }
            }

            return map;
        }

        private static ExporterMap? Load(int year)
        {
            string resource = "BIMinFormation.Exporter.Catalog.exporter-map-" + year + ".txt";
            using var stream = typeof(ExporterMap).GetTypeInfo().Assembly.GetManifestResourceStream(resource);
            if (stream == null) return null;
            using var reader = new StreamReader(stream);
            return Parse(reader, year);
        }
    }
}
