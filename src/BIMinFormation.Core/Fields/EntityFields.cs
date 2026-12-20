using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Rules;

namespace BIMinFormation.Core.Fields
{
    /// <summary>Group of a field in the windows (plan, I.3.1).</summary>
    public enum FieldGroup
    {
        /// <summary>Attributes with a simple value (text, number, enumeration, boolean).</summary>
        Attributes,

        /// <summary>Attributes that are an entity, a list or a select (OwnerHistory, Representation…): read only.</summary>
        Structure,

        /// <summary>Standard <c>Pset_</c> that apply to the entity and predefined type.</summary>
        PropertySets,

        /// <summary>Standard <c>Qto_</c> that apply to the entity and predefined type.</summary>
        Quantities,

        /// <summary>What the .ids ask outside the standard (user sets, classification, material, partOf).</summary>
        Other,
    }

    /// <summary>Where the value of a field comes from in Revit.</summary>
    public enum FieldSource
    {
        /// <summary>A Revit field (<c>BuiltInParameter</c>): editable.</summary>
        BuiltIn,

        /// <summary>An exporter override parameter (<c>IfcName</c>…): editable, Apply creates the parameter.</summary>
        Override,

        /// <summary>Written by the exporter (GlobalId, OwnerHistory…): read only.</summary>
        Exporter,

        /// <summary>No measured path, or measured that this Revit does not write it: read only.</summary>
        NotExported,

        /// <summary>The standard parameter Revit installs (<c>Pset_WallCommon.FireRating</c>): editable.</summary>
        StandardParameter,

        /// <summary>Entity and predefined type of the element (IfcExportAs): read only in the fields windows.</summary>
        Classification,

        /// <summary>Standard quantity: the exporter calculates it (or reads its <c>Qto_</c> parameter, 2027).</summary>
        ExporterQuantity,

        /// <summary>A requirement of the .ids outside the standard: it follows the fill service (plugin parameter).</summary>
        Requirement,

        /// <summary>
        /// No line in the paths file, but the exporter's code writes the attribute (inventory, plan I.19 Z3): read only, to be
        /// checked in the IFC.
        /// </summary>
        Unmapped,
    }

    /// <summary>One field of an IFC entity: an attribute, a standard property or a requirement of the .ids.</summary>
    public sealed class EntityField
    {
        public FieldGroup Group { get; internal set; }
        public FieldSource Source { get; internal set; }

        /// <summary>Attribute name (<c>Name</c>), or <c>Pset.Property</c>, or the requirement label.</summary>
        public string Name { get; internal set; } = "";

        /// <summary>The set of a property; <c>null</c> for attributes.</summary>
        public string? PropertySet { get; internal set; }

        /// <summary>The property or attribute name.</summary>
        public string? Property { get; internal set; }

        /// <summary>Nature of an attribute's value; <c>null</c> for properties.</summary>
        public AttributeValueKind? Kind { get; internal set; }

        /// <summary>Declared type of the attribute (<c>IfcLabel</c>) or IFC type of the property (<c>IFCBOOLEAN</c>).</summary>
        public string? DataType { get; internal set; }

        /// <summary>Values the schema accepts (enumeration, boolean, logical); <c>null</c> = free.</summary>
        public IReadOnlyList<string>? Choices { get; internal set; }

        /// <summary>The attribute is OPTIONAL in the schema (properties are always optional).</summary>
        public bool IsOptional { get; internal set; } = true;

        /// <summary>The path of the attribute in the paths file; <c>null</c> for properties and when nothing was measured.</summary>
        public AttributePath? Path { get; internal set; }

        /// <summary>The Revit parameter or field that holds the value (<c>PROJECT_NUMBER</c>, <c>IfcName</c>, <c>Pset_X.Y</c>).</summary>
        public string? Parameter { get; internal set; }

        /// <summary>What the .ids ask of this field (consolidated); <c>null</c> = not required.</summary>
        public PlannedRequirement? Requirement { get; internal set; }

        public bool IsRequired => Requirement != null;

