using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Ids;

namespace BIMinFormation.Exporter
{
    /// <summary>
    /// Standard properties the exporter also reads from a Revit built-in parameter, after the parameters named
    /// <c>Pset_X.Prop</c> and <c>Prop</c>: <c>RevitBuiltInParameterMapper</c> in <c>PropertySetDescription.cs</c> of the
    /// revit-ifc code (Release_26 and Release_27, the same table). The built-in is found by its id, so it works in any Revit
    /// language: the "Classificação de incêndio" of a door type goes out as <c>Pset_DoorCommon.FireRating</c> (usage test of
    /// 15/12/2026, Snowdon in Revit 2026: 15 door types with "NR" or "90 MIN" in the IFC, shown pending by the plugin).
    /// The names are those of the Revit <c>BuiltInParameter</c> enumeration (this project does not reference the Revit API).
    /// </summary>
    public static class ExporterBuiltIns
    {
        /// <summary>Any standard set with a property of this name.</summary>
        private static readonly Dictionary<string, string> General = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Span"] = "INSTANCE_LENGTH_PARAM",
            ["CeilingCovering"] = "ROOM_FINISH_CEILING",
            ["WallCovering"] = "ROOM_FINISH_WALL",
            ["FloorCovering"] = "ROOM_FINISH_FLOOR",
            ["FireRating"] = "FIRE_RATING",
            ["ThermalTransmittance"] = "ANALYTICAL_HEAT_TRANSFER_COEFFICIENT",
        };

        /// <summary>Only this set and property.</summary>
        private static readonly Dictionary<(string Set, string Property), string> Specific = new Dictionary<(string, string), string>
        {
            [("Pset_ManufacturerTypeInformation", "Manufacturer")] = "ALL_MODEL_MANUFACTURER",
            [("Pset_CoveringCommon", "TotalThickness")] = "CEILING_THICKNESS",
            [("Pset_LightFixtureTypeCommon", "TotalWattage")] = "LIGHTING_FIXTURE_WATTAGE",
            [("Pset_RoofCommon", "TotalArea")] = "HOST_AREA_COMPUTED",
        };

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<IfcSchemaVersion, IReadOnlyList<(string Set, string Property, string BuiltIn)>> Cache =
            new System.Collections.Concurrent.ConcurrentDictionary<IfcSchemaVersion, IReadOnlyList<(string, string, string)>>();

        /// <summary>The built-in the exporter reads for a standard property, or <c>null</c>.</summary>
        public static string? For(string propertySet, string property)
        {
            if (General.TryGetValue(property, out string? general)) return general;
            return Specific.TryGetValue((propertySet, property), out string? specific) ? specific : null;
        }

        /// <summary>Every standard set and property of the schema the exporter can fill from a built-in parameter.</summary>
        public static IReadOnlyList<(string Set, string Property, string BuiltIn)> All(IfcSchemaCatalog schema) =>
            Cache.GetOrAdd(schema.Version, _ => schema.PropertySets
                .Where(s => s.Name.StartsWith("Pset_", StringComparison.Ordinal))
                .SelectMany(s => s.Properties.Select(p => (Set: s.Name, Property: p.Name)))
                .Select(p => (p.Set, p.Property, BuiltIn: For(p.Set, p.Property)))
                .Where(p => p.BuiltIn != null)
                .Select(p => (p.Set, p.Property, p.BuiltIn!))
                .OrderBy(p => p.Set, StringComparer.Ordinal).ThenBy(p => p.Property, StringComparer.Ordinal)
                .ToList());
    }
}
