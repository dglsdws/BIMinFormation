using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// IFC export with the options the checklist asks for. Exporting changes the document temporarily, so it runs in a
    /// transaction that is rolled back at the end: the model does not change.
    /// </summary>
    public static class IfcExport
    {
        /// <param name="parameterTemplate">
        /// 2027: the parameter template the Export button saves in the configuration (<c>Revit2027Export.SaveParameterTemplate</c>),
        /// passed in the <c>PropertyMapping</c> option (revit-ifc Release_27.x.x, <c>PropertySetOptions</c>): the exporter
        /// then reads the sets and quantities, and the sets left out by "only what the IDS asks", from it. Without it the IFC
        /// check took the session template and wrote every common set (12/12/2026: the roof slabs got Pset_SlabCommon in the
        /// check IFC and nothing in the exported one).
        /// </param>
        /// <param name="commonPropertySets">
        /// The common sets (Pset_…), as the Export button sets them (<c>ExportSetup.CommonPropertySets</c>: off when "only what
        /// the IDS asks" asks only quantities). Report of 14/12/2026, 2.1: the IFC check always wrote them in 2023 to 2026.
        /// </param>
        public static string Export(Document document, string folder, string name, IFCVersion version,
            string? propertySetsFile, bool baseQuantities = true, string? parameterTemplate = null, bool commonPropertySets = true)
        {
            Directory.CreateDirectory(folder);
            var options = new IFCExportOptions
            {
                FileVersion = version,
                ExportBaseQuantities = baseQuantities,
                WallAndColumnSplitting = false,
            };
            options.AddOption("ExportBaseQuantities", baseQuantities ? "true" : "false"); // 2027 without a named template reads it from here
            options.AddOption("ExportIFCCommonPropertySets", commonPropertySets ? "true" : "false");
            options.AddOption("ExportInternalRevitPropertySets", "false");
            // a roof (and a floor) as one entity, not an IfcRoof with one IfcSlab ROOF per slope (revit-ifc Release_27.x.x,
            // RoofExporter.ExportRoofOrFloorAsContainer: createSubcomponents = !ExportHostAsSingleEntity). The slab parts took the
            // slab specifications (IFCSLAB ROOF) in a ceramic tile roof (12/12/2026); the roof keeps its sets, quantities and
            // material (Qto_RoofBaseQuantities is defined for IfcRoof, HostObjectExporter gives the material to the roof)
            options.AddOption("ExportHostAsSingleEntity", "true");
            if (propertySetsFile != null)
            {
                options.AddOption("ExportUserDefinedPsets", "true");
                options.AddOption("ExportUserDefinedPsetsFileName", propertySetsFile);
            }

            if (parameterTemplate != null) options.AddOption("PropertyMapping", parameterTemplate);

            return Export(document, folder, name, options, prepare: document => Session(document, baseQuantities, commonPropertySets, propertySetsFile));
        }

        /// <summary>
        /// 2026: the exporter ignores the set and quantity options and reads them from the session parameter template, which
        /// the export window fills from the configuration (2027 without a named template reads the options again; filling it
        /// does no harm). 2027: the user sets come from the document; written only during the export (the transaction is
        /// rolled back).
        /// </summary>
        private static void Session(Document document, bool baseQuantities, bool commonPropertySets, string? propertySetsFile)
        {
            var template = IFCParameterTemplate.GetOrCreateInSessionTemplate(document);
            template.ExportIFCBaseQuantities = baseQuantities;
            template.ExportIFCCommonPropertySets = commonPropertySets;
            template.ExportRevitElementParameters = false;
            // the session template may keep these on from an earlier export by hand (report of 14/12/2026, 2.1)
            template.ExportRevitMaterialParameters = false;
            template.ExportRevitSchedules = false;
#if REVIT2027
            if (propertySetsFile != null) Revit2027Export.WriteUserPropertySets(document, propertySetsFile);
#endif
        }

        /// <summary>
        /// The Export window (plan, I.27): exports to <paramref name="path"/> with a saved configuration of the Revit export
        /// window (<see cref="ExportConfiguration.ForExport"/>), each key turned into an exporter option as the revit-ifc does
        /// (<c>Release_27.x.x</c>, <c>IFCExportConfiguration.UpdateOptions</c>). Linked files are exported by the Revit
        /// window, not by the exporter, so they do not come out here.
        /// </summary>
        internal static string Export(Document document, string path, JsonMap configuration, ElementId activeView, ExportSetup setup)
        {
            var options = new IFCExportOptions();
            bool viewFilter = configuration.GetBool("VisibleElementsOfCurrentView") && activeView != ElementId.InvalidElementId;
            options.FilterViewId = viewFilter ? activeView : ElementId.InvalidElementId;
            var values = configuration.Options().ToList();
            bool template = values.Any(v => v.Key == "PropertyMapping" && v.Value.Length > 0);
            var version = IFCVersion.IFC4;
            foreach (var (key, text) in values.Select(v => (v.Key, v.Value)))
            {
                switch (key)
                {
                    case "Name":
                        options.AddOption("ConfigName", text);
                        break;
                    case "IFCVersion":
                        if (int.TryParse(text, out int number)) version = (IFCVersion)number;
                        else if (Enum.TryParse(text, out IFCVersion named)) version = named;
                        options.FileVersion = version;
                        break;
                    case "ActivePhaseId":
                        if (!viewFilter && long.TryParse(text, out long phase) && phase > 0 && document.GetElement(new ElementId(phase)) is Phase)
                            options.AddOption(key, text);
                        break;
                    case "SpaceBoundaries":
                        if (int.TryParse(text, out int level)) options.SpaceBoundaryLevel = level;
                        break;
                    case "SplitWallsAndColumns":
                        options.WallAndColumnSplitting = text == "true";
                        break;
                    case "VisibleElementsOfCurrentView":
                    case "IsBuiltIn":
                    case "IsInSession":
                    case "ActiveViewId":
                        break;
                    case "PropertyMapping":
                        if (text.Length > 0) options.AddOption(key, text);
                        break;
                    case "ExportIFCCommonPropertySets":
                    case "ExportInternalRevitPropertySets":
                    case "ExportBaseQuantities":
                    case "ExportMaterialPsets":
                    case "ExportSchedulesAsPsets":
                    case "ExportUserDefinedPsets":
                        if (!template) options.AddOption(key, text);
                        break;
                    default:
                        options.AddOption(key, text);
                        break;
                }
            }

            // steel only in the IFC2x3 views (CanIncludeSteelElements)
            if (version != IFCVersion.IFC2x3 && version != IFCVersion.IFC2x3CV2 && version != IFCVersion.IFCCOBIE
                && version != IFCVersion.IFC2x3FM && version != IFCVersion.IFC2x3BFM)
            {
                options.AddOption("IncludeSteelElements", "false");
            }

            options.ExportBaseQuantities = setup.BaseQuantities;
            string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            string name = Path.GetFileNameWithoutExtension(path);
            return Export(document, folder, name, options,
                prepare: document => Session(document, setup.BaseQuantities, setup.CommonPropertySets, setup.PropertySetsFile));
        }

        /// <summary>The configuration asks for linked files, which only the Revit export window exports.</summary>
        internal static bool AsksLinks(JsonMap configuration) =>
            configuration.Options().FirstOrDefault(v => v.Key == "ExportLinkedFiles").Value is { } links
            && links.Length > 0 && links != "0" && links != "false" && links != "DontExport";

        /// <summary>
        /// Warnings the exporter raised in the last export, with the categories of the elements (e.g. "An unexpected error
        /// occurred while exporting these elements" for text notes of the Snowdon Towers sample, which are not exported).
        /// The plugin exports are temporary (IFC check, tests): the warnings go to the result instead of a Revit window.
        /// </summary>
        public static IReadOnlyList<string> LastWarnings { get; private set; } = Array.Empty<string>();

        /// <summary>An export of the plugin is running (its warnings go to <see cref="LastWarnings"/>).</summary>
        public static bool Exporting { get; private set; }

        public static string Export(Document document, string folder, string name, IFCExportOptions options,
            Action<Document>? prepare = null)
        {
            Directory.CreateDirectory(folder);
            var warnings = new List<string>();
            void Quiet(object? sender, Autodesk.Revit.DB.Events.FailuresProcessingEventArgs e)
            {
                var accessor = e.GetFailuresAccessor();
                if (!accessor.GetDocument().Equals(document)) return;
                foreach (var failure in accessor.GetFailureMessages().Where(f => f.GetSeverity() == FailureSeverity.Warning).ToList())
                {
                    var categories = failure.GetFailingElementIds().Select(id => document.GetElement(id)?.Category?.Name ?? id.IdValue().ToString())
                        .Distinct().ToList();
                    warnings.Add(failure.GetDescriptionText() + (categories.Count > 0 ? " (" + string.Join(", ", categories) + ")" : ""));
                    accessor.DeleteWarning(failure);
                }
            }

            document.Application.FailuresProcessing += Quiet;
            Exporting = true;
            try
            {
                using (var transaction = new Transaction(document, Tr.T("BIMinFormation: exportação IFC")))
                {
                    transaction.Start();
                    prepare?.Invoke(document);
                    document.Export(folder, name, options);
                    transaction.RollBack();
                }
            }
            finally
            {
                document.Application.FailuresProcessing -= Quiet;
                Exporting = false;
                LastWarnings = warnings.GroupBy(w => w).Select(g => g.Key + (g.Count() > 1 ? " ×" + g.Count() : "")).ToList();
                foreach (string warning in LastWarnings) Log.Info("Exporter warning: " + warning);
            }

            return Path.Combine(folder, name.EndsWith(".ifc") ? name : name + ".ifc");
        }
    }
}
