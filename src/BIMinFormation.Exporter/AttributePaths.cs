using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BIMinFormation.Ids;

namespace BIMinFormation.Exporter
{
    /// <summary>How an IFC attribute gets its value from Revit.</summary>
    public enum AttributePathKind
    {
        /// <summary>A Revit field (<c>BuiltInParameter</c>), e.g. project number → <c>IfcProject.Name</c>.</summary>
        BuiltIn,

        /// <summary>An exporter override parameter (<c>IfcName</c>, <c>IfcDescription</c>…); Apply creates it.</summary>
        Override,

        /// <summary>Written by the exporter (GlobalId, OwnerHistory…): read only.</summary>
        Exporter,

        /// <summary>Entity and predefined type of the element (IfcExportAs and the predefined type parameter): read only here.</summary>
        Classification,

        /// <summary>Measured: this Revit does not write the attribute.</summary>
        None,
    }

    /// <summary>One line of the paths file: where an attribute of an entity comes from, in a range of Revit versions.</summary>
    public sealed class AttributePath
    {
        public string Entity { get; }
        public string Attribute { get; }
        public AttributePathKind Kind { get; }

        /// <summary>
        /// The parameter written: the <c>BuiltInParameter</c> name, or the first override parameter; <c>null</c> for exporter,
        /// classification and none.
        /// </summary>
        public string? Detail => Parameters.Count > 0 ? Parameters[0] : null;

        /// <summary>
        /// The parameters the exporter reads, in its order (the first one with a value wins; e.g. <c>IfcName</c>, then
        /// <c>NameOverride</c>). The window writes the first.
        /// </summary>
        public IReadOnlyList<string> Parameters { get; }

        /// <summary>
        /// What the exporter writes when the parameters are empty: a <c>BuiltInParameter</c> name (<c>ROOM_NUMBER</c>),
        /// <c>name</c> (the element name), <c>attr:X</c> (the value of attribute X) or <c>=text</c> (a fixed text); <c>null</c> = nothing.
        /// </summary>
        public string? Fallback { get; }

        /// <summary>Schemas the line holds for (e.g. <c>IFC2X3</c>, <c>IFC4</c>); <c>null</c> = all.</summary>
        public IReadOnlyCollection<string>? Schemas { get; }

        /// <summary>Revit spec of a parameter to create that is not text (e.g. <c>length</c>); <c>null</c> = text.</summary>
        public string? Spec { get; }

        /// <summary>
        /// Override: the exporter reads the parameters on the Revit type of the element (option <c>on=type</c>; e.g.
        /// <c>WINDOW_PARTITIONING_TYPE</c>), so the window reads and writes them there (the value holds for every element of
        /// the type, plan I.16 V2).
        /// </summary>
        public bool OnType { get; }

        /// <summary>
        /// None: the exporter writes the value only on this IFC type object (option <c>typeobject=</c>, e.g. <c>IfcDoorType</c>),
        /// not on the occurrence the .ids check (plan, I.16 V2); <c>null</c> = not written at all.
        /// </summary>
        public string? TypeObject { get; }

        /// <summary>
        /// Override on a family type: the exporter reads the parameter on the "original symbol" of each instance
        /// (<c>ExporterIFCUtils.GetOriginalSymbol</c>, option <c>read=original</c>), which in Revit 2027 is a hidden copy of
        /// the type; the plugin reads the value there and writes it on both (plan, I.18.2).
        /// </summary>
        public bool ReadsOriginal { get; }

        /// <summary>
        /// Exporter: what the exporter writes the value from (option <c>from=</c>, underscores for spaces, e.g.
        /// <c>from=dimensões_do_tipo</c>); <c>null</c> = not said (plan, I.19 Z2).
        /// </summary>
        public string? From { get; }

        /// <summary>
        /// None: why the exporter does not write a value the user can set (option <c>cause=</c>, underscores for spaces):
        /// <c>null</c> (the code passes a fixed null), <c>schema</c> (written only in another schema) or <c>fixed:text</c>
        /// (always that text); <c>null</c> = measured without a known cause (plan, I.19 Z2).
        /// </summary>
        public string? Cause { get; }

        /// <summary>
        /// IfcSite: the parameters the exporter reads on the model element that becomes the site (option <c>element=</c>; the
        /// first element exported as IfcSite, e.g. a family of the Site category, or a topography surface). Empty otherwise.
        /// Which wins with both filled is <see cref="ElementOrder"/>.
        /// </summary>
        public IReadOnlyList<string> ElementParameters { get; }

        /// <summary>
        /// Option <c>elementorder=</c> of a site line: <c>project</c> (default; the Project Information parameters in
        /// <see cref="Parameters"/> win, SiteExporter.ExportSiteBase), <c>first</c> (the element's win: IFCInstanceExporter.SetRoot
        /// reads its IfcName again after the site name) or <c>only</c> (the Project Information ones are lost: SetRoot passes
        /// null as the original Description).
        /// </summary>
        public string ElementOrder { get; }

