using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Ids;
using BIMinFormation.Rules;

namespace BIMinFormation.Core.Prevalidation
{
    /// <summary>Summary of the check in the IFC.</summary>
    public sealed class IfcProbeInfo
    {
        public DateTime When { get; }
        public IfcSchemaVersion Schema { get; }

        /// <summary>Checks (specification × element) decided by the IFC.</summary>
        public int Decided { get; set; }

        /// <summary>Of the decided ones, how many were "to check" in the model.</summary>
        public int Resolved { get; set; }

        /// <summary>Model elements with a specification that were not exported to the IFC (category not exported, for example).</summary>
        public int NotExported { get; set; }

        /// <summary>Exported to the IFC, but there the specification does not apply (different entity or predefined type).</summary>
        public int NotApplicableInIfc { get; set; }

        /// <summary>Applicable only in the IFC, with no matching Revit element (e.g. project, site).</summary>
        public int OnlyInIfc { get; set; }

        /// <summary>
        /// Applicable in the IFC through a copy the exporter makes of a Revit element, with a GlobalId of its own and the
        /// element id in the Tag (a stair repeated on each level by "Multistory Top Level"): shown on the Revit element.
        /// </summary>
        public int Copies { get; set; }

        /// <summary>Warnings the Revit exporter raised in the export of the check (elements it could not export).</summary>
        public List<string> ExporterWarnings { get; } = new List<string>();

        public IfcProbeInfo(DateTime when, IfcSchemaVersion schema)
        {
            When = when;
            Schema = schema;
        }
    }

    /// <summary>
    /// Marks the id of the state of an IFC type object (plan, I.17 lot T; I.18 lot X1, R5-01): the model reader gives it to
    /// a Revit type that has an exported occurrence, so the type state and the occurrence states of that type do not
    /// collide. Shared by the model reader (that builds the states) and the IFC probe (that links them to the file, where
    /// the exporter calculates the type's own GlobalId only while exporting, so it has to be found by Tag instead).
    /// </summary>
    public static class TypeStates
    {
        public const string Suffix = "#IfcType";

        public static bool Is(string id) => id.EndsWith(Suffix, StringComparison.Ordinal);

        /// <summary>The Revit element id in a type state's id (the part before the suffix); the id unchanged when it has none.</summary>
        public static string RevitId(string id) => Is(id) ? id.Substring(0, id.Length - Suffix.Length) : id;
    }

    /// <summary>
    /// Check in the IFC: the specifications evaluated on the actually exported IFC, linked to the Revit elements by
    /// GlobalId. What was "to check" in the model (quantities, material, Psets the exporter calculates…) becomes pass or
    /// fail, because the IFC is what will be delivered.
    /// </summary>
    public static class IfcProbe
    {
        /// <summary>
        /// One per IFC file and without the GlobalId of an element in the model (Revit gives them project-level GUIDs): linked
        /// by entity when the IFC has exactly one.
        /// </summary>
        private static readonly HashSet<string> ProjectLevel = new HashSet<string>(StringComparer.Ordinal) { "IFCPROJECT", "IFCBUILDING", "IFCSITE" };

        public static PrevalidationResult Merge(PrevalidationResult model, ModelState ifc, DateTime when)
        {
            var info = new IfcProbeInfo(when, ifc.Schema);
            var specifications = model.Specifications.Select(s => s.Specification).ToList();

            // the IFC evaluated as the client's validator would, by GlobalId
            var exported = new Dictionary<string, ElementState>(StringComparer.Ordinal);
            foreach (var element in ifc.Elements)
            {
                string? id = element.GlobalId;
                if (id != null && !exported.ContainsKey(id)) exported[id] = element;
            }

            // the project-level entity of the IFC, when there is only one of it
            var single = ifc.Elements.Where(e => ProjectLevel.Contains(e.Entity) && e.GlobalId != null).GroupBy(e => e.Entity)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().GlobalId!, StringComparer.Ordinal);

