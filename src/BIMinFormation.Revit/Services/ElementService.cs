using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Classification;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.Services
{
    /// <summary>An element of the Elements list: what it is in the IFC now.</summary>
    internal sealed class ElementItem
    {
        public Element Element { get; set; } = null!;

        /// <summary>The entity as the IFC will have it (spelled as in the schema), or <c>null</c> when nothing goes out.</summary>
        public string? Entity { get; set; }

        public string? PredefinedType { get; set; }
        public string Text { get; set; } = "";

        /// <summary>The Revit type of the element (its id; -1 = none), for the node Entity → Type → Element (plan, I.11 F5).</summary>
        public long TypeId { get; set; } = -1;

        /// <summary>"Family: Type" of the element type; <c>null</c> = no type.</summary>
        public string? TypeText { get; set; }

        /// <summary>The Mark of the element (Revit), for the node of the list (plan, I.25 A2 item 2); <c>null</c> = none.</summary>
        public string? Mark { get; set; }

        /// <summary>The node of the list: the id and the mark, without repeating the type (plan, I.25 A2 item 2).</summary>
        public string NodeText => Element.Id.IdValue() + (string.IsNullOrWhiteSpace(Mark) ? "" : " · " + Mark);
    }

    /// <summary>
    /// The Elements button (phase C3 of the plan): each element of the model in the information panel. The classification
    /// (entity, predefined type, identity specification and codes) goes through <see cref="ClassificationService"/>, the
    /// same writing the Classification window had (groups, the 2027 basic wall, stair runs, USERDEFINED on the type…); the
    /// fields of the entity go through <see cref="FieldService"/>.
    /// </summary>
    internal static class ElementService
    {
        /// <summary>
        /// The elements that go out as IfcElement (spaces are in the Spatial Elements), with the entity read as the IFC will
        /// have it. <paramref name="only"/> limits to the ids given (the Revit selection).
        /// </summary>
        public static List<ElementItem> List(Document document, PluginContext context, ICollection<ElementId>? only = null)
        {
            var model = ModelCache.Read(document, context);
            var keep = only == null || only.Count == 0 ? null : new HashSet<long>(only.Select(i => i.IdValue()));
            var items = new List<ElementItem>();
            // the site element goes out only as the IfcSite in 2026 and IFC2x3 (it is in the Spatial Elements; plan phase D)
            foreach (var element in ModelReader.ProductElements(document, ModelReader.ModelElements(document), context.Schema))
            {
                if (element is SpatialElement || keep != null && !keep.Contains(element.Id.IdValue())) continue;
                items.Add(Item(document, context, model, element));
            }

            return items;
        }

        /// <summary>One element of the list, from the model already read (no pass over the model).</summary>
        public static ElementItem Item(Document document, PluginContext context, Element element) =>
            Item(document, context, ModelCache.Read(document, context), element);

        private static ElementItem Item(Document document, PluginContext context, ModelState model, Element element)
        {
            var state = model.Find(element.Id.IdValue().ToString());
            string? entity = state?.Entity is { } read ? context.SchemaCatalog.Entity(read)?.Name ?? read : null;
            var type = document.GetElement(element.GetTypeId());
            if (entity == null)
            {
                entity = ModelReader.Entity(element, type as ElementType).Entity is { } own ? context.SchemaCatalog.Entity(own)?.Name ?? own : null;
            }

            var typeName = type?.Name;
            return new ElementItem
            {
                Element = element,
                Entity = entity,
                PredefinedType = state?.PredefinedType,
                Text = element.Name + (typeName != null && typeName != element.Name ? " · " + typeName : "") + " [" + element.Id.IdValue() + "]",
                TypeId = type is ElementType ? type.Id.IdValue() : -1,
                Mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
                TypeText = type is ElementType elementType
                    ? (string.IsNullOrEmpty(elementType.FamilyName) ? elementType.Name : elementType.FamilyName + ": " + elementType.Name)
                    : null,
            };
        }

        /// <summary>
        /// The selection with the members of the model groups in it, nested groups included (report of 10/12/2026: a group
        /// selected opened the Elements window empty; the old Fill In Parameters did this).
        /// </summary>
        public static ICollection<ElementId> ExpandGroups(Document document, ICollection<ElementId> selection)
        {
            var result = new List<ElementId>();
            var seen = new HashSet<long>();
            var stack = new Stack<ElementId>(selection);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!seen.Add(id.IdValue())) continue;
                if (document.GetElement(id) is Group group)
                {
                    foreach (var member in group.GetMemberIds()) stack.Push(member);
                }
                else
                {
                    result.Add(id);
                }
            }

            return result;
        }

        /// <summary>
        /// The selection as the Elements list sees it: groups expanded and only what the list shows (a link, a room or a
        /// dimension selected left "Só os selecionados no Revit (2)" checked over an empty list; live test of 14/12/2026).
        /// </summary>
        public static List<ElementId> ListSelection(Document document, ICollection<ElementId> selection) =>
            ExpandGroups(document, selection).Where(id => IsListElement(document, id)).ToList();

        /// <summary>
        /// An element of the model that is in the list of the Elements (not a space, level, type or annotation): a selection
        /// with one of them takes the Data window to the Elements tab (plan, I.11 F6).
        /// </summary>
        public static bool IsListElement(Document document, ElementId id) =>
            document.GetElement(id) is { } element && !(element is SpatialElement) && ModelReader.IsModelElement(element);

        /// <summary>The entities an element can take: the IfcElement subtypes of the schema that are not abstract.</summary>
        public static List<string> Entities(IfcSchemaCatalog catalog) =>
            catalog.Entities.Where(e => !e.IsAbstract && catalog.IsSubtypeOf(e.Name, "IfcElement")).Select(e => e.Name)
                .OrderBy(n => n, StringComparer.Ordinal).ToList();

        /// <summary>
        /// The specifications chosen by identity (e.g. Sistema_Construtivo, BIMPR EOI) that accept the entity: an entity facet
        /// (requirement or applicability) that takes it or one of its supertypes, or none (decision of the plan, I.3).
        /// </summary>
        public static List<Specification> Identities(PluginContext context, string? entity)
        {
            var scheme = context.Scheme;
            if (entity == null) return scheme.IdentitySpecifications.ToList();
            var names = context.SchemaCatalog.Ancestry(entity).Select(e => e.Name).ToList();
            return scheme.IdentitySpecifications.Where(s =>
            {
                var facets = s.Requirements.Facets.Concat(s.Applicability.Facets).OfType<EntityFacet>().ToList();
                return facets.Count == 0 || facets.Any(f => f.Name != null && names.Any(n => ValueMatcher.Matches(f.Name, n.ToUpperInvariant())
                                                                                             || ValueMatcher.Matches(f.Name, n)));
            }).ToList();
        }

        /// <summary>The classification systems the .ids ask (one code per system and element).</summary>
        public static List<string> Systems(PluginContext context) =>
            context.Scheme.Systems.Select(s => s.System).ToList();

        /// <summary>The fields of the element for the entity it has now (as the IFC will have it).</summary>
        public static FieldView View(Document document, PluginContext context, Element element)
        {
            var row = FillService.BuildRow(document, context, element);
            var item = Item(document, context, element); // not List: it went through the whole model for one element
            string entity = row?.State?.Entity is { } read ? context.SchemaCatalog.Entity(read)?.Name ?? read
                : item?.Entity ?? "IfcBuildingElementProxy";
            var view = FieldService.Build(document, context, element, entity, row?.State?.PredefinedType ?? item?.PredefinedType, row,
                IfcGuid.For(element));
            AddIdentities(view, document, context, element, entity);
            return view;
        }

        /// <summary>
        /// The fields of the IFC type object of a Revit type (<c>IfcDoorType</c>…, plan I.17 lot T3): the attributes and standard
        /// sets of the type entity in the schema, what the .ids ask of it and the paths of the exporter, written on the type
        /// itself, so every element of the type follows. <c>null</c> when the type has no type object in this model.
        /// </summary>
        public static FieldView? TypeView(Document document, PluginContext context, ElementType type)
        {
            var row = FillService.BuildTypeRow(document, context, type);
            if (row?.State == null) return null;
            string entity = context.SchemaCatalog.Entity(row.State.Entity)?.Name ?? row.State.Entity;
            return FieldService.Build(document, context, type, entity, row.State.PredefinedType, row, row.State.GlobalId);
        }

        /// <summary>
        /// The fields as they will be once the values typed in the lines that decide a specification (an identity, a property
        /// a specification applies by) are applied: Alvenaria → Drywall shows Tipo_Placa at once and hides the block, before
        /// Apply (report of 10/12/2026, improvement 2; the old Fill In Parameters did it). Nothing is written. Several elements:
        /// each one is planned again and merged. <c>null</c> when the specifications do not change.
        /// </summary>
        /// <param name="typed">Text per line (<see cref="FieldItem.Key"/>), as typed in the window.</param>
        /// <param name="chosenEntity">
        /// The entity chosen in the classification and not applied (plan, I.11 F8: the fields of the new entity show at once);
        /// <c>null</c> = the one in the model. An identity typed replaces it (it is what the identity writes).
        /// </param>
        /// <param name="chosenPredefined">The predefined type chosen and not applied; <c>null</c> = the one in the model.</param>
        public static FieldView? Replan(Document document, PluginContext context, FieldView view, IReadOnlyDictionary<string, string> typed,
            string? chosenEntity = null, string? chosenPredefined = null) =>
            Replan(document, context, view, typed, chosenEntity, chosenPredefined, false);

        /// <param name="member">One of several elements: an empty predefined type leaves it as it is unless its entity changes (Apply of several).</param>
        private static FieldView? Replan(Document document, PluginContext context, FieldView view, IReadOnlyDictionary<string, string> typed,
            string? chosenEntity, string? chosenPredefined, bool member)
        {
            if (view.Members != null)
            {
                var members = view.Members.Select(m => Replan(document, context, m, typed, chosenEntity, chosenPredefined, true)).ToList();
                if (members.All(m => m == null)) return null;
                return FieldService.Merge(members.Select((m, i) => m ?? view.Members[i]).ToList());
            }

            var element = view.Target;
            var row = view.Row;
            if (element == null || row?.State == null) return null;
            var values = new List<(string Set, string Property, string Value, string? DataType)>();
            string? entity = null, predefined = null, schemaPredefined = null;
            bool userDefined = false;
            foreach (var item in view.Items.Where(i => i.Decides))
            {
                if (!typed.TryGetValue(item.Key, out string? text)) continue;
                text = text.Trim();
                if (item.Identities != null && item.Identities.TryGetValue(text, out var spec))
                {
                    // the identity writes the entity, the predefined type and its properties (ClassificationService)
                    var action = ClassificationAction.For(spec, context.Schema);
                    values.AddRange(action.Properties.Select(p => (p.PropertySet, p.Property, p.Value, p.DataType)));
                    if (action.Entity != null) entity = action.Entity;
                    if (action.PredefinedType != null)
                    {
                        schemaPredefined = action.PredefinedType;
                        userDefined = action.PredefinedType == "USERDEFINED";
                        predefined = userDefined ? action.ObjectType ?? action.PredefinedType : action.PredefinedType;
                    }
                }
                else if (item.Identities == null || text.Length == 0)
                {
                    values.Add((item.Group, item.Ifc, text, item.Cell?.DataType ?? item.DataType));
                }
            }

            string? identityEntity = entity, identityPredefined = schemaPredefined;
            // the classification on screen (plan, I.11 F8): the base the identity replaces; only what differs from the model
            string modelEntity = context.SchemaCatalog.Entity(row.State.Entity)?.Name ?? row.State.Entity;
            if (entity == null && chosenEntity != null && !string.Equals(chosenEntity, modelEntity, StringComparison.OrdinalIgnoreCase))
            {
                entity = chosenEntity;
            }

            // USERDEFINED: the name is the ObjectType typed (or the one in the model); a model already USERDEFINED plans again
            // when the ObjectType typed differs from its effective type (I.13 R2-06)
            string? objectType = chosenPredefined == "USERDEFINED" ? ObjectType(view, typed) : null;
            if (schemaPredefined == null && !string.IsNullOrEmpty(chosenPredefined)
                && (chosenPredefined == "USERDEFINED"
                    ? !row.State.IsUserDefined
                      || objectType != null && ObjectTypeTyped(view, typed) && !string.Equals(objectType, row.State.PredefinedType, StringComparison.Ordinal)
                    : row.State.IsUserDefined || !string.Equals(chosenPredefined, row.State.PredefinedType, StringComparison.OrdinalIgnoreCase)))
            {
                schemaPredefined = chosenPredefined;
                userDefined = chosenPredefined == "USERDEFINED";
                predefined = userDefined ? objectType ?? chosenPredefined : chosenPredefined;
            }

            // the predefined type box emptied ("" on screen), or another entity chosen without one: the simulation has no
            // predefined type (the one of before leaked: SOLIDWALL in IfcDoor, I.13 R2-02), except the DOOR / WINDOW a door or
            // window goes out with (the same rule as the reading of the model)
            bool clearPredefined = schemaPredefined == null
                                   && (chosenPredefined == "" && (entity != null || !member && row.State.PredefinedType != null)
                                       || chosenPredefined == null && identityEntity == null && entity != null);
            if (clearPredefined)
            {
                predefined = ModelReader.DoorWindowDefault(context.SchemaCatalog, entity ?? modelEntity, element is FamilyInstance);
                if (predefined != null && string.Equals(predefined, row.State.PredefinedType, StringComparison.Ordinal) && entity == null)
                {
                    clearPredefined = false; // a door emptied stays DOOR: as in the model
                    predefined = null;
                }
            }

            bool classification = entity != null || schemaPredefined != null || clearPredefined;
            if (values.Count == 0 && !classification)
            {
                // back to what the model has (entity or predefined type chosen back): read again
                return view.Replanned ? View(document, context, element) : null;
            }

            var planned = FillService.PlanWith(document, context, row, values, entity, predefined, userDefined, always: classification || view.Replanned,
                clearPredefined: clearPredefined);
            if (planned == null) return null;

            string shown = entity != null ? context.SchemaCatalog.Entity(entity)?.Name ?? entity : modelEntity;
            var result = FieldService.Build(document, context, element, shown,
                clearPredefined ? predefined : schemaPredefined ?? row.State.PredefinedType, planned, view.GlobalId);
            AddIdentities(result, document, context, element, shown);
            result.Replanned = true;
            result.IdentityEntity = identityEntity;
            result.IdentityPredefined = identityPredefined;
            return result;
        }

        /// <summary>An ObjectType was typed in the window (not only the one the element has).</summary>
        private static bool ObjectTypeTyped(FieldView view, IReadOnlyDictionary<string, string> typed) =>
            ObjectTypeItem(view) is { } item && typed.TryGetValue(item.Key, out string? text) && text.Trim() != item.Value.Trim();

        private static FieldItem? ObjectTypeItem(FieldView view) =>
            view.Items.FirstOrDefault(i => i.Ifc == "ObjectType" && i.GroupKey == "\u0001" + Core.Fields.FieldGroup.Attributes);

        /// <summary>The ObjectType typed in the window or, when nothing was typed, the one the element has.</summary>
        private static string? ObjectType(FieldView view, IReadOnlyDictionary<string, string> typed)
        {
            var item = ObjectTypeItem(view);
            if (item == null) return null;
            string text = (typed.TryGetValue(item.Key, out string? value) ? value : item.Value).Trim();
            return text.Length > 0 ? text : null;
        }

        /// <summary>
        /// The properties that decide an identity specification of the entity (e.g. MaisEngBIM.Sistema_Construtivo: each
        /// value applies "Parede: Alvenaria", "Parede: Drywall"…): a line of its set, with the values of the specifications in
        /// the list, editable (also when a .ids asks it as a requirement: the same line, not a second one).
        /// </summary>
        private static void AddIdentities(FieldView view, Document document, PluginContext context, Element element, string entity)
        {
            var specs = Identities(context, entity);
            if (specs.Count == 0) return;
            var recognized = new HashSet<string>(ClassificationService.Row(document, context, element).Classifications.Select(s => s.Name));
            var writes = specs.SelectMany(s => ClassificationAction.For(s, context.Schema).Properties.Select(p => (Spec: s, Write: p)))
                .GroupBy(x => (x.Write.PropertySet, x.Write.Property));
            foreach (var group in writes)
            {
                var byValue = new Dictionary<string, Specification>(StringComparer.Ordinal);
                foreach (var (spec, write) in group)
                {
                    if (!byValue.ContainsKey(write.Value)) byValue[write.Value] = spec;
                }

                string current = group.Where(x => recognized.Contains(x.Spec.Name)).Select(x => x.Write.Value).FirstOrDefault() ?? "";
                var line = view.Items.FirstOrDefault(i => i.Group == group.Key.PropertySet && i.Ifc == group.Key.Property);
                if (line == null)
                {
                    line = new FieldItem
                    {
                        Group = group.Key.PropertySet,
                        Ifc = group.Key.Property,
                        DataType = group.First().Write.DataType,
                        Note = Tr.T("escolhe a ficha"),
                    };
                    view.Items.Add(line);
                }

                if (line.Value.Length == 0) line.Value = current;
                line.Identities = byValue;
                line.ReadOnly = null;
                line.Locked = null;
                line.NotExported = false;
            }
        }

        /// <summary>
        /// Writes the classification chosen for one element (one undo step): the entity and predefined type, the identity
        /// specification and the codes per system; only what differs from the element now.
        /// </summary>
        /// <param name="entity">The entity to write; <c>null</c> = leave entity and predefined type as they are.</param>
        /// <param name="clearEntity">Clear the IfcExportAs of the instance (the entity box emptied).</param>
        /// <param name="clearPredefined">Clear the predefined type of the instance (the box emptied).</param>
        /// <param name="codes">Code per system; an empty code clears the one the element has (report of 10/12/2026).</param>
        public static ApplySummary Classify(Document document, PluginContext context, Element element, string? entity, string? predefined,
            Specification? identity, IReadOnlyDictionary<string, string> codes, string parametersFile,
            bool clearEntity = false, bool clearPredefined = false)
        {
            var row = ClassificationService.Row(document, context, element);
            var clearCodes = codes.Where(c => c.Value.Trim().Length == 0 && row.CodeText(c.Key).Length > 0)
                .Select(c => (c.Key, row.CodeText(c.Key))).ToList();
            if (clearEntity || clearPredefined || clearCodes.Count > 0)
            {
                using var group = new TransactionGroup(document, Tr.T("BIMinFormation: Classificação"));
                group.Start();
                var cleared = new ApplySummary();
                using (var transaction = new Transaction(document, Tr.T("BIMinFormation: Classificação")))
                {
                    transaction.Start();
                    var watch = TransactionResult.Watch(transaction);
                    int count = ClassificationService.ClearParts(element, clearEntity, clearPredefined, clearCodes, cleared.Failures);
                    if (count > 0)
                    {
                        string? undone = TransactionResult.Commit(transaction, watch);
                        if (undone != null) cleared.Failures.Insert(0, undone);
                        else cleared.Applied++;
                    }
                    else
                    {
                        transaction.RollBack();
                    }
                }

                var rest = Classify(document, context, element, entity, predefined, identity,
                    codes.Where(c => c.Value.Trim().Length > 0).ToDictionary(c => c.Key, c => c.Value), parametersFile);
                group.Assimilate();
                rest.Applied += cleared.Applied;
                rest.Failures.InsertRange(0, cleared.Failures.Distinct());
                return rest;
            }

            Choose(context, row, entity, predefined, identity, codes);
            return row.Effective(context.Schema) == null
                ? new ApplySummary()
                : ClassificationService.Apply(document, context, new[] { row }, parametersFile);
        }

        /// <summary>
        /// Writes the classification chosen for several elements in one transaction and one creation of parameters (I.13 R5,
        /// P4: one element at a time made a transaction, a DocumentChanged and a ParameterWriter.Ensure each); only what
        /// differs from each element. The failures name the element.
        /// </summary>
        public static ApplySummary ClassifyMany(Document document, PluginContext context,
            IReadOnlyList<(Element Element, string? Entity, string? Predefined, IReadOnlyDictionary<string, string> Codes)> items, string parametersFile)
        {
            var rows = new List<ClassificationRow>();
            foreach (var item in items)
            {
                var row = ClassificationService.Row(document, context, item.Element);
                Choose(context, row, item.Entity, item.Predefined, null, item.Codes);
                if (row.Effective(context.Schema) != null) rows.Add(row);
            }

            return rows.Count == 0 ? new ApplySummary() : ClassificationService.Apply(document, context, rows, parametersFile);
        }

        /// <summary>
        /// The identities chosen (the property that decides an identity specification), for one or several elements. Several
        /// on one element (Tipo_Abertura and Material_Folha of a door, report R6-03) are written in rounds: the k-th of each
        /// element in one classification, read after the round before, so a paste in N elements stays one transaction (I.14
        /// P5). The caller groups the rounds into one undo step. Identities of one element that ask for different entities
        /// or predefined types are all refused.
        /// </summary>
        public static ApplySummary ClassifyIdentities(Document document, PluginContext context,
            IReadOnlyList<(Element Element, string? Predefined, Specification Identity)> items, string parametersFile)
        {
            var summary = new ApplySummary();
            var queues = new List<List<(Element Element, string? Predefined, Specification Identity)>>();
            foreach (var group in items.GroupBy(i => i.Element.Id.IdValue()))
            {
                var list = group.ToList();
                if (Conflict(context, list.Select(i => i.Identity).ToList()) is { } pair)
                {
                    var element = list[0].Element;
                    summary.Failures.Add(element.Name + " [" + element.Id.IdValue() + "]: " + Tr.T("as fichas «") + pair.First.Name + Tr.T("» e «")
                                         + pair.Second.Name + Tr.T("» pedem classificações diferentes (entidade ou tipo predefinido); escolha uma."));
                    continue;
                }

                queues.Add(list);
            }

            for (int round = 0; queues.Any(q => q.Count > round); round++)
            {
                var rows = new List<ClassificationRow>();
                foreach (var item in queues.Where(q => q.Count > round).Select(q => q[round]))
                {
                    var row = ClassificationService.Row(document, context, item.Element);
                    // after the first round, the predefined type is the one that round wrote
                    Choose(context, row, null, round == 0 ? item.Predefined : row.CurrentPredefined ?? item.Predefined, item.Identity,
                        new Dictionary<string, string>());
                    if (row.Effective(context.Schema) != null) rows.Add(row);
                }

                if (rows.Count == 0) continue;
                var applied = ClassificationService.Apply(document, context, rows, parametersFile);
                summary.Applied += applied.Applied;
                summary.Unchanged += applied.Unchanged;
                summary.Failures.AddRange(applied.Failures);
                summary.Notes.AddRange(applied.Notes);
            }

            return summary;
        }

        /// <summary>The first two identities that ask for different entities or predefined types; <c>null</c> = they agree.</summary>
        private static (Specification First, Specification Second)? Conflict(PluginContext context, IReadOnlyList<Specification> identities)
        {
            var actions = identities.Select(s => (Spec: s, Action: ClassificationAction.For(s, context.Schema))).ToList();
            static bool Differ(string? a, string? b) => a != null && b != null && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < actions.Count; i++)
            {
                for (int j = i + 1; j < actions.Count; j++)
                {
                    if (Differ(actions[i].Action.Entity, actions[j].Action.Entity)
                        || Differ(actions[i].Action.PredefinedType, actions[j].Action.PredefinedType)
                        || Differ(actions[i].Action.ObjectType, actions[j].Action.ObjectType))
                    {
                        return (actions[i].Spec, actions[j].Spec);
                    }
                }
            }

            return null;
        }

        /// <summary>What the row writes: the entity and predefined type, the identity and the codes that differ from the element.</summary>
        private static void Choose(PluginContext context, ClassificationRow row, string? entity, string? predefined, Specification? identity,
            IReadOnlyDictionary<string, string> codes)
        {
            string? current = row.CurrentEntity == null ? null : context.SchemaCatalog.Entity(row.CurrentEntity)?.Name ?? row.CurrentEntity;
            bool entityChanged = entity != null && (!string.Equals(entity, current, StringComparison.OrdinalIgnoreCase)
                                                    || (predefined ?? "") != (row.CurrentPredefined ?? ""));
            if (entityChanged) row.ChosenEntity = ClassificationAction.ForEntity(entity!, string.IsNullOrEmpty(predefined) ? null : predefined, context.Schema);

            if (identity != null && !row.Classifications.Any(s => s.Name == identity.Name))
            {
                var action = ClassificationAction.For(identity, context.Schema);
                if (action.NeedsPredefinedChoice && predefined != null && action.PredefinedTypeChoices!.Contains(predefined))
                {
                    action = action.WithPredefinedType(predefined);
                }

                row.Chosen = action;
            }

            foreach (var code in codes)
            {
                if (code.Value.Trim() != row.CodeText(code.Key)) row.ChosenCodes[code.Key] = code.Value.Trim();
            }
        }
    }
}