        /// <summary>
        /// For a site read on a model element (<see cref="ElementParameters"/>): the path of the element's own parameters. The
        /// Project Information ones go in <see cref="ProjectParameters"/> (read first) or, with <c>elementorder=first</c>, in
        /// the fallback (<c>project:SiteName</c>, read after). The Name empty is then the element's IFC name (<c>ifcname</c>,
        /// "Family:Type:Id"), not "Default".
        /// </summary>
        public AttributePath ForElement()
        {
            if (ElementParameters.Count == 0) return this;
            string? fallback = Attribute == "Name" ? "ifcname" : null;
            if (ElementOrder == "first") fallback = "project:" + string.Join(",", Parameters) + (fallback != null ? "|" + fallback : "");
            return new AttributePath(Entity, Attribute, Kind, ElementParameters, FirstYear, LastYear, fallback, Schemas, Spec, OnType, TypeObject,
                ReadsOriginal, From, Cause) { ProjectParameters = ElementOrder == "project" ? Parameters : new string[0] };
        }

        /// <summary>The same line with another fallback (the rest of a <c>project:</c> fallback).</summary>
        public AttributePath WithFallback(string? fallback) =>
            new AttributePath(Entity, Attribute, Kind, Parameters, FirstYear, LastYear, fallback, Schemas, Spec, OnType, TypeObject,
                ReadsOriginal, From, Cause, ElementParameters, ElementOrder) { ProjectParameters = ProjectParameters };

        /// <summary>The Project Information parameters read before the element's (<see cref="ForElement"/>); empty otherwise.</summary>
        public IReadOnlyList<string> ProjectParameters { get; private set; } = new string[0];

        public int FirstYear { get; }
        public int LastYear { get; }

        internal AttributePath(string entity, string attribute, AttributePathKind kind, IReadOnlyList<string> parameters, int firstYear,
            int lastYear, string? fallback, IReadOnlyCollection<string>? schemas, string? spec, bool onType = false, string? typeObject = null,
            bool readsOriginal = false, string? from = null, string? cause = null, IReadOnlyList<string>? elementParameters = null,
            string elementOrder = "project")
        {
            ElementParameters = elementParameters ?? new string[0];
            ElementOrder = elementOrder;
            ReadsOriginal = readsOriginal;
            From = from;
            Cause = cause;
            OnType = onType;
            TypeObject = typeObject;
            Entity = entity;
            Attribute = attribute;
            Kind = kind;
            Parameters = parameters;
            FirstYear = firstYear;
            LastYear = lastYear;
            Fallback = fallback;
            Schemas = schemas;
            Spec = spec;
        }

        public bool AppliesTo(int? year) => year == null || (year >= FirstYear && year <= LastYear);

        /// <summary>The line holds for the schema (<c>null</c> = unknown schema: it holds).</summary>
        public bool AppliesTo(IfcSchemaCatalog? schema) =>
            Schemas == null || schema == null || Schemas.Contains(schema.Name, StringComparer.OrdinalIgnoreCase);

        public override string ToString() => Entity + "." + Attribute + " " + Kind + (Detail != null ? " " + string.Join(",", Parameters) : "")
                                             + (Fallback != null ? " fallback=" + Fallback : "");
    }

    /// <summary>
    /// Path of each IFC attribute in Revit, by exporter version (plan, I.3.1): a hand-written file embedded in the DLL
    /// (<c>Paths/attribute-paths.txt</c>), from the measurements. The lookup goes up the entity's ancestry in the target
    /// schema and the most specific line wins; no line = the attribute does not come out of this Revit.
    /// </summary>
    public static class AttributePaths
    {
        public const string ResourceName = "BIMinFormation.Exporter.Paths.attribute-paths.txt";

        private static readonly Lazy<IReadOnlyList<AttributePath>> Loaded = new Lazy<IReadOnlyList<AttributePath>>(Load);

        public static IReadOnlyList<AttributePath> All => Loaded.Value;

        /// <summary>
        /// The path of an attribute of the entity in this Revit (<paramref name="year"/> <c>null</c> = any version), or
        /// <c>null</c> when nothing was measured. <paramref name="schema"/> <c>null</c>: only the entity itself and
        /// <c>IfcRoot</c> are looked at, whatever the schema.
        /// </summary>
        public static AttributePath? Find(IfcSchemaCatalog? schema, string entity, string attribute, int? year = null)
        {
            // a line only counts where the schema defines the attribute (IfcRoot lines hold for every entity that has it)
            if (schema?.Entity(entity) != null && schema.Attribute(entity, attribute) == null) return null;
            var ancestry = schema?.Entity(entity) != null
                ? schema.Ancestry(entity).Select(e => e.Name).ToList()
                : new List<string> { entity, "IfcRoot" };
            foreach (string name in ancestry)
            {
                var path = All.FirstOrDefault(p => string.Equals(p.Entity, name, StringComparison.OrdinalIgnoreCase)
                                                   && p.Attribute == attribute && p.AppliesTo(year) && p.AppliesTo(schema));
                if (path != null) return path;
            }

            return null;
        }

