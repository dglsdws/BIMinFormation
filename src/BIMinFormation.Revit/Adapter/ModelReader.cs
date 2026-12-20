using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Core.Prevalidation;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>Where the effective IFC entity of the element came from.</summary>
    public enum EntityOrigin
    {
        /// <summary><c>IFC_EXPORT_ELEMENT_AS</c> on the instance.</summary>
        Instance,

        /// <summary><c>IFC_EXPORT_ELEMENT_TYPE_AS</c> on the type.</summary>
        Type,

        /// <summary>Default mapping of the category (approximation of the exporter); unmapped categories: proxy.</summary>
        Inferred,
    }

    /// <summary>
    /// Reads Revit elements as <see cref="ElementState"/>: the view the exported IFC will have. Entity and predefined type
    /// from the export parameters (instance before type), properties from the parameters named <c>Set.Property</c>
    /// (instance) and <c>Set.Property[Type]</c> (type, inherited by the occurrence), values converted to SI, attributes from
    /// the override parameters and <c>ClassificationCode</c>.
    /// </summary>
    public sealed class ModelReader
    {
        private static readonly Dictionary<BuiltInCategory, string> CategoryEntities = new Dictionary<BuiltInCategory, string>
        {
            [BuiltInCategory.OST_Walls] = "IfcWall",
            [BuiltInCategory.OST_Floors] = "IfcSlab",
            [BuiltInCategory.OST_Roofs] = "IfcRoof",
            [BuiltInCategory.OST_Ceilings] = "IfcCovering",
            [BuiltInCategory.OST_Doors] = "IfcDoor",
            [BuiltInCategory.OST_Windows] = "IfcWindow",
            [BuiltInCategory.OST_Columns] = "IfcColumn",
            [BuiltInCategory.OST_StructuralColumns] = "IfcColumn",
            [BuiltInCategory.OST_StructuralFraming] = "IfcBeam",
            // structural foundations: no fixed entity. A wall foundation goes out IfcFooting STRIP_FOOTING (FootingExporter, see
            // Entity); isolated footings and foundation slabs take the category mapping, IfcSlab BASESLAB by default
            // (ExporterUtil.OverrideExportTypeForStructuralFamilies makes a footing IfcFooting only when the mapping says
            // proxy). Measured 20/12/2026 in Revit 2026 and 2027 (harness -Only quantidades): a family of the structural
            // foundation template, placed as a footing, came out IFCSLAB .BASESLAB.; the plugin read it as IfcFooting.
            [BuiltInCategory.OST_Stairs] = "IfcStair",
            [BuiltInCategory.OST_Railings] = "IfcRailing",
            [BuiltInCategory.OST_StairsRailing] = "IfcRailing", // the railing elements (Railing); checked in 2027: one IfcRailing each
            [BuiltInCategory.OST_Ramps] = "IfcRamp",
            [BuiltInCategory.OST_CurtainWallPanels] = "IfcPlate",
            [BuiltInCategory.OST_CurtainWallMullions] = "IfcMember",
            [BuiltInCategory.OST_Furniture] = "IfcFurniture",
            [BuiltInCategory.OST_GenericModel] = "IfcBuildingElementProxy",
            [BuiltInCategory.OST_PipeCurves] = "IfcPipeSegment",
            [BuiltInCategory.OST_PipeFitting] = "IfcPipeFitting",
            [BuiltInCategory.OST_DuctCurves] = "IfcDuctSegment",
            [BuiltInCategory.OST_DuctFitting] = "IfcDuctFitting",
            [BuiltInCategory.OST_CableTray] = "IfcCableCarrierSegment",
            [BuiltInCategory.OST_Conduit] = "IfcCableCarrierSegment",
            [BuiltInCategory.OST_LightingFixtures] = "IfcLightFixture",
            [BuiltInCategory.OST_Rooms] = "IfcSpace",
            // areas of the area plans: measured in 2027 (MeasureSuite.Areas), an IfcSpace each, with the ClassificationCode
            // of the area (the Snowdon Towers sample: 100 of its 154 IfcSpace)
            [BuiltInCategory.OST_Areas] = "IfcSpace",
            // stair parts, measured in Revit 2023 to 2027: they go out inside the IfcStair (runs, landings, supports)
            [(BuiltInCategory)(-2000919)] = "IfcStairFlight", // runs
            [(BuiltInCategory)(-2000920)] = "IfcSlab", // landings (LANDING)
            [(BuiltInCategory)(-2000123)] = "IfcMember", // supports (STRINGER)
            [BuiltInCategory.OST_Toposolid] = "IfcGeographicElement", // checked: 2025 to 2027 export it so; the site stays on Project Information
        };

        /// <summary>Predefined type the exporter gives to a category without IfcExportAs (measured in Revit 2027).</summary>
        private static readonly Dictionary<long, string> CategoryPredefined = new Dictionary<long, string>
        {
            [-2000920] = "LANDING", // stair landing (IfcSlab)
            [-2000123] = "STRINGER", // stair support (IfcMember)
            // curtain wall parts (MeasureSuite.SystemsAndContainment, 2023 to 2027): IfcPlate.CURTAIN_PANEL and
            // IfcMember.MULLION, aggregated by the IfcCurtainWall (feedback of 08/12/2026)
            [(long)BuiltInCategory.OST_CurtainWallPanels] = "CURTAIN_PANEL",
            [(long)BuiltInCategory.OST_CurtainWallMullions] = "MULLION",
            // cable tray and conduit (same measurement): the exporter writes the predefined type
            [(long)BuiltInCategory.OST_CableTray] = "CABLETRAYSEGMENT",
            [(long)BuiltInCategory.OST_Conduit] = "CONDUITSEGMENT",
        };

        /// <summary>Predefined type of an IfcCovering by category, when nothing else gives one (see <see cref="DefaultPredefined"/>).</summary>
        private static readonly Dictionary<long, string> CoveringPredefined = new Dictionary<long, string>
        {
            [(long)BuiltInCategory.OST_Ceilings] = "CEILING",
            [(long)BuiltInCategory.OST_Floors] = "FLOORING",
            [(long)BuiltInCategory.OST_Roofs] = "ROOFING",
        };

        /// <summary>
        /// The exporter category mapping (<c>exportlayers-ifc-IAI.txt</c>, installed with Revit in ProgramData): category id
        /// → IFC class and predefined type, for the categories the exporter does not handle in its own code. Measured in Revit
        /// 2023 to 2027: fire alarm devices go out as IfcAlarm, data devices as IfcElectricAppliance, sprinklers as
        /// IfcFireSuppressionTerminal, plumbing fixtures as IfcFlowTerminal, mechanical equipment as proxy, as the file says.
        /// </summary>
        private static Dictionary<string, (string Entity, string? Predefined)>? _exporterCategories;

        /// <summary>
        /// The category mapping by category id or, in files without the id column (Revit 2023), by the category name in the
        /// language of Revit.
        /// </summary>
        private static bool FromExporterFile(Element element, out (string Entity, string? Predefined) mapped)
        {
            var map = ExporterCategories(element.Document);
            mapped = default;
            return element.Category != null
                   && (map.TryGetValue("#" + element.Category.Id.IdValue(), out mapped) || map.TryGetValue(element.Category.Name, out mapped));
        }

        private static Dictionary<string, (string Entity, string? Predefined)> ExporterCategories(Document document)
        {
            if (_exporterCategories != null) return _exporterCategories;
            var map = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
            try
            {
                string file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk",
                    "RVT " + document.Application.VersionNumber, "exportlayers-ifc-IAI.txt");
                if (System.IO.File.Exists(file))
                {
                    foreach (string line in System.IO.File.ReadAllLines(file))
                    {
                        if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                        var fields = line.Split('\t');
                        // category, subcategory, class, type, ..., id: only lines with a class. A subcategory line is taken by
                        // its id alone ("Calhas" under Telhados, -2001391: the exporter writes the gutter IfcPipeSegment GUTTER,
                        // report R6-02); not its openings, which are not elements of the plugin
                        if (fields.Length < 3 || fields[2].Trim().Length == 0) continue;
                        bool subcategory = fields[1].Length > 0;
                        string? id = long.TryParse(fields[fields.Length - 1].Trim(), out long number) ? "#" + number : null;
                        string entity = fields[2].Trim();
                        if (entity.StartsWith("IFC", StringComparison.Ordinal) && entity.Length > 3 && char.IsUpper(entity[3]))
                        {
                            entity = "Ifc" + entity.Substring(3); // IFCCableCarrierSegment as written in some lines
                        }

                        if (entity.EndsWith("Type", StringComparison.OrdinalIgnoreCase)) entity = entity.Substring(0, entity.Length - 4);
                        string? predefined = fields.Length > 3 && fields[3].Trim().Length > 0 ? fields[3].Trim() : null;
                        if (subcategory
                            && (id == null || !entity.StartsWith("Ifc", StringComparison.Ordinal) || entity == "IfcOpeningElement")) continue;
                        if (id != null) map[id] = (entity, predefined);
                        if (!subcategory) map[fields[0].Trim()] = (entity, predefined);
                    }
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                Log.Info("Exporter category mapping not read: " + ex.Message);
            }

            return _exporterCategories = map;
        }

        /// <summary>
        /// Predefined type the exporter gives without IfcExportAs: stair parts and run style, the stair by its shape, else
        /// the category mapping file; a floor the file says nothing about is FLOOR, or BASESLAB under a foundation slab. For a category of
        /// <see cref="CategoryEntities"/> the file counts only when it names the same entity as the element has (the
        /// toposolid TERRAIN).
        /// </summary>
        private static string? DefaultPredefined(Element element, string? entity)
        {
            if (element is Autodesk.Revit.DB.Architecture.StairsRun run)
            {
                switch (run.StairsRunStyle)
                {
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Straight: return "STRAIGHT";
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Winder: return "WINDER";
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Spiral: return "SPIRAL";
                    default: return null;
                }
            }

            long category = element.Category?.Id.IdValue() ?? 0;
            if (Is(entity, "IfcMember") && IsBrace(element)) return "BRACE";
            if (CategoryPredefined.TryGetValue(category, out string? predefined)) return predefined;
            if (element is WallFoundation && Is(entity, "IfcFooting")) return "STRIP_FOOTING"; // FootingExporter.ExportFootingElement
            // a ceiling, floor or roof exported as IfcCovering: the exporter takes the category (revit-ifc Release_27.x.x,
            // CeilingExporter.ExportCovering, lines 131-142), not the mapping file, which gives the ceilings no type; measured
            // in Revit 2027 (user report of 16/12/2026: IfcCoveringType .CEILING. for a ceiling without a predefined type)
            if (Is(entity, "IfcCovering") && CoveringPredefined.TryGetValue(category, out string? covering)) return covering;
            if (!CategoryEntities.TryGetValue((BuiltInCategory)category, out string? usual))
            {
                return FromExporterFile(element, out var mapped) ? mapped.Predefined : null;
            }

            if (!Is(entity, usual)) return null;
            if (element is Autodesk.Revit.DB.Architecture.Stairs stairs) return StairPredefined(stairs);
            string? fromMapping = FromExporterFile(element, out var fromFile) && Is(entity, fromFile.Entity) ? fromFile.Predefined : null;
            // the file comes first in the exporter (PredefinedType ??=): with "Pisos IfcSlab FLOOR" a slab on grade goes out
            // FLOOR too (measured in Revit 2027); BASESLAB only where the file gives the floors no predefined type
            return element is Floor floor && usual == "IfcSlab" ? fromMapping ?? (IsBaseSlab(floor) ? "BASESLAB" : "FLOOR") : fromMapping;
        }

        /// <summary>
        /// A floor whose analytical element is analyzed as slab on grade or mat goes out BASESLAB, when the mapping file
        /// gives no predefined type (revit-ifc
        /// Release_27.x.x, FloorExporter.cs, lines 511-530).
        /// </summary>
        private static bool IsBaseSlab(Floor floor)
        {
            var manager = Autodesk.Revit.DB.Structure.AnalyticalToPhysicalAssociationManager
                .GetAnalyticalToPhysicalAssociationManager(floor.Document);
            var id = manager?.GetAssociatedElementId(floor.Id);
            return id != null && id != ElementId.InvalidElementId
                   && floor.Document.GetElement(id) is Autodesk.Revit.DB.Structure.AnalyticalElement analytical
                   && (analytical.AnalyzeAs == Autodesk.Revit.DB.Structure.AnalyzeAs.SlabOnGrade
                       || analytical.AnalyzeAs == Autodesk.Revit.DB.Structure.AnalyzeAs.Mat);
        }

        /// <summary>
        /// The IfcStairTypeEnum the exporter reads in the shape of a stair: the same counting of runs, landings and winders
        /// and the same angles between straight runs as revit-ifc Release_27.x.x, StairsExporter.GetValidatedStairType
        /// (lines 224-391). NOTDEFINED where that rule decides nothing.
        /// </summary>
        private static string StairPredefined(Autodesk.Revit.DB.Architecture.Stairs stairs)
        {
            const string undefined = "NOTDEFINED";
            var runs = stairs.GetStairsRuns();
            if (runs.Count == 0) return undefined;
            int landings = stairs.GetStairsLandings().Count;
            int straight = 0, curved = 0, winders = 0;
            var lines = new List<Line>();
            foreach (var id in runs)
            {
                if (!(stairs.Document.GetElement(id) is Autodesk.Revit.DB.Architecture.StairsRun run)) continue;
                switch (run.StairsRunStyle)
                {
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Winder:
                        winders++;
                        break;
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Straight:
                        var path = run.GetStairsPath().ToList();
                        var segments = path.TakeWhile(c => c is Line).Cast<Line>().ToList();
                        if (segments.Count > 1) break;
                        straight++;
                        lines.AddRange(segments);
                        break;
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Sketched:
                        var sketched = run.GetStairsPath().ToList();
                        var sketchedLines = sketched.OfType<Line>().ToList();
                        int curves = sketched.Count - sketchedLines.Count;
                        if (sketchedLines.Count == 1 && curves == 0)
                        {
                            straight++;
                            lines.AddRange(sketchedLines);
                        }
                        else if (sketchedLines.Count == 0 && curves == 1)
                        {
                            curved++;
                        }

                        break;
                    case Autodesk.Revit.DB.Architecture.StairsRunStyle.Spiral:
                        return "SPIRAL_STAIR";
                }
            }

            static bool About(double a, double b) => Math.Abs(a - b) < 1e-9; // MathUtil.IsAlmostEqual of the exporter
            double Dot(int a, int b) => lines[a].Direction.DotProduct(lines[b].Direction);
            double Start(int i) => lines[i].GetEndPoint(0).Z;
            int flights = straight + curved;
            if (flights == 1) return straight == 1 ? "STRAIGHT_RUN_STAIR" : "CURVED_RUN_STAIR";
            if (flights == 2 && curved == 2 && landings == 1) return "TWO_CURVED_RUN_STAIR";
            if (flights == 2 && straight == 2 && lines.Count == 2)
            {
                if (About(Dot(0, 1), 1) && landings == 1) return "TWO_STRAIGHT_RUN_STAIR";
                if (About(Dot(0, 1), 0)) return landings == 1 ? "QUARTER_TURN_STAIR" : winders == 1 ? "HALF_WINDING_STAIR" : undefined;
                if (About(Dot(0, 1), -1)) return winders == 1 ? "HALF_WINDING_STAIR" : landings == 1 ? "HALF_TURN_STAIR" : undefined;
            }
            else if (flights == 3 && straight == 3 && lines.Count == 3 && About(Dot(0, 1), 0) && About(Dot(1, 2), 0))
            {
                if (winders == 2) return "TWO_QUARTER_WINDING_STAIR";
                if (landings == 2)
                {
                    return About(Start(0), Start(1)) || About(Start(0), Start(2)) || About(Start(1), Start(2))
                        ? "DOUBLE_RETURN_STAIR" : "TWO_QUARTER_TURN_STAIR";
                }
            }
            else if (flights == 4 && straight == 4 && lines.Count == 4 && About(Dot(0, 1), 0) && About(Dot(1, 2), 0) && About(Dot(2, 3), 0))
            {
                return winders == 3 ? "THREE_QUARTER_WINDING_STAIR" : landings == 3 ? "THREE_QUARTER_TURN_STAIR" : undefined;
            }

            return undefined;
        }

        /// <summary>Suffix of the state id of <c>IfcProject</c>, read from Project Information like <c>IfcBuilding</c>.</summary>
        public const string ProjectSuffix = "#IfcProject";

        /// <summary>Suffix of the state id of <c>IfcSite</c> when it is read from Project Information.</summary>
        public const string SiteSuffix = "#IfcSite";

        /// <summary>Suffix of the state id of the <c>IfcDistributionSystem</c> of a Revit system (reached only by relation).</summary>
        public const string SystemSuffix = "#IfcDistributionSystem";

        /// <summary>Project-level entities: one per IFC file, linked to the IFC by entity (their GlobalId is not an element's).</summary>
        public static readonly IReadOnlyCollection<string> ProjectLevelEntities = new[] { "IFCPROJECT", "IFCBUILDING", "IFCSITE" };

        /// <summary>Revit element of a state id (<c>123</c>, or <c>123#IfcSite</c> for the states read from Project Information).</summary>
        public static ElementId ElementIdOf(string stateId)
        {
            int hash = stateId.IndexOf('#');
            return long.Parse(hash < 0 ? stateId : stateId.Substring(0, hash), System.Globalization.CultureInfo.InvariantCulture).ToElementId();
        }

        /// <summary>
        /// What a state id selects in the view: the element, or, for a type object (<see cref="TypeSuffix"/>), the elements of
        /// the Revit type (a type itself cannot be selected in a view).
        /// </summary>
        public static IReadOnlyCollection<ElementId> SelectableIds(Document document, string stateId)
        {
            var id = ElementIdOf(stateId);
            if (!IsTypeState(stateId)) return new[] { id };
            return ModelElements(document).Where(e => e.GetTypeId() == id).Select(e => e.Id).ToList();
        }

        private readonly Func<string, string, string?> _dataTypeOf;
        private readonly ExportMapping? _mapping;
        private readonly IfcSchemaCatalog? _schema;

        /// <summary>
        /// The predefined type a door or window (family instance) without one goes out with: DOOR / WINDOW on its type
        /// (revit-ifc Release_27.x.x, DoorWindowInfo.Initialize), only where the schema gives the entity a PredefinedType
        /// (not IFC2X3); <c>null</c> otherwise. Also the empty predefined type simulated by the plan (I.13, R2-02).
        /// </summary>
        internal static string? DoorWindowDefault(IfcSchemaCatalog? schema, string? entity, bool familyInstance)
        {
            if (!familyInstance || entity == null || schema != null && schema.Attribute(entity, "PredefinedType") == null) return null;
            if (string.Equals(entity, "IfcWindow", StringComparison.OrdinalIgnoreCase)) return "WINDOW";
            if (string.Equals(entity, "IfcDoor", StringComparison.OrdinalIgnoreCase)) return "DOOR";
            return null;
        }

        /// <param name="dataTypeOf">
        /// IFC type the exporter will write <c>(set, property)</c> with (from the PropertySets file or the standard Pset);
        /// <c>null</c> lets the type come from the parameter spec.
        /// </param>
        /// <param name="mapping">
        /// Mapping of the user sets per entity: the value of each property comes from the parameter the exporter will read for
        /// the element's entity (the same property may have parameters of different types).
        /// </param>
        /// <param name="schema">Schema of the export: entity hierarchy for what the exporter drops (see <see cref="DropsPredefinedType"/>).</param>
        /// <param name="droppedValue">Why a value given in a parameter does not reach the IFC (entity, set, property); read as missing.</param>
        public ModelReader(Func<string, string, string?>? dataTypeOf = null, ExportMapping? mapping = null, IfcSchemaCatalog? schema = null,
            Func<string?, string, string, string?>? droppedValue = null)
        {
            _dataTypeOf = dataTypeOf ?? ((s, p) => null);
            _mapping = mapping;
            _schema = schema;
            _droppedValue = droppedValue;
        }

        private readonly Func<string?, string, string, string?>? _droppedValue;

        /// <summary>
        /// The exporter does not write the predefined type: measured in Revit 2027 (IFC 4.3), an element without a type (a
        /// generic shape) exported as an installation element (<c>IfcDistributionElement</c> and subtypes) or a surface
        /// feature comes out with PredefinedType empty, while building elements keep it.
        /// </summary>
        public static bool DropsPredefinedType(ElementType? type, string? entity, IfcSchemaCatalog schema) =>
            type == null && entity != null
            && (schema.IsSubtypeOf(entity, "IfcDistributionElement") || schema.IsSubtypeOf(entity, "IfcFeatureElement"));

        /// <summary>
        /// The standard set applies to an element of this entity and predefined type, by the applicable entities of the set
        /// template (e.g. <c>Pset_SanitaryTerminalTypeSink</c>: <c>IfcSanitaryTerminal/SINK</c>). The exporter writes a
        /// standard set only where it applies (measured in Revit 2026 and 2027: a bidet does not get the sink set, a bend does
        /// not get <c>Pset_FittingJunction</c>, a light sensor does not get the rain sensor set). A set without template
        /// entities (or not in the schema) applies.
        /// </summary>
        public static bool PsetApplies(IfcSchemaCatalog schema, string propertySet, string? entity, string? predefined) =>
            schema.PropertySetApplies(propertySet, entity, predefined);

        /// <summary>
        /// Predefined values the exporter does not write (measured in Revit 2026 and 2027, IFC 4.3, every entity and predefined
        /// type the BIM PR specifications ask for, on a family with a type): the door values that only IFC 4.3 has, BOOM_BARRIER
        /// and TURNSTILE, come out empty whatever the way they are given (instance, type, ExportAs "IfcDoor.BOOM_BARRIER");
        /// IfcSlab APPROACH_SLAB and SIDEWALK come out as FLOOR (instance, type or both; Snowdon Towers sample, hardscape as
        /// SIDEWALK); in 2027 IfcSurfaceFeature PAVEMENTSURFACEMARKING comes out empty. They are written as USERDEFINED with
        /// the name, which the IDS accepts. The slab and surface feature values were measured on a family with a type: a
        /// system floor keeps them (BIM PR LAJE APPROACH_SLAB and CALCADA SIDEWALK pass in the 210 specifications test).
        /// </summary>
        public static bool DropsPredefinedValue(string? entity, string? value, bool familyInstance) =>
            Is(entity, "IfcDoor") && (Is(value, "BOOM_BARRIER") || Is(value, "TURNSTILE"))
            || familyInstance && Is(entity, "IfcSlab") && (Is(value, "APPROACH_SLAB") || Is(value, "SIDEWALK"))
#if REVIT2027
            || familyInstance && Is(entity, "IfcSurfaceFeature") && Is(value, "PAVEMENTSURFACEMARKING")
#endif
            ;

        /// <summary>
        /// Predefined type of a basic wall as the IDS reads it in the exported IFC 4 and 4.3 (the IDS takes the type's value
        /// unless it is NOTDEFINED). From the test exports of 08/12/2026: up to Revit 2026 the wall type goes out STANDARD
        /// unless another value is given; Revit 2027 writes the value on the type only, the wall itself goes out empty, and
        /// where 2026 wrote STANDARD the type goes out NOTDEFINED, so the IDS reads no predefined type (feedback of
        /// 08/12/2026: a specification listing every wall value, NOTDEFINED included, did not reach the walls in the IFC).
        /// </summary>
        private string? BasicWallPredefined(Element element, string? entity, string? predefined)
        {
            if (!(element is Wall wall) || wall.WallType?.Kind != WallKind.Basic || _schema == null
                || _schema.Version == IfcSchemaVersion.Ifc2X3 || !(Is(entity, "IfcWall") || Is(entity, "IfcWallStandardCase")))
            {
                return predefined;
            }
#if REVIT2027
            return Is(predefined, "STANDARD") || Is(predefined, "NOTDEFINED") ? null : predefined;
#else
            return predefined ?? "STANDARD";
#endif
        }

        /// <summary>
        /// The 2027 exporter does not write STANDARD on a basic wall, given on the wall or on its type (it goes out NOTDEFINED,
        /// see <see cref="BasicWallPredefined"/>); USERDEFINED with IfcElementType = STANDARD on the type is read as STANDARD
        /// by the IDS (MeasureSuite.BasicWallPredefined, IFC 4.3 and IFC4).
        /// </summary>
        public static bool DropsBasicWallStandard(Element? element, string? predefined) => BasicWall2027(element) && Is(predefined, "STANDARD");

        /// <summary>
        /// With USERDEFINED, the IDS reads the name of the IFC type object, which the exporter takes from the type parameter
        /// IfcElementType or, without it, the family name: a family instance (Revit 2026 and 2027) and a basic wall
        /// (MeasureSuite.BasicWallPredefined, Revit 2023 to 2027). Elsewhere the name is the element's IfcObjectType.
        /// </summary>
        public static bool NameOnType(Element? element) => element is FamilyInstance || element is Wall wall && wall.WallType?.Kind == WallKind.Basic;

        private const bool Exporter2026 =
            true;

        private static bool BasicWall2027(Element? element) =>
#if REVIT2027
            element is Wall wall && wall.WallType?.Kind == WallKind.Basic;
#else
            false;
#endif

        private static bool Is(string? text, string expected) => string.Equals(text, expected, StringComparison.OrdinalIgnoreCase);

        private static readonly IfcSchemaCatalog Ifc4 = IfcSchemaCatalog.For(IfcSchemaVersion.Ifc4);

        /// <summary>
        /// In IFC2X3, the type entity that keeps the class of an entity written as its supertype (IfcFurniture →
        /// IfcFurnitureType, the exporter's IFCFURNITURETYPE); <c>null</c> when there is none or the schema is another.
        /// </summary>
        private static string? Ifc2X3Type(string? asked, string? exported, IfcSchemaCatalog? schema) =>
            schema?.Version == IfcSchemaVersion.Ifc2X3 && asked != null && exported != null && !Is(asked, exported)
                ? schema.Entity(asked + "Type")?.Name
                : null;

        /// <summary>
        /// Entity the exporter writes for the one asked (measured in Revit 2027): what is not a physical element (not an
        /// <c>IfcProduct</c>, e.g. <c>IfcConstructionEquipmentResource</c>) goes out as proxy; in IFC 4.3 <c>IfcFlowTerminal</c>
        /// and <c>IfcEnergyConversionDevice</c> go out as <c>IfcDistributionElement</c> (Revit 2027 only).
        /// </summary>
        public static string ExportedEntity(string entity, IfcSchemaCatalog schema)
        {
            // a type entity (IfcBoilerType) goes out as the occurrence (IfcBoiler), as Entity reads IfcExportAs
            if (entity.EndsWith("Type", StringComparison.OrdinalIgnoreCase) && schema.Entity(entity.Substring(0, entity.Length - 4)) != null)
            {
                entity = entity.Substring(0, entity.Length - 4);
            }

            if (schema.Entity(entity) != null && !schema.IsSubtypeOf(entity, "IfcProduct")) return "IfcBuildingElementProxy";
            // IfcGeographicElement is IFC4 on: in IFC2x3 a Site family goes out as proxy (measured in 2026 and 2027 on
            // 14/12/2026, suite "IfcSite de um elemento do modelo")
            if (schema.Entity(entity) == null && string.Equals(entity, "IfcGeographicElement", StringComparison.OrdinalIgnoreCase))
            {
                return "IfcBuildingElementProxy";
            }

            // an IFC4 entity IFC2X3 does not have goes out as its closest supertype there (IfcFurniture → IfcFurnishingElement,
            // IfcPipeSegment → IfcFlowSegment, IfcLightFixture → IfcFlowTerminal), proxy when that one is abstract; the
            // specific class stays on the type (IfcFurnitureType; see Ifc2X3Type). Seen in the third-party .ids test of
            // 19/12/2026: NL (IFC2X3) on the Snowdon Towers sample, 366 IFCFURNISHINGELEMENT in the IFC read as IfcFurniture
            if (schema.Version == IfcSchemaVersion.Ifc2X3 && schema.Entity(entity) == null && Ifc4.Entity(entity) is { } known)
            {
                for (string? up = known.Supertype; up != null; up = Ifc4.Entity(up)?.Supertype)
                {
                    if (schema.Entity(up) is { } found) return found.IsAbstract ? "IfcBuildingElementProxy" : found.Name;
                }
            }
#if REVIT2027
            // only the 2027 exporter: measured in Revit 2026 (IFC 4.3, families with a type) they keep the entity
            if (schema.Version == IfcSchemaVersion.Ifc4X3Add2
                && (string.Equals(entity, "IfcFlowTerminal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entity, "IfcEnergyConversionDevice", StringComparison.OrdinalIgnoreCase)))
            {
                return "IfcDistributionElement";
            }
#endif

            return entity;
        }

        /// <summary>
        /// Entity the exporter cannot give to the element: <c>IfcRamp</c> on what is not a Revit ramp makes the export fail for
        /// the element ("unexpected error", checked in 2027) and it is left out of the IFC.
        /// </summary>
        public static bool FailsExport(Element element, string? entity) =>
            string.Equals(entity, "IfcRamp", StringComparison.OrdinalIgnoreCase)
            && element.Category?.Id.IdValue() != (long)BuiltInCategory.OST_Ramps;

        /// <summary>Model elements that go into the grid (no types, views, levels, grids or reference planes).</summary>
        private static readonly HashSet<long> ExcludedCategories = new HashSet<long>
        {
            (int)BuiltInCategory.OST_ProjectBasePoint,
            (int)BuiltInCategory.OST_SharedBasePoint,
            (int)BuiltInCategory.OST_Cameras,
            (int)BuiltInCategory.OST_RvtLinks,
            (int)BuiltInCategory.OST_ProjectInformation,
            (int)BuiltInCategory.OST_Viewers,
            (int)BuiltInCategory.OST_Levels,
            (int)BuiltInCategory.OST_Grids,
            (int)BuiltInCategory.OST_CLines,
            (int)BuiltInCategory.OST_Materials,
            (int)BuiltInCategory.OST_IOSModelGroups,
            (int)BuiltInCategory.OST_Lines,
            (int)BuiltInCategory.OST_SketchLines,
            (int)BuiltInCategory.OST_Sun,
            (int)BuiltInCategory.OST_HVAC_Zones,
            (int)BuiltInCategory.OST_LegendComponents,

            // created by Revit along with other elements and not exported on their own (checked in 2027): the center line of
            // pipes, ducts, conduits and cable trays, and the parts of a railing (it comes out as one IfcRailing). Read as
            // elements, they took the specification of their host and Fill In Parameters failed on read-only parameters
            (int)BuiltInCategory.OST_CenterLines,
            (int)BuiltInCategory.OST_PipeCurvesCenterLine,
            (int)BuiltInCategory.OST_PipeFittingCenterLine,
            (int)BuiltInCategory.OST_FlexPipeCurvesCenterLine,
            (int)BuiltInCategory.OST_DuctCurvesCenterLine,
            (int)BuiltInCategory.OST_DuctFittingCenterLine,
            (int)BuiltInCategory.OST_FlexDuctCurvesCenterLine,
            (int)BuiltInCategory.OST_ConduitCenterLine,
            (int)BuiltInCategory.OST_ConduitFittingCenterLine,
            (int)BuiltInCategory.OST_CableTrayCenterLine,
            (int)BuiltInCategory.OST_CableTrayFittingCenterLine,
            (int)BuiltInCategory.OST_RailingTopRail,
            (int)BuiltInCategory.OST_RailingHandRail,
            (int)BuiltInCategory.OST_StairsRailingBaluster,
            (int)BuiltInCategory.OST_RailingSupport,
            (int)BuiltInCategory.OST_RailingTermination,
            (int)BuiltInCategory.OST_RailingRailPathExtensionLines,
            (int)BuiltInCategory.OST_RailingRailPathLines,
        };

        public static IList<Element> ModelElements(Document document)
        {
            var phase = ExportConfiguration.ExportPhase(document);
            bool partsLeftOut = ExportConfiguration.PartsLeftOut(document);
            bool bodilessOpeningsLeftOut = ExportConfiguration.BodilessOpeningsLeftOut(document);
            return new FilteredElementCollector(document)
                .WhereElementIsNotElementType()
                .WhereElementIsViewIndependent()
                .Where(e => IsModelPart(e) && !OutsideExport(e, phase, partsLeftOut, bodilessOpeningsLeftOut))
                .ToList();
        }

        /// <summary>
        /// An element <see cref="ModelElements"/> reads (the same rule): a selection of a grid, a model line or a link does not
        /// take the Data window to the Elements nor say "fora da lista" (I.13 R2-09).
        /// </summary>
        public static bool IsModelElement(Element element) => !(element is ElementType) && !element.ViewSpecific && IsModelPart(element)
                                                              && !OutsideExport(element, ExportConfiguration.ExportPhase(element.Document),
                                                                                ExportConfiguration.PartsLeftOut(element.Document),
                                                                                ExportConfiguration.BodilessOpeningsLeftOut(element.Document));

        /// <summary>
        /// "Export to IFC" set to No on the element, or By Type on the element and No on its type (revit-ifc
        /// ElementFilteringUtil.GetExportElementState: the element's value first, the type's when the element says By Type;
        /// over the category). Seen in the third-party .ids test of 19/12/2026 (Snowdon Towers sample).
        /// </summary>
        public static bool ExportSwitchedOff(Element element)
        {
            var own = (IFCExportElement)(element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT)?.AsInteger() ?? 0);
            if (own != IFCExportElement.ByType) return own == IFCExportElement.No;
            var type = element.Document.GetElement(element.GetTypeId());
            var ofType = (IFCExportElementType)(type?.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE)?.AsInteger() ?? 0);
            return ofType == IFCExportElementType.No;
        }

        /// <summary>
        /// An element the exporter leaves out of the IFC by design option or phase, as revit-ifc ElementFilteringUtil does
        /// (GetDesignOptionFilter, GetPhaseStatusFilter, IsRoomInInvalidPhase; third-party .ids test of 19/12/2026, Snowdon
        /// Towers sample in 2027: 685 elements evaluated by the plugin were not in the IFC): a secondary design option (the
        /// main model and the primary options go out), a phase status other than none, existing and new in the exported phase
        /// (demolished, temporary, past and future stay out), and a room of another phase (spaces and areas are not checked).
        /// Also a part when the export does not write parts (<paramref name="partsLeftOut"/>, revit-ifc PartExporter) and an
        /// element with no volume (<see cref="WithoutBody"/>), doors and windows included when
        /// <paramref name="bodilessOpeningsLeftOut"/>.
        /// <paramref name="phase"/>: <see cref="ExportConfiguration.ExportPhase"/>; <paramref name="partsLeftOut"/>:
        /// <see cref="ExportConfiguration.PartsLeftOut"/>; <paramref name="bodilessOpeningsLeftOut"/>:
        /// <see cref="ExportConfiguration.BodilessOpeningsLeftOut"/>.
        /// </summary>
        public static bool OutsideExport(Element element, ElementId? phase, bool partsLeftOut, bool bodilessOpeningsLeftOut = false)
        {
            if (ExportSwitchedOff(element)) return true;
            if (element.DesignOption is { IsPrimary: false }) return true;
            if (partsLeftOut && element is Part) return true;
            if (WithoutBody(element, bodilessOpeningsLeftOut)) return true;
            if (phase == null) return false;
            if (element is SpatialElement)
            {
                if (!(element is Autodesk.Revit.DB.Architecture.Room)) return false;
                var own = element.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
                return own != null && own != ElementId.InvalidElementId && own != phase;
            }

            try
            {
                var status = element.GetPhaseStatus(phase);
                return status != ElementOnPhaseStatus.None && status != ElementOnPhaseStatus.Existing && status != ElementOnPhaseStatus.New;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// An element the exporter writes nothing for because it has no volume (revit-ifc FamilyInstanceExporter: no solid
        /// or mesh, the type is not valid and the instance is skipped): a family instance whose 3D geometry has neither solid
        /// nor mesh (a 2D symbol such as a wheelchair circle or a floor drain drawn in plan, a reference column, an empty
        /// curtain panel), and a curtain wall whose panels and mullions all are so. A curtain wall used as the panel of
        /// another curtain wall goes out only with a volume of its own (CurtainSystemExporter hands the panel to
        /// WallExporter.ExportWall, and ExportWallBase returns with no solid or mesh: the Snowdon Towers sample had 23).
        /// Doors and windows stay unless <paramref name="openings"/> (<see cref="ExportConfiguration.BodilessOpeningsLeftOut"/>):
        /// with 2D or a bounding box the exporter writes them from their opening. A family with nested shared families stays
        /// (they go out on their own). Third-party
        /// .ids test of 19/12/2026 (Snowdon Towers sample): these were the elements evaluated by the plugin and absent from
        /// the IFC; railings, curtain walls with mullions, beam systems and rebar have no geometry of their own and go out,
        /// so the rule is not "no geometry".
        /// </summary>
        public static bool WithoutBody(Element element, bool openings = false)
        {
            try
            {
                var category = element.Category?.Id.IdValue();
                if (element is Wall { CurtainGrid: { } grid })
                {
                    if (category == (int)BuiltInCategory.OST_CurtainWallPanels)
                        return !HasBody(element.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }));
                    var ids = grid.GetPanelIds().Concat(grid.GetMullionIds()).ToList();
                    return ids.Count > 0 && ids.All(id => element.Document.GetElement(id) is { } part && WithoutBody(part));
                }

                if (!(element is FamilyInstance instance)) return false;
                if (!openings && (category == (int)BuiltInCategory.OST_Doors || category == (int)BuiltInCategory.OST_Windows))
                    return false;
                if (instance.GetSubComponentIds().Count > 0) return false;
                return !HasBody(element.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return false;
            }
        }

        private static bool HasBody(GeometryElement? geometry)
        {
            if (geometry == null) return false;
            foreach (var item in geometry)
            {
                if (item is Solid solid && solid.Faces.Size > 0) return true;
                if (item is Mesh mesh && mesh.NumTriangles > 0) return true;
                if (item is GeometryInstance instance && HasBody(instance.GetSymbolGeometry())) return true;
            }

            return false;
        }

        private static bool IsModelPart(Element e) =>
            e.Category != null && e.Category.CategoryType == CategoryType.Model
            && !ExcludedCategories.Contains(e.Category.Id.IdValue())
            && !(e is Level) && !(e is Grid) && !(e is ReferencePlane) && !(e is SketchBase)
            && !(e is InternalOrigin) && !(e is BasePoint)
            && !NotExported(e)
            && (e is Area area ? area.Area > 0 // no bounding box; an area not enclosed does not go out
                : e.get_BoundingBox(null) != null); // no geometry: resources, settings, legends

        /// <summary>
        /// A stair run goes out as an IfcStairFlight of its stair with only its classification code: the exporter takes none
        /// of the other parameters of the run (measured in 2027, MeasureSuite: the plugin set, the EOI and IfcExportAs stay
        /// out of it) but takes its ClassificationCode (measured in 2027 on 06/12/2026: the NL .ids asks a code on every
        /// element, and the 43 runs of the Snowdon Towers sample came out without one). IfcExportAs on the run makes it go out
        /// a second time as an element of its own (the Snowdon Towers runs classified as proxies: 43 runs exported twice).
        /// A run is read with its codes only (<see cref="IsPlainRun"/>): the Classification takes its code and refuses an
        /// entity or a specification; Fill In Parameters leaves it out. One that already has IfcExportAs is read as any
        /// element, so the Classification can remove it (<see cref="RunsWithExportAs"/>).
        /// </summary>
        internal static bool HasExportAs(Element element) =>
            !string.IsNullOrEmpty(element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS)?.AsString())
            || !string.IsNullOrEmpty(element.Document.GetElement(element.GetTypeId())?.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS)?.AsString());

        /// <summary>A stair run without IfcExportAs: in the IFC only its classification code (see <see cref="HasExportAs"/>).</summary>
        public static bool IsPlainRun(Element element) => element is Autodesk.Revit.DB.Architecture.StairsRun && !HasExportAs(element);

        /// <summary>Stair runs with IfcExportAs: the exporter writes each one twice (in the stair and on its own).</summary>
        public static int RunsWithExportAs(Document document) =>
            new FilteredElementCollector(document).OfClass(typeof(Autodesk.Revit.DB.Architecture.StairsRun)).Count(HasExportAs);

        /// <summary>
        /// Model elements the exporter never writes as an element of their own (measured in Revit 2027 with the Snowdon Towers
        /// sample, 7,305 elements): model lines (area boundaries, room separation, stair and ramp sketches), sheets, curtain
        /// grids, multistory stairs (their stairs go out) and openings (they go out as IfcOpeningElement of the host). Read as
        /// elements they showed in the Classification as proxies, recognized by every specification that applies to any proxy.
        /// </summary>
        private static bool NotExported(Element element) =>
            element is CurveElement || element is View || element is CurtainGridLine || element is Opening
            || element is Autodesk.Revit.DB.Architecture.MultistoryStairs;

        /// <summary>Parameters of an element, gone through once, with lookup by name (LookupParameter goes through the list on every lookup).</summary>
        private sealed class ParameterIndex
        {
            private readonly Dictionary<string, Parameter> _byName = new Dictionary<string, Parameter>(StringComparer.Ordinal);

            public List<Parameter> All { get; } = new List<Parameter>();

            public ParameterIndex(Element element)
            {
                foreach (Parameter parameter in element.Parameters)
                {
                    if (parameter == null) continue;
                    All.Add(parameter);
                    string? name = parameter.Definition?.Name;
                    if (name != null && !_byName.ContainsKey(name)) _byName[name] = parameter;
                }
            }

            public Parameter? Get(string name) => _byName.TryGetValue(name, out var parameter) ? parameter : null;

            private Dictionary<Guid, Parameter>? _byGuid;

            /// <summary>Shared parameter by GUID (the map is built on the first lookup).</summary>
            public Parameter? Get(Guid guid)
            {
                if (_byGuid == null)
                {
                    _byGuid = new Dictionary<Guid, Parameter>();
                    foreach (var parameter in All)
                    {
                        if (parameter.IsShared && !_byGuid.ContainsKey(parameter.GUID)) _byGuid[parameter.GUID] = parameter;
                    }
                }

                return _byGuid.TryGetValue(guid, out var found) ? found : null;
            }

            /// <summary>Like <see cref="ModelReader.Lookup"/>: <c>BuiltInParameter.XXX</c> or name.</summary>
            public Parameter? Lookup(Element element, string name) =>
                name.StartsWith("BuiltInParameter.", StringComparison.Ordinal) ? ModelReader.Lookup(element, name) : Get(name);
        }

        /// <summary>Accumulated time per read step (performance probe for the tests).</summary>
        internal static readonly Dictionary<string, System.Diagnostics.Stopwatch> Profile = new Dictionary<string, System.Diagnostics.Stopwatch>();

        private static System.Diagnostics.Stopwatch Watch(string step)
        {
            if (!Profile.TryGetValue(step, out var watch))
            {
                watch = new System.Diagnostics.Stopwatch();
                Profile[step] = watch;
            }

            return watch;
        }

        /// <summary>Types already read in this read: type parameters are read once, not once per instance.</summary>
        private sealed class Session
        {
            /// <summary>Building storeys by elevation, read once per reading.</summary>
            public List<Level>? Stories { get; set; }

            public Dictionary<long, (ParameterIndex Index, Dictionary<string, Dictionary<string, PropertyState>> Sets)> Types { get; } =
                new Dictionary<long, (ParameterIndex, Dictionary<string, Dictionary<string, PropertyState>>)>();
        }

        private (ParameterIndex Index, Dictionary<string, Dictionary<string, PropertyState>> Sets) TypeData(ElementType type, Session session)
        {
            if (!session.Types.TryGetValue(type.Id.IdValue(), out var data))
            {
                var index = new ParameterIndex(type);
                var sets = new Dictionary<string, Dictionary<string, PropertyState>>(StringComparer.Ordinal);
                Collect(index.All, PropertySource.Type, sets);
                CollectBuiltIns(type, PropertySource.Type, sets);
                data = (index, sets);
                session.Types[type.Id.IdValue()] = data;
            }

            return data;
        }

        /// <summary>
        /// The Revit native text parameter the exporter reads for a standard property (<see cref="ExporterBuiltIns"/>: FireRating
        /// in "Classificação de incêndio", the room finishes, the manufacturer), where the plugin writes it instead of creating
        /// <c>Pset_X.Prop</c>: a parameter of that name would hide the native one in the IFC and leave two values for one thing
        /// (user decision of 15/12/2026). <c>null</c> when the element or its type already has <c>Pset_X.Prop</c> or
        /// <c>Prop</c> (the exporter reads them first), or no writable native parameter. <paramref name="onType"/>: found on
        /// the Revit type of an occurrence (FIRE_RATING of doors and walls is a type parameter).
        /// </summary>
        public static Parameter? NativeStandard(Element element, string propertySet, string property, out BuiltInParameter builtIn, out bool onType)
        {
            onType = false;
            builtIn = BuiltInParameter.INVALID;
            if (ExporterBuiltIns.For(propertySet, property) is not { } name || !Enum.TryParse(name, out builtIn)) return null;
            var type = element is ElementType ? null : element.Document.GetElement(element.GetTypeId());
            // a named parameter with a value wins, as the exporter reads it first; an empty one (installed by a template, or
            // emptied) is passed over for the native one, as the exporter does and as CollectBuiltIns reads (Neon R10-01)
            static bool Filled(Parameter? named) => named is { HasValue: true }
                                                    && (named.StorageType != StorageType.String || !string.IsNullOrEmpty(named.AsString()));
            foreach (var owner in new[] { element, type })
            {
                if (owner != null && (Filled(owner.LookupParameter(propertySet + "." + property)) || Filled(owner.LookupParameter(propertySet + "." + property + "[Type]"))
                                      || Filled(owner.LookupParameter(property))))
                    return null;
            }

            foreach (var owner in new[] { element, type })
            {
                if (owner?.get_Parameter(builtIn) is { StorageType: StorageType.String, IsReadOnly: false } parameter)
                {
                    onType = owner == type;
                    return parameter;
                }
            }

            return null;
        }

        public ModelState Read(Document document, IfcSchemaVersion schema)
        {
            var session = new Session();
            // as ModelCache.Read: the storeys too (the container of the elements), the systems only by relation
            var model = ProductElements(document, ModelElements(document), schema);
            return new ModelState(schema, model.Concat(Storeys(document, model)).Select(e => Read(e, session)).ToList(), ReadSystems(document));
        }

        public ElementState Read(Element element) => Read(element, new Session());

        /// <summary>
        /// Topography surface that the exporter writes as the <c>IfcSite</c> (checked in 2023: the site properties come from
        /// it); <c>null</c> when there is none, and then the site comes from Project Information. A toposolid (2025+) is
        /// exported as <c>IfcGeographicElement</c> and does not take the site.
        /// </summary>
        public static Element? SiteTopography(Document document) =>
            new FilteredElementCollector(document).OfClass(typeof(Autodesk.Revit.DB.Architecture.TopographySurface))
                .Cast<Autodesk.Revit.DB.Architecture.TopographySurface>()
                .Where(t => !t.IsSiteSubRegion).OrderBy(t => t.Id.IdValue()).FirstOrDefault();

        /// <summary>
        /// The model element the exporter writes as the <c>IfcSite</c> (Exporter.ExportSite, the same in revit-ifc
        /// Release_26.x.x and Release_27.x.x): the first topography surface, else the first element whose entity is IfcSite
        /// (IfcExportAs on the instance or the type, or the category mapping: a family of the Site category), by element id.
        /// <c>null</c> = the site comes from Project Information ("Default"). Measured on 14/12/2026 in Revit 2026 with the
        /// Snowdon Towers sample: the first Site family ("Parking Symbol - ADA") became the IfcSite, the other 74 IfcGeographicElement.
        /// </summary>
        public static Element? SiteElement(Document document)
        {
            // several collectors, asked 4 to 6 times per refresh of the windows: once per change of the model (Neon OPT-04);
            // not inside a transaction, where a change is only seen at the commit (DocumentChanged)
            if (document.IsModifiable) return FindSiteElement(document);
            // a document closed since is no longer valid: Equals on it throws (seen in the Revit suites)
            if (_site is { } known && known.Document.IsValidObject && known.Document.Equals(document) && known.Generation == ModelCache.Generation
                && (known.Element == null || known.Element.IsValidObject))
            {
                return known.Element;
            }

            var found = FindSiteElement(document);
            _site = (document, ModelCache.Generation, found);
            return found;
        }

        private static (Document Document, int Generation, Element? Element)? _site;

        private static Element? FindSiteElement(Document document)
        {
            if (SiteTopography(document) is { } topography) return topography;
            var candidates = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_Site).WhereElementIsNotElementType().ToElements()
                .Concat(new FilteredElementCollector(document).WhereElementIsNotElementType()
                    .WherePasses(new ElementParameterFilter(ParameterFilterRuleFactory.CreateBeginsWithRule(
                        new ElementId(BuiltInParameter.IFC_EXPORT_ELEMENT_AS), "IfcSite"))).ToElements());
            var siteTypes = new FilteredElementCollector(document).WhereElementIsElementType()
                .WherePasses(new ElementParameterFilter(ParameterFilterRuleFactory.CreateBeginsWithRule(
                    new ElementId(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS), "IfcSite"))).ToElementIds();
            // by the type of any element, system families too (a floor or toposolid whose type is IfcSite): FamilyInstanceFilter
            // only finds loadable families (Neon R10-02; SiteExporter.ShouldExportElementAsSite takes any element)
            foreach (var typeId in siteTypes)
            {
                candidates = candidates.Concat(new FilteredElementCollector(document).WhereElementIsNotElementType()
                    .WherePasses(new ElementParameterFilter(ParameterFilterRuleFactory.CreateEqualsRule(new ElementId(BuiltInParameter.ELEM_TYPE_PARAM), typeId)))
                    .ToElements());
            }

            return candidates.GroupBy(e => e.Id.IdValue()).Select(g => g.First()).OrderBy(e => e.Id.IdValue())
                .FirstOrDefault(e => IsModelPart(e)
                                     && string.Equals(SiteEntity(e, document.GetElement(e.GetTypeId()) as ElementType), "IfcSite", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The model element of the site goes out also as its own product only in Revit 2027 from IFC4 on: the IfcSite without
        /// geometry plus an IfcGeographicElement with it (SiteExporter.ExportElementAsSiteWithGeographicElement). In 2026 and
        /// in IFC2x3 it is only the IfcSite, and it leaves the Elements list.
        /// </summary>
        public static bool AlsoProduct(IfcSchemaVersion schema) => RevitYear >= 2027 && schema != IfcSchemaVersion.Ifc2X3;

        /// <summary>The elements read as themselves: without the site element when it is only the IfcSite (<see cref="AlsoProduct"/>).</summary>
        public static IList<Element> ProductElements(Document document, IList<Element> model, IfcSchemaVersion schema)
        {
            if (AlsoProduct(schema) || !(SiteElement(document) is { } site)) return model;
            return model.Where(e => e.Id != site.Id).ToList();
        }

        /// <summary>The state id of the IfcSite: the site element, or Project Information, with <see cref="SiteSuffix"/>.</summary>
        public static string SiteStateId(Document document) =>
            ((SiteElement(document) ?? (Element?)document.ProjectInformation)?.Id.IdValue().ToString() ?? "") + SiteSuffix;

        /// <summary>
        /// The path of an attribute as read on <paramref name="element"/>: on a model element that is the site, the IfcSite
        /// lines read the element's own parameters (<see cref="AttributePath.ForElement"/>), after Project Information's.
        /// </summary>
        public static AttributePath? PathFor(Element element, AttributePath? path) =>
            path != null && path.ElementParameters.Count > 0 && !(element is ProjectInfo) ? path.ForElement() : path;

        /// <summary>
        /// <c>IfcProject</c>, <c>IfcBuilding</c> and <c>IfcSite</c>: the exporter writes their properties from the Project
        /// Information parameters (checked in 2023, 2025, 2026 and 2027), the site also from its model element when there is
        /// one (<see cref="SiteElement"/>). Without a GlobalId of an element: the exporter gives them project-level GUIDs.
        /// </summary>
        public List<ElementState> ReadProjectLevel(Document document)
        {
            var info = document.ProjectInformation;
            if (info == null) return new List<ElementState>();
            var session = new Session();
            string id = info.Id.IdValue().ToString();
            var site = SiteElement(document) ?? info;
            return new List<ElementState>
            {
                Read(info, session, "IfcProject", id + ProjectSuffix, ProjectLevelGuid(document, "IfcProject")),
                Read(info, session, "IfcBuilding", id, ProjectLevelGuid(document, "IfcBuilding")),
                Read(site, session, "IfcSite", site.Id.IdValue() + SiteSuffix, ProjectLevelGuid(document, "IfcSite")),
            };
        }

        /// <summary>
        /// Suffix of the state id of the IFC type object of a Revit type (<c>IfcDoorType</c>…): <c>123#IfcType</c> is the type
        /// <c>123</c> (plan, I.17 lot T). The occurrences keep their own states; the .ids that apply to the type entity apply
        /// here. Shared with <see cref="TypeStates"/> (plan, I.18 lot X1), which the IFC probe also needs.
        /// </summary>
        public const string TypeSuffix = TypeStates.Suffix;

        /// <summary>The state id is the one of a type object (<see cref="TypeSuffix"/>).</summary>
        public static bool IsTypeState(string stateId) => TypeStates.Is(stateId);

        /// <summary>"Family:Type", the Name the exporter gives the type object without an override (NamingUtil.GetIFCBaseName).</summary>
        internal static string? TypeObjectName(ElementType type)
        {
            string family = type.FamilyName == "???" ? "" : type.FamilyName ?? "";
            string name = type.Name == "???" ? "" : type.Name ?? "";
            string full = family.Length > 0 && name.Length > 0 ? family + ":" + name : family.Length > 0 ? family : name;
            return full.Length == 0 ? null : full;
        }

        /// <summary>
        /// One state per Revit type that has an exported occurrence whose entity has a type object in the schema (plan, I.17 lot
        /// T2): <c>IfcDoorType</c> for the doors of a door family type. The entity is the type entity of the first occurrence
        /// (Revit gives one entity to a type in practice); the predefined type is the occurrence's. <paramref name="occurrences"/>
        /// are the states read and the id of the Revit type of each.
        /// </summary>
        public List<ElementState> ReadTypes(Document document, IEnumerable<(ElementState State, long TypeId)> occurrences) =>
            ReadTypes(document, occurrences, out _);

        /// <summary>The type objects, with the Revit type of each state read (the model cache keeps them by type).</summary>
        public List<ElementState> ReadTypes(Document document, IEnumerable<(ElementState State, long TypeId)> occurrences,
            out Dictionary<ElementState, long> typeOf)
        {
            var states = new List<ElementState>();
            typeOf = new Dictionary<ElementState, long>(ReferenceEqualityComparer.Instance);
            if (_schema == null) return states;
            var session = new Session();
            foreach (var group in occurrences.Where(o => o.TypeId > 0).GroupBy(o => o.TypeId))
            {
                var first = group.First().State;
                // IFC2X3: the specific type the occurrence keeps (IfcFurnitureType of an IfcFurnishingElement)
                string? typeEntity = first.TypeEntity != null ? _schema.Entity(first.TypeEntity)?.Name ?? _schema.TypeEntityOf(first.Entity)
                    : _schema.TypeEntityOf(first.Entity);
                if (typeEntity == null || !(document.GetElement(group.Key.ToElementId()) is ElementType type)) continue;
                var state = ReadType(type, typeEntity, first, session);
                states.Add(state);
                typeOf[state] = group.Key;
            }

            return states;
        }

        /// <summary>The state of the type object of one Revit type: its attributes by the paths file and its own parameters.</summary>
        private ElementState ReadType(ElementType type, string typeEntity, ElementState occurrence, Session session)
        {
            var own = new ParameterIndex(type);
            var attributes = new Dictionary<string, StateValue>(StringComparer.Ordinal);
            string? guid = null;
            // a FamilySymbol's IFC GlobalId is calculated only at export time (GUIDUtil.GenerateIFCGuidFrom: depends on
            // mirroring, level, material and the GUID cache), so it cannot be read here; the IFC probe links it by Tag
            // instead (plan, I.18 lot X1, R5-01). Other type kinds (wall, floor, roof: HostObjAttributes) measured the same.
            if (type is not FamilySymbol)
            {
                try
                {
                    guid = IfcGuid.For(type);
                }
                catch (Exception)
                {
                    // a type without an export id: the state goes without a GlobalId
                }
            }

            if (guid != null) attributes["GlobalId"] = StateValue.Of(guid);
            foreach (string attribute in AttributePaths.All.Where(p => p.Kind is AttributePathKind.Override or AttributePathKind.BuiltIn)
                         .Select(p => p.Attribute).Distinct())
            {
                var path = AttributePaths.Find(_schema, typeEntity, attribute, RevitYear);
                if (path == null || path.Kind != AttributePathKind.Override) continue;
                // the parameter on the type itself, or its "[Type]" variant (the exporter reads both on a type)
                string? value = path.Parameters.Select(p => PathText(own.Get(p), path) ?? PathText(own.Get(p + "[Type]"), path))
                    .FirstOrDefault(v => v != null);
                if (path.ReadsOriginal) value = FromOriginals(type, path, value);
                value ??= Fallback(type, path, a => attributes.TryGetValue(a, out var known) && !known.IsEmpty ? known.ToString() : null);
                if (value != null) attributes[attribute] = StateValue.Of(value);
            }

            // the exporter fills the PredefinedType of a type object: NOTDEFINED when the occurrence has none (wall and
            // railing types, report R6-01)
            string? predefined = occurrence.PredefinedType
                                 ?? (_schema?.Attribute(typeEntity, "PredefinedType") != null ? "NOTDEFINED" : null);
            return new ElementState(
                type.Id.IdValue() + TypeSuffix,
                typeEntity.ToUpperInvariant(),
                predefinedType: predefined,
                isUserDefined: occurrence.IsUserDefined,
                attributes: attributes,
                propertySets: PropertySets(type, own, null, null, null, typeEntity, predefined),
                classifications: Classifications(own, null));
        }

        /// <summary>Element id whose export GUID the exporter gives each project-level entity (measured in the IFC).</summary>
        internal static readonly IReadOnlyDictionary<string, long> ProjectLevelIds = new Dictionary<string, long>
        {
            ["IfcProject"] = -16, ["IfcBuilding"] = -15, ["IfcSite"] = -14,
        };

        /// <summary>
        /// GlobalId the exporter writes for IfcProject, IfcBuilding and IfcSite: the one stored in Project Information (when
        /// the export keeps the IFC GUIDs), otherwise the export GUID of a fixed special element id.
        /// </summary>
        public static string ProjectLevelGuid(Document document, string entity)
        {
            var stored = entity switch
            {
                "IfcProject" => BuiltInParameter.IFC_PROJECT_GUID,
                "IfcBuilding" => BuiltInParameter.IFC_BUILDING_GUID,
                _ => BuiltInParameter.IFC_SITE_GUID,
            };
            string? value = document.ProjectInformation == null ? null : Text(document.ProjectInformation, stored);
            if (value != null && value.Length == 22) return value;
            return IfcGuid.Compress(ExportUtils.GetExportId(document, ProjectLevelIds[entity].ToElementId()));
        }

        /// <summary>Reads several elements in a single session (types read once).</summary>
        public List<ElementState> Read(IEnumerable<Element> elements)
        {
            var session = new Session();
            return elements.Select(e => Read(e, session)).ToList();
        }

        private ElementState Read(Element element, Session session, string? entityOverride = null, string? idOverride = null,
            string? globalId = null)
        {
            var watch = Watch(Tr.T("índice de parâmetros"));
            watch.Start();
            var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
            var own = new ParameterIndex(element);
            var typeData = type == null ? ((ParameterIndex Index, Dictionary<string, Dictionary<string, PropertyState>> Sets)?)null : TypeData(type, session);
            var typeIndex = typeData?.Index;
            watch.Stop();
            watch = Watch(Tr.T("entidade e atributos"));
            watch.Start();
            string? entity = entityOverride ?? Entity(element, type).Entity;
            string? asked = entity;
            bool swapped = false;
            if (entityOverride == null && entity != null && _schema != null)
            {
                string exported = ExportedEntity(entity, _schema);
                swapped = !string.Equals(exported, entity, StringComparison.OrdinalIgnoreCase);
                entity = exported; // read as the IFC will have it
            }
#if REVIT2027
            // a DirectShape of plumbing fixtures (no type) goes out IfcDistributionElement in IFC4 too, while a family keeps
            // IfcFlowTerminal there (measured in Revit 2027 on 12/12/2026: 24 DirectShapes of the "Prédio de testes")
            if (entityOverride == null && element is DirectShape && type == null && Is(entity, "IfcFlowTerminal")
                && _schema?.Version == IfcSchemaVersion.Ifc4 && !HasExportAs(element))
            {
                entity = "IfcDistributionElement";
                swapped = true;
            }
#endif

            string? predefined = Predefined(element, type)
                                 ?? (entityOverride == null && Text(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS) == null ? DefaultPredefined(element, entity) : null)
                                 // exported as IfcCovering by IfcExportAs, without a type: the category one too (a floor as
                                 // IfcCovering goes out FLOORING)
                                 ?? (entityOverride == null && Is(entity, "IfcCovering")
                                     && CoveringPredefined.TryGetValue(element.Category?.Id.IdValue() ?? 0, out string? covering) ? covering : null);
            if (_schema != null && DropsPredefinedType(type, entity, _schema)
                || swapped && string.Equals(entity, "IfcDistributionElement", StringComparison.OrdinalIgnoreCase))
            {
                predefined = null; // read as the IFC will have it
            }

            if (DropsPredefinedValue(entity, predefined, element is FamilyInstance)) predefined = null;
            // IFC2X3 has ShapeType on the stair and no PredefinedType on the floor: nothing to read there
            if (predefined != null && entity != null && _schema != null && (element is Autodesk.Revit.DB.Architecture.Stairs || element is Floor)
                && _schema.Attribute(entity, "PredefinedType") == null)
            {
                predefined = null;
            }
            // a door or window without a predefined type goes out as DOOR / WINDOW on its type (revit-ifc Release_27.x.x,
            // DoorWindowInfo.Initialize: exportType.GetPredefinedTypeOrDefault("DOOR") / ("WINDOW"); exported IFC of 09/12/2026:
            // IFCWINDOWTYPE(...,.WINDOW.,...)), which the IDS reads: "Janela: Propriedades Base" (IFCWINDOW/WINDOW) applied in the
            // IFC and not in the window
            // only where the schema gives the entity a PredefinedType (not IFC2X3, report of 10/12/2026)
            if (predefined == null || predefined == "NOTDEFINED") predefined = DoorWindowDefault(_schema, entity, element is FamilyInstance) ?? predefined;

            predefined = BasicWallPredefined(element, entity, predefined);
            // a room or area without IfcExportType goes out NOTDEFINED on the IfcSpace itself (revit-ifc Release_27.x.x,
            // SpatialElementExporter.cs: GetPredefinedTypeOrDefault); IFC2X3 has no PredefinedType there (report R6-01)
            if (predefined == null && Is(entity, "IfcSpace") && _schema?.Attribute("IfcSpace", "PredefinedType") != null)
            {
                predefined = "NOTDEFINED";
            }
            string? objectType = Text(own, "IfcObjectType") ?? Text(typeIndex, "IfcObjectType[Type]");
            bool userDefined = predefined == "USERDEFINED";
            if (userDefined)
            {
                // a family instance goes out with a type object, and the IDS reads USERDEFINED from the type name: the exporter
                // writes the type parameter IfcElementType or, without it, the family name (measured in Revit 2026 and 2027;
                // a basic wall the same, MeasureSuite.BasicWallPredefined). A basic wall in 2023 and 2025 has no type name
                // without IfcElementType, and the IDS reads the wall's ObjectType (IfcObjectType)
                predefined = NameOnType(element) && type != null
                    ? Text(typeIndex, "IfcElementType") ?? (element is Wall && !Exporter2026 ? objectType : type.FamilyName)
                    : objectType;
            }

            var attributes = new Dictionary<string, StateValue>(StringComparer.Ordinal);
            bool plainRun = entityOverride == null && IsPlainRun(element); // only the GlobalId and the codes go out
            // the same as the exported IFC; the site (also from a topography surface) has the project-level GUID
            string? exportedId = entityOverride != null ? globalId
                : entity == "IfcSite" ? ProjectLevelGuid(element.Document, "IfcSite") : IfcGuid.For(element);
            if (exportedId != null) attributes["GlobalId"] = StateValue.Of(exportedId);
            watch.Stop();
            // each attribute by its path in the paths file (AttributePaths): the override parameter of the entity, or the Revit
            // field (IfcProject Name, LongName and Phase from Project Information, revit-ifc Release_27.x.x and the
            // measurements of 2023 to 2027, MeasureSuite.ProjectInformation). IfcProject has no ObjectType override.
            // Spatial elements (C2, revit-ifc Release_27.x.x): several parameters in the exporter's order and, empty, what it writes
            // by itself (storey and room names, site "Default", building LongName = Name)
            string pathEntity = entity ?? "IfcBuildingElementProxy";
            foreach (string attribute in AttributePaths.All.Where(p => p.Kind is AttributePathKind.Override or AttributePathKind.BuiltIn)
                         .Select(p => p.Attribute).Distinct())
            {
                if (plainRun) break;
                var path = PathFor(element, AttributePaths.Find(_schema, pathEntity, attribute, RevitYear));
                if (path == null || path.Kind is not (AttributePathKind.Override or AttributePathKind.BuiltIn)) continue;
                // the site element: the Site* of Project Information first (SiteExporter.ExportSiteBase)
                string? value = ProjectValue(element, path) ?? (path.Kind == AttributePathKind.BuiltIn
                    ? Enum.TryParse(path.Detail, out BuiltInParameter field) ? Text(element, field) : null
                    : path.OnType // read by the exporter on the type, by its own name (WINDOW_PARTITIONING_TYPE, plan I.16 V2)
                        ? (path.ReadsOriginal && OriginalSymbols.Of(element) is { } original // the hidden copy it reads (I.18.2)
                            ? path.Parameters.Select(p => PathText(original.LookupParameter(p), path)).FirstOrDefault(v => v != null)
                            : path.Parameters.Select(p => PathText(typeIndex?.Get(p), path)).FirstOrDefault(v => v != null))
                        : path.Parameters.Select(p => PathText(own.Get(p), path) ?? PathText(typeIndex?.Get(p + "[Type]"), path)).FirstOrDefault(v => v != null));
                value ??= Fallback(element, path, a => attributes.TryGetValue(a, out var known) && !known.IsEmpty ? known.ToString() : null);
                if (value != null)
                {
                    // a length (IfcElevationWithFlooring) is a number in metres, as the IFC has it: a text failed the numeric
                    // bounds of the .ids that the IFC meets (report of 10/12/2026)
                    attributes[attribute] = path.Spec == "length"
                                            && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double metres)
                        ? StateValue.Of(metres)
                        : StateValue.Of(value);
                }
            }

            // without the IfcName/IfcTag override the exporter still writes Name (and Tag on elements): read as the IFC has it
            if (!plainRun && entityOverride == null)
            {
                foreach (string attribute in new[] { "Name", "Tag" })
                {
                    if (!attributes.ContainsKey(attribute) && ExporterAttribute(element, attribute) is { } value)
                    {
                        attributes[attribute] = StateValue.Of(value);
                    }
                }
            }

            return new ElementState(
                idOverride ?? element.Id.IdValue().ToString(),
                (entity ?? "IfcBuildingElementProxy").ToUpperInvariant(),
                typeEntity: Ifc2X3Type(asked, entity, _schema)?.ToUpperInvariant(),
                predefinedType: predefined,
                isUserDefined: userDefined,
                attributes: attributes,
                propertySets: plainRun ? new List<PropertySetState>()
                    : PropertySets(element, own, type, typeIndex, typeData?.Sets, entity, predefined),
                classifications: Classifications(own, typeIndex),
                relations: entityOverride != null ? ProjectLevelRelations(element.Document, entityOverride) : Relations(element, session, entity));
        }

        /// <summary>
        /// Name and Tag the exporter writes without the IfcName/IfcTag parameters, measured in the IFC of Revit 2023 to 2027
        /// (feedback of 08/12/2026: a specification asking for Name left a pending cell the exporter fills): an element
        /// "Family:Type:Id" with the Id in Tag; a storey the level name; a room or MEP space its number (no Tag).
        /// <c>null</c> when it is not known.
        /// </summary>
        public static string? ExporterAttribute(Element element, string attribute)
        {
            if (element is ProjectInfo) return null;
            if (element is Level) return attribute == "Name" ? element.Name : null;
            if (element is Autodesk.Revit.DB.Architecture.Room || element is Autodesk.Revit.DB.Mechanical.Space)
            {
                return attribute == "Name" ? ((SpatialElement)element).Number : null;
            }

            if (element is SpatialElement) return null; // areas: not measured
            if (!(element.Document.GetElement(element.GetTypeId()) is ElementType type)) return null;
            string id = element.Id.IdValue().ToString();
            return attribute == "Name" ? type.FamilyName + ":" + type.Name + ":" + id
                : attribute == "Tag" ? id
                : null;
        }

        /// <summary>
        /// The relations the exporter writes for the element, measured in Revit 2023 to 2027 (MeasureSuite.SystemsAndContainment;
        /// feedback of 08/12/2026: specifications with "part of" never applied in Revit). A model element is contained in the
        /// storey of its level (or the closest storey below a level that is not one); a room or area is aggregated by that
        /// storey; a curtain panel or mullion is aggregated by its curtain wall; a pipe, duct or fitting is assigned to the
        /// IfcDistributionSystem of its Revit system. A storey is aggregated by the building.
        /// </summary>
        /// <summary>
        /// IfcBuilding in IfcSite in IfcProject (IfcRelAggregates, as every export of Revit writes them; report of 14/12/2026,
        /// 2.4). The site is its model element when there is one (<see cref="SiteElement"/>), else the Project Information.
        /// </summary>
        private static ElementRelations? ProjectLevelRelations(Document document, string entity)
        {
            var info = document.ProjectInformation;
            if (info == null) return null;
            string id = info.Id.IdValue().ToString();
            if (string.Equals(entity, "IfcBuilding", StringComparison.OrdinalIgnoreCase))
            {
                return new ElementRelations(aggregate: SiteStateId(document));
            }

            return string.Equals(entity, "IfcSite", StringComparison.OrdinalIgnoreCase)
                ? new ElementRelations(aggregate: id + ProjectSuffix)
                : null;
        }

        /// <summary>
        /// The wall (or roof, floor) a door or window fills: the exporter cuts an IfcOpeningElement in the host and fills it
        /// (IfcRelVoidsElement, IfcRelFillsElement). Kept here as the host itself, which is what a partOf on these relations asks
        /// (report of 14/12/2026, 2.4). Not in a curtain wall: there the door is a panel of the wall, without an opening.
        /// </summary>
        private static string? FilledHost(Element element, long category) =>
            (category == (long)BuiltInCategory.OST_Doors || category == (long)BuiltInCategory.OST_Windows)
            && element is FamilyInstance { Host: HostObject host }
            && !(host is Autodesk.Revit.DB.Wall { WallType: { Kind: WallKind.Curtain } })
                ? host.Id.IdValue().ToString()
                : null;

        private static ElementRelations? Relations(Element element, Session session, string? entity)
        {
            var document = element.Document;
            if (element is Level)
            {
                return document.ProjectInformation == null ? null : new ElementRelations(aggregate: document.ProjectInformation.Id.IdValue().ToString());
            }

            session.Stories ??= StoryLevels(document);
            string? storey = StoreyOf(document, element.LevelId, session.Stories)?.Id.IdValue().ToString();
            long category = element.Category?.Id.IdValue() ?? 0;
            if (element is SpatialElement) return new ElementRelations(aggregate: storey);
            if ((category == (long)BuiltInCategory.OST_CurtainWallPanels || category == (long)BuiltInCategory.OST_CurtainWallMullions)
                && element is FamilyInstance { Host: { } host })
            {
                return new ElementRelations(aggregate: host.Id.IdValue().ToString(), groups: Systems(element));
            }

            // a run or landing is a part of its IfcStair (IfcRelAggregates; report of 14/12/2026, 2.4)
            string? stair = element switch
            {
                Autodesk.Revit.DB.Architecture.StairsRun run => run.GetStairs()?.Id.IdValue().ToString(),
                Autodesk.Revit.DB.Architecture.StairsLanding landing => landing.GetStairs()?.Id.IdValue().ToString(),
                _ => null,
            };
            var groups = Systems(element);
            if (stair != null) return new ElementRelations(aggregate: stair, groups: groups);
            string? container = RoomContainer(element, entity) ?? storey;
            string? filled = FilledHost(element, category);
            return container == null && groups.Count == 0 && filled == null
                ? null
                : new ElementRelations(container: container, groups: groups, voids: filled);
        }

        /// <summary>
        /// The room that contains a family instance in the IFC (read in revit-ifc Release_27.x.x, FamilyInstanceExporter: every
        /// family instance except beam, column, door, window, member, plate and system furniture goes into the IfcSpace of the
        /// room it is in, through <c>PlacementSetter.UpdateRoomRelativeCoordinates</c>, not into the storey; the IFC check of
        /// 11/12/2026 showed a toilet and a counter in the IfcSpace). <c>null</c> = not in a placed room.
        /// </summary>
        private static string? RoomContainer(Element element, string? entity)
        {
            if (!(element is FamilyInstance instance) || entity is "IfcBeam" or "IfcColumn" or "IfcDoor" or "IfcWindow" or "IfcMember"
                    or "IfcPlate" or "IfcSystemFurnitureElement")
            {
                return null;
            }

            try
            {
                Element? room = instance.Room;
                if (room?.Location == null) room = instance.Space;
                return room?.Location == null ? null : room.Id.IdValue().ToString();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        /// <summary>The systems the element belongs to (not the electrical circuits, not measured), as state ids.</summary>
        private static IReadOnlyList<string> Systems(Element element)
        {
            var systems = new List<MEPSystem>();
            try
            {
                if (element is MEPCurve curve)
                {
                    if (curve.MEPSystem != null) systems.Add(curve.MEPSystem);
                }
                else if (element is FamilyInstance { MEPModel: { ConnectorManager: { } manager } })
                {
                    foreach (Connector connector in manager.Connectors)
                    {
                        if (connector.MEPSystem != null) systems.Add(connector.MEPSystem);
                    }
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // a connector without a domain: no system
            }

            return systems.Where(s => !(s is Autodesk.Revit.DB.Electrical.ElectricalSystem))
                .Select(s => s.Id.IdValue().ToString() + SystemSuffix).Distinct().ToList();
        }

        private static List<Level> StoryLevels(Document document) =>
            new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>()
                .Where(l => l.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() != 0)
                .OrderBy(l => l.ProjectElevation).ToList();

        /// <summary>
        /// The storey the exporter places an element of this level in: the level itself when it is a building storey;
        /// otherwise the closest storey below (a wall on a reference level at 6 m went to "Nível 2", measured in 2023 to 2027),
        /// or the lowest one.
        /// </summary>
        private static Level? StoreyOf(Document document, ElementId levelId, IReadOnlyList<Level> stories)
        {
            if (levelId == ElementId.InvalidElementId || !(document.GetElement(levelId) is Level level)) return null;
            if (level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() != 0) return level;
            return stories.LastOrDefault(s => s.ProjectElevation <= level.ProjectElevation + 1e-6) ?? stories.FirstOrDefault();
        }

        /// <summary>
        /// The IfcDistributionSystem of each Revit piping and duct system (IfcSystem in IFC2X3), with the predefined type the
        /// exporter gives its classification (measured in Revit 2023 to 2027, the same in all; a classification without one
        /// goes out USERDEFINED with the system type name). Only reached by relation: they are not elements of the plugin.
        /// </summary>
        public List<ElementState> ReadSystems(Document document)
        {
            var states = new List<ElementState>();
            bool ifc2x3 = _schema?.Version == IfcSchemaVersion.Ifc2X3;
            foreach (var system in new FilteredElementCollector(document).OfClass(typeof(MEPSystem)).Cast<MEPSystem>())
            {
                if (system is Autodesk.Revit.DB.Electrical.ElectricalSystem) continue;
                var type = document.GetElement(system.GetTypeId()) as MEPSystemType;
                string? predefined = type == null ? null : SystemPredefined.TryGetValue(type.SystemClassification, out string? known) ? known : null;
                bool userDefined = predefined == null && type != null;
                states.Add(new ElementState(system.Id.IdValue().ToString() + SystemSuffix, ifc2x3 ? "IFCSYSTEM" : "IFCDISTRIBUTIONSYSTEM",
                    predefinedType: ifc2x3 ? null : predefined ?? type?.Name, isUserDefined: !ifc2x3 && userDefined,
                    attributes: new Dictionary<string, StateValue>(StringComparer.Ordinal) { ["Name"] = StateValue.Of(system.Name) }));
            }

            return states;
        }

        /// <summary>Predefined type of the IfcDistributionSystem by Revit system classification (measured in 2023 to 2027).</summary>
        private static readonly Dictionary<MEPSystemClassification, string> SystemPredefined = new Dictionary<MEPSystemClassification, string>
        {
            [MEPSystemClassification.SupplyHydronic] = "HEATING",
            [MEPSystemClassification.ReturnHydronic] = "HEATING",
            [MEPSystemClassification.Sanitary] = "SEWAGE",
            [MEPSystemClassification.DomesticHotWater] = "DOMESTICHOTWATER",
            [MEPSystemClassification.DomesticColdWater] = "DOMESTICCOLDWATER",
            [MEPSystemClassification.FireProtectWet] = "FIREPROTECTION",
            [MEPSystemClassification.FireProtectDry] = "FIREPROTECTION",
            [MEPSystemClassification.FireProtectPreaction] = "FIREPROTECTION",
            [MEPSystemClassification.Vent] = "VENT",
            [MEPSystemClassification.SupplyAir] = "VENTILATION",
            [MEPSystemClassification.ReturnAir] = "VENTILATION",
            [MEPSystemClassification.ExhaustAir] = "EXHAUST",
        };

        /// <summary>
        /// Levels the exporter writes as IfcBuildingStorey: marked as building storey and with some model element (the 2023
        /// exporter does not write an empty storey; checked in the IFC). They stay out of the Classification and Fill In
        /// Parameters grids and go into the pre-validation (e.g. storey name required by the .ids).
        /// </summary>
        public static IList<Element> Storeys(Document document, IEnumerable<Element> modelElements)
        {
            // an element on a level that is not a storey goes to the storey below (see StoreyOf)
            var stories = StoryLevels(document);
            var used = new HashSet<long>(modelElements.Select(e => e.LevelId).Distinct()
                .Select(l => StoreyOf(document, l, stories)?.Id.IdValue() ?? -1));
            return stories.Where(l => used.Contains(l.Id.IdValue())).Cast<Element>().ToList();
        }

        /// <summary>Effective entity: instance &gt; type &gt; category. <c>IfcWall.SOLIDWALL</c> becomes just <c>IfcWall</c>.</summary>
        public static (string? Entity, EntityOrigin Origin) Entity(Element element, ElementType? type)
        {
            if (element is Level)
            {
                return ("IfcBuildingStorey", EntityOrigin.Inferred);
            }

            // the site topography is the IfcSite (state SiteSuffix, ReadProjectLevel); as itself, where it also goes out
            // (AlsoProduct), it is an IfcGeographicElement
            if (element is Autodesk.Revit.DB.Architecture.TopographySurface topography && !topography.IsSiteSubRegion
                && SiteTopography(element.Document)?.Id == element.Id)
            {
                return ("IfcGeographicElement", EntityOrigin.Inferred);
            }

            // IfcExportAs = IfcSite: the first one is the site (SiteElement, its own state) and, as an element, an
            // IfcGeographicElement as the others of the Site category (Exporter.ExportSite)
            string? instance = Text(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS);
            if (instance != null)
            {
                return (NotSite(StripPredefined(instance)), EntityOrigin.Instance);
            }

            string? typeValue = type == null ? null : Text(type, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
            if (typeValue != null)
            {
                return (NotSite(StripPredefined(typeValue)), EntityOrigin.Type);
            }

            // a wall of a curtain type goes out as IfcCurtainWall (measured in Revit 2023 to 2027)
            if (element is Autodesk.Revit.DB.Wall { WallType: { Kind: WallKind.Curtain } })
            {
                return ("IfcCurtainWall", EntityOrigin.Inferred);
            }

            // a DirectShape goes out with the entity of its category, as a family (revit-ifc Release_27.x.x, Exporter.cs
            // lines 1325-1333; measured: furniture IfcFurniture, plumbing fixtures IfcFlowTerminal, report R6-02)
            // a category without an entity in the table goes out as proxy (exporter default), and so it is read and offered
            // in the Classification (planting, specialty equipment...)
            // then the exporter category mapping file (what the exporter itself uses for these categories)
            if (element.Category == null) return ("IfcBuildingElementProxy", EntityOrigin.Inferred);
            if (IsBrace(element)) return ("IfcMember", EntityOrigin.Inferred);
            if (element is WallFoundation) return ("IfcFooting", EntityOrigin.Inferred); // Exporter.cs: FootingExporter
            long id = element.Category.Id.IdValue();
            return CategoryEntities.TryGetValue((BuiltInCategory)id, out string? mapped) ? (mapped, EntityOrigin.Inferred)
                // a site component (family of the Site category) goes out as IfcGeographicElement, not as the IfcSite of the
                // mapping file: the first one is also the IfcSite (SiteElement, measured in Revit 2026 with the Snowdon Towers sample)
                : FromExporterFile(element, out var fromFile)
                    ? ((element is FamilyInstance || element is DirectShape) && string.Equals(fromFile.Entity, "IfcSite", StringComparison.OrdinalIgnoreCase)
                        ? "IfcGeographicElement" : fromFile.Entity, EntityOrigin.Inferred)
                : ("IfcBuildingElementProxy", EntityOrigin.Inferred);
        }

        /// <summary>
        /// A structural framing placed as a brace: the exporter writes IfcMember BRACE, not the IfcBeam of the category
        /// (measured 19/12/2026 in Revit 2026 and 2027, harness -Only quantidades: the plugin read it as IfcBeam).
        /// </summary>
        private static bool IsBrace(Element element) =>
            element is FamilyInstance { StructuralType: Autodesk.Revit.DB.Structure.StructuralType.Brace } instance
            && instance.Category?.Id.IdValue() == (long)BuiltInCategory.OST_StructuralFraming;

        private static string NotSite(string entity) =>
            string.Equals(entity, "IfcSite", StringComparison.OrdinalIgnoreCase) ? "IfcGeographicElement" : entity;

        /// <summary>
        /// The entity the exporter's GetPotentialProductExportType gives the element (instance IfcExportAs, then the type's, then
        /// the category): <c>IfcSite</c> marks a candidate to the site (<see cref="SiteElement"/>).
        /// </summary>
        private static string? SiteEntity(Element element, ElementType? type) =>
            Text(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS) is { } instance ? StripPredefined(instance)
            : type != null && Text(type, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS) is { } typeValue ? StripPredefined(typeValue)
            : element.Category != null && CategoryEntities.TryGetValue((BuiltInCategory)element.Category.Id.IdValue(), out string? mapped) ? mapped
            : FromExporterFile(element, out var fromFile) ? fromFile.Entity
            : null;

        /// <summary>
        /// The predefined type the user gave the element: IfcExportType, else the part after the dot of IfcExportAs
        /// ("IfcWall.SOLIDWALL", the exporter takes it when IfcExportType is empty; report of 14/12/2026, 2.2), first on the
        /// instance, then on the type. <c>null</c> = none given (the exporter then uses its default).
        /// </summary>
        public static string? Predefined(Element element, ElementType? type) =>
            Text(element, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE)
            ?? AfterDot(Text(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS))
            ?? (type == null ? null : Text(type, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE_TYPE)
                                      ?? AfterDot(Text(type, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS)));

        private static string? AfterDot(string? value)
        {
            int dot = value?.IndexOf('.') ?? -1;
            return dot > 0 && dot < value!.Length - 1 ? value.Substring(dot + 1).Trim() : null;
        }

        private static string StripPredefined(string value)
        {
            int dot = value.IndexOf('.');
            string entity = dot > 0 ? value.Substring(0, dot) : value;
            return entity.EndsWith("Type", StringComparison.OrdinalIgnoreCase) ? entity.Substring(0, entity.Length - 4) : entity;
        }

        private List<PropertySetState> PropertySets(Element element, ParameterIndex own, ElementType? type, ParameterIndex? typeIndex,
            Dictionary<string, Dictionary<string, PropertyState>>? typeSets, string? entity, string? predefined)
        {
            var watch = Watch("propriedades");
            watch.Start();
            // type first (read once per type); the occurrence overrides per property (IDS rule)
            var sets = new Dictionary<string, Dictionary<string, PropertyState>>(StringComparer.Ordinal);
            if (typeSets != null)
            {
                foreach (var pair in typeSets)
                {
                    sets[pair.Key] = new Dictionary<string, PropertyState>(pair.Value, StringComparer.Ordinal);
                }
            }

            Collect(own.All, PropertySource.Occurrence, sets);
            CollectBuiltIns(element, PropertySource.Occurrence, sets, entity, predefined, true);
            CollectIsExternal(element, sets, entity, predefined);
            watch.Stop();
            if (_mapping != null)
            {
                watch = Watch(Tr.T("propriedades do mapeamento"));
                watch.Start();
                CollectMapped(element, own, type, typeIndex, entity ?? ExportMapping.FallbackEntity, sets);
                watch.Stop();
            }

            // a standard set the exporter does not write for this entity and predefined type (read as the IFC will have it); a
            // user set with the same name (the mapping) stays
            return sets.Where(s => !(_schema != null && s.Key.StartsWith("Pset_", StringComparison.Ordinal) && !PsetApplies(_schema, s.Key, entity, predefined)
                                     && (_mapping == null || !_mapping.For(entity ?? ExportMapping.FallbackEntity).Any(p => p.PropertySet == s.Key))))
                .Select(s => new PropertySetState(s.Key, s.Value.Values
                    .Where(p => _droppedValue == null || _droppedValue(entity, s.Key, p.Name) == null).ToList()))
                .ToList();
        }

        /// <summary>User sets: the parameter the PropertySets file names for the entity.</summary>
        private void CollectMapped(Element element, ParameterIndex own, ElementType? type, ParameterIndex? typeIndex, string entity,
            Dictionary<string, Dictionary<string, PropertyState>> sets)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mapped in _mapping!.For(entity))
            {
                Element? owner = mapped.Scope == ParameterScope.Type ? type : element;
                var ownerIndex = mapped.Scope == ParameterScope.Type ? typeIndex : own;
                Parameter? parameter;
                StateValue? value;
                if (mapped.ParameterGuid == null)
                {
                    // link: like the exporter, by name on the instance and then on the type; a text property gets the value formatted
                    // as Revit shows it
                    parameter = RevitLinks.Find(element, type, mapped.Parameter) ?? (owner == null ? null : Lookup(owner, mapped.Parameter));
                    bool text = mapped.IdsDataType == null || IfcDataTypes.Classify(mapped.IdsDataType) == IfcValueKind.String;
                    value = parameter == null || !parameter.HasValue ? null
                        : text && parameter.StorageType != StorageType.String
                            ? (RevitLinks.ExportedText(parameter) is { } shown ? StateValue.Of(shown) : null)
                            : Value(parameter);
                }
                else
                {
                    parameter = owner == null || ownerIndex == null ? null
                        : ownerIndex.Get(mapped.ParameterGuid.Value) ?? ownerIndex.Lookup(owner, mapped.Parameter);
                    value = parameter != null && parameter.HasValue ? Value(parameter) : null;
                }

                if (parameter == null || value == null)
                {
                    continue;
                }

                if (!sets.TryGetValue(mapped.PropertySet, out var properties))
                {
                    properties = new Dictionary<string, PropertyState>(StringComparer.Ordinal);
                    sets[mapped.PropertySet] = properties;
                }

                var source = mapped.Scope == ParameterScope.Type ? PropertySource.Type : PropertySource.Occurrence;
                string? dataType = mapped.IdsDataType ?? DataTypeOf(parameter);
                if (properties.TryGetValue(mapped.Name, out var previous) && previous.Source == source && seen.Contains(mapped.PropertySet + "\t" + mapped.Name + "\t" + source))
                {
                    continue; // type variants: the first with a value wins (the exporter would write both)
                }

                seen.Add(mapped.PropertySet + "\t" + mapped.Name + "\t" + source);
                properties[mapped.Name] = new PropertyState(mapped.Name, PropertyKind.Single, dataType, new[] { value }, source);
            }
        }

        private IReadOnlyList<(string Set, string Property, BuiltInParameter BuiltIn)>? _builtIns;

        /// <summary>
        /// Standard properties the exporter fills from a Revit built-in parameter when no parameter named <c>Pset_X.Prop</c> or
        /// <c>Prop</c> has a value (<see cref="ExporterBuiltIns"/>: <c>FireRating</c> from "Classificação de incêndio"…), read
        /// on the element as the exporter does (the type's go through <see cref="TypeData"/>). A set that does not apply to the
        /// entity is dropped later with the others.
        /// </summary>
        private IReadOnlyList<string>? _isExternalSets;

        /// <summary>
        /// The <c>IsExternal</c> the exporter writes in an occurrence when no parameter gives it (IsExternalCalculator in every
        /// standard set of the inventory): <see cref="IsExternalByExporter"/>, as a value of source <see cref="PropertySource.Exporter"/>
        /// (user decision of 15/12/2026: show whether it goes out true or false). The sets that do not apply to the entity are
        /// dropped later, like the others.
        /// </summary>
        /// <summary>The sets of <see cref="_isExternalSets"/> the exporter writes for one entity and predefined type, per pair.</summary>
        private readonly Dictionary<(string?, string?), List<string>> _isExternalFor = new Dictionary<(string?, string?), List<string>>();

        private void CollectIsExternal(Element element, Dictionary<string, Dictionary<string, PropertyState>> sets, string? entity, string? predefined)
        {
            if (_schema == null || element is ElementType) return;
            if (_isExternalSets == null)
            {
                var map = ExporterMap.For(RuntimeExporter.Current.Year);
                _isExternalSets = _schema.PropertySets.Where(s => s.Name.StartsWith("Pset_", StringComparison.Ordinal) && s.Property("IsExternal") != null
                                                                  && map?.Property(_schema, s.Name, "IsExternal")?.Calculator == "IsExternalCalculator")
                    .Select(s => s.Name).ToList();
            }

            // only the sets of the entity (Neon OPT-02: one set per Pset_*Common with IsExternal was made for every element and
            // dropped by PsetApplies afterwards)
            if (!_isExternalFor.TryGetValue((entity, predefined), out var forEntity))
            {
                var schema = _schema;
                forEntity = _isExternalSets.Where(s => PsetApplies(schema, s, entity, predefined)).ToList();
                _isExternalFor[(entity, predefined)] = forEntity;
            }

            if (forEntity.Count == 0) return;
            bool? external = null;
            foreach (string set in forEntity)
            {
                if (sets.TryGetValue(set, out var existing) && existing.TryGetValue("IsExternal", out var known) && known.Values.Count > 0) continue;
                external ??= IsExternalByExporter(element);
                if (external == null) return;
                if (!sets.TryGetValue(set, out var properties))
                {
                    properties = new Dictionary<string, PropertyState>(StringComparer.Ordinal);
                    sets[set] = properties;
                }

                properties["IsExternal"] = new PropertyState("IsExternal", PropertyKind.Single, "IFCBOOLEAN", new[] { StateValue.Of(external.Value) },
                    PropertySource.Exporter);
            }
        }

        /// <summary>
        /// CategoryUtil.IsElementExternal of revit-ifc (Release_26 and Release_27, the same rule): a Yes/No parameter
        /// <c>IsExternal</c> on the element or its type; else the FUNCTION_PARAM of the type, external unless Interior (Foundation,
        /// Retaining, Soffit and Core-shaft too); else roofs and mass exterior walls external, mass interior walls internal; a
        /// family instance as its host (or the element of its host face); else internal. <c>null</c> for a type.
        /// </summary>
        public static bool? IsExternalByExporter(Element element, int depth = 0)
        {
            if (element == null || element is ElementType || depth > 8) return null;
            var type = element.Document.GetElement(element.GetTypeId());
            foreach (var owner in new[] { element, type })
            {
                if (owner?.LookupParameter("IsExternal") is { StorageType: StorageType.Integer, HasValue: true } yesNo) return yesNo.AsInteger() != 0;
            }

            if (type?.get_Parameter(BuiltInParameter.FUNCTION_PARAM) is { StorageType: StorageType.Integer } function)
                return function.AsInteger() != (int)WallFunction.Interior;
            long category = element.Category?.Id.IdValue() ?? 0;
            if (category == (long)BuiltInCategory.OST_Roofs || category == (long)BuiltInCategory.OST_MassExteriorWall) return true;
            if (category == (long)BuiltInCategory.OST_MassInteriorWall) return false;
            if (element is FamilyInstance instance)
            {
                var host = instance.Host;
                if (host == null && instance.HostFace is { } face) host = element.Document.GetElement(face);
                if (host != null) return IsExternalByExporter(host, depth + 1) ?? false;
            }

            return false;
        }

        /// <summary>The pairs of <see cref="_builtIns"/> whose set the exporter writes for one entity and predefined type.</summary>
        private readonly Dictionary<(string?, string?), List<(string Set, string Property, BuiltInParameter BuiltIn)>> _builtInsFor =
            new Dictionary<(string?, string?), List<(string, string, BuiltInParameter)>>();

        /// <summary>
        /// The native parameters the exporter reads for standard properties (<see cref="ExporterBuiltIns"/>). With
        /// <paramref name="byEntity"/> (an occurrence, whose entity is known), only the standard sets of the entity (Neon
        /// OPT-02); a type is read once for all its occurrences, so all of them.
        /// </summary>
        private void CollectBuiltIns(Element element, PropertySource source, Dictionary<string, Dictionary<string, PropertyState>> sets,
            string? entity = null, string? predefined = null, bool byEntity = false)
        {
            if (_schema == null) return;
            _builtIns ??= ExporterBuiltIns.All(_schema)
                .Select(p => (p.Set, p.Property, Parsed: Enum.TryParse(p.BuiltIn, out BuiltInParameter builtIn) ? builtIn : BuiltInParameter.INVALID))
                .Where(p => p.Parsed != BuiltInParameter.INVALID)
                .Select(p => (p.Set, p.Property, p.Parsed))
                .ToList();
            var pairs = _builtIns;
            if (byEntity)
            {
                if (!_builtInsFor.TryGetValue((entity, predefined), out var forEntity))
                {
                    var schema = _schema;
                    forEntity = _builtIns.Where(p => !p.Set.StartsWith("Pset_", StringComparison.Ordinal) || PsetApplies(schema, p.Set, entity, predefined)).ToList();
                    _builtInsFor[(entity, predefined)] = forEntity;
                }

                pairs = forEntity;
            }

            var read = new Dictionary<BuiltInParameter, (StateValue? Value, bool FromType)>();
            // the native parameter of the element or, for an occurrence, of its type (PropertyUtil reads the element or its
            // symbol); an empty named parameter does not hide it (Neon R10-01: an emptied Pset_WallCommon.FireRating of the
            // occurrence hid the "Classificação de incêndio" of the type, which the exporter writes)
            var ownerType = byEntity && element is not ElementType ? element.Document.GetElement(element.GetTypeId()) : null;
            foreach (var (set, property, builtIn) in pairs)
            {
                if (sets.TryGetValue(set, out var existing) && existing.TryGetValue(property, out var known) && known.Values.Any(v => !v.IsEmpty)) continue;
                if (!read.TryGetValue(builtIn, out var found))
                {
                    var own = element.get_Parameter(builtIn);
                    var parameter = own ?? ownerType?.get_Parameter(builtIn);
                    var read1 = parameter == null || !parameter.HasValue ? null : Value(parameter);
                    // an empty text is not written (PropertyUtil.CreateLabelPropertyFromElement)
                    if (read1?.Text is { Length: 0 }) read1 = null;
                    found = (read1, own == null && parameter != null);
                    read[builtIn] = found;
                }

                var value = found.Value;
                if (value == null) continue;
                if (!sets.TryGetValue(set, out var properties))
                {
                    properties = new Dictionary<string, PropertyState>(StringComparer.Ordinal);
                    sets[set] = properties;
                }

                string? dataType = _dataTypeOf(set, property) ?? _schema.PropertySet(set)?.Property(property)?.DataType;
                properties[property] = new PropertyState(property, PropertyKind.Single, dataType, new[] { value }, found.FromType ? PropertySource.Type : source);
            }
        }

        /// <summary>Parameter by name, or built-in when the mapping says <c>BuiltInParameter.XXX</c>.</summary>
        internal static Parameter? Lookup(Element element, string name)
        {
            const string prefix = "BuiltInParameter.";
            if (name.StartsWith(prefix, StringComparison.Ordinal)
                && Enum.TryParse(name.Substring(prefix.Length), out BuiltInParameter builtIn))
            {
                return element.get_Parameter(builtIn);
            }

            return element.LookupParameter(name);
        }

        private void Collect(IEnumerable<Parameter> parameters, PropertySource source, Dictionary<string, Dictionary<string, PropertyState>> sets)
        {
            foreach (Parameter parameter in parameters)
            {
                string? name = parameter?.Definition?.Name;
                if (parameter == null || name == null)
                {
                    continue;
                }

                if (name.EndsWith("[Type]", StringComparison.Ordinal))
                {
                    name = name.Substring(0, name.Length - "[Type]".Length);
                }

                // "BIMPR.Altura (Label)": type variant of a user property
                int suffix = name.EndsWith(")", StringComparison.Ordinal) ? name.LastIndexOf(" (", StringComparison.Ordinal) : -1;
                if (suffix > 0)
                {
                    name = name.Substring(0, suffix);
                }

                int dot = name.IndexOf('.');
                if (dot <= 0 || dot == name.Length - 1 || !parameter.HasValue)
                {
                    continue;
                }

                string set = name.Substring(0, dot);
                string property = name.Substring(dot + 1);
                if (_mapping != null && _mapping.IsCustom(set, property))
                {
                    continue; // read through the mapping, with the right parameter for the entity
                }

                var value = Value(parameter);
                if (value == null)
                {
                    continue;
                }

                string? dataType = _dataTypeOf(set, property) ?? DataTypeOf(parameter);
                if (!sets.TryGetValue(set, out var properties))
                {
                    properties = new Dictionary<string, PropertyState>(StringComparer.Ordinal);
                    sets[set] = properties;
                }

                properties[property] = new PropertyState(property, PropertyKind.Single, dataType, new[] { value }, source);
            }
        }

        /// <summary>Parameter value as the IDS sees it (SI, boolean for Yes/No).</summary>
        public static StateValue? Value(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    string? text = parameter.AsString();
                    return text == null ? null : StateValue.Of(text);
                case StorageType.Integer:
                    return parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo
                        ? StateValue.Of(parameter.AsInteger() != 0)
                        : StateValue.Of((long)parameter.AsInteger());
                case StorageType.Double:
                    return StateValue.Of(RevitSpecs.ToSi(parameter.AsDouble(), parameter.Definition.GetDataType()));
                default:
                    return null;
            }
        }

        private static string? DataTypeOf(Parameter parameter)
        {
            var spec = parameter.Definition.GetDataType();
            if (spec == SpecTypeId.String.Text) return "IFCLABEL";
            if (spec == SpecTypeId.Boolean.YesNo) return "IFCBOOLEAN";
            if (spec == SpecTypeId.Int.Integer) return "IFCINTEGER";
            if (spec == SpecTypeId.Length) return "IFCLENGTHMEASURE";
            if (spec == SpecTypeId.Area) return "IFCAREAMEASURE";
            if (spec == SpecTypeId.Volume) return "IFCVOLUMEMEASURE";
            if (spec == SpecTypeId.Mass) return "IFCMASSMEASURE";
            return spec == SpecTypeId.Number ? "IFCREAL" : null;
        }

        private static readonly string[] ClassificationNames =
            new[] { "ClassificationCode" }.Concat(Enumerable.Range(2, 9).Select(i => "ClassificationCode(" + i + ")")).ToArray();

        private static List<ClassificationState> Classifications(ParameterIndex own, ParameterIndex? type)
        {
            var result = new List<ClassificationState>();
            foreach (string name in ClassificationNames)
            {
                string? code = Text(own, name) ?? Text(type, name + "[Type]") ?? Text(type, name);
                if (code == null)
                {
                    continue;
                }

                // [System]Code:Description (description after the last ':')
                string? system = null;
                if (code.StartsWith("[", StringComparison.Ordinal) && code.IndexOf(']') > 0)
                {
                    system = code.Substring(1, code.IndexOf(']') - 1);
                    code = code.Substring(code.IndexOf(']') + 1);
                }

                int colon = code.LastIndexOf(':');
                result.Add(new ClassificationState(system, new[] { colon > 0 ? code.Substring(0, colon) : code }));
            }

            return result;
        }

        /// <summary>The Revit version of this build (the exporter in use), for the lines of the paths file.</summary>
        public static int RevitYear => 2000 + typeof(Document).Assembly.GetName().Version!.Major;

        /// <summary>
        /// The value the exporter writes for a <c>read=original</c> path on a family type: the value of a hidden original symbol
        /// of its instances when one differs from the visible type (a value written only on the visible type never reaches the
        /// IFC; plan, I.18.2), else the visible value.
        /// </summary>
        private static string? FromOriginals(Element type, AttributePath path, string? visible)
        {
            foreach (var hidden in OriginalSymbols.Hidden(type))
            {
                string? value = path.Parameters.Select(p => PathText(hidden.LookupParameter(p), path)).FirstOrDefault(v => v != null);
                if (value != visible) return value;
            }

            return visible;
        }

        /// <summary>
        /// Value of a parameter of a path: text as is; a length (<c>spec=length</c>) in metres, as the IFC has it (the
        /// exporter scales it to the IFC unit, metres in the plugin's export).
        /// </summary>
        private static string? PathText(Parameter? parameter, AttributePath path)
        {
            if (parameter == null || !parameter.HasValue) return null;
            if (path.Spec == "length" && parameter.StorageType == StorageType.Double)
            {
                return UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), UnitTypeId.Meters).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            }

            return Text(parameter);
        }

        /// <summary>
        /// The value of the attribute by its path, as the exporter writes it: the Revit field, or the first override
        /// parameter with a value (instance, then type), or what the exporter writes with them empty (<see cref="Fallback"/>).
        /// <paramref name="attribute"/> gives the value of another attribute (<c>attr:Name</c>).
        /// </summary>
        public static string? ValueOf(Element element, AttributePath path, Func<string, string?>? attribute = null)
        {
            path = PathFor(element, path)!;
            string? value = ProjectValue(element, path) ?? path.Kind switch
            {
                AttributePathKind.BuiltIn => Enum.TryParse(path.Detail, out BuiltInParameter field) ? Text(element, field) : null,
                AttributePathKind.Override when path.OnType => path.Parameters
                    .Select(p => PathText(((path.ReadsOriginal ? OriginalSymbols.Of(element) : null)
                                           ?? element.Document.GetElement(element.GetTypeId()))?.LookupParameter(p), path))
                    .FirstOrDefault(v => v != null),
                AttributePathKind.Override when path.ReadsOriginal && element is FamilySymbol => FromOriginals(element, path,
                    path.Parameters.Select(p => PathText(element.LookupParameter(p), path) ?? PathText(element.LookupParameter(p + "[Type]"), path))
                        .FirstOrDefault(v => v != null)),
                AttributePathKind.Override => path.Parameters
                    .Select(p => PathText(element.LookupParameter(p), path)
                                 ?? PathText(element is ElementType ? element.LookupParameter(p + "[Type]") : element.Document.GetElement(element.GetTypeId())?.LookupParameter(p + "[Type]"), path))
                    .FirstOrDefault(v => v != null),
                _ => null,
            };
            return value ?? Fallback(element, path, attribute);
        }

        /// <summary>
        /// The value of the Project Information parameters a site element path reads first (<see cref="AttributePath.ProjectParameters"/>:
        /// SiteName…, which win over the element's); <c>null</c> when empty or not a site element path.
        /// </summary>
        public static string? ProjectValue(Element element, AttributePath path) =>
            path.ProjectParameters.Count == 0 || element.Document.ProjectInformation is not { } info ? null
                : path.ProjectParameters.Select(p => PathText(info.LookupParameter(p), path)).FirstOrDefault(v => v != null);

        /// <summary>
        /// What the exporter writes when the parameters of the path are empty (option <c>fallback</c> of the paths file):
        /// a Revit field, the element name, another attribute or a fixed text; <c>null</c> = nothing.
        /// </summary>
        public static string? Fallback(Element element, AttributePath path, Func<string, string?>? attribute = null)
        {
            string? fallback = path.Fallback;
            if (fallback == null) return null;
            if (fallback.StartsWith("=", StringComparison.Ordinal)) return fallback.Substring(1);
            if (fallback == "name") return string.IsNullOrWhiteSpace(element.Name) ? null : element.Name;
            // the site element (AttributePath.ForElement): its IFC name, NamingUtil.GetIFCName
            if (fallback == "ifcname") return ExporterAttribute(element, "Name");
            // the site element with elementorder=first: the Project Information parameters after the element's, then the rest
            if (fallback.StartsWith("project:", StringComparison.Ordinal))
            {
                string[] parts = fallback.Substring(8).Split(new[] { '|' }, 2);
                var info = element.Document.ProjectInformation;
                string? project = info == null ? null
                    : parts[0].Split(',').Select(p => PathText(info.LookupParameter(p), path)).FirstOrDefault(v => v != null);
                return project ?? (parts.Length > 1 ? Fallback(element, path.WithFallback(parts[1]), attribute) : null);
            }
            // the type object (plan I.17 lote T): "Family:Type" is its Name in the IFC (NamingUtil.GetIFCBaseName), the Revit id its Tag
            if (fallback == "typename") return element is ElementType named ? TypeObjectName(named) : null;
            if (fallback == "typeid") return element is ElementType ? element.Id.IdValue().ToString() : null;
            if (fallback.StartsWith("attr:", StringComparison.Ordinal))
            {
                string other = fallback.Substring(5);
                return attribute?.Invoke(other);
            }

            return Enum.TryParse(fallback, out BuiltInParameter field) ? Text(element, field) : null;
        }

        internal static string? Text(Element element, BuiltInParameter id)
        {
            var parameter = element.get_Parameter(id);
            string? value = parameter?.AsString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static string? Text(ParameterIndex? index, string name) => index == null ? null : Text(index.Get(name));

        internal static string? Text(Element element, string name) => Text(element.LookupParameter(name));

        private static string? Text(Parameter? parameter)
        {
            if (parameter == null || !parameter.HasValue)
            {
                return null;
            }

            string? value = parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
