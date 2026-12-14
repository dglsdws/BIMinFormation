using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;

namespace BIMinFormation.Core.Mapping
{
    /// <summary>
    /// Revit IFC export window configuration built from the specifications (the same decisions as
    /// <see cref="ExportChecklist"/>): IFC version, base quantities, standard sets and PropertySets file. The Export button
    /// saves this configuration in the project and opens the Revit window with it; Revit does the export.
    /// </summary>
    public sealed class ExportSetup
    {
        /// <summary>Configuration name in the export window list.</summary>
        public const string DefaultName = "BIMinFormation (IDS)";

        public string Name { get; private set; } = DefaultName;

        /// <summary>Name in the <c>IFCVersion</c> enum (e.g. <c>IFC4DTV</c>); <c>null</c> when this Revit does not deliver the schema.</summary>
        public string? IfcVersion { get; private set; }

        public bool BaseQuantities { get; private set; }
        public bool CommonPropertySets { get; private set; } = true;
        public bool InternalRevitPropertySets { get; private set; }

        /// <summary>User PropertySets file; <c>null</c> when the specifications only ask for standard sets.</summary>
        public string? PropertySetsFile { get; private set; }

        /// <summary>Reasons not to export (e.g. IFC 4.3 in Revit 2023).</summary>
        public List<string> Problems { get; } = new List<string>();

        /// <summary>Mapping warnings: requirements the PropertySets file cannot meet (type conflict, no output).</summary>
        public List<string> MappingWarnings { get; } = new List<string>();

        public bool CanExport => IfcVersion != null && Problems.Count == 0;

        /// <summary>
        /// Only the standard sets the specifications ask for (project option, see <c>ProjectProfile.ExportOnlyRequested</c>):
        /// the common sets are turned off when no specification asks for one, and, where the exporter allows (Revit 2027
        /// parameter template), every standard set and property outside <see cref="RequestedSets"/> is left out.
        /// </summary>
        public bool OnlyRequested { get; private set; }

        /// <summary>
        /// Standard sets the exporter generates (<c>Pset_</c> common and <c>Qto_</c>) asked for in the applicability or the
        /// requirements, with the properties asked for (<c>null</c> = every property of the set); <c>null</c> when a
        /// specification names the set by a pattern (then nothing is left out).
        /// </summary>
        public IReadOnlyDictionary<string, ISet<string>?>? RequestedSets { get; private set; }

        /// <summary>
        /// Whether the quantity sets can be left out by name. Not in IFC2X3 when a specification asks for "BaseQuantities":
        /// the IDS names the IfcElementQuantity of the IFC2X3, the Revit 2027 parameter template lists the quantity sets by
        /// their Qto_ names, and leaving out the Qto_ sets not asked for left the IFC without any quantity (user feedback of
        /// 06/12/2026, NL .ids, (4.1) Ruimtes failing in an IFC exported by the Export button).
        /// </summary>
        public bool RestrictQuantities { get; private set; } = true;

        /// <summary>
        /// A standard property the plugin fills by itself (the project address in Pset_Address, IFC 4.3 in 2027) also goes
        /// out when only the requested sets are exported.
        /// </summary>
        public void AlsoRequest(string set, string property)
        {
            if (RequestedSets == null) return; // nothing is left out
            var requested = new Dictionary<string, ISet<string>?>(System.StringComparer.Ordinal);
            foreach (var pair in RequestedSets) requested[pair.Key] = pair.Value;
            if (!requested.TryGetValue(set, out var properties)) requested[set] = new HashSet<string>(System.StringComparer.Ordinal) { property };
            else if (properties != null) requested[set] = new HashSet<string>(properties, System.StringComparer.Ordinal) { property };
            RequestedSets = requested;
            CommonPropertySets = true;
        }

        /// <summary>
        /// Standard properties (<c>Set.Property</c>) the exporter writes in a requested set of the element type even though no
        /// specification asks for them: it calculates them itself and joins them after the parameter template
        /// (<see cref="ExporterMap.AddedToType"/>; Revit 2027, IFC 4.3 door and window panel). Empty when everything requested
        /// goes out alone, or when nothing is left out.
        /// </summary>
        public IReadOnlyList<string> AddedByExporter(IfcSchemaVersion schema, ExporterCatalog exporter)
        {
            if (!OnlyRequested || RequestedSets == null || exporter.Year < 2027 || !(ExporterMap.For(exporter.Year) is { } map))
                return new string[0];
            var catalog = IfcSchemaCatalog.For(schema);
            return RequestedSets.Where(p => p.Value != null)
                .OrderBy(p => p.Key, System.StringComparer.Ordinal)
                .SelectMany(p => map.AddedToType(catalog, p.Key).Where(n => !p.Value!.Contains(n)).Select(n => p.Key + "." + n))
                .ToList();
        }