        /// <summary>
        /// <see cref="FieldSource.NotExported"/> with no line, and the exporter's code writes the attribute nowhere (inventory
        /// of the year, plan I.19 Z3).
        /// </summary>
        public bool ProvenNotWritten { get; internal set; }

        /// <summary>
        /// The standard parameter of a property (installed, or from the exporter's definition: see
        /// <see cref="StandardParameter.IsInstalled"/>); <c>null</c> for attributes and when there is none.
        /// </summary>
        public StandardParameter? Standard { get; internal set; }

        /// <summary>
        /// The exporter's calculator for an empty property (its definition, plan I.19 Z4) when it always writes a value
        /// (<see cref="ExporterPsetEntry.CalculatorAlwaysWrites"/>), or <c>null</c>. One that reads a parameter that may be
        /// empty (FireRatingCalculator) is left out: the line stays pending and can be typed.
        /// </summary>
        public string? ExporterCalculator { get; internal set; }

        /// <summary>The value can be given in the window.</summary>
        public bool IsEditable => Source is FieldSource.BuiltIn or FieldSource.Override or FieldSource.StandardParameter or FieldSource.Requirement
                                  || (Source == FieldSource.ExporterQuantity && Parameter != null);

        public override string ToString() => Group + " " + Name + " " + Source + (Parameter != null ? " " + Parameter : "")
                                             + (IsRequired ? " *" : "");
    }

