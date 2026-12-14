using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Classification;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.Services
{
    /// <summary>A row of the Classification grid.</summary>
    public sealed class ClassificationRow
    {
        public ElementId Id { get; set; } = ElementId.InvalidElementId;
        public int Order { get; set; }
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string TypeName { get; set; } = "";

        /// <summary>A stair run: only its classification code goes out (see ModelReader.HasExportAs).</summary>
        public bool IsStairRun { get; set; }

        /// <summary>A stair run with an entity (an earlier version wrote it): it goes out twice, the Classification removes it.</summary>
        public bool RunWithEntity { get; set; }
        public string Level { get; set; } = "";
        public string? CurrentEntity { get; set; }
        public string? CurrentPredefined { get; set; }
        public EntityOrigin Origin { get; set; }
        public RecognitionResult? Recognition { get; set; }

        /// <summary>Specification chosen by identity (BIM PR EOI) and not applied yet.</summary>
        public ClassificationAction? Chosen { get; set; }

        /// <summary>Entity and predefined type chosen by themselves (a .ids whose specifications apply by entity), not applied yet.</summary>
        public ClassificationAction? ChosenEntity { get; set; }

        /// <summary>Classification codes typed per system (system → code), not applied yet.</summary>
        public Dictionary<string, string> ChosenCodes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Codes the element has, per system (read like the exporter: ClassificationCode parameters, "[System]code").</summary>
        public Dictionary<string, string> Codes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>What Apply writes: the choices together (see <see cref="ClassificationAction.Compose"/>).</summary>
        public ClassificationAction? Effective(IfcSchemaVersion schema) => ClassificationAction.Compose(Chosen, ChosenEntity, ChosenCodes, schema);

        /// <summary>The code of a system: the one typed, else the one in the model.</summary>
        public string CodeText(string system) =>
            ChosenCodes.TryGetValue(system, out string? typed) ? typed : Codes.TryGetValue(system, out string? current) ? current : "";

        public string ElementText => Name + " · " + Category + (TypeName.Length > 0 ? " · " + TypeName : "");

        public string SpecText
        {
            get
            {
                if (Chosen != null)
                {
                    return Chosen.Label + (Chosen.NeedsPredefinedChoice ? Tr.T(" (escolha o tipo predefinido)") : "");
                }

                if (Recognition == null)
                {
                    return "";
                }

                switch (Recognition.Status)
                {
                    case RecognitionStatus.Classified:
                    case RecognitionStatus.Multiple:
                        // a specification that applies by the entity alone (BIM PR LASTRO E BERCO: every proxy) is not a
                        // classification of the element: the column stays blank and the tooltip says it (user feedback)
                        var own = Classifications;
                        return own.Count == 0 ? "" : own.Count == 1 ? own[0].Name : own.Count + Tr.T(" fichas aplicáveis");
                    case RecognitionStatus.OrphanIdentity:
                        return Tr.T("(sem ficha: ") + Recognition.OrphanValue + ")";
                    default:
                        return "";
                }
            }
        }

        /// <summary>Text of the IFCEXPORTAS column.</summary>
        public string ExportAsText
        {
            get
            {
                string Current() => CurrentEntity == null
                    ? Tr.T("(vazio)")
                    : CurrentEntity + (CurrentPredefined != null ? " (" + CurrentPredefined + ")" : "");

                var chosen = Chosen?.Entity != null ? Chosen : ChosenEntity ?? Chosen;
                if (chosen == null)
                {
                    switch (Origin)
                    {
                        case EntityOrigin.Instance: return Current();
                        case EntityOrigin.Type: return Tr.T("(tipo) ") + Current();
                        case EntityOrigin.Inferred: return Tr.T("(inferido) ") + Current();
                        default: return Tr.T("(vazio)");
                    }
                }

                if (chosen.Entity == null)
                {
                    return chosen.Problems.Any(p => p == Tr.T("A ficha aceita mais de uma entidade: escolha a entidade à mão.")) ? Tr.T("(alternativa: escolha à mão)") : Tr.T("(ficha sem entity)");
                }

                string target = chosen.Entity + (chosen.PredefinedType != null ? " (" + (chosen.ObjectType ?? chosen.PredefinedType) + ")" : "");
                bool sameEntity = Origin == EntityOrigin.Instance && string.Equals(CurrentEntity, chosen.Entity, StringComparison.OrdinalIgnoreCase);
                if (sameEntity && (chosen.PredefinedType == null || CurrentPredefined == chosen.PredefinedType))
                {
                    return target + Tr.T(" (já)");
                }

                if (sameEntity)
                {
                    return Current() + " → " + chosen.PredefinedType;
                }

                return "→ " + target;
            }
        }

        public string ToolTip =>
            "ID " + Id.IdValue() + (Level.Length > 0 ? Tr.T(" · nível ") + Level : "")
            + (Classifications.Count > 1 ? "\n" + string.Join("\n", Classifications.Select(s => s.Name)) : "")
            + (ByEntity.Count > 0
                ? "\n" + Tr.T("No IFC, ") + string.Join(", ", ByEntity.Select(s => s.Name)) + Tr.T(" vale para todo ") + CurrentEntity
                  + Tr.T(" (a ficha não pede classificação): classifique o elemento com outra ficha para que ele saia com outra entidade, ")
                  + Tr.T("ou ele será conferido por ela.")
                : "")
            + (Chosen != null && Chosen.Problems.Count > 0 ? "\n" + string.Join("\n", Chosen.Problems) : "");

        /// <summary>Recognized specifications that classify the element (an identity such as the EOI, not only the entity).</summary>
        public IReadOnlyList<Specification> Classifications =>
            Recognition?.Specifications.Where(s => !ByEntityOnly(s)).ToList() ?? (IReadOnlyList<Specification>)Array.Empty<Specification>();

        /// <summary>Recognized specifications that apply by the entity alone (every element of the entity in the IFC).</summary>
        public IReadOnlyList<Specification> ByEntity =>
            Recognition?.Specifications.Where(ByEntityOnly).ToList() ?? (IReadOnlyList<Specification>)Array.Empty<Specification>();

        public bool HasSpec => Chosen != null || Classifications.Count > 0;

        /// <summary>
        /// The specification applies by the entity alone (no identity such as an EOI): nothing was written on the element, and
        /// it covers every element of the entity (e.g. BIM PR LASTRO E BERCO on every proxy).
        /// </summary>
        public static bool ByEntityOnly(Specification specification) =>
            specification.Applicability.Facets.Count > 0 && specification.Applicability.Facets.All(f => f is EntityFacet);
    }

    public sealed class ApplySummary
    {
        public int Applied { get; set; }
        public int Unchanged { get; set; }
        public List<string> Failures { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();

        public override string ToString() =>
            Tr.T("Aplicados: ") + Applied + Tr.T("\nSem alterações: ") + Unchanged + Tr.T("\nFalhas: ") + Failures.Count
            + (Failures.Count > 0 ? "\n\n" + string.Join("\n", Failures.Take(20)) : "")
            + (Notes.Count > 0 ? "\n\n" + string.Join("\n", Notes.Distinct().Take(10)) : "");
    }

    /// <summary>Builds the Classification grid and applies the chosen specifications.</summary>
    public static class ClassificationService
    {
        public static List<ClassificationRow> BuildRows(Document document, PluginContext context)
        {
            var model = ModelCache.Read(document, context);
            var recognizer = context.Recognizer;
            int order = 0;

            // no row for the building (Project Information): what a specification calls a building is not necessarily the
            // project (in the BIM PR protocol it is a massing study); it is in the Spatial Elements
            return ModelReader.ModelElements(document).Select(e => Row(document, e, model, recognizer, order++)).ToList();
        }

        /// <summary>The classification of one element (the Elements window): what it is now, the specifications recognized and its codes.</summary>
        public static ClassificationRow Row(Document document, PluginContext context, Element element) =>
            Row(document, element, ModelCache.Read(document, context), context.Recognizer, 0);

        private static ClassificationRow Row(Document document, Element element, ModelState model, Recognizer recognizer, int order)
        {
            var type = document.GetElement(element.GetTypeId()) as ElementType;
            var (entity, origin) = ModelReader.Entity(element, type);
            var state = model.Find(element.Id.IdValue().ToString());
            var row = new ClassificationRow
            {
                Id = element.Id,
                Order = order,
                Name = element.Name,
                Category = element.Category?.Name ?? "",
                TypeName = type?.Name ?? "",
                IsStairRun = element is Autodesk.Revit.DB.Architecture.StairsRun,
                RunWithEntity = element is Autodesk.Revit.DB.Architecture.StairsRun && ModelReader.HasExportAs(element),
                Level = (document.GetElement(element.LevelId) as Level)?.Name ?? "",
                CurrentEntity = entity,
                CurrentPredefined = ModelReader.Text(element, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE)
                                    ?? (type == null ? null : ModelReader.Text(type, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE_TYPE)),
                Origin = origin,
                Recognition = state == null ? null : recognizer.Recognize(state, model),
            };
            if (state != null)
            {
                foreach (var classification in state.Classifications)
                {
                    string system = classification.System ?? "";
                    if (!row.Codes.ContainsKey(system) && classification.Values.Count > 0)
                    {
                        row.Codes[system] = classification.Values[0];
                    }
                }
            }

            return row;
        }

        /// <summary>Writes, in a single transaction, every row with a chosen specification (not only the selection).</summary>
        public static ApplySummary Apply(Document document, PluginContext context, IReadOnlyList<ClassificationRow> rows, string parametersFile)
        {
            var summary = new ApplySummary();
            var effective = rows.Select(r => (Row: r, Action: r.Effective(context.Schema))).Where(x => x.Action != null)
                .ToDictionary(x => x.Row, x => x.Action!);
            // a stair run takes only a classification code (see ModelReader.HasExportAs): a specification or an entity is
            // refused with the reason
            foreach (var run in effective.Keys.Where(r => document.GetElement(r.Id) is Autodesk.Revit.DB.Architecture.StairsRun
                                                          && (r.Chosen != null || r.ChosenEntity != null)).ToList())
            {
                summary.Failures.Add(run.ElementText + ": " + Tr.T("o lance faz parte da escada: o exportador o escreve como IfcStairFlight só com o ")
                                     + Tr.T("código de classificação dele, sem os outros parâmetros, e uma entidade gravada nele o exporta duas vezes. ")
                                     + Tr.T("No lance, informe só o código."));
                effective.Remove(run);
            }

            var pending = effective.Keys.ToList();
            if (pending.Count == 0)
            {
                return summary;
            }

            var writer = new ParameterWriter(document, parametersFile);
            var categories = pending.Select(r => document.GetElement(r.Id)?.Category).Where(c => c != null).Cast<Category>()
                .GroupBy(c => c.Id.IdValue()).Select(g => g.First()).ToList();

            using var transaction = new Transaction(document, Tr.T("BIMinFormation: Classificação"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);
            var onType = EntityOnType(document, pending, effective, summary);

            // 1. identity parameters (and the fallback IfcObjectType), bound to the union of the batch categories
            ParameterRequest Identity(Core.Classification.IdentityWrite write) => IdentityRequest(context, write);

            foreach (var write in pending.SelectMany(r => effective[r].Properties).GroupBy(w => w.PropertySet + "/" + w.Property).Select(g => g.First()))
            {
                writer.Ensure(Identity(write), categories);
            }

            // the exporter drops some predefined values (IFC 4.3 door BOOM_BARRIER, TURNSTILE): written as USERDEFINED by name
            foreach (var row in pending.Where(r => ModelReader.DropsPredefinedValue(effective[r].Entity, effective[r].PredefinedType,
                         document.GetElement(r.Id) is FamilyInstance)).ToList())
            {
                summary.Notes.Add(row.ElementText + ": " + Tr.T("o exportador do Revit não escreve ") + effective[row].PredefinedType
                                  + Tr.T(" (valor do IFC 4.3); gravado como USERDEFINED com esse nome, que o IDS aceita."));
                effective[row] = effective[row].AsUserDefined();
            }

            // a basic wall in Revit 2027: STANDARD goes out NOTDEFINED; USERDEFINED with the name on the type reaches the IDS
            foreach (var row in pending.Where(r => ModelReader.DropsBasicWallStandard(document.GetElement(r.Id), effective[r].PredefinedType)).ToList())
            {
                summary.Notes.Add(row.ElementText + ": " + Tr.T("o exportador do Revit 2027 não escreve STANDARD numa parede básica; ")
                                  + Tr.T("gravado como USERDEFINED com esse nome no tipo, que o IDS lê como STANDARD."));
                effective[row] = effective[row].AsUserDefined();
            }

            if (pending.Any(r => effective[r].ObjectType != null))
            {
                writer.Ensure(Overrides.Request("IfcObjectType"), categories);
            }

            if (pending.Any(r => effective[r].ElementType != null && ModelReader.NameOnType(document.GetElement(r.Id))))
            {
                writer.Ensure(Overrides.TypeRequest("IfcElementType"), categories);
            }

            foreach (string attribute in pending.SelectMany(r => effective[r].Attributes.Keys).Distinct())
            {
                if (AttributePaths.OverrideParameter(attribute) is { } parameter)
                {
                    writer.Ensure(Overrides.Request(parameter), categories);
                }
            }

            if (pending.Any(r => effective[r].ClassificationCodes.Count > 0))
            {
                writer.Ensure(Overrides.Request("ClassificationCode"), categories);
            }

            // 2. entity, predefined type and identity, element by element
            foreach (var row in pending)
            {
                var element = document.GetElement(row.Id);
                if (element == null)
                {
                    summary.Failures.Add(row.Id.IdValue() + Tr.T(": elemento não existe mais"));
                    continue;
                }

                var action = effective[row];
                if (onType.Refused.Contains(row.Id.IdValue())) continue;
                if (!action.CanApply || action.NeedsPredefinedChoice)
                {
                    summary.Failures.Add(row.ElementText + ": " + (action.NeedsPredefinedChoice
                        ? Tr.T("escolha o tipo predefinido da ficha")
                        : string.Join(" ", action.Problems)));
                    continue;
                }

                // USERDEFINED on a family instance (or a basic wall in 2027): the IDS reads the name from the type (IfcElementType
                // of the Revit type, shared by every element of the type), so a type that already carries another name cannot take this one
                var elementType = action.ElementType != null && ModelReader.NameOnType(element) ? document.GetElement(element.GetTypeId()) as ElementType : null;
                string? typeName = elementType?.LookupParameter("IfcElementType")?.AsString();
                if (elementType != null && !string.IsNullOrEmpty(typeName) && typeName != action.ElementType)
                {
                    summary.Failures.Add(row.ElementText + ": " + Tr.T("o tipo \"") + elementType.Name + Tr.T("\" já tem IfcElementType = ") + typeName
                                         + Tr.T(" (outro elemento desse tipo); duplique o tipo para usar ") + action.ElementType + ".");
                    continue;
                }

                try
                {
                    int changes = writer.Apply(element, action, Identity, onType.Types.Contains(row.Id.IdValue()));
                    if (elementType != null && typeName != action.ElementType)
                    {
                        changes += writer.Set(elementType, Overrides.TypeRequest("IfcElementType"), action.ElementType!);
                        summary.Notes.Add(row.ElementText + ": " + Tr.T("IfcElementType = ") + action.ElementType + Tr.T(" no tipo \"") + elementType.Name
                                          + Tr.T("\" (o nome do tipo no IFC; vale para todos os elementos desse tipo)."));
                    }

                    if (changes > 0) summary.Applied++; else summary.Unchanged++;

                    // what the exporter will not do with this element, said now instead of only in the IFC check
                    var type = document.GetElement(element.GetTypeId()) as ElementType;
                    if (action.PredefinedType != null && action.Entity != null && ModelReader.DropsPredefinedType(type, action.Entity, context.SchemaCatalog))
                    {
                        summary.Notes.Add(row.ElementText + ": " + Tr.T("o exportador do Revit não escreve o tipo predefinido de ") + action.Entity
                                          + Tr.T(" num elemento sem tipo (forma genérica); use uma família com tipo."));
                    }

                    string? exported = action.Entity == null ? null : ModelReader.ExportedEntity(action.Entity, context.SchemaCatalog);
                    if (exported != null && !string.Equals(exported, action.Entity, StringComparison.OrdinalIgnoreCase))
                    {
                        summary.Notes.Add(row.ElementText + ": " + Tr.T("o exportador do Revit escreve ") + action.Entity + Tr.T(" como ") + exported + ".");
                    }

                    if (ModelReader.FailsExport(element, action.Entity))
                    {
                        summary.Notes.Add(row.ElementText + ": " + Tr.T("o exportador do Revit não exporta IfcRamp de um elemento que não é rampa do Revit (o elemento fica fora do IFC)."));
                    }
                }
                catch (Exception ex)
                {
                    summary.Failures.Add(row.ElementText + ": " + ex.Message);
                }
            }

            // the applied specification joins the specifications in use (if the list was computed): the mapping now covers it
            var inUse = context.Profile.SpecificationsInUse;
            var added = pending.Select(r => effective[r].Specification?.Name).Where(n => n != null && inUse != null && !inUse.Contains(n)).Cast<string>().Distinct().ToList();
            if (summary.Applied > 0 && added.Count > 0)
            {
                var profile = Core.Profile.ProjectProfile.FromJson(context.Profile.ToJson());
                profile.SpecificationsInUse!.AddRange(added);
                ProfileStorage.Save(document, profile);
            }

            if (summary.Applied > 0)
            {
                string? undone = TransactionResult.Commit(transaction, watch);
                if (undone != null)
                {
                    summary.Failures.Insert(0, undone);
                    summary.Unchanged += summary.Applied;
                    summary.Applied = 0;
                }
            }
            else
            {
                transaction.RollBack();
            }

            return summary;
        }

        /// <summary>
        /// Elements of a model group whose entity or predefined type has to change: Revit only changes IfcExportAs and the
        /// predefined type of a grouped element in Edit Group (the parameters do not vary by group instance; outside it the
        /// whole Classification was undone, measured with the Snowdon Towers sample). They go on the element type instead
        /// (the exporter reads the type when the element has no value of its own), when every element of the type gets the
        /// same entity in this Apply or has its own value; otherwise the element is refused with the reason.
        /// </summary>
        private static (HashSet<long> Types, HashSet<long> Refused) EntityOnType(Document document, IReadOnlyList<ClassificationRow> pending,
            IReadOnlyDictionary<ClassificationRow, ClassificationAction> effective, ApplySummary summary)
        {
            var types = new HashSet<long>();
            var refused = new HashSet<long>();
            Dictionary<long, List<Element>>? byType = null;
            var chosen = pending.ToDictionary(r => r.Id.IdValue(), r => effective[r]);
            foreach (var row in pending)
            {
                var element = document.GetElement(row.Id);
                var action = effective[row];
                if (element == null || !action.CanApply || action.NeedsPredefinedChoice) continue;
                string? exportAs = ModelReader.Text(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS);
                string? predefined = ModelReader.Text(element, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE);
                bool changes = (action.ExportAs != null && exportAs != action.ExportAs)
                               || (action.PredefinedType != null && predefined != action.PredefinedType);
                if (!changes || !ParameterWriter.FixedInGroup(element, element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS))) continue;

                string group = document.GetElement(element.GroupId)?.Name ?? "";
                var type = document.GetElement(element.GetTypeId()) as ElementType;
                if (exportAs != null || predefined != null || type == null)
                {
                    refused.Add(row.Id.IdValue());
                    summary.Failures.Add(row.ElementText + ": " + Tr.T("elemento do grupo ") + group
                                         + Tr.T(" com IfcExportAs próprio; o Revit só o muda em Editar grupo (vale para todas as cópias)."));
                    continue;
                }

                if (byType == null)
                {
                    // the elements the plugin lists (the others do not go out in the IFC, so the type entity does not matter there)
                    byType = ModelReader.ModelElements(document)
                        .Where(e => e.GetTypeId() != ElementId.InvalidElementId)
                        .GroupBy(e => e.GetTypeId().IdValue()).ToDictionary(g => g.Key, g => g.ToList());
                }

                // every element of the type: the same entity in this Apply, or a value of its own (the type does not reach it)
                var others = byType.TryGetValue(type.Id.IdValue(), out var list) ? list : new List<Element>();
                var different = others.Where(o => !(chosen.TryGetValue(o.Id.IdValue(), out var other)
                                                     && other.ExportAs == action.ExportAs && other.PredefinedType == action.PredefinedType)
                                                  && ModelReader.Text(o, BuiltInParameter.IFC_EXPORT_ELEMENT_AS) == null).ToList();
                if (different.Count > 0)
                {
                    refused.Add(row.Id.IdValue());
                    summary.Failures.Add(row.ElementText + ": " + Tr.T("elemento do grupo ") + group + Tr.T("; o Revit só muda a entidade dele em ")
                                         + Tr.T("Editar grupo, e gravá-la no tipo \"") + type.Name + Tr.T("\" mudaria também ") + different.Count
                                         + Tr.T(" elemento(s) desse tipo com outra classificação. Classifique todos os elementos do tipo juntos, ou use Editar grupo."));
                    continue;
                }

                types.Add(row.Id.IdValue());
            }

            if (types.Count > 0)
            {
                summary.Notes.Add(types.Count + Tr.T(" elemento(s) de grupos de modelo: a entidade e o tipo predefinido foram gravados no tipo ")
                                  + Tr.T("(o Revit só muda a instância em Editar grupo); valem para todos os elementos desse tipo."));
            }

            return (types, refused);
        }

        /// <summary>Plugin parameter of an identity property (the name the mapping gives it, found by GUID).</summary>
        private static ParameterRequest IdentityRequest(PluginContext context, Core.Classification.IdentityWrite write)
        {
            var dataType = DataTypeMap.Resolve(write.DataType ?? "IFCLABEL", context.Exporter);
            string name = context.Mapping.NameFor(write.PropertySet, write.Property, dataType.PropertyType ?? "Label", ParameterScope.Instance);
            return ParameterRequest.For(write.PropertySet, write.Property, dataType, false, name: name);
        }

        /// <summary>
        /// Removes the Classification of the rows: for every specification recognized on the element, clears what applying it
        /// writes (identity, entity, predefined type, object type, attribute overrides, classification code), where the element
        /// still has that value. Values filled in later (Fill In Parameters) stay. A single transaction.
        /// </summary>
        public static ApplySummary Remove(Document document, PluginContext context, IReadOnlyList<ClassificationRow> rows, string parametersFile) =>
            Remove(document, context, rows, parametersFile, null);

        /// <param name="changed">Receives the ids of the elements changed (none when the transaction was undone).</param>
        private static ApplySummary Remove(Document document, PluginContext context, IReadOnlyList<ClassificationRow> rows, string parametersFile,
            HashSet<long>? changed)
        {
            var summary = new ApplySummary();
            var writer = new ParameterWriter(document, parametersFile);
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: Remover classificação"));
            transaction.Start();
            void Changed(ClassificationRow row)
            {
                summary.Applied++;
                changed?.Add(row.Id.IdValue());
            }

            var watch = TransactionResult.Watch(transaction);
            foreach (var row in rows)
            {
                var element = document.GetElement(row.Id);
                var specifications = row.Recognition?.Specifications ?? (IReadOnlyList<Specification>)Array.Empty<Specification>();
                int cleared = element == null ? 0 : ClearRun(element);
                if (element == null || specifications.Count == 0)
                {
                    if (cleared > 0) Changed(row);
                    else summary.Unchanged++;
                    continue;
                }

                if (specifications.All(ClassificationRow.ByEntityOnly))
                {
                    if (cleared > 0)
                    {
                        // a stair run whose entity was cleared (a specification by entity alone, e.g. every proxy, still saw it)
                        Changed(row);
                        continue;
                    }

                    summary.Unchanged++;
                    summary.Notes.Add(row.ElementText + ": " + Tr.T("a ficha vale para toda a entidade (") + row.CurrentEntity
                                      + Tr.T("); nada foi gravado no elemento. Para tirá-lo da ficha, mude a entidade (IfcExportAs)."));
                    continue;
                }

                try
                {
                    int changes = cleared;
                    foreach (var action in specifications.SelectMany(s => Variants(ClassificationAction.For(s, context.Schema))))
                    {
                        changes += writer.Clear(element, action, w => IdentityRequest(context, w));
                    }

                    if (changes > 0) Changed(row); else summary.Unchanged++;
                }
                catch (Exception ex)
                {
                    summary.Failures.Add(row.ElementText + ": " + ex.Message);
                }
            }

            if (summary.Applied > 0)
            {
                string? undone = TransactionResult.Commit(transaction, watch);
                if (undone != null)
                {
                    summary.Failures.Insert(0, undone);
                    summary.Unchanged += summary.Applied;
                    summary.Applied = 0;
                    changed?.Clear();
                }
            }
            else
            {
                transaction.RollBack();
            }

            return summary;
        }

        /// <summary>
        /// A stair run takes no classification (see ModelReader.HasExportAs): its entity and predefined type go away, whatever
        /// they are, so the run goes out only as part of its stair. Returns how many parameters were cleared.
        /// </summary>
        private static int ClearRun(Element element)
        {
            if (!(element is Autodesk.Revit.DB.Architecture.StairsRun)) return 0;
            int cleared = 0;
            // the run type is used only by runs: its entity goes too (written there for runs in model groups)
            var type = element.Document.GetElement(element.GetTypeId());
            foreach (var (owner, id) in new[]
                     {
                         (element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS), (element, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE),
                         (type, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS), (type, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE_TYPE),
                     })
            {
                var parameter = owner?.get_Parameter(id);
                if (parameter == null || parameter.IsReadOnly || string.IsNullOrEmpty(parameter.AsString())) continue;
                parameter.Set(string.Empty);
                cleared++;
            }

            return cleared;
        }

        /// <summary>
        /// The action and, when the specification lets the user pick the predefined type, one action per choice; each also as
        /// USERDEFINED by name (how a value the exporter drops was written).
        /// </summary>
        private static IEnumerable<ClassificationAction> Variants(ClassificationAction action)
        {
            var all = new List<ClassificationAction> { action };
            if (action.PredefinedType == null && action.PredefinedTypeChoices != null)
            {
                all.AddRange(action.PredefinedTypeChoices.Select(action.WithPredefinedType));
            }

            return all.Concat(all.Select(a => a.AsUserDefined()).Where(a => !ReferenceEquals(a, action) && a.PredefinedType == "USERDEFINED"));
        }

        /// <summary>
        /// Clears parts of the classification of an element, whatever wrote them (report of 10/12/2026: an entity, predefined
        /// type or code emptied in the Elements window stayed in the model): the entity (IfcExportAs) and predefined type of the
        /// instance, and the ClassificationCode parameter that holds each system given ("" = the code without system).
        /// <paramref name="codes"/> gives the system and the code shown. To be called inside a transaction. Returns how many
        /// parameters were cleared; what an element of a model group cannot change goes to <paramref name="failures"/>.
        /// </summary>
        internal static int ClearParts(Element element, bool entity, bool predefined, IEnumerable<(string System, string Code)> codes,
            List<string> failures)
        {
            int cleared = 0;
            void Clear(Parameter? parameter)
            {
                if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String || string.IsNullOrEmpty(parameter.AsString())) return;
                if (ParameterWriter.FixedInGroup(element, parameter))
                {
                    failures.Add(Tr.T("elemento de grupo: o Revit só muda ") + parameter.Definition.Name + Tr.T(" em Editar grupo (vale para todas as cópias)"));
                    return;
                }

                parameter.Set("");
                cleared++;
            }

            if (entity) Clear(element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS));
            if (predefined) Clear(element.get_Parameter(BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE));
            var slots = new[] { "ClassificationCode" }.Concat(Enumerable.Range(2, 9).Select(i => "ClassificationCode(" + i + ")")).ToList();
            foreach (var (system, code) in codes)
            {
                string prefix = system.Length == 0 ? "" : "[" + system + "]";
                foreach (string slot in slots)
                {
                    var parameter = element.LookupParameter(slot);
                    string value = parameter?.AsString() ?? "";
                    if (value.Length == 0) continue;
                    if (prefix.Length > 0 ? value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) : value == code)
                    {
                        Clear(parameter);
                    }
                }
            }

            return cleared;
        }

        /// <summary>
        /// Clears the property that decides an identity specification (e.g. MaisEngBIM.Sistema_Construtivo) in the plugin
        /// parameter where the Classification writes it. To be called inside a transaction. Returns 1 when it was cleared.
        /// </summary>
        internal static int ClearIdentity(PluginContext context, Element element, string propertySet, string property, IEnumerable<Specification> specifications)
        {
            var write = specifications.SelectMany(s => ClassificationAction.For(s, context.Schema).Properties)
                .FirstOrDefault(w => w.PropertySet == propertySet && w.Property == property);
            var request = write == null ? null : IdentityRequest(context, write);
            var parameter = request == null
                ? element.LookupParameter(propertySet + "." + property)
                : element.get_Parameter(request.Guid) ?? element.LookupParameter(request.Name);
            if (parameter == null || parameter.IsReadOnly) return 0;
            if (parameter.StorageType == StorageType.String)
            {
                if (string.IsNullOrEmpty(parameter.AsString())) return 0;
                parameter.Set("");
                return 1;
            }

            // an integer, real or yes/no identity (I.13 R2-14: only text was cleared)
            if (!parameter.HasValue) return 0;
            return parameter.ClearValue() ? 1 : 0;
        }

        /// <summary>
        /// "Clear classification" of the Elements window (report of 10/12/2026): what the specifications recognized wrote
        /// (<see cref="Remove"/>), and the entity, predefined type and classification codes of the instance, whatever wrote
        /// them. One undo step.
        /// </summary>
        public static ApplySummary ClearAll(Document document, PluginContext context, IReadOnlyList<ClassificationRow> rows, string parametersFile)
        {
            using var group = new TransactionGroup(document, Tr.T("BIMinFormation: Limpar classificação"));
            group.Start();
            // each element counted once, whichever transaction cleared it; nothing from one that was undone (I.13 R2-14)
            var changed = new HashSet<long>();
            var summary = Remove(document, context, rows, parametersFile, changed);
            using (var transaction = new Transaction(document, Tr.T("BIMinFormation: Limpar classificação")))
            {
                transaction.Start();
                var watch = TransactionResult.Watch(transaction);
                var second = new HashSet<long>();
                foreach (var row in rows)
                {
                    var element = document.GetElement(row.Id);
                    if (element == null) continue;
                    var failures = new List<string>();
                    if (ClearParts(element, true, true, row.Codes.Select(c => (c.Key, c.Value)), failures) > 0) second.Add(row.Id.IdValue());
                    summary.Failures.AddRange(failures.Distinct().Select(f => row.ElementText + ": " + f));
                }

                if (second.Count > 0)
                {
                    string? undone = TransactionResult.Commit(transaction, watch);
                    if (undone != null) summary.Failures.Insert(0, undone);
                    else changed.UnionWith(second);
                }
                else
                {
                    transaction.RollBack();
                }
            }

            summary.Applied = changed.Count;
            summary.Unchanged = Math.Max(0, rows.Count - changed.Count);
            group.Assimilate();
            return summary;
        }
    }

    /// <summary>Exporter override parameters (text), with a deterministic GUID.</summary>
    public static class Overrides
    {
        public static ParameterRequest Request(string name) =>
            new ParameterRequest(name, SpecTypeId.String.Text,
                Core.Fill.ParameterGuid.Create(Core.Fill.ParameterGuid.Namespace, "override:" + name), false);

        /// <summary>Override parameter that is a length (<c>spec=length</c>, e.g. <c>IfcElevationWithFlooring</c>).</summary>
        public static ParameterRequest LengthRequest(string name) =>
            new ParameterRequest(name, SpecTypeId.Length,
                Core.Fill.ParameterGuid.Create(Core.Fill.ParameterGuid.Namespace, "override:" + name), false);

        /// <summary>
        /// A standard Pset parameter: the one Revit installs (Autodesk GUID) or, when Revit does not install it, the one the
        /// exporter's own definition reads, with the type of its <c>PropertyType</c> (plan I.19 Z4); <c>null</c> = neither.
        /// </summary>
        public static ParameterRequest? StandardRequest(string name, StandardParameter? definition, ExporterCatalog exporter)
        {
            if (PluginContext.Installed.Request(name) is { } installed) return installed;
            if (definition?.ExporterPropertyType == null) return null;
            var type = DataTypeMap.Resolve(definition.ExporterPropertyType, exporter);
            return type.IsSupported
                ? ParameterRequest.For(definition.PropertySet, definition.Property, type, name.EndsWith("[Type]", StringComparison.Ordinal), name: name)
                : null;
        }

        /// <summary>Override parameter of the type (e.g. <c>IfcElementType</c>, the name of the IFC type object).</summary>
        public static ParameterRequest TypeRequest(string name) =>
            new ParameterRequest(name, SpecTypeId.String.Text,
                Core.Fill.ParameterGuid.Create(Core.Fill.ParameterGuid.Namespace, "override:" + name + "[Type]"), true);
    }
}
