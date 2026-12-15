using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>Kind of a node of the spatial tree.</summary>
    internal enum SpatialKind
    {
        Site,
        Building,

        /// <summary>A level marked as building storey: an <c>IfcBuildingStorey</c>.</summary>
        Storey,

        /// <summary>A level not marked as building storey: it does not go out; its elements go to the storey below.</summary>
        Level,

        /// <summary>Room, MEP space or area: an <c>IfcSpace</c>.</summary>
        Space,
    }

    /// <summary>One node of the Spatial Elements tree: site → building → storeys (levels) → spaces.</summary>
    internal sealed class SpatialNode
    {
        public SpatialKind Kind { get; set; }

        /// <summary>The element the values are written to (Project Information for site and building).</summary>
        public Element Element { get; set; } = null!;

        /// <summary>The IFC entity (e.g. <c>IfcSite</c>), <c>null</c> for a level that does not go out.</summary>
        public string? Entity { get; set; }

        public string Text { get; set; } = "";
        public List<SpatialNode> Children { get; } = new List<SpatialNode>();

        /// <summary>Model elements (not spaces) the exporter places in this storey, also from levels that are not storeys.</summary>
        public int Contained { get; set; }

        /// <summary>For a level: the elevation in the project units, as Revit shows it.</summary>
        public string? Elevation { get; set; }
    }

    /// <summary>
    /// The Spatial Elements button (phase C2 of the plan): the spatial structure as the exporter writes it, read in revit-ifc
    /// Release_27.x.x — the site and the building from Project Information, a storey for each level marked as building storey
    /// (LevelUtil.IsBuildingStory), the elements of a level that is not a storey in the storey below (measured in 2023 to
    /// 2027), and an IfcSpace for each room, MEP space and area. Each item shows its fields (<see cref="FieldService"/>).
    /// </summary>
    internal static class SpatialService
    {
        public static SpatialNode Tree(Document document)
        {
            var info = document.ProjectInformation;
            var site = new SpatialNode
            {
                Kind = SpatialKind.Site,
                // the model element the exporter writes as the IfcSite (a Site family, plan phase D), else Project Information
                Element = ModelReader.SiteElement(document) ?? info,
                Entity = "IfcSite",
                Text = Tr.T("Terreno") + " (IfcSite)",
            };
            var building = new SpatialNode
            {
                Kind = SpatialKind.Building,
                Element = info,
                Entity = "IfcBuilding",
                Text = Tr.T("Edifício") + " (IfcBuilding)" + (Text(info, BuiltInParameter.PROJECT_BUILDING_NAME) is { } name ? ": " + name : ""),
            };
            site.Children.Add(building);

            var levels = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation).ToList();
            var stories = levels.Where(IsStorey).ToList();
            var model = ModelReader.ModelElements(document);
            var nodes = new Dictionary<long, SpatialNode>();
            foreach (var level in levels)
            {
                bool storey = IsStorey(level);
                var node = new SpatialNode
                {
                    Kind = storey ? SpatialKind.Storey : SpatialKind.Level,
                    Element = level,
                    Entity = storey ? "IfcBuildingStorey" : null,
                    Text = level.Name + (storey ? "" : " — " + Tr.T("não é pavimento")),
                    Elevation = level.get_Parameter(BuiltInParameter.LEVEL_ELEV)?.AsValueString(),
                };
                nodes[level.Id.IdValue()] = node;
                building.Children.Add(node);
            }

            foreach (var element in model)
            {
                var storey = StoreyOf(document, element.LevelId, stories);
                if (storey == null || !nodes.TryGetValue(storey.Id.IdValue(), out var node)) continue;
                if (element is SpatialElement spatial)
                {
                    node.Children.Add(new SpatialNode
                    {
                        Kind = SpatialKind.Space,
                        Element = spatial,
                        Entity = "IfcSpace",
                        Text = SpaceText(spatial),
                    });
                }
                else
                {
                    node.Contained++;
                }
            }

            foreach (var node in nodes.Values) node.Children.Sort((a, b) => string.Compare(a.Text, b.Text, StringComparison.CurrentCulture));
            return site;
        }

        /// <summary>LevelUtil.IsBuildingStory of the exporter: the parameter, or a storey when the level does not have it.</summary>
        public static bool IsStorey(Level level) => level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() != 0;

        /// <summary>The storey the exporter places an element of this level in (the same rule as the model reading).</summary>
        private static Level? StoreyOf(Document document, ElementId levelId, IReadOnlyList<Level> stories)
        {
            if (levelId == ElementId.InvalidElementId || !(document.GetElement(levelId) is Level level)) return null;
            if (IsStorey(level)) return level;
            return stories.LastOrDefault(s => s.ProjectElevation <= level.ProjectElevation + 1e-6) ?? stories.FirstOrDefault();
        }

        private static string SpaceText(SpatialElement spatial)
        {
            string number = spatial.Number ?? "";
            // the name parameter: Element.Name of a room already ends with the number ("Sala 101"; report of 10/12/2026: "101 Sala 101")
            string name = spatial.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? spatial.Name ?? "";
            // a room is the common case: no "(Ambiente)" after it (plan, I.25 A2 item 2); areas and MEP spaces keep their kind
            string? kind = spatial is Area ? Tr.T("Área") : spatial is Autodesk.Revit.DB.Mechanical.Space ? Tr.T("Espaço de MEP") : null;
            return ((number.Length > 0 ? number + " " : "") + (spatial is Area ? "" : name)).Trim() + (kind != null ? " (" + kind + ")" : "");
        }

        private static string? Text(Element element, BuiltInParameter id) =>
            element.get_Parameter(id)?.AsString() is { Length: > 0 } text ? text : null;

        /// <summary>The fields of a node (<c>null</c> for a level that is not a storey: it does not go out).</summary>
        public static FieldView? View(Document document, PluginContext context, SpatialNode node)
        {
            switch (node.Kind)
            {
                case SpatialKind.Site:
                    return FieldService.Build(document, context, node.Element, "IfcSite", null,
                        FillService.BuildProjectLevelRow(document, context, ModelReader.SiteSuffix), ModelReader.ProjectLevelGuid(document, "IfcSite"));
                case SpatialKind.Building:
                    return FieldService.Build(document, context, node.Element, "IfcBuilding", null,
                        FillService.BuildProjectLevelRow(document, context, ""), ModelReader.ProjectLevelGuid(document, "IfcBuilding"));
                case SpatialKind.Storey:
                case SpatialKind.Space:
                    var row = FillService.BuildRow(document, context, node.Element);
                    string entity = row?.State?.Entity is { } read && context.SchemaCatalog.Entity(read) is { } known ? known.Name : node.Entity!;
                    return FieldService.Build(document, context, node.Element, entity, row?.State?.PredefinedType, row, IfcGuid.For(node.Element));
                default:
                    return null;
            }
        }

        /// <summary>
        /// Marks or unmarks a level as building storey (the "Building Story" parameter the exporter reads), in one undo step.
        /// Returns the Revit error when it undid the change, or <c>null</c>.
        /// </summary>
        public static string? SetStorey(Document document, Level level, bool storey)
        {
            var parameter = level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY);
            if (parameter == null || parameter.IsReadOnly) return Tr.T("o Revit não deixa alterar este campo");
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: pavimento de construção"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);
            parameter.Set(storey ? 1 : 0);
            return TransactionResult.Commit(transaction, watch);
        }
    }
}
