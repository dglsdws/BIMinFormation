using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>A Project Information field the IFC header entities come from, with where it goes in the IFC.</summary>
    internal sealed class ProjectInformationField
    {
        public BuiltInParameter Parameter { get; set; }

        /// <summary>Group in the window: project, building, organization.</summary>
        public string Group { get; set; } = "";

        /// <summary>Name of the Revit parameter, in the language of the Revit in use (as in Manage → Project Information).</summary>
        public string Label { get; set; } = "";

        /// <summary>Where the exporter writes it (measured), or that it does not go to the IFC.</summary>
        public string InIfc { get; set; } = "";

        public string Value { get; set; } = "";

        public bool Multiline { get; set; }

        public bool ReadOnly { get; set; }
    }

    /// <summary>
    /// Project Information of Fill In Parameters (user feedback of 01/12/2026): the fields the exporter writes in every IFC
    /// (IfcProject, IfcBuilding, the authoring organization and person), written straight to the Revit parameters of Manage →
    /// Project Information, so the plugin and Revit never disagree. Where each one goes was measured in Revit 2023, 2025, 2026
    /// and 2027 (MeasureSuite: a marker per field, searched in the exported IFC).
    /// </summary>
    internal static class ProjectInformationService
    {
        private static int Year => 2000 + typeof(Document).Assembly.GetName().Version!.Major;

        private static IEnumerable<(BuiltInParameter Parameter, string Group, string InIfc, bool Multiline)> Fields(IfcSchemaVersion schema)
        {
            string project = Tr.T("Projeto");
            string building = Tr.T("Edifício");
            string authoring = Tr.T("Organização e autoria");
            string none = Tr.T("não sai no IFC");
            yield return (BuiltInParameter.PROJECT_NAME, project, "IfcProject.LongName", false);
            yield return (BuiltInParameter.PROJECT_NUMBER, project, "IfcProject.Name", false);
            yield return (BuiltInParameter.PROJECT_STATUS, project, "IfcProject.Phase", false);
            yield return (BuiltInParameter.CLIENT_NAME, project, none, false);
            yield return (BuiltInParameter.PROJECT_ISSUE_DATE, project, none, false);
            yield return (BuiltInParameter.PROJECT_BUILDING_NAME, building, "IfcBuilding.Name", false);
            // the building address (IfcBuilding.BuildingAddress), except IFC 4.3 in 2027: the attribute is deprecated and the
            // Export button copies the address to Pset_Address on IfcBuilding and IfcSite (ExportService.CopyAddress)
            bool pset = Year >= 2027 && schema == IfcSchemaVersion.Ifc4X3Add2;
            yield return (BuiltInParameter.PROJECT_ADDRESS, building, pset ? "Pset_Address.AddressLines" : "IfcBuilding → IfcPostalAddress.AddressLines", true);
            yield return (BuiltInParameter.PROJECT_ORGANIZATION_NAME, authoring, "IfcOrganization.Name", false);
            yield return (BuiltInParameter.PROJECT_ORGANIZATION_DESCRIPTION, authoring, "IfcOrganization.Description", false);
            yield return (BuiltInParameter.PROJECT_AUTHOR, authoring, "IfcPerson.GivenName", false);
        }

        /// <summary>The fields with their current values (the ones this Revit has).</summary>
        public static List<ProjectInformationField> Read(Document document, IfcSchemaVersion schema)
        {
            var info = document.ProjectInformation;
            var fields = new List<ProjectInformationField>();
            if (info == null) return fields;
            foreach (var (parameter, group, inIfc, multiline) in Fields(schema))
            {
                var p = info.get_Parameter(parameter);
                if (p == null || p.StorageType != StorageType.String) continue;
                fields.Add(new ProjectInformationField
                {
                    Parameter = parameter,
                    Group = group,
                    Label = p.Definition.Name,
                    InIfc = inIfc,
                    Value = p.AsString() ?? "",
                    Multiline = multiline,
                    ReadOnly = p.IsReadOnly,
                });
            }

            return fields;
        }

        /// <summary>
        /// Writes the changed values in one transaction. Returns how many changed, and the Revit error when it undid the
        /// transaction (<c>null</c> otherwise).
        /// </summary>
        public static (int Changed, string? Error) Write(Document document, IReadOnlyList<ProjectInformationField> fields)
        {
            var info = document.ProjectInformation;
            if (info == null) return (0, null);
            static string Lines(string? text) => (text ?? "").Replace("\r\n", "\n");
            var changed = fields.Where(f => !f.ReadOnly && Lines(info.get_Parameter(f.Parameter)?.AsString()) != Lines(f.Value)).ToList();
            if (changed.Count == 0) return (0, null);
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: Informações do projeto"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);
            foreach (var field in changed)
            {
                info.get_Parameter(field.Parameter).Set(field.Value);
            }

            string? undone = TransactionResult.Commit(transaction, watch);
            return undone == null ? (changed.Count, null) : (0, undone);
        }
    }
}
