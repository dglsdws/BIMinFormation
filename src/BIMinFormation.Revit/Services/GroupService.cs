using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// Ungrouping for Fill In Parameters (user decision of 01/12/2026). The Revit only changes length, angle, number, integer
    /// and yes/no parameters of a grouped element in Edit Group, which an add-in cannot enter; at the end of a project, with
    /// the modeling done, the user ungroups and fills the elements like any other. Ungrouping keeps the elements (same id,
    /// same IFC GlobalId); the model loses the group propagation and the IFC its IfcGroup. A group inside another one is
    /// ungrouped too, until the elements are free.
    /// </summary>
    internal static class GroupService
    {
        /// <summary>The model groups (outermost first) that hold the elements.</summary>
        public static List<ElementId> GroupsOf(Document document, IEnumerable<ElementId> elements) =>
            elements.Select(document.GetElement).Where(e => e != null && e.GroupId != ElementId.InvalidElementId)
                .Select(e => Outermost(document, e.GroupId)).Distinct().ToList();

        private static ElementId Outermost(Document document, ElementId group)
        {
            for (int i = 0; i < 20; i++)
            {
                var parent = document.GetElement(group)?.GroupId ?? ElementId.InvalidElementId;
                if (parent == ElementId.InvalidElementId) return group;
                group = parent;
            }

            return group;
        }

        /// <summary>
        /// Ungroups the groups of the elements, nested ones included, in one transaction. Returns how many groups were
        /// ungrouped, counted as <see cref="GroupsOf"/> does (the outermost ones, as the question showed), and the Revit
        /// error when it undid the transaction.
        /// </summary>
        public static (int Groups, string? Error) Ungroup(Document document, IReadOnlyCollection<ElementId> elements)
        {
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: desagrupar"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);
            int count = GroupsOf(document, elements).Count;
            for (int pass = 0; pass < 20; pass++)
            {
                var groups = elements.Select(document.GetElement).Where(e => e != null && e.GroupId != ElementId.InvalidElementId)
                    .Select(e => e.GroupId).Distinct().ToList();
                if (groups.Count == 0) break;
                foreach (var id in groups)
                {
                    if (document.GetElement(id) is Group group)
                    {
                        group.UngroupMembers();
                    }
                }
            }

            string? error = TransactionResult.Commit(transaction, watch);
            return error == null ? (count, null) : (0, error);
        }
    }
}
