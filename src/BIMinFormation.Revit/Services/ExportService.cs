using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Core.Profile;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// Prepares the export through the Revit window: generates the PropertySets file in the format of the Revit in use and
    /// saves the "BIMinFormation (IDS)" configuration in the project.
    /// </summary>
    public static class ExportService
    {
        /// <summary>
        /// PropertySets file of the Export button: a single plugin file, rewritten on every click with the current project (the
        /// Revit window reads the file when exporting). Not the standalone file saved from Settings. One per Revit version: with
        /// two versions open, the Export of one would rewrite the file the other is about to export with.
        /// </summary>
        public static string PropertySetsPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIMinFormation", "Exportacao",
                "BIMinFormation_PropertySets_" + ModelReader.RevitYear + ".txt");

        /// <summary>
        /// Rewrites the values calculated by the plugin (derived link, e.g. the element material) that changed in the model,
        /// so the IFC comes out with the current value. Only those: the rest of Fill In Parameters stays with the user.
        /// </summary>
        public static int RefreshDerived(Document document, PluginContext context)
        {
            // the material and, in 2027, the links (copied to the plugin parameter)
            // and the quantity links (copied to the Qto parameter the exporter reads)
            // any link may be a copy (2027, quantities, entities tied by subtype in 2023–2026): Fill In Parameters decides
            if (context.Profile.Mappings.Count == 0) return 0;
            var rows = FillService.BuildRows(document, context);
            foreach (var cell in rows.SelectMany(r => r.Cells).Where(c => !c.Derived))
            {
                cell.Typed = null;
            }

            if (!rows.SelectMany(r => r.Cells).Any(c => c.ToWrite())) return 0;
            string parameters = string.IsNullOrEmpty(context.Profile.ParametersFile) ? ParameterWriter.DefaultParametersFile : context.Profile.ParametersFile!;
            return FillService.Apply(document, context, rows, parameters).Written;
        }

        /// <summary>PropertySets file header: plugin version, date, specifications, schema, exporter and format.</summary>
        internal static string PropertySetsHeader(PluginContext context, int specifications, string origin = "") =>
            Tr.T("Arquivo de PropertySets gerado pelo BIMinFormation ") + App.Version + origin + " — "
            + DateTime.Now.ToString(Tr.T("yyyy-MM-dd HH:mm")) + Tr.T("\nFichas: ") + specifications
            + " (" + ProfileStatus.Name(context.Schema) + Tr.T("); exportador do Revit ") + context.Exporter.Year
            + Tr.T("\nFormato: ") + MappingFormats.Describe(context.Format);

        /// <summary>Parameter name in the project, found by GUID (parameters created earlier with another name).</summary>
        internal static string? ActualName(Document document, MappedProperty property) =>
            property.ParameterGuid == null ? null : SharedParameterElement.Lookup(document, property.ParameterGuid.Value)?.Name;

        /// <summary>
        /// Stairs the exporter repeats on several levels ("Multistory Top Level", or multistory stairs). Measured in Revit 2026
        /// and 2027 (StairsSuite, and the Snowdon Towers sample): each extra level is a copy ("name:2") with GlobalIds of its own
        /// and the element id in the Tag; the copies of the stair, its runs and its railings come out without the type object
        /// (2027 also without the predefined type of the stair and the railings), and the parts (stringers) with the parameters
        /// of the stair, its EOI included. Nothing written on the elements reaches the copies (IfcExportAs with the predefined
        /// type neither); one stair per level does.
        /// </summary>
        public static string? MultistoryWarning(Document document)
        {
            int count = new FilteredElementCollector(document).OfClass(typeof(Autodesk.Revit.DB.Architecture.Stairs))
                .Cast<Autodesk.Revit.DB.Architecture.Stairs>()
                .Count(s => s.NumberOfStories > 1 || s.MultistoryStairsId != ElementId.InvalidElementId);
            bool predefined = ModelReader.RevitYear >= 2027;
            return count == 0
                ? null
                : count + Tr.T(" escada(s) de vários pavimentos: o exportador do Revit repete a escada em cada pavimento, e as cópias ")
                  + (predefined ? Tr.T("saem sem tipo predefinido nem objeto de tipo (os guarda-corpos também)") : Tr.T("saem sem objeto de tipo (os guarda-corpos também)"))
                  + Tr.T(", com as peças (longarinas) levando os parâmetros e o EOI da escada. Para o IFC atender às fichas, modele uma ")
                  + Tr.T("escada por pavimento.");
        }

        /// <summary>Stair runs with IfcExportAs (classified by an earlier version): each goes out twice (see ModelReader.HasExportAs).</summary>
        public static string? RunsWarning(Document document)
        {
            int count = ModelReader.RunsWithExportAs(document);
            return count == 0
                ? null
                : count + Tr.T(" lance(s) de escada com entidade gravada (IfcExportAs): o exportador exporta cada um duas vezes, na ")
                  + Tr.T("escada e solto. Use Limpar classificação na janela Elementos.");
        }

        /// <summary>
        /// Revit 2023 only: the exporter writes a project address of several lines (Enter in the address editor) as a single
        /// IfcPostalAddress.AddressLines entry with the lines glued together ("Rua A, 100Centro"); 2025 and newer keep one
        /// entry per line (measured in MeasureSuite.MultiLineAddress). IDS cannot check IfcPostalAddress, so nothing fails:
        /// the warning only suggests writing the address on one line. The plugin does not change the field (user decision,
        /// 08/12/2026).
        /// </summary>
        public static string? AddressWarning(Document document)
        {
            if (ModelReader.RevitYear != 2023) return null;
            string address = (document.ProjectInformation?.get_Parameter(BuiltInParameter.PROJECT_ADDRESS)?.AsString() ?? "").Trim();
            return address.IndexOf('\n') < 0 && address.IndexOf('\r') < 0
                ? null
                : Tr.T("O endereço do projeto (Informações do projeto) tem mais de uma linha: o exportador do Revit 2023 junta as ")
                  + Tr.T("linhas sem separador no IFC (\"Rua A, 100Centro\"). Escreva o endereço numa linha só, separando as partes por vírgula.");
        }

        private static string Parameters(PluginContext context) =>
            string.IsNullOrEmpty(context.Profile.ParametersFile) ? ParameterWriter.DefaultParametersFile : context.Profile.ParametersFile!;

        /// <summary>
        /// IFC 4.3 in Revit 2027 (revit-ifc Release_27.x.x): the address attributes of IfcBuilding and IfcSite are deprecated
        /// in IFC 4.3, so the exporter no longer writes the Project Information address there (2023 to 2026 do,
        /// IfcBuilding.BuildingAddress). IFC 4.3 puts it in Pset_Address, which the exporter fills from the standard
        /// parameter Pset_Address.AddressLines on Project Information (IfcSite and IfcBuilding). The Project Address is copied
        /// there on every export, so it follows the Revit field (not when a specification asks for Pset_Address: then it is
        /// filled in Fill In Parameters). Needs an open transaction. Returns whether there is an address.
        /// </summary>
        internal static bool CopyAddress(Document document, string parametersFile)
        {
            var info = document.ProjectInformation;
            if (info == null) return false;
            string address = (info.get_Parameter(BuiltInParameter.PROJECT_ADDRESS)?.AsString() ?? "").Trim();
            var request = PluginContext.Installed.Request("Pset_Address.AddressLines");
            if (request == null) return false;
            var parameter = info.get_Parameter(request.Guid);
            if (address.Length == 0)
            {
                if (parameter != null && !parameter.IsReadOnly && !string.IsNullOrEmpty(parameter.AsString())) parameter.Set("");
                return false;
            }

            if (parameter == null)
            {
                new ParameterWriter(document, parametersFile).Ensure(request, new[] { info.Category });
                parameter = info.get_Parameter(request.Guid);
            }

            if (parameter == null || parameter.IsReadOnly) return false;
            if (parameter.AsString() != address) parameter.Set(address);
            return true;
        }

        /// <summary>
        /// Properties of the standard <c>Pset_</c> filled in the model: a parameter named <c>Pset_X.Prop</c> (or
        /// <c>Pset_X.Prop[Type]</c>) with a value in some element or type of its binding. "Only what the specifications ask
        /// for" leaves out what nobody asked for <b>and nobody filled</b> (user feedback of 12/12/2026: LiningDepth and
        /// ElevationOfRefHeight filled in the Data window did not come out of the IFC).
        /// </summary>
        internal static List<(string Set, string Property)> FilledStandardProperties(Document document, PluginContext context)
        {
            var sets = context.SchemaCatalog.PropertySets.Where(s => !s.IsQuantitySet)
                .ToDictionary(s => s.Name, s => new HashSet<string>(s.Properties.Select(p => p.Name), StringComparer.Ordinal), StringComparer.Ordinal);
            var found = new HashSet<(string Set, string Property)>();
            var wanted = new[] { new List<(Definition Definition, (string, string) Key)>(), new List<(Definition Definition, (string, string) Key)>() };
            var categories = new[] { new HashSet<ElementId>(), new HashSet<ElementId>() }; // instances, types
            for (var binding = document.ParameterBindings.ForwardIterator(); binding.MoveNext();)
            {
                if (binding.Key is not { } definition || binding.Current is not ElementBinding bound) continue;
                string name = definition.Name.EndsWith("[Type]", StringComparison.Ordinal)
                    ? definition.Name.Substring(0, definition.Name.Length - "[Type]".Length) : definition.Name;
                int dot = name.IndexOf('.');
                if (dot <= 0) continue;
                string set = name.Substring(0, dot), property = name.Substring(dot + 1);
                if (!sets.TryGetValue(set, out var properties) || !properties.Contains(property)
                    || !context.Exporter.WritesInExportView(context.SchemaCatalog.Version, set)) continue;
                int scope = bound is TypeBinding ? 1 : 0;
                wanted[scope].Add((definition, (set, property)));
                foreach (Category category in bound.Categories) categories[scope].Add(category.Id);
            }

            for (int scope = 0; scope < 2; scope++)
            {
                if (wanted[scope].Count == 0 || categories[scope].Count == 0) continue;
                var collector = new FilteredElementCollector(document).WherePasses(new ElementMulticategoryFilter(categories[scope]));
                foreach (var element in scope == 1 ? collector.WhereElementIsElementType() : collector.WhereElementIsNotElementType())
                {
                    foreach (var (definition, key) in wanted[scope])
                    {
                        if (found.Contains(key)) continue;
                        var parameter = element.get_Parameter(definition);
                        if (parameter != null && parameter.HasValue
                            && (parameter.StorageType != StorageType.String || !string.IsNullOrWhiteSpace(parameter.AsString())))
                        {
                            found.Add(key);
                        }
                    }
                }
            }

            return found.ToList();
        }

        public static ExportSetup Prepare(Document document, PluginContext context, string? propertySetsPath = null)
        {
            context = SpecificationUse.Refresh(document, context); // the mapping covers the specifications in use now
            var specifications = context.Profile.MappedSpecifications(context.Library.Specifications);
            var file = PropertySetsFile.From(context.Mapping, context.SchemaCatalog, p => ActualName(document, p));

            string? path = null;
            if (file.Sets.Count > 0)
            {
                path = propertySetsPath ?? PropertySetsPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            }

            var setup = ExportSetup.Build(specifications, context.Schema, context.Exporter, path, context.Profile.ExportOnlyRequested);
            setup.MappingWarnings.AddRange(file.Warnings);
            if (MultistoryWarning(document) is { } stairs) setup.MappingWarnings.Add(stairs);
            if (RunsWarning(document) is { } runs) setup.MappingWarnings.Add(runs);
            if (AddressWarning(document) is { } address) setup.MappingWarnings.Add(address);
            if (!setup.CanExport) return setup;

            RefreshDerived(document, context);

            if (setup.OnlyRequested)
            {
                foreach (var (set, property) in FilledStandardProperties(document, context)) setup.AlsoRequest(set, property);
            }

            if (path != null)
            {
                File.WriteAllBytes(path, file.ToBytes(PropertySetsHeader(context, specifications.Count, Tr.T(" (Exportar)"))));
            }

            using (var transaction = new Transaction(document, Tr.T("BIMinFormation: configuração de exportação IFC")))
            {
                transaction.Start();
#if REVIT2027
                // 2027: the user sets go to the document and the options to the configuration parameter template
                Adapter.Revit2027Export.WriteUserPropertySets(document, path); // no file: only removes the ones written before
                // a specification that asks for Pset_Address is filled in Fill In Parameters: the plugin does not touch it
                bool asked = specifications.Any(s => s.Requirements.Facets.Concat(s.Applicability.Facets).OfType<Ids.PropertyFacet>()
                    .Any(p => p.PropertySet is Ids.SimpleValue set && set.Text == "Pset_Address"));
                if (setup.IfcVersion == "IFC4x3" && !asked && CopyAddress(document, Parameters(context))) setup.AlsoRequest("Pset_Address", "AddressLines");
                ExportConfiguration.Save(document, setup, Adapter.Revit2027Export.SaveParameterTemplate(document, setup));
#else
                ExportConfiguration.Save(document, setup);
#endif
                transaction.Commit();
            }

            return setup;
        }
    }
}
