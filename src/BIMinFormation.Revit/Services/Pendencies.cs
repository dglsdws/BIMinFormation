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
        /// <summary>Requirements not met in a row (0 = every requirement met).</summary>
        public static int Count(FillElementRow row) =>
            row.Cells.Count(c => c.Evaluate().Status is CellStatus.Pending or CellStatus.Invalid or CellStatus.Prohibited);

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
                if (row.Cells.Count == 0 || id == info) continue;
                result[id] = Count(row);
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
                result[id] = row == null || row.Cells.Count == 0 ? (int?)null : Count(row);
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
            return row == null || row.Cells.Count == 0 ? (int?)null : Count(row);
        }
    }
}
