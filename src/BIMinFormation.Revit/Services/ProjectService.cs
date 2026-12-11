using System;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// The Project button (IfcProject, phase C1 of the plan, redone by the rule of the fields in I.8): the fields of
    /// <see cref="FieldService"/> for the IfcProject, written to Project Information, plus the authoring that goes in the
    /// header of every IFC (IfcOrganization, IfcPerson).
    /// </summary>
    internal static class ProjectService
    {
        public const string DescriptionParameter = "IfcDescription";
        public const string Entity = "IfcProject";

        public static FieldView Build(Document document, PluginContext context)
        {
            var info = document.ProjectInformation;
            if (info == null) return new FieldView { Entity = Entity };
            var view = FieldService.Build(document, context, info, Entity, null, FillService.BuildProjectRow(document, context),
                ModelReader.ProjectLevelGuid(document, Entity));

            // authoring: the exporter writes it in the header of every IFC (IfcOwnerHistory)
            string authoring = Tr.T("Autoria (IfcOrganization e IfcPerson)");
            foreach (var field in ProjectInformationService.Read(document, context.Schema)
                         .Where(f => f.InIfc.StartsWith("IfcOrganization", StringComparison.Ordinal) || f.InIfc.StartsWith("IfcPerson", StringComparison.Ordinal)))
            {
                view.Items.Add(new FieldItem
                {
                    Group = authoring,
                    Ifc = field.InIfc,
                    Source = field.Label,
                    Value = field.Value,
                    Field = field.Parameter,
                    ReadOnly = field.ReadOnly ? Tr.T("o Revit não deixa alterar este campo") : null,
                });
            }

            return view;
        }
    }
}