        public static ExportSetup Build(IEnumerable<Specification> specifications, IfcSchemaVersion schema,
            ExporterCatalog exporter, string? propertySetsFile, bool onlyRequested = false)
        {
            var specs = specifications.ToList();
            var catalog = IfcSchemaCatalog.For(schema);
            var origins = specs.SelectMany(s => s.Requirements.Facets)
                .Select(f => ValueOrigins.Classify(f, catalog, exporter).Origin)
                .ToList();
            var requested = Requested(specs, catalog, exporter);
            var setup = new ExportSetup
            {
                BaseQuantities = origins.Contains(ValueOrigin.ExporterQuantity),
                PropertySetsFile = propertySetsFile,
                OnlyRequested = onlyRequested,
                RequestedSets = requested,
                RestrictQuantities = schema != IfcSchemaVersion.Ifc2X3 || !specs
                    .SelectMany(s => s.Applicability.Facets.Concat(s.Requirements.Facets)).OfType<PropertyFacet>()
                    .Any(f => f.PropertySet is SimpleValue { Text: "BaseQuantities" }),
                CommonPropertySets = !onlyRequested || requested == null || requested.Keys.Any(k => !k.StartsWith("Qto_", System.StringComparison.Ordinal) && k != "BaseQuantities"),
            };

            string? version = schema switch
            {
                // the Design Transfer View, with quantities; it also drops the sets outside its certified list
                // (Pset_DoorWindowGlazingType…), which the mapping puts in user sets (ExporterCatalog.WritesInExportView)
                IfcSchemaVersion.Ifc2X3 or IfcSchemaVersion.Ifc4 => ExporterCatalog.ExportVersion(schema),
                // 2026+: IFC4x3 writes IFC4X3_ADD2 with quantities; 2025: only the Reference View (no quantities);
                // 2023.1/2024: experimental (IFC4X3 header)
                IfcSchemaVersion.Ifc4X3Add2 when exporter.Year >= 2025 => "IFC4x3",
                _ => null,
            };

            if (version == null)
            {
                setup.Problems.Add(Tr.T("As fichas pedem IFC 4.3 (IFC4X3_ADD2), que o Revit ") + exporter.Year + Tr.T(" não entrega: ")
                                   + (exporter.CanExport(schema)
                                       ? Tr.T("o 4.3 experimental grava o cabeçalho IFC4X3 e não exporta quantidades.")
                                       : Tr.T("esta versão não tem IFC 4.3."))
                                   + Tr.T(" Exporte do Revit 2026 ou mais novo."));
            }
            else if (schema == IfcSchemaVersion.Ifc4X3Add2 && setup.BaseQuantities && !exporter.Ifc4x3WithQuantities)
            {
                setup.Problems.Add(Tr.T("As fichas pedem quantidades (Qto_), e o Revit ") + exporter.Year + Tr.T(" exporta IFC 4.3 só na Vista ")
                                   + Tr.T("de Referência, que não grava quantidades. Exporte do Revit 2026 ou mais novo (Vista de ")
                                   + Tr.T("Transferência de Projeto IFC4x3)."));
                version = null;
            }
            else if (!exporter.IfcVersions.Contains(version))
            {
                setup.Problems.Add(Tr.T("O exportador do Revit ") + exporter.Year + Tr.T(" não tem a opção ") + version + ".");
                version = null;
            }

            setup.IfcVersion = version;
            return setup;
        }

        /// <summary>
        /// Whether the exporter writes a standard set (where it applies) with this
        /// configuration: in 2023–2026 every common set goes out together (one switch), in 2027 the parameter template leaves
        /// out a standard set no specification asks for when only the requested sets are exported. A standard <c>Pset_</c>
        /// property the exporter does not generate as the IDS asks is not put in a user set with the same name where this
        /// holds: the element would get two sets of that name, which the openBIM practice does not admit (IfcTester joins the
        /// names but checks type and value in one set only; measured in Revit 2026, PR.21.35 CHUVEIRO AUTOMATICO,
        /// <c>Pset_FireSuppressionTerminalTypeCommon.Status</c>). User decision of 07/12/2026.
        /// </summary>
        internal static System.Func<string, bool> StandardSetWritten(IReadOnlyList<Specification> specifications, IfcSchemaCatalog catalog,
            ExporterCatalog exporter, bool onlyRequested)
        {
            var requested = Requested(specifications, catalog, exporter);
            bool common = !onlyRequested || requested == null
                          || requested.Keys.Any(k => !k.StartsWith("Qto_", System.StringComparison.Ordinal) && k != "BaseQuantities");
            // a set Revit installs no parameter for, but that the exporter's own definitions write (inventory, plan I.19 Z4)
            var map = ExporterMap.For(exporter.Year);
            // and only inside the certified list of the view the plugin exports with (IFC4 Design Transfer View, IFC2x3 CV2)
            return set => (exporter.HasStandardSet(set) || map?.HasPropertySet(catalog, set) == true)
                          && exporter.WritesInExportView(catalog.Version, set)
                          && (exporter.Year < 2027 ? common : !onlyRequested || requested == null || requested.ContainsKey(set));
        }

        /// <summary>See <see cref="RequestedSets"/>.</summary>
        private static Dictionary<string, ISet<string>?>? Requested(IEnumerable<Specification> specifications, IfcSchemaCatalog catalog,
            ExporterCatalog exporter)
        {
            var sets = new Dictionary<string, ISet<string>?>(System.StringComparer.Ordinal);
            foreach (var facet in specifications.SelectMany(s => s.Applicability.Facets.Concat(s.Requirements.Facets)).OfType<PropertyFacet>())
            {
                if (!(facet.PropertySet is SimpleValue set))
                {
                    return null; // a pattern may name any standard set
                }

                var origin = ValueOrigins.Classify(facet, catalog, exporter).Origin;
                if (origin != ValueOrigin.StandardParameter && origin != ValueOrigin.ExporterQuantity) continue;
                if (!(facet.BaseName is SimpleValue name))
                {
                    sets[set.Text] = null;
                    continue;
                }

                if (sets.TryGetValue(set.Text, out var properties))
                {
                    properties?.Add(name.Text);
                }
                else
                {
                    sets[set.Text] = new HashSet<string>(System.StringComparer.Ordinal) { name.Text };
                }
            }

            return sets;
        }
    }
}
