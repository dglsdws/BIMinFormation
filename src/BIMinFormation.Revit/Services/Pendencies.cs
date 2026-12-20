using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Fill;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>
    /// What the .ids still ask of each element, for the colors of the lists (Elements, Spatial Elements): the requirements not
    /// met, counted as the fields panel counts them (pending, invalid or prohibited).
    /// </summary>
    internal static class Pendencies
    {
        /// <summary>
        /// A situation that leaves the requirement unmet: pending, invalid, prohibited, or not exportable (this Revit does not
        /// write it as the .ids asks, so the IFC fails whatever the model holds; it was counted as ok, user report of 11/12/2026).
        /// One rule for the trees, the totals, the footer and the "Pendentes" filter.
        /// </summary>
        public static bool IsPending(CellStatus status) =>
            status is CellStatus.Pending or CellStatus.Invalid or CellStatus.Prohibited or CellStatus.NotExportable;

        /// <summary>
        /// Nothing required in the row: no cell and no entity requirement not met (a specification that only asks the entity
        /// or the predefined type has no cell; plan I.30 B3).
        /// </summary>
        public static bool Empty(FillElementRow row) => row.Cells.Count == 0 && row.EntityFailures.Count == 0;

        /// <summary>Requirements not met in a row (0 = every requirement met).</summary>
        public static int Count(FillElementRow row) => row.Cells.Count(c => IsPending(c.Evaluate().Status)) + row.EntityFailures.Count;

        /// <summary>
        /// Element id → requirements not met, for the elements some specification applies to (an element missing from the
        /// result has nothing required). Project Information (project, building, site) is left out: see <see cref="ProjectLevel"/>.
        /// </summary>
        public static Dictionary<long, int> Of(Document document, PluginContext context)
        {
            var result = new Dictionary<long, int>();
            long info = document.ProjectInformation?.Id.IdValue() ?? -1;
            foreach (var row in FillService.BuildRows(document, context))
            {
                long id = row.Id.IdValue();
                if (Empty(row) || id == info) continue;
                result[id] = Count(row);
            }

            // the storeys: levels are not model elements (the rows above leave them out), but the Spatial tree marks them
            // (third-party .ids test of 19/12/2026: NL storey Name out of the pattern failed in the pre-validation and the
            // tree showed nothing pending)
            foreach (var storey in ModelReader.Storeys(document, ModelReader.ModelElements(document)))
            {
                var row = FillService.BuildRow(document, context, storey);
                if (row != null && !Empty(row)) result[storey.Id.IdValue()] = Count(row);
            }

            return result;
        }

        /// <summary>
        /// Revit type id → requirements not met of its IFC type object (<c>IfcDoorType</c>…, plan I.17 lot T3 item 3), for the
        /// types some specification applies to.
        /// </summary>
        public static Dictionary<long, int> OfTypes(Document document, PluginContext context)
        {
            var result = new Dictionary<long, int>();
            foreach (var row in FillService.BuildTypeRows(document, context))
            {
                if (!Empty(row)) result[row.Id.IdValue()] = Count(row);
            }

            return result;
        }

        /// <summary>
        /// The same for some elements only (after Apply, report of 10/12/2026: the whole model was evaluated again for one
        /// wall): id → requirements not met, or <c>null</c> when nothing is required of the element (or it no longer exists).
        /// </summary>
        public static Dictionary<long, int?> Of(Document document, PluginContext context, IEnumerable<long> ids)
        {
            var result = new Dictionary<long, int?>();
            foreach (long id in ids.Distinct())
            {
                var element = document.GetElement(id.ToElementId());
                var row = element == null || ModelReader.IsPlainRun(element) ? null : FillService.BuildRow(document, context, element);
                result[id] = row == null || Empty(row) ? (int?)null : Count(row);
            }

            return result;
        }

        /// <summary>
        /// Requirements not met of a project-level entity (suffix as <see cref="FillService.BuildProjectLevelRow"/>);
        /// <c>null</c> when nothing is required of it.
        /// </summary>
        public static int? ProjectLevel(Document document, PluginContext context, string suffix)
        {
            var row = FillService.BuildProjectLevelRow(document, context, suffix);
            return row == null || Empty(row) ? (int?)null : Count(row);
        }
    }
}
