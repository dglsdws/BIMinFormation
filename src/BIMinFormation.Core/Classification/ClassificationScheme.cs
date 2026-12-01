using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Ids;

namespace BIMinFormation.Core.Classification
{
    /// <summary>How a specification chooses its elements (its applicability), which decides where the user acts.</summary>
    public enum SpecificationRole
    {
        /// <summary>
        /// By an identity of the .ids itself: a property of its own set with a fixed value (BIM PR <c>BIMPR.EOI =
        /// PR.11.05 PAREDE</c>). The specification is a class: the Classification picks it.
        /// </summary>
        Identity,

        /// <summary>By the IFC entity (and predefined type) alone: it applies to every element of the entity.</summary>
        Entity,

        /// <summary>By a classification code (system and value): it applies to the elements with that code.</summary>
        Classification,

        /// <summary>
        /// By data (standard property values, attributes, material, part of) or by anything with a GlobalId: it applies as a
        /// consequence of what Fill In Parameters writes, or to every object. Never picked.
        /// </summary>
        Data,
    }

    /// <summary>A property the .ids uses as identity in the applicability (e.g. <c>BIMPR.EOI</c>).</summary>
    public sealed class IdentityKey : IEquatable<IdentityKey>
    {
        public string PropertySet { get; }
        public string Property { get; }

        public IdentityKey(string propertySet, string property)
        {
            PropertySet = propertySet;
            Property = property;
        }

        public bool Equals(IdentityKey? other) => other != null && other.PropertySet == PropertySet && other.Property == Property;
        public override bool Equals(object? obj) => Equals(obj as IdentityKey);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(PropertySet + "\t" + Property);
        public override string ToString() => PropertySet + "." + Property;
    }

    /// <summary>An entity (and predefined type) that makes specifications apply, with those specifications.</summary>
    public sealed class EntityOption
    {
        /// <summary>As spelled in the schema (e.g. <c>IfcWall</c>).</summary>
        public string Entity { get; }

        /// <summary>Predefined type the specifications ask with the entity; <c>null</c> = any.</summary>
        public string? PredefinedType { get; }

        public IReadOnlyList<Specification> Specifications { get; }

        public EntityOption(string entity, string? predefinedType, IReadOnlyList<Specification> specifications)
        {
            Entity = entity;
            PredefinedType = predefinedType;
            Specifications = specifications;
        }

        public override string ToString() => Entity + (PredefinedType != null ? "." + PredefinedType : "");
    }

    /// <summary>A classification system the .ids asks (in the applicability or in the requirements).</summary>
    public sealed class ClassificationSystemDemand
    {
        /// <summary>System name (e.g. <c>NL/SfB (4 cijfers)</c>); empty when the facet does not name the system.</summary>
        public string System { get; }

        /// <summary>The codes the .ids accepts (a value or a restriction: list, pattern); <c>null</c> = any code.</summary>
        public IdsValue? Codes { get; }

        /// <summary>Specifications that require a code of the system.</summary>
        public IReadOnlyList<Specification> RequiredBy { get; }

        /// <summary>Specifications that apply to the elements with a code of the system (role <see cref="SpecificationRole.Classification"/>).</summary>
        public IReadOnlyList<Specification> SelectedBy { get; }

        public ClassificationSystemDemand(string system, IdsValue? codes, IReadOnlyList<Specification> requiredBy, IReadOnlyList<Specification> selectedBy)
        {
            System = system;
            Codes = codes;
            RequiredBy = requiredBy;
            SelectedBy = selectedBy;
        }

        public override string ToString() => System.Length == 0 ? "(sem sistema)" : System;
    }

    /// <summary>
    /// What the Classification asks for a library of specifications, read from the kind of facets, whatever the language of
    /// the .ids: the IFC entity and predefined type (one per element), the identity of the .ids when it has one (BIM PR EOI;
    /// one value per identity property) and one code per classification system it asks. Everything else (properties,
    /// attributes, material, quantities) is data, for Fill In Parameters. The specifications are not picked except the
    /// identity ones: they apply as a consequence, several at a time.
    /// Measured on the .ids at hand: BIM PR 209 of 210 by identity (EOI), Finland 1,217 of 1,372 by identity, the
    /// Netherlands, Luxembourg, BIM Permit and the buildingSMART examples by entity.
    /// </summary>
    public sealed class ClassificationScheme
    {
        private readonly Dictionary<Specification, SpecificationRole> _roles;

        public IReadOnlyList<IdentityKey> Identities { get; }

        /// <summary>Specifications picked by identity (the Identity column), in library order.</summary>
        public IReadOnlyList<Specification> IdentitySpecifications { get; }

        /// <summary>Entities (and predefined types) that make specifications apply by themselves.</summary>
        public IReadOnlyList<EntityOption> Entities { get; }

        public IReadOnlyList<ClassificationSystemDemand> Systems { get; }

        /// <summary>Specifications that apply by data or to every object (informative: "as Fill In Parameters decides").</summary>
        public IReadOnlyList<Specification> ByData { get; }

        public SpecificationRole RoleOf(Specification specification) =>
            _roles.TryGetValue(specification, out var role) ? role : SpecificationRole.Data;

