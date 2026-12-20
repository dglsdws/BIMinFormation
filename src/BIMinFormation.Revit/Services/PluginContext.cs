using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Core.Profile;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// What the windows need from a document: profile (from the .rvt, or from the user preferences), loaded specifications,
    /// target schema, catalogs and the model reader. The specifications are cached while the files do not change.
    /// </summary>
    public sealed class PluginContext
    {
        private static string? _cacheKey;
        private static IdsLibrary? _cacheLibrary;

        public ProjectProfile Profile { get; }
        public IdsLibrary Library { get; }
        public IfcSchemaVersion Schema { get; }
        public IfcSchemaCatalog SchemaCatalog { get; }
        public ExporterCatalog Exporter { get; }
        public ProfileStatus Status { get; }
        public ModelReader Reader { get; }

        /// <summary>User sets per entity, as the PropertySets file will declare them.</summary>
        public ExportMapping Mapping { get; }

        /// <summary>Mapping format: the one of the Revit exporter in use.</summary>
        public MappingFormat Format { get; }

        /// <summary>Data type required by the .ids for each (set, property).</summary>
        public IReadOnlyDictionary<string, string> DataTypes { get; }

        /// <summary>Properties the specifications in use ask of each set the exporter builds itself (see <see cref="DroppedWeight"/>).</summary>
        private readonly Dictionary<string, List<string>> _builtSetQuantities;

        /// <summary>Why a weight given in the Qto parameter does not reach the IFC (the 2027 column); <c>null</c> when it does.</summary>
        public string? DroppedWeight(string? entity, string propertySet, string property) =>
            ValueOrigins.DropsGivenWeight(Exporter, entity, propertySet, property,
                _builtSetQuantities.TryGetValue(propertySet, out var asked) ? asked : (IEnumerable<string>)Array.Empty<string>());

        private Core.Classification.ClassificationScheme? _scheme;
        private Core.Classification.Recognizer? _recognizer;

        /// <summary>
        /// Identity specifications and classification systems of the .ids in use, built once per context (report of
        /// 10/12/2026: built again for every element shown).
        /// </summary>
        public Core.Classification.ClassificationScheme Scheme => _scheme ??= Core.Classification.ClassificationScheme.From(Library.Specifications, SchemaCatalog);

        /// <summary>Recognizer of the specifications in use, built once per context.</summary>
        public Core.Classification.Recognizer Recognizer => _recognizer ??= new Core.Classification.Recognizer(Library.Specifications);

        private HashSet<(string Set, string Property)>? _conditions;

        /// <summary>
        /// Properties some specification applies by (<c>Info_Group.Sistema_Construtivo = 'Alvenaria'</c>), built once per
        /// context (Neon OPT-01: built again for every element read in Fill In Parameters).
        /// </summary>
        public HashSet<(string Set, string Property)> Conditions => _conditions ??= new HashSet<(string, string)>(Library.Specifications
            .SelectMany(s => s.Applicability.Facets.OfType<PropertyFacet>())
            .Where(p => p.PropertySet is SimpleValue && p.BaseName is SimpleValue)
            .Select(p => (((SimpleValue)p.PropertySet).Text, ((SimpleValue)p.BaseName).Text)));

        public static InstalledParameters Installed => InstalledParameters.Current;

        private PluginContext(ProjectProfile profile, ProfileStatus status, IdsLibrary library, IfcSchemaVersion schema,
            ExporterCatalog exporter)
        {
            Profile = profile;
            Status = status;
            Library = library;
            Schema = schema;
            SchemaCatalog = IfcSchemaCatalog.For(schema);
            Exporter = exporter;
            var dataTypes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var facet in library.Specifications.SelectMany(s => s.Applicability.Facets.Concat(s.Requirements.Facets)).OfType<PropertyFacet>())
            {
                if (facet.PropertySet is SimpleValue p && facet.BaseName is SimpleValue b && facet.DataType != null)
                {
                    string key = p.Text + "/" + b.Text;
                    if (!dataTypes.ContainsKey(key))
                    {
                        dataTypes[key] = facet.DataType;
                    }
                }
            }

            DataTypes = dataTypes;
            Format = MappingFormats.ForRevitYear(exporter.Year); // the format of the Revit exporter in use
            // only the specifications in use in the model (or all, by the option or before the first computation)
            Mapping = ExportMapping.Build(profile.MappedSpecifications(library.Specifications), schema, exporter, profile, Format);
            _builtSetQuantities = profile.MappedSpecifications(library.Specifications)
                .SelectMany(s => s.Applicability.Facets.Concat(s.Requirements.Facets)).OfType<PropertyFacet>()
                .Where(f => f.PropertySet is SimpleValue set && ValueOrigins.SetsBuiltByExporter.Contains(set.Text) && f.BaseName is SimpleValue)
                .GroupBy(f => ((SimpleValue)f.PropertySet).Text)
                .ToDictionary(g => g.Key, g => g.Select(f => ((SimpleValue)f.BaseName).Text).Distinct().ToList());
            Reader = new ModelReader((s, p) => DataTypes.TryGetValue(s + "/" + p, out var t) ? t : null, Mapping, SchemaCatalog, DroppedWeight);
        }

        /// <summary>Document profile; without a profile in the .rvt, a new profile with the folder from the preferences.</summary>
        public static ProjectProfile LoadProfile(Document document)
        {
            ProjectProfile? profile = null;
            try
            {
                profile = ProfileStorage.Load(document);
            }
            catch (Exception ex)
            {
                Log.Error("Unreadable project profile; using the user preferences.", ex);
            }

            if (profile == null)
            {
                var settings = PluginSettings.Load();
                profile = new ProjectProfile { IdsFolder = settings.IdsFolder };
                if (settings.IdsFile != null) profile.IdsFiles = new List<string> { settings.IdsFile };
            }

            return profile;
        }

        /// <summary>
        /// Builds the context, or returns <c>null</c> with a message about what is missing (folder not chosen, no specifications,
        /// no schema defined).
        /// </summary>
        public static PluginContext? Create(Document document, out string? problem)
        {
            var profile = LoadProfile(document);
            RevitLinks.ResolveNames(document, profile); // links: parameter name in the language of the Revit in use
            var exporter = RuntimeExporter.Current.WithReferenceView(profile.ReferenceView); // IFC4: DTV or RV (plan, I.29)
            var status = ProfileStatus.Evaluate(profile, exporter);
            // no source is the plugin without .ids (plan, I.28): an empty library; a source without specifications is a problem
            if (status.Library == null || (status.Library.Specifications.Count == 0 && !string.IsNullOrWhiteSpace(profile.IdsFolder)))
            {
                problem = status.Summary;
                return null;
            }

            if (status.Schema == null)
            {
                problem = Tr.T("Defina o esquema IFC alvo em Configurações (os .ids misturam versões).");
                return null;
            }

            problem = null;
            return new PluginContext(profile, status, Cached(profile, status.Library), status.Schema.Value, exporter);
        }

        /// <summary>
        /// The same context with another profile (a link saved or undone, I.14 R3-02): the mapping and the model reader are
        /// built again from it, the .ids, the schema and the exporter stay (nothing is read from disk).
        /// </summary>
        public PluginContext WithProfile(Document document, ProjectProfile profile)
        {
            RevitLinks.ResolveNames(document, profile);
            return new PluginContext(profile, Status, Library, Schema, Exporter);
        }

        private static IdsLibrary Cached(ProjectProfile profile, IdsLibrary fresh)
        {
            string key = string.Join("|", profile.ResolveFiles().Select(f => f + "@" + (File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks : 0)));
            if (key == _cacheKey && _cacheLibrary != null)
            {
                return _cacheLibrary;
            }

            _cacheKey = key;
            _cacheLibrary = fresh;
            return fresh;
        }
    }
}
