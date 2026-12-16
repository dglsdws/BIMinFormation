using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Fill;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>A parameter created by the plugin in the project.</summary>
    public sealed class CleanupCandidate
    {
        public ElementId Id { get; set; } = ElementId.InvalidElementId;
        public Guid Guid { get; set; }
        public string Name { get; set; } = "";

        /// <summary>The current mapping (specifications in use) uses the parameter.</summary>
        public bool InMapping => UsedBy.Count > 0;

        /// <summary>Specifications in use (applied to some element) that keep the parameter in the mapping.</summary>
        public IReadOnlyList<string> UsedBy { get; set; } = Array.Empty<string>();

        /// <summary>Filled and read by the exporter, although no specification in use asks for it.</summary>
        public bool Exported { get; set; }

        /// <summary>Elements and types with a value in the parameter.</summary>
        public int WithValue { get; set; }
    }

    /// <summary>
    /// Plugin parameter cleanup: after changing specifications or linking to Revit, parameters the mapping does not use are
    /// left over. The plugin's are the ones in its shared parameter file and the ones it would create for the specifications
    /// in the folder (deterministic GUID). Deleting removes the parameter and its values; the ones in the current mapping are excluded.
    /// </summary>
    public static class ParameterCleanup
    {
        public static List<CleanupCandidate> Find(Document document, PluginContext context)
        {
            var plugin = new HashSet<Guid>(FromParametersFile(context));
            foreach (var specification in context.Library.Specifications)
            {
                foreach (var facet in specification.Requirements.Facets.Concat(specification.Applicability.Facets).OfType<PropertyFacet>())
                {
                    if (!(facet.PropertySet is SimpleValue set) || !(facet.BaseName is SimpleValue name)) continue;
                    if (ValueOrigins.Classify(facet, context.SchemaCatalog, context.Exporter).Origin != ValueOrigin.CustomParameter) continue;
                    string type = DataTypeMap.Resolve(facet.DataType ?? "IFCLABEL", context.Exporter).PropertyType ?? "Label";
                    foreach (string variant in new[] { type, "Label" })
                    {
                        plugin.Add(ParameterGuid.For(set.Text, name.Text, variant, false));
                        plugin.Add(ParameterGuid.For(set.Text, name.Text, variant, true));
                    }
                }
            }

            // in use by name, not by GUID (plan I.22): standard parameters never enter the mapping, and the GUID of one name
            // may differ from what the current schema would ask for
            var used = UsedNames(context);
            var exported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (set, property) in ExportService.FilledStandardProperties(document, context))
            {
                exported.Add(set + "." + property);
                exported.Add(set + "." + property + "[Type]");
            }

            foreach (var path in AttributePaths.All.Where(p => p.Kind == AttributePathKind.Override && p.Detail != null))
            {
                exported.Add(path.Detail!);
                exported.Add(path.Detail + "[Type]");
            }
            // Pset_Address.AddressLines: the Export button keeps the project address there (IFC 4.3 in 2027) without a
            // specification, so no mapping holds it; it is in use, not a leftover
            Guid? address = PluginContext.Installed.Request("Pset_Address.AddressLines")?.Guid;
            var result = new List<CleanupCandidate>();
            var shareds = new FilteredElementCollector(document).OfClass(typeof(SharedParameterElement)).Cast<SharedParameterElement>()
                .Where(s => plugin.Contains(s.GuidValue)).ToList();
            var counts = CountWithValue(document, shareds);
            foreach (var shared in shareds)
            {
                int withValue = counts.TryGetValue(shared.GuidValue, out int count) ? count : 0;
                result.Add(new CleanupCandidate
                {
                    Id = shared.Id,
                    Guid = shared.GuidValue,
                    Name = shared.Name,
                    Exported = withValue > 0 && exported.Contains(shared.Name),
                    UsedBy = used.TryGetValue(shared.Name, out var usedBy) ? usedBy.ToList()
                        : shared.GuidValue == address ? new[] { Tr.T("endereço do projeto (Exportar IFC, IFC 4.3)") }
                        : Array.Empty<string>(),
                    WithValue = withValue,
                });
            }

            return result.OrderBy(c => c.InMapping).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Elements and types with a value in each parameter, in one pass over the document: one collector whose filter is
        /// "has a value in any of them", then each element found is read (Neon OPT-06; before, two whole collectors per
        /// parameter). A text emptied after holding a value still "has value" for Revit (test report of 15/12/2026): it counts
        /// as empty.
        /// </summary>
        private static Dictionary<Guid, int> CountWithValue(Document document, IReadOnlyList<SharedParameterElement> shareds)
        {
            var counts = new Dictionary<Guid, int>();
            if (shareds.Count == 0) return counts;
            var filters = shareds.Select(s => (ElementFilter)new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasValueParameterRule(s.Id)))
                .ToList();
            var filter = filters.Count == 1 ? filters[0] : new LogicalOrFilter(filters);
            var guids = shareds.Select(s => s.GuidValue).ToList();
            foreach (var element in new FilteredElementCollector(document).WherePasses(filter))
            {
                foreach (var guid in guids)
                {
                    var parameter = element.get_Parameter(guid);
                    if (parameter is not { HasValue: true }) continue;
                    if (parameter.StorageType == StorageType.String && string.IsNullOrEmpty(parameter.AsString())) continue;
                    counts[guid] = counts.TryGetValue(guid, out int n) ? n + 1 : 1;
                }
            }

            return counts;
        }

        /// <summary>Parameter names the specifications in use read, with the specifications.</summary>
        private static Dictionary<string, SortedSet<string>> UsedNames(PluginContext context)
        {
            var used = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            void Use(string parameter, string specification)
            {
                foreach (string name in new[] { parameter, parameter + "[Type]" })
                {
                    if (!used.TryGetValue(name, out var list)) used[name] = list = new SortedSet<string>(StringComparer.CurrentCulture);
                    list.Add(specification);
                }
            }

            foreach (var mapped in context.Mapping.Entities.SelectMany(context.Mapping.For)) Use(mapped.Parameter, mapped.Specification);
            foreach (var specification in context.Profile.MappedSpecifications(context.Library.Specifications))
            {
                foreach (var facet in specification.Requirements.Facets.Concat(specification.Applicability.Facets))
                {
                    if (facet is PropertyFacet { PropertySet: SimpleValue set, BaseName: SimpleValue property })
                    {
                        Use(set.Text + "." + property.Text, specification.Name);
                    }
                    else if (facet is AttributeFacet { Name: SimpleValue attribute })
                    {
                        foreach (var path in AttributePaths.All.Where(p => p.Kind == AttributePathKind.Override && p.Detail != null
                                                                           && p.Attribute == attribute.Text))
                        {
                            Use(path.Detail!, specification.Name);
                        }
                    }
                }
            }

            return used;
        }

        /// <summary>GUIDs in the plugin shared parameter file (PARAM lines).</summary>
        private static IEnumerable<Guid> FromParametersFile(PluginContext context)
        {
            string path = string.IsNullOrEmpty(context.Profile.ParametersFile) ? ParameterWriter.DefaultParametersFile : context.Profile.ParametersFile!;
            if (!File.Exists(path)) yield break;
            foreach (string line in File.ReadLines(path))
            {
                var fields = line.Split('\t');
                if (fields.Length > 2 && fields[0] == "PARAM" && Guid.TryParse(fields[1], out var guid)) yield return guid;
            }
        }

        /// <summary>Deletes the parameters (and values) in one transaction; never the ones in the current mapping.</summary>
        public static int Delete(Document document, IEnumerable<CleanupCandidate> candidates)
        {
            var ids = candidates.Where(c => !c.InMapping).Select(c => c.Id).ToList();
            if (ids.Count == 0) return 0;
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: limpar parâmetros"));
            transaction.Start();
            document.Delete(ids);
            transaction.Commit();
            return ids.Count;
        }
    }
}
