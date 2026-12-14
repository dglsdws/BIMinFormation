using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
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

            return Export(document, folder, name, options, prepare: document =>
            {
#if REVIT2026_OR_GREATER
                // 2026: the exporter ignores these three options and reads quantities, common sets and Revit sets from the session
                // parameter template, which the export window fills from the configuration (2027 without a named template reads the
                // options again; filling it does no harm)
                var template = IFCParameterTemplate.GetOrCreateInSessionTemplate(document);
                template.ExportIFCBaseQuantities = baseQuantities;
                template.ExportIFCCommonPropertySets = commonPropertySets;
                template.ExportRevitElementParameters = false;
                // the session template may keep these on from an earlier export by hand (report of 14/12/2026, 2.1)
                template.ExportRevitMaterialParameters = false;
                template.ExportRevitSchedules = false;
#endif
#if REVIT2027
                // 2027: the user sets come from the document; written only during the export (the transaction is rolled back)
                if (propertySetsFile != null) Revit2027Export.WriteUserPropertySets(document, propertySetsFile);
#endif
            });
        }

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