        private ClassificationScheme(Dictionary<Specification, SpecificationRole> roles, IReadOnlyList<IdentityKey> identities,
            IReadOnlyList<Specification> identitySpecifications, IReadOnlyList<EntityOption> entities,
            IReadOnlyList<ClassificationSystemDemand> systems, IReadOnlyList<Specification> byData)
        {
            _roles = roles;
            Identities = identities;
            IdentitySpecifications = identitySpecifications;
            Entities = entities;
            Systems = systems;
            ByData = byData;
        }

        /// <summary>A standard set (the IFC schema or the exporter): its properties are data, never an identity of the .ids.</summary>
        public static bool IsStandardSet(string propertySet) =>
            propertySet.StartsWith("Pset_", StringComparison.Ordinal) || propertySet.StartsWith("Qto_", StringComparison.Ordinal)
            || propertySet == "BaseQuantities";

        /// <summary>The identity property of the applicability (own set, fixed value), or <c>null</c>.</summary>
        public static IdentityKey? IdentityOf(Specification specification) =>
            specification.Applicability.Facets.OfType<PropertyFacet>()
                .Where(p => p.PropertySet is SimpleValue set && !IsStandardSet(set.Text) && p.BaseName is SimpleValue && p.Value is SimpleValue)
                .Select(p => new IdentityKey(((SimpleValue)p.PropertySet).Text, ((SimpleValue)p.BaseName).Text))
                .FirstOrDefault();

        public static SpecificationRole Classify(Specification specification)
        {
            var facets = specification.Applicability.Facets;
            if (IdentityOf(specification) != null) return SpecificationRole.Identity;
            if (facets.OfType<ClassificationFacet>().Any()) return SpecificationRole.Classification;
            if (facets.Count > 0 && facets.All(f => f is EntityFacet)) return SpecificationRole.Entity;
            return SpecificationRole.Data;
        }

        public static ClassificationScheme From(IEnumerable<Specification> specifications, IfcSchemaCatalog catalog)
        {
            var list = specifications.ToList();
            var roles = list.ToDictionary(s => s, Classify);
            var identities = list.Select(IdentityOf).Where(k => k != null).Cast<IdentityKey>().Distinct().ToList();

            // entity → specifications that apply to every element of it (one option per entity and predefined type)
            var entities = new Dictionary<string, (string Entity, string? Predefined, List<Specification> Specs)>(StringComparer.OrdinalIgnoreCase);
            foreach (var specification in list.Where(s => roles[s] == SpecificationRole.Entity))
            {
                foreach (var facet in specification.Applicability.Facets.OfType<EntityFacet>())
                {
                    var names = facet.Name is SimpleValue simple ? new[] { simple.Text }
                        : (facet.Name as RestrictionValue)?.ClosedList() ?? (IReadOnlyList<string>)Array.Empty<string>();
                    IEnumerable<string?> predefined = facet.PredefinedType is SimpleValue p ? new string?[] { p.Text }
                        : (IEnumerable<string?>?)(facet.PredefinedType as RestrictionValue)?.ClosedList() ?? new string?[] { null };
                    foreach (string name in names)
                    {
                        string entity = catalog.Entity(name)?.Name ?? name;
                        foreach (string? value in predefined)
                        {
                            string key = entity + "." + value;
                            if (!entities.TryGetValue(key, out var option))
                            {
                                option = (entity, value, new List<Specification>());
                                entities[key] = option;
                            }

                            if (!option.Specs.Contains(specification)) option.Specs.Add(specification);
                        }
                    }
                }
            }

            // classification systems: required (requirements) or selecting (applicability)
            var systems = new Dictionary<string, (IdsValue? Codes, List<Specification> Required, List<Specification> Selected)>(StringComparer.Ordinal);
            foreach (var specification in list)
            {
                foreach (var (facet, selecting) in specification.Applicability.Facets.OfType<ClassificationFacet>().Select(f => (f, true))
                             .Concat(specification.Requirements.Facets.OfType<ClassificationFacet>().Select(f => (f, false))))
                {
                    if (!selecting && facet.Cardinality == FacetCardinality.Prohibited) continue;
                    string system = facet.System is SimpleValue name ? name.Text : facet.System?.ToString() ?? "";
                    if (!systems.TryGetValue(system, out var demand))
                    {
                        demand = (facet.Value, new List<Specification>(), new List<Specification>());
                        systems[system] = demand;
                    }

                    var target = selecting ? demand.Selected : demand.Required;
                    if (!target.Contains(specification)) target.Add(specification);
                }
            }

            return new ClassificationScheme(
                roles,
                identities,
                list.Where(s => roles[s] == SpecificationRole.Identity).ToList(),
                entities.Values.Select(e => new EntityOption(e.Entity, e.Predefined, e.Specs))
                    .OrderBy(e => e.Entity, StringComparer.Ordinal).ThenBy(e => e.PredefinedType ?? "", StringComparer.Ordinal).ToList(),
                systems.Select(s => new ClassificationSystemDemand(s.Key, s.Value.Codes, s.Value.Required, s.Value.Selected)).ToList(),
                list.Where(s => roles[s] == SpecificationRole.Data).ToList());
        }
    }
}