            // (entity, Tag) of the IFC's type objects (IfcDoorType…), to link a Revit type state by Tag = the Revit type id
            // (plan, I.18 lot X1, R5-01): the exporter can give a type more than one IFC type object (mirrored, or one per
            // material), so a state can link to several
            var typeObjects = new Dictionary<(string Entity, string Tag), List<ElementState>>();
            foreach (var element in ifc.Elements)
            {
                bool isTypeEntity = element.Entity.EndsWith("TYPE", StringComparison.Ordinal) || element.Entity.EndsWith("STYLE", StringComparison.Ordinal);
                if (!isTypeEntity || !(element.Attributes.TryGetValue("Tag", out var tag) && tag.Text is { Length: > 0 } text)) continue;
                var key = (element.Entity, text);
                if (!typeObjects.TryGetValue(key, out var list)) typeObjects[key] = list = new List<ElementState>();
                list.Add(element);
            }

            // the GlobalId(s) that decide a Revit element in the IFC: its own (or the project-level one when there is only
            // one), or, for a type state, the type object(s) linked by Tag above; empty when nothing links
            IReadOnlyList<string> KeysOf(ElementState element)
            {
                if (TypeStates.Is(element.Id) && typeObjects.TryGetValue((element.Entity, TypeStates.RevitId(element.Id)), out var types))
                {
                    return types.Where(t => t.GlobalId != null).Select(t => t.GlobalId!).ToList();
                }

                string? id = ProjectLevel.Contains(element.Entity) && single.TryGetValue(element.Entity, out var projectId)
                    ? projectId : element.GlobalId;
                return id != null ? new[] { id } : Array.Empty<string>();
            }

            var inIfc = specifications.ToDictionary(s => s, s => new Dictionary<string, ElementResult>(StringComparer.Ordinal));
            var index = new SpecificationIndex(specifications);
            foreach (var element in ifc.Elements)
            {
                string? id = element.GlobalId;
                if (id == null) continue;
                foreach (var specification in index.Applicable(element, ifc))
                {
                    inIfc[specification][id] = SpecificationEvaluator.EvaluateElement(specification, element, ifc);
                }
            }

            var revitByGlobalId = new Dictionary<string, ElementState>(StringComparer.Ordinal);
            var revitById = new Dictionary<string, ElementState>(StringComparer.Ordinal);
            foreach (var element in model.Model.Elements)
            {
                foreach (string id in KeysOf(element))
                {
                    if (!revitByGlobalId.ContainsKey(id)) revitByGlobalId[id] = element;
                }

                if (!revitById.ContainsKey(element.Id)) revitById[element.Id] = element;
            }

            // an IFC element with a GlobalId unknown to the model and the id of a Revit element in the Tag: a copy the exporter
            // made of it (measured: the stair repeated by "Multistory Top Level" goes once per level, its parts carrying the
            // stair's parameters and its railings without the type object)
            ElementState? CopyOf(ElementState inFile) =>
                inFile.Attributes.TryGetValue("Tag", out var tag) && tag.Text is { Length: > 0 } text && revitById.TryGetValue(text, out var revit)
                    ? revit
                    : null;

            var checks = new List<SpecificationCheck>();
            foreach (var check in model.Specifications)
            {
                var results = inIfc[check.Specification];
                var elements = new List<ElementCheck>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in check.Elements)
                {
                    var ids = KeysOf(element.Element);
                    foreach (string id in ids) seen.Add(id);
                    var found = ids.Where(results.ContainsKey).Select(id => (Id: id, Result: results[id])).ToList();
                    if (found.Count == 1)
                    {
                        elements.Add(FromIfc(check.Specification, element.Element, found[0].Result,
                            exported.TryGetValue(found[0].Id, out var inFile) ? inFile : null, ifc.Schema));
                        info.Decided++;
                        if (element.Status == CheckStatus.Unknown) info.Resolved++;
                    }
                    else if (found.Count > 1)
                    {
                        // a type state linked to several IFC type objects (mirrored, or one per material; plan I.18 X1,
                        // R5-01): the worst of them decides, like a copy does for an occurrence (FromIfcTypes)
                        elements.Add(FromIfcTypes(check.Specification, element.Element, found, exported));
                        info.Decided++;
                        if (element.Status == CheckStatus.Unknown) info.Resolved++;
                    }
                    else if (ids.Select(id => exported.TryGetValue(id, out var e) ? e : null).FirstOrDefault(e => e != null) is { } other)
                    {
                        info.NotApplicableInIfc++;
                        elements.Add(Keep(check.Specification, element,
                            Tr.T("no IFC a ficha não alcança o elemento (saiu como ") + other.Entity + ")"));
                    }
                    else
                    {
                        info.NotExported++;
                        elements.Add(Keep(check.Specification, element, Tr.T("não saiu no IFC")));
                    }
                }