        /// <summary>The override parameter of the attribute in the entity (e.g. <c>IfcName</c>), or <c>null</c>.</summary>
        public static string? OverrideParameter(IfcSchemaCatalog? schema, string entity, string attribute, int? year = null) =>
            Find(schema, entity, attribute, year) is { Kind: AttributePathKind.Override } path ? path.Detail : null;

        /// <summary>
        /// The override parameter an attribute has in the elements (the generic line, without a specific entity), or
        /// <c>null</c>: for callers that only know the attribute name (the Classification identity).
        /// </summary>
        public static string? OverrideParameter(string attribute) => OverrideParameter(null, "IfcRoot", attribute);

        /// <summary>The attributes with a generic override parameter (attribute → parameter), in file order.</summary>
        public static IEnumerable<KeyValuePair<string, string>> Overrides =>
            All.Where(p => p.Kind == AttributePathKind.Override && p.Entity == "IfcRoot")
                .Select(p => new KeyValuePair<string, string>(p.Attribute, p.Detail!));

        /// <summary>The lines of one entity (no ancestry), e.g. the Project Information fields of <c>IfcProject</c>.</summary>
        public static IEnumerable<AttributePath> Of(string entity, int? year = null) =>
            All.Where(p => string.Equals(p.Entity, entity, StringComparison.OrdinalIgnoreCase) && p.AppliesTo(year));

        private static IReadOnlyList<AttributePath> Load()
        {
            var assembly = typeof(AttributePaths).GetTypeInfo().Assembly;
            using var stream = assembly.GetManifestResourceStream(ResourceName)
                               ?? throw new InvalidOperationException("Attribute paths not embedded: " + ResourceName);
            using var reader = new StreamReader(stream);
            return Parse(reader);
        }

        internal static IReadOnlyList<AttributePath> Parse(TextReader reader)
        {
            var paths = new List<AttributePath>();
            string? line;
            int number = 0;
            while ((line = reader.ReadLine()) != null)
            {
                number++;
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] f = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 5) throw new FormatException("attribute-paths.txt, line " + number + ": 5 columns expected");
                AttributePathKind kind = f[2] switch
                {
                    "builtin" => AttributePathKind.BuiltIn,
                    "override" => AttributePathKind.Override,
                    "exporter" => AttributePathKind.Exporter,
                    "classification" => AttributePathKind.Classification,
                    "none" => AttributePathKind.None,
                    _ => throw new FormatException("attribute-paths.txt, line " + number + ": unknown path '" + f[2] + "'"),
                };
                string[] years = f[4].Split('-');
                int first = int.Parse(years[0]);
                int last = years.Length > 1 ? int.Parse(years[1]) : first;
                string? fallback = null, spec = null, typeObject = null, from = null, cause = null;
                string[]? element = null;
                string elementOrder = "project";
                bool onType = false, readsOriginal = false;
                IReadOnlyCollection<string>? schemas = null;
                foreach (string option in f.Skip(5))
                {
                    int equals = option.IndexOf('=');
                    if (equals <= 0) throw new FormatException("attribute-paths.txt, line " + number + ": option '" + option + "' without '='");
                    string key = option.Substring(0, equals), value = option.Substring(equals + 1);
                    switch (key)
                    {
                        case "fallback": fallback = value; break;
                        case "schemas": schemas = value.Split(','); break;
                        case "spec": spec = value; break;
                        case "on" when value == "type": onType = true; break;
                        case "typeobject": typeObject = value; break;
                        case "element" when kind == AttributePathKind.Override: element = value.Split(','); break;
                        case "elementorder" when value is "project" or "first" or "only": elementOrder = value; break;
                        case "read" when value == "original": readsOriginal = true; break;
                        case "from" when kind == AttributePathKind.Exporter: from = value.Replace('_', ' '); break;
                        case "cause" when kind == AttributePathKind.None
                                          && (value is "null" or "schema" || value.StartsWith("fixed:", StringComparison.Ordinal)):
                            cause = value.Replace('_', ' ');
                            break;
                        default: throw new FormatException("attribute-paths.txt, line " + number + ": unknown option '" + key + "'");
                    }
                }

                var parameters = f[3] == "-" ? new string[0] : f[3].Split(',');
                paths.Add(new AttributePath(f[0], f[1], kind, parameters, first, last, fallback, schemas, spec, onType, typeObject, readsOriginal,
                    from, cause, element, elementOrder));
            }

            return paths;
        }
    }
}