    /// <summary>
    /// Every field of an IFC entity in the target schema (plan, I.3.1 and I.8): all attributes (with the inherited ones,
    /// from <see cref="IfcSchemaCatalog.AllAttributes"/>), the standard <c>Pset_</c>/<c>Qto_</c> that apply to the entity and
    /// predefined type, and what the .ids ask outside the standard. Each one with its path in Revit (the paths file for the
    /// attributes, the exporter catalog for the standard properties) and the requirement of the .ids, when there is one.
    /// No fixed list of attributes: the schema says which fields there are.
    /// </summary>
    public static class EntityFields
    {
        public static IReadOnlyList<EntityField> For(string entity, string? predefined, IfcSchemaCatalog schema, ExporterCatalog exporter,
            IEnumerable<PlannedRequirement>? requirements = null)
        {
            var fields = new List<EntityField>();
            var info = schema.Entity(entity);
            if (info == null) return fields;
            entity = info.Name;
            var asked = (requirements ?? Enumerable.Empty<PlannedRequirement>()).ToList();
            var used = new HashSet<PlannedRequirement>();

            PlannedRequirement? Asked(FacetKind kind, string? set, string name)
            {
                var found = asked.FirstOrDefault(r => r.Kind == kind && r.Name == name
                                                      && (set == null || string.Equals(r.PropertySet, set, StringComparison.Ordinal)));
                if (found != null) used.Add(found);
                return found;
            }

            // 1. attributes, inherited first (STEP order); the derived ones do not go in the file
            foreach (var attribute in schema.AllAttributes(entity))
            {
                if (schema.LookupAttribute(entity, attribute.Name) == AttributeLookup.Derived) continue;
                bool structure = attribute.Kind is AttributeValueKind.Entity or AttributeValueKind.Aggregate or AttributeValueKind.Select
                    or AttributeValueKind.Binary or AttributeValueKind.Unknown;
                var path = AttributePaths.Find(schema, entity, attribute.Name, exporter.Year);
                var field = new EntityField
                {
                    Group = structure ? FieldGroup.Structure : FieldGroup.Attributes,
                    Name = attribute.Name,
                    Property = attribute.Name,
                    Kind = attribute.Kind,
                    DataType = attribute.DeclaredType,
                    Choices = Choices(attribute, schema),
                    IsOptional = attribute.IsOptional,
                    Path = path,
                    Parameter = path?.Detail,
                    Requirement = Asked(FacetKind.Attribute, null, attribute.Name),
                };
                field.Source = path?.Kind switch
                {
                    AttributePathKind.BuiltIn => FieldSource.BuiltIn,
                    AttributePathKind.Override => FieldSource.Override,
                    AttributePathKind.Exporter => FieldSource.Exporter,
                    AttributePathKind.Classification => FieldSource.Classification,
                    _ => FieldSource.NotExported,
                };
                if (structure && field.Source is FieldSource.BuiltIn or FieldSource.Override) field.Source = FieldSource.NotExported;
                // no line: the inventory of the exporter's code decides (plan I.19 Z3); years without one stay as they were
                if (path == null && ExporterMap.For(exporter.Year) is { } map)
                {
                    if (map.Writes(schema, entity, attribute.Name)) field.Source = FieldSource.Unmapped;
                    else field.ProvenNotWritten = true;
                }

                fields.Add(field);
            }

            // 2. standard sets that apply to the entity and predefined type (a set without applicable entities is left out:
            // it would apply to everything)
            foreach (var set in schema.PropertySets
                         .Where(s => s.ApplicableEntities.Count > 0 && schema.PropertySetApplies(s.Name, entity, predefined))
                         .OrderBy(s => s.IsQuantitySet).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                bool quantity = set.IsQuantitySet || set.Name.StartsWith("Qto_", StringComparison.Ordinal);
                foreach (var property in set.Properties)
                {
                    // installed by Revit, or (plan I.19 Z4) the name the exporter's own definition reads, created by the plugin
                    var parameter = quantity
                        ? exporter.FindStandardParameter(set.Name, property.Name, ParameterScope.Instance)
                          ?? exporter.FindStandardParameter(set.Name, property.Name, ParameterScope.Type)
                        : ExporterMap.FindStandardParameter(schema, exporter, set.Name, property.Name);
                    var map = quantity ? null : ExporterMap.For(exporter.Year);
                    var definition = map?.Property(schema, set.Name, property.Name);
                    fields.Add(new EntityField
                    {
                        Standard = parameter,
                        ExporterCalculator = definition?.CalculatorAlwaysWrites == true ? definition.Calculator : null,
                        // the exporter defines no such property in this schema: it never writes it in its standard set
                        ProvenNotWritten = parameter == null && map != null && definition == null,
                        Group = quantity ? FieldGroup.Quantities : FieldGroup.PropertySets,
                        Source = quantity ? FieldSource.ExporterQuantity
                            : parameter != null ? FieldSource.StandardParameter : FieldSource.NotExported,
                        Name = set.Name + "." + property.Name,
                        PropertySet = set.Name,
                        Property = property.Name,
                        DataType = property.DataType,
                        Choices = property.EnumerationValues.Count > 0 ? property.EnumerationValues : null,
                        Parameter = quantity && !ValueOrigins.AcceptsQuantityValues(exporter, set.Name, property.Name) ? null : parameter?.ParameterName,
                        Requirement = Asked(FacetKind.Property, set.Name, property.Name),
                    });
                }
            }

            // 3. the rest of what the .ids ask (user sets, classification, material, partOf, attributes the schema lacks)
            foreach (var requirement in asked.Where(r => !used.Contains(r) && r.Kind != FacetKind.Entity))
            {
                fields.Add(new EntityField
                {
                    Group = FieldGroup.Other,
                    Source = FieldSource.Requirement,
                    Name = requirement.Kind == FacetKind.Property ? requirement.PropertySet + "." + requirement.Name : requirement.Name ?? requirement.Key,
                    PropertySet = requirement.PropertySet,
                    Property = requirement.Name,
                    DataType = requirement.DataType,
                    Requirement = requirement,
                });
            }

            return fields;
        }

        private static IReadOnlyList<string>? Choices(IfcAttributeInfo attribute, IfcSchemaCatalog schema)
        {
            switch (attribute.Kind)
            {
                case AttributeValueKind.Enumeration:
                    return attribute.DeclaredType != null ? schema.Enumeration(attribute.DeclaredType) : null;
                case AttributeValueKind.Boolean:
                    return new[] { "true", "false" }; // as IDS 1.0 writes them (report of 10/12/2026)
                case AttributeValueKind.Logical:
                    return new[] { "true", "false", "unknown" };
                default:
                    return null;
            }
        }
    }
}