                // applicable in the IFC but not put in the specification by the model
                foreach (var pair in results.Where(p => !seen.Contains(p.Key)))
                {
                    if (revitByGlobalId.TryGetValue(pair.Key, out var revit))
                    {
                        elements.Add(FromIfc(check.Specification, revit, pair.Value, exported.TryGetValue(pair.Key, out var inFile) ? inFile : null, ifc.Schema));
                        info.Decided++;
                    }
                    else if (exported.TryGetValue(pair.Key, out var copy) && CopyOf(copy) is { } original)
                    {
                        // on the Revit element, together with what the original gave (one row per element)
                        int at = elements.FindIndex(e => e.Element.Id == original.Id);
                        var merged = FromCopy(check.Specification, original, pair.Value, copy, at >= 0 ? elements[at] : null);
                        if (at >= 0) elements[at] = merged;
                        else elements.Add(merged);
                        info.Copies++;
                    }
                    else
                    {
                        info.OnlyInIfc++;
                    }
                }

                checks.Add(new SpecificationCheck(check.Specification, elements));
            }

            return new PrevalidationResult(checks, model.Orphans, model.Model, info);
        }

        private static ElementCheck FromIfc(Specification specification, ElementState revit, ElementResult result, ElementState? inFile,
            IfcSchemaVersion schema) =>
            new ElementCheck(revit, specification.Requirements.Facets.Select(f =>
            {
                var failure = result.Failures.FirstOrDefault(x => ReferenceEquals(x.Facet, f));
                string label = Prevalidator.Label(f);
                return failure == null
                    ? new RequirementCheck(f, CheckStatus.Pass, label, Quantity(f, inFile, schema))
                    : new RequirementCheck(f, CheckStatus.Fail, label, Tr.T("no IFC: ") + Prevalidator.Describe(failure.Result));
            }).ToList(), fromIfc: true);

        /// <summary>
        /// The result of an exporter copy on its Revit element: a requirement the copy fails is a failure, with the copy name in
        /// the reason; the others keep what the element already had (or pass, when the copy is the only one there).
        /// </summary>
        private static ElementCheck FromCopy(Specification specification, ElementState revit, ElementResult result, ElementState copy,
            ElementCheck? existing)
        {
            string name = copy.Attributes.TryGetValue("Name", out var value) && value.Text is { Length: > 0 } text ? text : copy.Entity;
            var requirements = specification.Requirements.Facets.Select(f =>
            {
                var failure = result.Failures.FirstOrDefault(x => ReferenceEquals(x.Facet, f));
                if (failure != null)
                {
                    return new RequirementCheck(f, CheckStatus.Fail, Prevalidator.Label(f),
                        Tr.T("no IFC, na cópia que o exportador faz do elemento (") + copy.Entity + " " + name + "): "
                        + Prevalidator.Describe(failure.Result), copyEntity: copy.Entity);
                }

                return existing?.Requirements.FirstOrDefault(r => ReferenceEquals(r.Facet, f))
                       ?? new RequirementCheck(f, CheckStatus.Pass, Prevalidator.Label(f), null);
            }).ToList();
            return new ElementCheck(revit, requirements, fromIfc: true);
        }

        /// <summary>
        /// The result of a Revit type state linked to several IFC type objects (plan, I.18 lot X1, R5-01: the exporter makes
        /// more than one type object for the same Revit type, e.g. mirrored or by material): a requirement that fails in any
        /// of them is a failure, with that type object's name in the reason; the rest pass.
        /// </summary>
        private static ElementCheck FromIfcTypes(Specification specification, ElementState revit, IReadOnlyList<(string Id, ElementResult Result)> found,
            IReadOnlyDictionary<string, ElementState> exported)
        {
            var requirements = specification.Requirements.Facets.Select(f =>
            {
                foreach (var (id, result) in found)
                {
                    var failure = result.Failures.FirstOrDefault(x => ReferenceEquals(x.Facet, f));
                    if (failure == null) continue;
                    string name = exported.TryGetValue(id, out var inFile) && inFile.Attributes.TryGetValue("Name", out var value)
                                  && value.Text is { Length: > 0 } text ? text : id;
                    return new RequirementCheck(f, CheckStatus.Fail, Prevalidator.Label(f),
                        Tr.T("no IFC, num dos tipos que o exportador cria para ele (") + name + "): " + Prevalidator.Describe(failure.Result));
                }

                return new RequirementCheck(f, CheckStatus.Pass, Prevalidator.Label(f), null);
            }).ToList();
            return new ElementCheck(revit, requirements, fromIfc: true);
        }

        /// <summary>The value of a quantity in the IFC (the exporter calculates it only when exporting): "in the IFC: 12.5".</summary>
        private static string? Quantity(Facet facet, ElementState? inFile, IfcSchemaVersion schema)
        {
            if (inFile == null || !(facet is PropertyFacet { PropertySet: SimpleValue set, BaseName: SimpleValue name })
                || !(set.Text.StartsWith("Qto_", StringComparison.Ordinal) || set.Text == "BaseQuantities"))
            {
                return null;
            }

            var value = inFile.PropertySets.FirstOrDefault(s => s.Name == set.Text)?.Properties.FirstOrDefault(p => p.Name == name.Text)
                ?.Values.FirstOrDefault(v => !v.IsEmpty);
            return value == null ? null : Tr.T("no IFC: ") + QuantityText(value, IfcSchemaCatalog.For(schema).PropertySet(set.Text)?.Property(name.Text)?.DataType ?? ((PropertyFacet)facet).DataType);
        }

        /// <summary>
        /// A quantity as the user reads it: 12 significant digits (no noise from the feet conversion) and the weight in kg. The
        /// reader keeps the IfcTester rule for quantities (mass converted to grams, unlike the properties), so the engine and the
        /// IfcTester agree; only the text shows kg.
        /// </summary>
        public static string QuantityText(StateValue value, string? dataType)
        {
            if (value.Kind != ValueKind.Real && value.Kind != ValueKind.Integer) return value.ToString();
            bool mass = string.Equals(dataType, "IFCMASSMEASURE", StringComparison.OrdinalIgnoreCase);
            double number = mass ? value.Number / 1000 : value.Number;
            return ValueMatcher.Clean(number).ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                   + (mass ? " kg" : "");
        }

        /// <summary>
        /// The IFC does not decide: the element stays to check, with the reason (not exported, or the specification does not
        /// apply there). Model failures stay failures.
        /// </summary>
        private static ElementCheck Keep(Specification specification, ElementCheck element, string note)
        {
            var requirements = element.Requirements.Select(r => r.Status == CheckStatus.Unknown
                ? new RequirementCheck(r.Facet, r.Status, r.Label, (r.Reason != null ? r.Reason + "; " : "") + note)
                : r).ToList();
            if (!requirements.Any(r => r.Status == CheckStatus.Unknown))
            {
                requirements.Insert(0, new RequirementCheck(specification.Applicability.Facets.First(), CheckStatus.Unknown, "IFC", note));
            }

            return new ElementCheck(element.Element, requirements);
        }
    }
}
