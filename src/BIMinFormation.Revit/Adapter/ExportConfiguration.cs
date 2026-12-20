using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using BIMinFormation.Core.Mapping;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// Saved configuration of the Revit IFC export window (revit-ifc, <c>IFCExportConfigurationsMap</c>): each
    /// configuration is a <see cref="DataStorage"/> with the JSON schema <c>C2A3E6FE-…</c> and the <c>MapField</c> field,
    /// the same from 2023 to 2027. The plugin writes its own with the <see cref="ExportSetup"/> fields and keeps the rest
    /// (what the user changed in the window stays). The Revit window does the export.
    /// </summary>
    public static class ExportConfiguration
    {
        private static readonly Guid SchemaId = new Guid("C2A3E6FE-CE51-4F35-8FF1-20C34567B687");
        private const string Field = "MapField";
        private const string UiApplication = "BIM.IFC.Export.UI.IFCCommandOverrideApplication";

        /// <summary>2023 exporter default (<c>IFCExportConfiguration.CreateDefaultConfiguration</c>), base of a new configuration.</summary>
        private const string Template =
            "{\"IFCVersion\":21,\"ExchangeRequirement\":3,\"IFCFileType\":0,\"ActivePhaseId\":-1,\"SpaceBoundaries\":0,"
            + "\"SplitWallsAndColumns\":false,\"IncludeSteelElements\":true,\"ProjectAddress\":{\"UpdateProjectInformation\":false,"
            + "\"AssignAddressToSite\":false,\"AssignAddressToBuilding\":true},\"Export2DElements\":false,\"ExportLinkedFiles\":false,"
            + "\"VisibleElementsOfCurrentView\":false,\"ExportRoomsInView\":false,\"ExportInternalRevitPropertySets\":false,"
            + "\"ExportIFCCommonPropertySets\":true,\"ExportBaseQuantities\":false,\"ExportSchedulesAsPsets\":false,"
            + "\"ExportSpecificSchedules\":false,\"ExportUserDefinedPsets\":false,\"ExportUserDefinedPsetsFileName\":\"\","
            + "\"ExportUserDefinedParameterMapping\":false,\"ExportUserDefinedParameterMappingFileName\":\"\","
            + "\"ClassificationSettings\":{\"ClassificationName\":null,\"ClassificationEdition\":null,\"ClassificationSource\":null,"
            + "\"ClassificationEditionDate\":\"\\/Date(-62135589600000)\\/\",\"ClassificationLocation\":null,\"ClassificationFieldName\":null},"
            + "\"TessellationLevelOfDetail\":0.5,\"ExportPartsAsBuildingElements\":false,\"ExportSolidModelRep\":false,"
            + "\"UseActiveViewGeometry\":false,\"UseFamilyAndTypeNameForReference\":false,\"Use2DRoomBoundaryForVolume\":false,"
            + "\"IncludeSiteElevation\":false,\"StoreIFCGUID\":false,\"ExportBoundingBox\":false,\"UseOnlyTriangulation\":false,"
            + "\"UseTypeNameOnlyForIfcType\":false,\"UseVisibleRevitNameAsEntityName\":false,\"SelectedSite\":null,\"SitePlacement\":0,"
            + "\"GeoRefCRSName\":\"\",\"GeoRefCRSDesc\":\"\",\"GeoRefEPSGCode\":\"\",\"GeoRefGeodeticDatum\":\"\",\"GeoRefMapUnit\":\"\","
            + "\"ExcludeFilter\":\"\",\"COBieCompanyInfo\":\"\",\"COBieProjectInfo\":\"\",\"Name\":\"\"}";

        private static Schema Schema()
        {
            // same definition as the Revit window: name and a text field, default access
            var existing = Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId);
            if (existing != null) return existing;
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("IFCExportConfigurationMap");
            builder.AddSimpleField(Field, typeof(string));
            return builder.Finish();
        }

        /// <summary>
        /// The phase the exporter writes, as revit-ifc ExportOptionsCache does: the phase of the view when exporting only the
        /// elements visible in it, otherwise the ActivePhaseId of the plugin configuration, otherwise the last phase of the
        /// project (measured in Revit 2027 with the Snowdon Towers sample: ActivePhaseId -1, the rooms of New Construction
        /// left out of the IFC, Retail Space 108 being the last phase). <c>null</c> without phases.
        /// </summary>
        internal static ElementId? ExportPhase(Document document)
        {
            var configuration = Plugin(document);
            if (configuration != null && configuration.GetBool("VisibleElementsOfCurrentView")
                && document.ActiveView?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() is { } viewPhase
                && document.GetElement(viewPhase) is Phase ofView)
            {
                return ofView.Id;
            }

            if (configuration?.GetText("ActivePhaseId") is string text && long.TryParse(text, out long id) && id > 0
                && document.GetElement(new ElementId(id)) is Phase chosen)
            {
                return chosen.Id;
            }

            return document.Phases.Cast<Phase>().LastOrDefault()?.Id;
        }

        /// <summary>
        /// Parts do not go out as elements of their own, as revit-ifc decides (ExportOptionsCache.ExportParts: only when
        /// exporting the elements visible in a view that shows parts only; PartExporter.ExportStandalonePart and
        /// ExportPartAsBuildingElement return otherwise). The structural exchange requirement keeps them: in the reference
        /// views the exporter writes the parts of a host with layers (ExporterUtil.ShouldExportPartsForRV). Measured with the
        /// Snowdon Towers sample in 2027: the parts of slab edges were evaluated by the plugin and absent from the IFC.
        /// </summary>
        internal static bool PartsLeftOut(Document document)
        {
            var configuration = Plugin(document);
            if (configuration?.GetText("ExchangeRequirement") == "2") return false; // KnownERNames.Structural
            return !(configuration != null && configuration.GetBool("VisibleElementsOfCurrentView")
                     && document.ActiveView is { } view && view.PartsVisibility == PartsVisibility.ShowPartsOnly);
        }

        /// <summary>
        /// Doors and windows with no volume do not go out (revit-ifc FamilyInstanceExporter.CreateTypeEntityHandle: no 3D, no
        /// 2D, no bounding box and no parts, in the Coordination View 2.0 group of OptionsUtil.ExportAsCoordinationView2 or
        /// the IFC4 Reference View; neither the type nor the instance is created). The 2D comes only with "Export 2D plan
        /// view elements". In the other versions they go out from their opening. Measured with the Snowdon Towers sample in
        /// 2027, IFC2x3 CV2.0: 47 Door-Opening and Schematic Opening Cut evaluated by the plugin and absent from the IFC.
        /// Before the plugin configuration exists (first Check in IFC or Export), the version it will be made with: the
        /// target schema of the project profile (IFC2x3 → CV2.0, IFC4 → the Reference View when chosen), without 2D or
        /// bounding box (the template of <see cref="Save"/>).
        /// </summary>
        internal static bool BodilessOpeningsLeftOut(Document document)
        {
            var configuration = Plugin(document);
            if (configuration == null)
            {
                var profile = ProfileStorage.Load(document);
                var schema = profile?.Schema;
                return schema == BIMinFormation.Ids.IfcSchemaVersion.Ifc2X3
                       || (schema == BIMinFormation.Ids.IfcSchemaVersion.Ifc4 && profile!.ReferenceView);
            }

            if (configuration.GetBool("Export2DElements") || configuration.GetBool("ExportBoundingBox")) return false;
            if (!int.TryParse(configuration.GetText("IFCVersion"), out int version)) return false;
            var ifc = (IFCVersion)version;
            return ifc == IFCVersion.IFC2x3CV2 || ifc == IFCVersion.IFC4 || ifc == IFCVersion.IFC2x3FM
                   || ifc == IFCVersion.IFC2x3BFM || ifc == IFCVersion.IFCBCA || ifc == IFCVersion.IFC4RV || ifc == IFCVersion.IFCSG;
        }

        private static JsonMap? Plugin(Document document) =>
            Saved(document).TryGetValue(BIMinFormation.Core.Mapping.ExportSetup.DefaultName, out string? json) ? JsonMap.Parse(json) : null;

        /// <summary>Configurations saved in the project (name → JSON).</summary>
        public static Dictionary<string, string> Saved(Document document)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var schema = Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId);
            if (schema == null) return result;
            foreach (var (_, json, values) in Entries(document, schema))
            {
                if (values.GetString("Name") is string text) result[text] = json;
            }

            return result;
        }

        private static IEnumerable<(DataStorage Storage, string Json, JsonMap Values)> Entries(Document document, Schema schema)
        {
            foreach (var storage in new FilteredElementCollector(document).OfClass(typeof(DataStorage)).Cast<DataStorage>())
            {
                var entity = storage.GetEntity(schema);
                if (entity == null || !entity.IsValid()) continue;
                string json = entity.Get<string>(Field);
                var values = JsonMap.Parse(json);
                if (values != null) yield return (storage, json, values);
            }
        }

        /// <summary>
        /// Creates or updates the plugin configuration in the project. Needs an open transaction. <paramref name="propertyMapping"/>:
        /// Revit 2027 parameter template the window uses instead of the set and quantity options.
        /// </summary>
        public static void Save(Document document, ExportSetup setup, string? propertyMapping = null)
        {
            if (setup.IfcVersion == null) throw new InvalidOperationException(Tr.T("Configuração sem versão IFC."));
            var schema = Schema();
            var current = Entries(document, schema).FirstOrDefault(e => setup.Name.Equals(e.Values.GetString("Name")));

            var values = current.Values ?? JsonMap.Parse(Template)!;
            values.Set("Name", setup.Name);
            values.Set("IFCVersion", (int)Enum.Parse(typeof(IFCVersion), setup.IfcVersion));
            values.Set("IFCFileType", 0); // .ifc
            values.Set("ExportBaseQuantities", setup.BaseQuantities);
            values.Set("ExportIFCCommonPropertySets", setup.CommonPropertySets);
            values.Set("ExportInternalRevitPropertySets", setup.InternalRevitPropertySets);
            // a roof (and a floor) as one entity, not an IfcRoof with one IfcSlab ROOF per slope (revit-ifc Release_27.x.x,
            // RoofExporter.ExportRoofOrFloorAsContainer: createSubcomponents = !ExportHostAsSingleEntity). The slab parts took the
            // slab specifications (IFCSLAB ROOF) in a ceramic tile roof (12/12/2026); the roof keeps its sets, quantities and
            // material (Qto_RoofBaseQuantities is defined for IfcRoof, HostObjectExporter gives the material to the roof)
            values.Set("ExportHostAsSingleEntity", true);
            values.Set("ExportSchedulesAsPsets", false);
            values.Set("ExportUserDefinedPsets", setup.PropertySetsFile != null);
            values.Set("ExportUserDefinedPsetsFileName", setup.PropertySetsFile ?? "");
            if (propertyMapping != null) values.Set("PropertyMapping", propertyMapping);

            var storage = current.Storage ?? DataStorage.Create(document);
            var entity = new Entity(schema);
            entity.Set(Field, values.ToString());
            storage.SetEntity(entity);
        }

        /// <summary>
        /// Keys of a configuration that the plugin decides (<see cref="Save"/>): with another configuration as the base of the
        /// Export window (plan, I.27), these come from the plugin configuration and the rest from the base.
        /// </summary>
        private static readonly string[] PluginKeys =
        {
            "IFCVersion", "IFCFileType", "ExportBaseQuantities", "ExportIFCCommonPropertySets", "ExportInternalRevitPropertySets",
            "ExportHostAsSingleEntity", "ExportSchedulesAsPsets", "ExportUserDefinedPsets", "ExportUserDefinedPsetsFileName",
            "PropertyMapping",
        };

        /// <summary>
        /// The configuration the Export window exports with: <paramref name="baseName"/> with the plugin keys of
        /// <paramref name="pluginName"/> (the plugin configuration itself when they are the same). Clean ("only what the
        /// specifications ask for"): no material and schedule sets either. Null when the plugin configuration is missing.
        /// </summary>
        internal static JsonMap? ForExport(Document document, string pluginName, string baseName, bool clean)
        {
            var saved = Saved(document);
            if (!saved.TryGetValue(pluginName, out string? pluginJson) || JsonMap.Parse(pluginJson) is not { } plugin) return null;
            var result = plugin;
            if (baseName != pluginName && saved.TryGetValue(baseName, out string? baseJson) && JsonMap.Parse(baseJson) is { } chosen)
            {
                foreach (string key in PluginKeys) chosen.CopyFrom(plugin, key);
                result = chosen;
            }

            if (clean)
            {
                result.Set("ExportMaterialPsets", false);
                result.Set("ExportSchedulesAsPsets", false);
            }

            return result;
        }

        /// <summary>
        /// Opens the Revit IFC export window. Tries to have the configuration already selected (the window starts with the last
        /// one used in the session, kept by the Autodesk add-in); returns whether it succeeded.
        /// </summary>
        public static bool OpenDialog(UIApplication application, string name)
        {
            bool selected = false;
            try
            {
                foreach (var loaded in application.LoadedApplications.Cast<IExternalApplication>())
                {
                    var type = loaded.GetType();
                    if (type.FullName != UiApplication) continue;
                    var field = type.GetField("m_mruConfiguration", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (field != null && field.FieldType == typeof(string))
                    {
                        field.SetValue(loaded, name);
                        selected = true;
                    }

                    // an edit of the same configuration made earlier in the session would replace the one saved now
                    var last = type.Assembly.GetType("BIM.IFC.Export.UI.IFCExport")
                        ?.GetProperty("LastSelectedConfig", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) as IDictionary;
                    last?.Remove(name);
                }
            }
            catch (Exception ex)
            {
                Log.Info("Export: could not preselect the configuration: " + ex.Message);
                selected = false;
            }

            application.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.ExportIFC));
            return selected;
        }
    }
}
