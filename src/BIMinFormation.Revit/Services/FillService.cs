using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Classification;
using BIMinFormation.Core.Fill;
using BIMinFormation.Core.Prevalidation;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.Services
{
    /// <summary>A requirement of an element in the Fill In Parameters property grid.</summary>
    public sealed class FillCellModel
    {
        public ElementId ElementId { get; set; } = ElementId.InvalidElementId;
        public PlannedRequirement Requirement { get; set; } = null!;
        public OriginResult Origin { get; set; } = null!;

        /// <summary>Requirement key (e.g. <c>property:BIMPR/Tipo</c>).</summary>
        public string Key => Requirement.Key;

        public string Label => Requirement.Kind == FacetKind.Property
            ? Requirement.PropertySet + " / " + Requirement.Name
            : Requirement.Kind == FacetKind.Classification
                ? Tr.T("Classificação") + " / " + (Requirement.Name ?? Tr.T("qualquer sistema"))
                : Requirement.Name ?? Requirement.Key;

        /// <summary>Official Portuguese definition of an IFC property (bSDD), or <c>null</c>.</summary>
        public string? Definition => Requirement.Kind == FacetKind.Property
            ? BsddNames.Definition(Requirement.PropertySet, Requirement.Name, Uri)
            : null;

        /// <summary>The bSDD uri of the requirement: any of the specifications joined in it may declare it.</summary>
        private string? Uri => Requirement.Facets.Select(f => f.Uri).FirstOrDefault(u => u != null);

        /// <summary>
        /// Classification required by the IDS: the system (<c>null</c> = any) written with the code in the exporter format,
        /// <c>[System]Code</c>, in the <c>ClassificationCode</c> parameter.
        /// </summary>
        public string? ClassificationSystem { get; set; }

        /// <summary>
        /// The classification code is typed here: Project Information (project, building, site) has no row in the
        /// Classification, where the codes of the elements are chosen.
        /// </summary>
        public bool CodeInFill { get; set; }

        public string Specs => string.Join(", ", Requirement.Sources.Select(s => s.Name).Distinct());

        public StateValue? ModelValue { get; set; }

        /// <summary>Typed value (or proposed by the .ids); <c>null</c> = not edited.</summary>
        public string? Typed { get; set; }

        /// <summary>
        /// The user emptied a value the model has (plan, I.15 U1): Apply clears the parameter. An empty <see cref="Typed"/>
        /// alone means "nothing typed" in the fill flows, so the clear is asked apart.
        /// </summary>
        public bool ClearRequested { get; set; }

        /// <summary>The typed value came from the .ids itself (single value): "automatic" status.</summary>
        public bool FromIds { get; set; }

        /// <summary>Parameter that receives the value, and whether it is on the type.</summary>
        public string? Parameter { get; set; }

        /// <summary>
        /// Revit field that receives the value instead of a parameter by name: IfcProject Name, LongName and Phase come from
        /// Project Information (a <c>builtin</c> line of <see cref="AttributePaths"/>); <c>null</c> otherwise.
        /// </summary>
        public BuiltInParameter? BuiltIn { get; set; }

        /// <summary>
        /// The override parameter is a length (<c>spec=length</c> of the paths file, e.g. IfcElevationWithFlooring): created as
        /// a length and written in metres, converted to Revit units (report of 10/12/2026).
        /// </summary>
        public bool LengthOverride { get; set; }

        public bool OnType { get; set; }

        public string? Conflict { get; set; }

        /// <summary>The value must be greater than zero: positive measure in the IDS or in the standard Pset template.</summary>
        public bool Positive { get; set; }

        /// <summary>
        /// Quantity: the exporter calculates it when no value is given. Not the weights (it does not calculate them), nor a
        /// quantity missing for this element in the last IFC check: those are values to fill in.
        /// </summary>
        public bool ExporterCalculates { get; set; } = true;

        /// <summary>The exporter calculates the quantity by the static rule (only the last IFC check says otherwise).</summary>
        public bool ExporterCalculatesByRule { get; set; } = true;

        /// <summary>
        /// This Revit takes a quantity value given in the <c>Qto_</c> parameter to the IFC (only 2027, see
        /// <see cref="ValueOrigins.AcceptsQuantityValues"/>); before, quantities stay with the exporter.
        /// </summary>
        public bool QuantityValuesAccepted { get; set; } = true;

        /// <summary>Quantity value the exporter wrote in the last IFC check (pre-validation), as text in SI units.</summary>
        public string? ExporterValue { get; set; }

        /// <summary>
        /// The user chose to give a value to a quantity the exporter calculates (replaces the calculation). A quantity the
        /// exporter calculates is locked by default.
        /// </summary>
        public bool Unlocked { get; set; }

        /// <summary>
        /// The exporter does not write this standard set for the entity and predefined type of the element (see
        /// <see cref="ModelReader.PsetApplies"/>): no value gets to the IFC.
        /// </summary>
        public string? NotWritten { get; set; }

        /// <summary>
        /// Standard property the exporter writes by itself when the parameter is empty (see
        /// <see cref="ValueOrigins.CalculatedStandard"/>): where it takes the value; <c>null</c> = not calculated.
        /// </summary>
        public string? CalculatedBy { get; set; }

        /// <summary>
        /// Name or Tag the exporter writes when the IfcName/IfcTag parameter is empty ("Family:Type:Id"); the cell is
        /// automatic when it meets what the specification asks.
        /// </summary>
        public string? ExporterWrites { get; set; }

        /// <summary>
        /// The exporter's Name or Tag meets the specification: the cell is locked like a quantity the exporter calculates
        /// (feedback of 08/12/2026); a double click unlocks it to give another value (IfcName/IfcTag).
        /// </summary>
        public bool LockedAttribute => ExporterWrites != null && !Unlocked && Typed == null && (ModelValue == null || ModelValue.IsEmpty)
                                       && Requirement.Cardinality != FacetCardinality.Prohibited && ExporterFits;

        private bool ExporterFits =>
            FillCell.Evaluate(Requirement, Origin.Origin, ExporterWritesValue ?? StateValue.Of(ExporterWrites!), null, DataType, Choices, Positive).Status == CellStatus.Ok;

        /// <summary>The typed value of <see cref="ExporterWrites"/> when it is not a text (the IsExternal the exporter calculates).</summary>
        public StateValue? ExporterWritesValue { get; set; }

        /// <summary>
        /// The element is in a model group and the parameter cannot vary by group instance (length, angle, number, integer,
        /// yes/no): Revit only changes it in Edit Group. The reason; <c>null</c> = writable.
        /// </summary>
        public string? GroupLocked { get; set; }

        /// <summary>Revit spec of the parameter that receives a number: shows the value in the project units too.</summary>
        public ForgeTypeId? Spec { get; set; }

        /// <summary>Why the plugin could not calculate the linked value (e.g. a material without density for the weight).</summary>
        public string? LinkProblem { get; set; }

        /// <summary>Linked to the weight the plugin calculates (volume × density).</summary>
        public bool WeightLink => Link?.Parameter == BIMinFormation.Core.Profile.ParameterMapping.DerivedWeight;

        /// <summary>Quantity the exporter calculates, still without a value and not unlocked: the grid does not edit it.</summary>
        public bool LockedQuantity => Origin.Origin == ValueOrigin.ExporterQuantity && Conflict == null && Parameter != null && !IsWritable;

        /// <summary>Profile link for the property on this entity.</summary>
        public BIMinFormation.Core.Profile.ParameterMapping? Link { get; set; }

        /// <summary>
        /// The property can take a link (I.14 R3-03, one rule for the window and for the reading): a set of the user, a
        /// standard set with an installed parameter, or a quantity where the value given reaches the IFC. Elsewhere a link
        /// would be saved in the profile and never read.
        /// </summary>
        public bool AcceptsLink { get; set; }

        /// <summary>
        /// Revit parameter whose value the plugin copies to its own parameter (Revit 2027: the exporter would read a linked
        /// parameter on every entity of the set, see <see cref="ExportMapping"/>); <c>null</c> = not a copied link.
        /// </summary>
        public string? CopyFrom { get; set; }

        /// <summary>The value comes from a Revit parameter: the plugin does not write it, the exporter reads it.</summary>
        public bool Linked => Link != null && !Link.IsDerived && CopyFrom == null;

        /// <summary>
        /// The value is calculated by the plugin (the element material, or the copy of a linked parameter) and written to the
        /// plugin parameter on every Apply and Export.
        /// </summary>
        public bool Derived => Link != null && (Link.IsDerived || CopyFrom != null);

        public bool IsWritable => Conflict == null && NotWritten == null && GroupLocked == null && Parameter != null && !Linked && !LockedAttribute
            && (Origin.Origin == ValueOrigin.CustomParameter || Origin.Origin == ValueOrigin.StandardParameter
                || Origin.Origin == ValueOrigin.AttributeOverride || Origin.Origin == ValueOrigin.ClassificationCode && CodeInFill
                || Origin.Origin == ValueOrigin.ExporterQuantity && QuantityValuesAccepted
                && (!ExporterCalculates || Unlocked || Link != null || (ModelValue != null && !ModelValue.IsEmpty)));

        public CellResult Evaluate()
        {
            var result = NotWritten != null ? new CellResult(CellStatus.NotExportable, NotWritten)
                // empty, the exporter writes it from the model (in a model group too): nothing pending; a value asked by the
                // .ids is checked in the IFC (the plugin does not know the one the exporter calculates)
                : CalculatedBy != null && Conflict == null && !Linked && Typed == null && (ModelValue == null || ModelValue.IsEmpty)
                  && Requirement.Cardinality != FacetCardinality.Prohibited
                ? (Requirement.Values.Count == 0
                    ? new CellResult(CellStatus.Automatic, CalculatedBy)
                    : new CellResult(CellStatus.Manual, CalculatedBy + Tr.T("; confira o valor no IFC")))
                // Name and Tag: the exporter always writes one; pending only when it does not meet the specification
                : ExporterWrites != null && Typed == null && (ModelValue == null || ModelValue.IsEmpty)
                  && Requirement.Cardinality != FacetCardinality.Prohibited
                ? (ExporterFits
                    ? new CellResult(CellStatus.Automatic, Tr.T("o exportador escreve: ") + LogicalText.Shown(ExporterWrites))
                    // in a model group the value cannot be written here: the reason of the group instead of "informe o valor"
                    : new CellResult(CellStatus.Pending, Tr.T("o exportador escreve ") + LogicalText.Shown(ExporterWrites)
                        + (GroupLocked != null ? Tr.T(", fora do que a ficha pede; ") + GroupLocked : Tr.T(", fora do que a ficha pede: informe o valor"))))
                : GroupLocked != null && Conflict == null && !Linked && (ModelValue == null || ModelValue.IsEmpty)
                ? new CellResult(Requirement.Cardinality == FacetCardinality.Optional ? CellStatus.Optional : CellStatus.Pending, GroupLocked)
                : GroupLocked != null && Conflict == null && !Linked
                ? FillCell.Evaluate(Requirement, Origin.Origin, ModelValue, null, DataType, Choices, Positive)
                : Conflict != null
                ? new CellResult(CellStatus.Invalid, Tr.T("conflito entre fichas: ") + Conflict)
                : Linked
                    ? FillCell.Evaluate(Requirement, Origin.Origin, ModelValue, null, DataType, Choices, Positive)
                // the classification code is what the element is: chosen in the Classification (one column per system)
                : Origin.Origin == ValueOrigin.ClassificationCode && !CodeInFill
                    ? (ModelValue == null || ModelValue.IsEmpty
                        ? new CellResult(CellStatus.Pending, Tr.T("defina o código na Classificação, no alto da janela Elementos (") + (ClassificationSystem ?? Tr.T("do sistema")) + ")")
                        : FillCell.Evaluate(Requirement, Origin.Origin, ModelValue, null, DataType, Choices, Positive))
                : !IsWritable && Origin.Origin != ValueOrigin.ExporterQuantity && Origin.Origin != ValueOrigin.NotExportable
                    ? new CellResult(CellStatus.Manual, Origin.Detail)
                    : FillCell.Evaluate(Requirement, Origin.Origin, ModelValue, Typed, DataType, Choices, Positive, ExporterCalculates);
            if (result.Status == CellStatus.Automatic && Origin.Origin == ValueOrigin.ExporterQuantity && ExporterValue != null)
            {
                result = new CellResult(CellStatus.Automatic, Tr.T("calculado pelo exportador; na última conferência no IFC: ") + ExporterValue);
            }
            else if (result.Status == CellStatus.Pending && Origin.Origin == ValueOrigin.ExporterQuantity && !QuantityValuesAccepted)
            {
                result = new CellResult(CellStatus.NotExportable, Origin.Detail);
            }
            else if (result.Status == CellStatus.Pending && LinkProblem != null && GroupLocked == null)
            {
                result = new CellResult(CellStatus.Pending, LinkProblem);
            }
            else if (result.Status == CellStatus.Pending && Origin.Origin == ValueOrigin.ExporterQuantity && GroupLocked == null)
            {
                result = new CellResult(CellStatus.Pending, ExporterCalculatesByRule
                    ? Tr.T("não saiu no IFC da última conferência: vincule ou informe")
                    : (ValueOrigins.NotCalculatedReason(Requirement.PropertySet ?? "", Requirement.Name ?? "", Requirement.DataType ?? DataType)
                       ?? Tr.T("o exportador do Revit não calcula esta quantidade")) + Tr.T(": vincule ou informe"));
            }

            // number in the IDS (e.g. IFCCOUNTMEASURE) written to an integer Revit parameter (Pset_DoorWindowGlazingType.GlassLayers):
            // only integers are written
            if (result.Status == CellStatus.Changed && IntegerTarget && Typed != null
                && !long.TryParse(Typed.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return new CellResult(CellStatus.Invalid, Tr.T("o parâmetro do Revit aceita só número inteiro"));
            }

            return result;
        }

        /// <summary>The parameter that receives the value stores integers (installed standard, or plugin parameter of integer type).</summary>
        public bool IntegerTarget =>
            Origin.Origin == ValueOrigin.StandardParameter ? Origin.Parameter?.RevitDataType == "INTEGER"
            : Origin.Origin == ValueOrigin.CustomParameter && Origin.DataType?.RevitSpec == "Int.Integer";

        /// <summary>
        /// Values accepted in the grid: the IDS ones or, for an enumerated standard property (e.g. Pset_WallCommon.Status),
        /// the schema enumeration, the only ones the exporter writes (filtered by the IDS ones, if any).
        /// </summary>
        public IReadOnlyList<string>? Choices { get; set; }

        /// <summary>Material link: all the materials of the element (first) and each one of them, for the user to pick.</summary>
        public IReadOnlyList<string>? MaterialOptions { get; set; }

        /// <summary>
        /// IFC type of the value: the IDS one or, when the IDS does not say, the one of the standard parameter installed by
        /// Autodesk (e.g. NL asks for Pset_WallCommon.LoadBearing without a dataType, and the parameter is Yes/No).
        /// </summary>
        public string? DataType
        {
            get
            {
                if (Requirement.DataType != null) return Requirement.DataType;
                if (LengthOverride) return "IFCLENGTHMEASURE";
                string? standard = Origin.Parameter?.IfcType;
                return standard != null && standard.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase)
                    ? standard.ToUpperInvariant()
                    : null;
            }
        }

        /// <summary>Text of the STATUS column.</summary>
        public string StatusText()
        {
            var result = Evaluate();
            if (Linked)
            {
                return result.Status == CellStatus.Ok ? Tr.T("vinculado")
                    : result.Status == CellStatus.Pending ? Tr.T("vínculo vazio")
                    : result.Status == CellStatus.Invalid ? Tr.T("inválido") : "vinculado";
            }

            // every link (copied parameter, calculated material or weight): "automático" while the value is due, then "vinculado"
            if (Derived && (result.Status == CellStatus.Ok || result.Status == CellStatus.Pending))
            {
                return result.Status == CellStatus.Ok ? Tr.T("vinculado") : Tr.T("vínculo vazio");
            }

            // not when the exporter calculates the value: the group is not why it has none
            bool calculated = CalculatedBy != null && result.Message != null && result.Message.StartsWith(CalculatedBy, StringComparison.Ordinal);
            if (GroupLocked != null && !calculated && (result.Status == CellStatus.Manual || result.Status == CellStatus.Pending)) return Tr.T("em grupo");

            switch (result.Status)
            {
                case CellStatus.Ok: return "ok";
                case CellStatus.Automatic: return Tr.T("calculado");
                case CellStatus.Changed: return FromIds ? Tr.T("automático") : Tr.T("alterado");
                case CellStatus.Pending: return Tr.T("pendente");
                case CellStatus.Optional: return Tr.T("opcional");
                case CellStatus.Invalid: return Tr.T("inválido");
                case CellStatus.NotExportable: return Tr.T("não exportável");
                case CellStatus.Prohibited: return Tr.T("proibido");
                // only checked in the modeling or in the IFC: the word of the Pre-validation (plan, I.10 F2)
                default: return Tr.T("a conferir");
            }
        }

        /// <summary>Typed value, or the model value; a cell linked to Revit always shows the linked value.</summary>
        public string ValueText => (Linked ? null : Typed) ?? (ModelValue == null || ModelValue.IsEmpty ? ExporterValue ?? ExporterWrites ?? "" : ModelValue.ToString());

        public bool ToWrite()
        {
            // a linked cell is not cleared here: the link decides the value (the window locks the line; this is the defence)
            if (ClearRequested) return IsWritable && !Linked && !Derived && CopyFrom == null;
            if (!IsWritable || Typed == null || Typed.Length == 0) return false;
            var status = Evaluate().Status;
            return status == CellStatus.Changed;
        }
    }

    /// <summary>An element in the Elements tab of Fill In Parameters.</summary>
    public sealed class FillElementRow
    {
        public ElementId Id { get; set; } = ElementId.InvalidElementId;

        /// <summary>Model group of the element (invalid when it is in none).</summary>
        public ElementId GroupId { get; set; } = ElementId.InvalidElementId;

        public int Order { get; set; }
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public List<Specification> Specifications { get; set; } = new List<Specification>();
        public List<FillCellModel> Cells { get; set; } = new List<FillCellModel>();
        public List<string> Notes { get; set; } = new List<string>();

        /// <summary>
        /// The entity requirements (entity and predefined type) of the specifications that apply, not met by the element:
        /// one sentence each (<see cref="FillService.EntityFailures"/>). They count as pending like a cell.
        /// </summary>
        public List<string> EntityFailures { get; set; } = new List<string>();

        /// <summary>What each of <see cref="EntityFailures"/> asks and what the element has (for a tooltip).</summary>
        public List<string> EntityDetails { get; } = new List<string>();

        /// <summary>One of <see cref="EntityFailures"/> is the entity itself (not only the predefined type).</summary>
        public bool EntityMismatch { get; set; }

        public string ElementText => Name + " · " + Category;

        public string SpecText => Specifications.Count == 0 ? "" : Specifications.Count == 1
            ? Specifications[0].Name
            : Specifications.Count + Tr.T(" fichas");

        public List<FillCellModel> Pending() =>
            Cells.Where(c => c.Evaluate().Status == CellStatus.Pending).ToList();

        /// <summary>What the row was planned from: the model read, and the element as it is in the model.</summary>
        internal FillSnapshot? Snapshot { get; set; }

        internal ElementState? State { get; set; }

        /// <summary>
        /// Values typed in requirements that a change of a condition took away (another Sistema_Construtivo): they come back
        /// with the condition, and are not written while hidden.
        /// </summary>
        internal Dictionary<string, string> Stash { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>The model read and the recognition shared by the rows of one Fill In Parameters build.</summary>
    internal sealed class FillSnapshot
    {
        public ModelState Model { get; }
        public Recognizer Recognizer { get; }

        /// <summary>Properties some specification applies by (<c>Info_Group.Sistema_Construtivo = 'Alvenaria'</c>).</summary>
        public HashSet<(string Set, string Property)> Conditions { get; }

        /// <summary>The recognizer and the conditions of the context, built once per context (Neon OPT-01).</summary>
        public FillSnapshot(ModelState model, PluginContext context)
        {
            Model = model;
            Recognizer = context.Recognizer;
            Conditions = context.Conditions;
        }

        public bool IsCondition(FillCellModel cell) =>
            cell.Requirement.Kind == FacetKind.Property && Conditions.Contains((cell.Requirement.PropertySet!, cell.Requirement.Name!));
    }

    public sealed class FillSummary
    {
        public int Written { get; set; }

        /// <summary>Values emptied on request (plan, I.15 U1), counted apart from <see cref="Written"/>.</summary>
        public int Cleared { get; set; }

        public int AlreadyCorrect { get; set; }
        public int Pending { get; set; }
        public int Invalid { get; set; }

        /// <summary>
        /// Cells in conflict between specifications of the .ids (the same property asked with different types): no value
        /// meets both, so they are not values to fix; counted apart from the invalid ones (2,886 in the Snowdon Towers sample).
        /// </summary>
        public int Conflicts { get; set; }

        public List<string> Failures { get; } = new List<string>();

        public override string ToString() =>
            Tr.T("Gravados: ") + Written + Tr.T("\nJá corretos: ") + AlreadyCorrect + Tr.T("\nPendentes: ") + Pending + Tr.T("\nInválidos: ") + Invalid
            + (Conflicts > 0 ? Tr.T("\nEm conflito entre fichas do .ids: ") + Conflicts
                               + Tr.T(" (as fichas pedem tipos diferentes para a mesma propriedade; nenhum valor atende às duas)") : "")
            + Tr.T("\nFalhas: ") + Failures.Count + (Failures.Count > 0 ? "\n\n" + string.Join("\n", Failures.Take(20)) : "");
    }

    /// <summary>Plan of each element with a specification, and writing of the values.</summary>
    public static class FillService
    {
        public static List<FillElementRow> BuildRows(Document document, PluginContext context)
        {
            var model = ModelCache.Read(document, context);
            var snapshot = new FillSnapshot(model, context);
            var recognizer = snapshot.Recognizer;
            var rows = new List<FillElementRow>();
            int order = 0;
            foreach (var element in ModelReader.ModelElements(document))
            {
                // a stair run goes out with its classification code only (set in the Classification): nothing to fill
                if (ModelReader.IsPlainRun(element)) continue;
                var state = model.Find(element.Id.IdValue().ToString());
                if (state == null)
                {
                    continue;
                }

                var recognition = recognizer.Recognize(state, model);
                var row = new FillElementRow
                {
                    Id = element.Id,
                    GroupId = element.GroupId,
                    Order = order++,
                    Name = element.Name,
                    Category = element.Category?.Name ?? "",
                    Specifications = recognition.Specifications.ToList(),
                    Snapshot = snapshot,
                    State = state,
                };
                if (recognition.Specifications.Count > 0)
                {
                    row.Cells = Cells(element, state, recognition.Specifications, context, row.Notes);
                    row.EntityFailures = EntityFailures(state, recognition.Specifications, model, out bool mismatch, row.EntityDetails);
                    row.EntityMismatch = mismatch;
                }

                rows.Add(row);
            }

            AddProjectLevel(document, context, snapshot, rows, order, null, false);
            return rows;
        }

        /// <summary>
        /// The IfcProject row (Project window): the specifications that apply to it and their requirements, also when none
        /// applies (no cells); <c>null</c> without Project Information.
        /// </summary>
        public static FillElementRow? BuildProjectRow(Document document, PluginContext context) =>
            BuildProjectLevelRow(document, context, ModelReader.ProjectSuffix);

        /// <summary>
        /// The row of a project-level entity read from Project Information: <see cref="ModelReader.ProjectSuffix"/> (IfcProject),
        /// <c>""</c> (IfcBuilding) or <see cref="ModelReader.SiteSuffix"/> (IfcSite), also when no specification applies.
        /// </summary>
        public static FillElementRow? BuildProjectLevelRow(Document document, PluginContext context, string suffix)
        {
            var snapshot = new FillSnapshot(ModelCache.Read(document, context), context);
            var rows = new List<FillElementRow>();
            AddProjectLevel(document, context, snapshot, rows, 0, suffix, true);
            return rows.FirstOrDefault();
        }

        /// <summary>
        /// The row of one element of the model (a storey, a space…) as in <see cref="BuildRows"/>; <c>null</c> when the
        /// element is not read (e.g. a level without elements, which the exporter does not write in every version).
        /// </summary>
        public static FillElementRow? BuildRow(Document document, PluginContext context, Element element)
        {
            var model = ModelCache.Read(document, context);
            var state = model.Find(element.Id.IdValue().ToString());
            if (state == null) return null;
            var snapshot = new FillSnapshot(model, context);
            var recognition = snapshot.Recognizer.Recognize(state, model);
            var row = new FillElementRow
            {
                Id = element.Id,
                GroupId = element.GroupId,
                Name = element.Name,
                Category = element.Category?.Name ?? "",
                Specifications = recognition.Specifications.ToList(),
                Snapshot = snapshot,
                State = state,
            };
            if (recognition.Specifications.Count > 0)
            {
                row.Cells = Cells(element, state, recognition.Specifications, context, row.Notes);
                row.EntityFailures = EntityFailures(state, recognition.Specifications, model, out bool mismatch, row.EntityDetails);
                row.EntityMismatch = mismatch;
            }
            return row;
        }

        /// <summary>
        /// The row of the IFC type object of a Revit type (<c>IfcDoorType</c>…, plan I.17 lot T): the specifications that apply to
        /// the type entity and their requirements, written on the type itself, which the exporter reads for the type object.
        /// <c>null</c> when the type has no type object in this model (no exported occurrence, or an entity without type).
        /// </summary>
        public static FillElementRow? BuildTypeRow(Document document, PluginContext context, ElementType type)
        {
            var model = ModelCache.Read(document, context);
            var state = model.Find(type.Id.IdValue() + ModelReader.TypeSuffix);
            if (state == null) return null;
            return TypeRow(model, new FillSnapshot(model, context), type, state, context);
        }

        /// <summary>The rows of every type object of the model, in one pass (the situation of the type nodes of the Elements).</summary>
        public static List<FillElementRow> BuildTypeRows(Document document, PluginContext context)
        {
            var model = ModelCache.Read(document, context);
            var snapshot = new FillSnapshot(model, context);
            var rows = new List<FillElementRow>();
            foreach (var state in model.Elements.Where(e => ModelReader.IsTypeState(e.Id)))
            {
                if (document.GetElement(ModelReader.ElementIdOf(state.Id)) is ElementType type) rows.Add(TypeRow(model, snapshot, type, state, context));
            }

            return rows;
        }

        private static FillElementRow TypeRow(ModelState model, FillSnapshot snapshot, ElementType type, ElementState state, PluginContext context)
        {
            var recognition = snapshot.Recognizer.Recognize(state, model);
            var row = new FillElementRow
            {
                Id = type.Id,
                Name = type.Name,
                Category = type.Category?.Name ?? "",
                Specifications = recognition.Specifications.ToList(),
                Snapshot = snapshot,
                State = state,
            };
            if (recognition.Specifications.Count > 0)
            {
                row.Cells = Cells(type, state, recognition.Specifications, context, row.Notes);
                row.EntityFailures = EntityFailures(state, recognition.Specifications, model, out bool mismatch, row.EntityDetails);
                row.EntityMismatch = mismatch;
            }
            return row;
        }

        /// <summary>
        /// Project, building and site: written to the Project Information parameters, which the exporter reads for them.
        /// <paramref name="only"/> keeps one of them (its state id suffix); <paramref name="keepEmpty"/> keeps a row without
        /// specifications.
        /// </summary>
        private static void AddProjectLevel(Document document, PluginContext context, FillSnapshot snapshot, List<FillElementRow> rows,
            int order, string? only, bool keepEmpty)
        {
            var project = document.ProjectInformation;
            if (project == null) return;
            var model = snapshot.Model;
            // the site from its model element when there is one (ModelReader.SiteElement): its parameters and property sets
            var site = ModelReader.SiteElement(document) ?? project;
            foreach (var (suffix, name) in new[]
                     {
                         (ModelReader.ProjectSuffix, Tr.T("Projeto")), ("", Tr.T("Edifício")), (ModelReader.SiteSuffix, Tr.T("Terreno")),
                     })
            {
                if (only != null && suffix != only) continue;
                var owner = suffix == ModelReader.SiteSuffix ? site : project;
                var state = model.Find(owner.Id.IdValue() + suffix);
                if (state == null) continue;
                var recognition = snapshot.Recognizer.Recognize(state, model);
                if (recognition.Specifications.Count == 0 && !keepEmpty) continue;
                var row = new FillElementRow
                {
                    Id = owner.Id,
                    Order = order++,
                    Name = name,
                    Category = owner.Category?.Name ?? "",
                    Specifications = recognition.Specifications.ToList(),
                    Snapshot = snapshot,
                    State = state,
                };
                if (recognition.Specifications.Count > 0)
                {
                    row.Cells = Cells(owner, state, recognition.Specifications, context, row.Notes);
                    row.EntityFailures = EntityFailures(state, recognition.Specifications, model, out bool mismatch, row.EntityDetails);
                    row.EntityMismatch = mismatch;
                }
                rows.Add(row);
            }
        }

        /// <summary>
        /// Plans the row again with the values typed in it, before Apply: a value typed in a property a specification applies
        /// by (Sistema_Construtivo = Alvenaria / Drywall) shows the requirements of that specification at once, and hides
        /// those of the one that no longer applies; their typed values wait in <see cref="FillElementRow.Stash"/> (user
        /// feedback of 07/12/2026). Nothing is written. Returns whether the specifications changed.
        /// </summary>
        public static bool Replan(Document document, PluginContext context, FillElementRow row)
        {
            if (row.Snapshot == null || row.State == null) return false;
            var typed = row.Cells.Where(c => c.Typed != null && !c.Linked && row.Snapshot.IsCondition(c)).ToList();
            var state = typed.Count == 0 ? row.State : WithTyped(row.State, typed);
            var specifications = row.Snapshot.Recognizer.Recognize(state, row.Snapshot.Model).Specifications.ToList();
            if (specifications.Count == row.Specifications.Count && specifications.All(row.Specifications.Contains)) return false;

            var element = document.GetElement(row.Id);
            if (element == null) return false;
            // a cell brought back to the model value (Typed null) leaves the stash: otherwise the old edit came back
            // (Alvenaria in the model, Drywall typed, back to Alvenaria: Drywall returned; Neon's audit of 07/12/2026)
            foreach (var cell in row.Cells.Where(c => !c.FromIds))
            {
                if (cell.Typed != null) row.Stash[cell.Key] = cell.Typed;
                else row.Stash.Remove(cell.Key);
            }
            var notes = new List<string>();
            // the cells read the element as it is in the model: the typed values are edits to write, not model values
            var cells = specifications.Count == 0 ? new List<FillCellModel>() : Cells(element, row.State, specifications, context, notes);
            foreach (var cell in cells.Where(c => !c.Linked && !c.Derived))
            {
                if (!row.Stash.TryGetValue(cell.Key, out var value)) continue;
                if (cell.ModelValue != null && !cell.ModelValue.IsEmpty && cell.ModelValue.ToString() == value) continue;
                cell.Typed = value;
                cell.FromIds = false;
            }

            row.Specifications = specifications;
            row.Cells = cells;
            row.Notes = notes;
            row.EntityDetails.Clear();
            row.EntityFailures = EntityFailures(row.State, specifications, row.Snapshot.Model, out bool entityMismatch, row.EntityDetails);
            row.EntityMismatch = entityMismatch;
            return true;
        }

        /// <summary>
        /// The row planned again as if the values given were in the model (the properties a specification applies by, and the
        /// entity and predefined type of an identity chosen): the Elements window shows the requirements of the specification
        /// chosen before Apply (report of 10/12/2026, improvement 2: Alvenaria → Drywall showed Tipo_Placa only after Apply).
        /// Nothing is written; the cells read the element as it is in the model. <c>null</c> when the specifications are the
        /// ones of <paramref name="row"/>.
        /// </summary>
        internal static FillElementRow? PlanWith(Document document, PluginContext context, FillElementRow row,
            IReadOnlyList<(string Set, string Property, string Value, string? DataType)> values, string? entity, string? predefined,
            bool userDefined = false, bool always = false, bool clearPredefined = false)
        {
            if (row.Snapshot == null || row.State == null) return null;
            var state = WithValues(row.State, values, entity, predefined, userDefined, clearPredefined);
            var specifications = row.Snapshot.Recognizer.Recognize(state, row.Snapshot.Model).Specifications.ToList();
            // always: the entity or predefined type on screen changed (plan, I.11 F8): the fields change even with the same
            // specifications (the attributes of the entity, the standard sets that apply)
            if (!always && specifications.Count == row.Specifications.Count && specifications.All(row.Specifications.Contains)) return null;

            var element = document.GetElement(row.Id);
            if (element == null) return null;
            var notes = new List<string>();
            // the cells test the entity and predefined type on screen (the standard sets that apply, the mapping, the attribute
            // paths: IfcWall → IfcDoor marked Pset_DoorCommon "not written", I.13 R2-01); the properties, attributes and
            // classifications stay those of the model (the typed values are edits to write, not model values)
            var cellState = WithValues(row.State, Array.Empty<(string, string, string, string?)>(), entity, predefined, userDefined, clearPredefined);
            var cells = specifications.Count == 0 ? new List<FillCellModel>() : Cells(element, cellState, specifications, context, notes);
            // the entity and predefined type on screen: choosing the one the specification asks clears it before Apply
            var details = new List<string>();
            var failures = EntityFailures(cellState, specifications, row.Snapshot.Model, out bool screenMismatch, details);
            var replanned = new FillElementRow
            {
                Id = row.Id,
                GroupId = row.GroupId,
                Order = row.Order,
                Name = row.Name,
                Category = row.Category,
                Specifications = specifications,
                Cells = cells,
                Notes = notes,
                EntityFailures = failures,
                EntityMismatch = screenMismatch,
                Snapshot = row.Snapshot,
                State = row.State,
            };
            replanned.EntityDetails.AddRange(details);
            return replanned;
        }

        /// <summary>The element with the typed values of the condition properties, as the recognition would read them.</summary>
        private static ElementState WithTyped(ElementState state, IReadOnlyList<FillCellModel> typed) =>
            WithValues(state, typed.Select(c => (c.Requirement.PropertySet!, c.Requirement.Name!, c.Typed!, c.DataType)).ToList(), null, null);

        /// <summary>
        /// The element with the values given (property set, property, text; an empty text = no value) and, when given, another
        /// entity (as in the schema) and predefined type, as the recognition would read them. The predefined type is the
        /// effective one (for USERDEFINED, the object type, with <paramref name="userDefined"/>). With
        /// <paramref name="clearPredefined"/> the predefined type is <paramref name="predefined"/> even when <c>null</c> (the box
        /// emptied, or another entity without one: the type of before does not leak, I.13 R2-02).
        /// </summary>
        private static ElementState WithValues(ElementState state, IReadOnlyList<(string Set, string Property, string Value, string? DataType)> given,
            string? entity, string? predefined, bool userDefined = false, bool clearPredefined = false)
        {
            var sets = state.PropertySets.ToDictionary(p => p.Name, p => p.Properties.ToList(), StringComparer.Ordinal);
            var order = state.PropertySets.Select(p => p.Name).ToList();
            foreach (var (set, name, text, givenType) in given)
            {
                if (!sets.TryGetValue(set, out var properties))
                {
                    sets[set] = properties = new List<PropertyState>();
                    order.Add(set);
                }

                int index = properties.FindIndex(p => p.Name == name);
                var old = index >= 0 ? properties[index] : null;
                string? dataType = old?.DataType ?? givenType;
                var values = text.Length == 0 ? new List<StateValue>() : new List<StateValue> { Rules.TypedValue.FromText(text, dataType) };
                var property = new PropertyState(name, old?.Kind ?? PropertyKind.Single, dataType, values, old?.Source ?? PropertySource.Occurrence);
                if (index >= 0) properties[index] = property;
                else properties.Add(property);
            }

            return new ElementState(state.Id, entity?.ToUpperInvariant() ?? state.Entity, state.TypeEntity,
                clearPredefined ? predefined : predefined ?? state.PredefinedType,
                clearPredefined ? predefined != null && userDefined : predefined != null ? userDefined : state.IsUserDefined, state.Attributes,
                order.Select(n => new PropertySetState(n, sets[n])).ToList(), state.Classifications, state.Material, state.Relations);
        }

        /// <summary>
        /// What a requirement the window does not write depends on, as a sentence for the header (plan, I.25 A2 item 3: it
        /// was "não gravável: PartOf").
        /// </summary>
        private static string UnplannedNote(FacetKind kind) => kind switch
        {
            FacetKind.PartOf => Tr.T("A relação com o pavimento é definida na modelagem."),
            FacetKind.Material => Tr.T("O material é definido na modelagem (material do Revit)."),
            FacetKind.Entity => Tr.T("A entidade é definida na classificação."),
            _ => Tr.T("não gravável: ") + kind,
        };

        /// <summary>
        /// The entity requirements of the specifications that apply (entity and predefined type, e.g. "PredefinedType
        /// Obrigatório em Paredes"), evaluated as the Pre-validation does (<see cref="FacetEvaluator"/>), for any entity: the
        /// ones not met, one sentence each. The Pre-validation failed the element and the Data window said nothing pending
        /// (user report of 16/12/2026, plan I.30 B3).
        /// </summary>
        internal static List<string> EntityFailures(ElementState state, IEnumerable<Specification> specifications, ModelState model,
            out bool entityMismatch, List<string>? details = null)
        {
            entityMismatch = false;
            var result = new List<string>();
            foreach (var specification in specifications)
            {
                if (specification.Usage == SpecificationUsage.Prohibited) continue;
                foreach (var facet in specification.Requirements.Facets.OfType<EntityFacet>())
                {
                    var check = FacetEvaluator.Evaluate(facet, state, model, FacetContext.Requirement);
                    if (check.Passed) continue;
                    bool predefined = check.Reason == FailureReason.PredefinedTypeMismatch;
                    if (!predefined) entityMismatch = true;
                    // short (user feedback of 16/12/2026: the list of accepted types was too long on screen); the detail goes
                    // to the tooltip of the box
                    result.Add((predefined ? Tr.T("PredefinedType obrigatório: ") : Tr.T("Entidade obrigatória: ")) + specification.Name);
                    details?.Add(specification.Name + Tr.T(": pede ") + Prevalidator.Asked(facet) + " (" + Prevalidator.Describe(check) + ")");
                }
            }

            return result.Distinct().ToList();
        }

        internal static List<FillCellModel> Cells(Element element, ElementState state, IReadOnlyList<Specification> specs,
            PluginContext context, List<string> notes)
        {
            var plan = RequirementPlanner.Plan(state, specs);
            var conflicts = plan.Conflicts.GroupBy(c => c.Requirement.Key).ToDictionary(g => g.Key, g => string.Join("; ", g.Select(c => c.Detail)));
            notes.AddRange(plan.Unplanned.Select(f => UnplannedNote(f.Kind)));
            var cells = new List<FillCellModel>();
            foreach (var requirement in plan.Requirements)
            {
                if (requirement.Kind != FacetKind.Property && requirement.Kind != FacetKind.Attribute && requirement.Kind != FacetKind.Classification)
                {
                    continue; // entity (Classification), material and partOf go in the notes
                }

                var origin = ValueOrigins.Classify(requirement.Facets[0], context.SchemaCatalog, context.Exporter);
                var cell = new FillCellModel
                {
                    ElementId = element.Id,
                    Requirement = requirement,
                    Origin = origin,
                    Conflict = conflicts.TryGetValue(requirement.Key, out var conflict) ? conflict : null,
                };

                if (requirement.Kind == FacetKind.Property)
                {
                    var modelProperty = state.PropertySets.FirstOrDefault(p => p.Name == requirement.PropertySet)
                        ?.Properties.FirstOrDefault(p => p.Name == requirement.Name);
                    cell.ModelValue = modelProperty?.Values.FirstOrDefault(v => !v.IsEmpty);
                    if (modelProperty?.Source == PropertySource.Exporter && cell.ModelValue != null)
                    {
                        // not in the model: what the exporter calculates (IsExternal), shown as what it writes, like Name and Tag
                        cell.ExporterWritesValue = cell.ModelValue;
                        cell.ExporterWrites = cell.ModelValue.ToString();
                        cell.ModelValue = null;
                    }
                    // the type object of a Revit type (plan, I.17 lot T): its parameters are type parameters, written on the type itself
                    cell.OnType = element is ElementType || context.Profile.IsTypeProperty(requirement.PropertySet!, requirement.Name!);
                    cell.Positive = IfcDataTypes.IsPositiveMeasure(requirement.DataType)
                                    || IfcDataTypes.IsPositiveMeasure(context.SchemaCatalog.PropertySet(requirement.PropertySet!)?.Property(requirement.Name!)?.DataType);
                    if (origin.Origin == ValueOrigin.CustomParameter && origin.DataType?.PropertyType != null)
                    {
                        // the parameter the PropertySets file names for the entity of this element
                        var mapped = context.Mapping.Find(state.Entity, requirement.PropertySet!, requirement.Name!, origin.DataType.PropertyType);
                        var other = mapped == null ? context.Mapping.Find(state.Entity, requirement.PropertySet!, requirement.Name!) : null;
                        if (other != null && cell.Conflict == null)
                        {
                            cell.Conflict = Tr.T("o exportador escreve ") + other.PropertySet + "." + other.Name + Tr.T(" como ") + other.PropertyType
                                            + Tr.T(" para ") + state.Entity + " (" + other.Specification + Tr.T("), e esta ficha pede ")
                                            + origin.DataType.PropertyType;
                        }

                        // the exporter writes the standard set of that name here: no user set with the same name (openBIM)
                        if (mapped == null && other == null) cell.NotWritten = context.Mapping.SameNameReason(state.Entity, requirement.PropertySet!);

                        cell.AcceptsLink = true;
                        cell.Link = context.Profile.Link(requirement.PropertySet!, requirement.Name!, state.Entity, requirement.Sources.Select(s => s.Name));
                        if (cell.Link != null && !cell.Link.IsDerived && mapped?.ParameterGuid != null)
                        {
                            cell.CopyFrom = cell.Link.Parameter; // the mapping kept the plugin parameter despite the link (2027)
                        }

                        cell.Parameter = mapped?.Parameter
                                         ?? context.Profile.MappedParameter(requirement.PropertySet!, requirement.Name!, state.Entity)
                                         ?? context.Mapping.NameFor(requirement.PropertySet!, requirement.Name!, origin.DataType.PropertyType,
                                             cell.OnType ? ParameterScope.Type : ParameterScope.Instance);
                    }
                    else if ((origin.Origin == ValueOrigin.StandardParameter || origin.Origin == ValueOrigin.ExporterQuantity) && origin.Parameter != null)
                    {
                        if (requirement.PropertySet!.StartsWith("Pset_", StringComparison.Ordinal)
                            && !ModelReader.PsetApplies(context.SchemaCatalog, requirement.PropertySet, state.Entity, state.PredefinedType))
                        {
                            cell.NotWritten = Tr.T("o exportador não escreve ") + requirement.PropertySet + Tr.T(" em ") + state.Entity
                                              + (state.PredefinedType != null ? "/" + state.PredefinedType : "")
                                              + Tr.T(" (vale para outro tipo; a ficha pede conjuntos de outro tipo)");
                        }

                        // a Qto with an installed parameter: empty, the exporter calculates; with a value, the exporter writes it
                        cell.Parameter = requirement.PropertySet + "." + requirement.Name + (cell.OnType ? "[Type]" : "");
                        if (origin.Origin == ValueOrigin.StandardParameter)
                        {
                            cell.CalculatedBy = cell.ExporterWrites != null ? null
                                : ValueOrigins.CalculatedStandard(requirement.PropertySet!, requirement.Name!, context.SchemaCatalog, context.Exporter);
                            // a link (I.10 F3) is copied to the standard parameter the exporter reads (I.14 R3-03: it was
                            // saved in the profile and never read)
                            cell.AcceptsLink = true;
                            cell.Link = context.Profile.Link(requirement.PropertySet!, requirement.Name!, state.Entity, requirement.Sources.Select(s => s.Name));
                            if (cell.Link != null && !cell.Link.IsDerived) cell.CopyFrom = cell.Link.Parameter;
                            // the native parameter the exporter reads (FireRating in "Classificação de incêndio"…): written there
                            // not a native one of the type for a link read per occurrence (instance parameter, material, weight):
                            // each occurrence would overwrite the type of all (Neon R10-03)
                            if (ModelReader.NativeStandard(element, requirement.PropertySet!, requirement.Name!, out var native, out bool nativeOnType) is { } nativeParameter
                                && !(nativeOnType && element is not ElementType && cell.Link != null && !LinkOnType(element, cell.Link)))
                            {
                                cell.BuiltIn = native;
                                cell.OnType = nativeOnType || element is ElementType;
                                cell.Parameter = nativeParameter.Definition.Name;
                            }
                        }

                        if (origin.Origin == ValueOrigin.ExporterQuantity)
                        {
                            cell.NotWritten ??= context.DroppedWeight(state.Entity, requirement.PropertySet!, requirement.Name!);
                            cell.QuantityValuesAccepted = ValueOrigins.AcceptsQuantityValues(context.Exporter, requirement.PropertySet, requirement.Name);
                            cell.ExporterCalculatesByRule = !ValueOrigins.NotCalculatedByExporter(requirement.Facets[0], context.SchemaCatalog);
                            cell.ExporterCalculates = cell.ExporterCalculatesByRule;
                            string? probed = ProbeService.Quantity(element.Document, state.GlobalId, requirement.PropertySet!, requirement.Name!, out bool exported,
                                state.Entity);
                            if (probed != null) cell.ExporterValue = probed;
                            else if (exported) cell.ExporterCalculates = false; // the element came out in the last check without it

                            // a link (Revit parameter or calculated weight) is copied to the Qto parameter, which the exporter reads
                            cell.AcceptsLink = cell.QuantityValuesAccepted;
                            cell.Link = cell.QuantityValuesAccepted
                                ? context.Profile.Link(requirement.PropertySet!, requirement.Name!, state.Entity, requirement.Sources.Select(s => s.Name))
                                : null;
                            if (cell.Link != null && !cell.Link.IsDerived) cell.CopyFrom = cell.Link.Parameter;
                        }
                    }
                }
                else if (requirement.Kind == FacetKind.Classification)
                {
                    // the code of the system the IDS asks for (any system when it does not say), in the ClassificationCode
                    // parameter where it already is, or in the first free one (the exporter reads ClassificationCode(2)… too)
                    cell.ClassificationSystem = requirement.Name;
                    // project, building, site, storeys and spaces have no classification box of their own (only the Elements
                    // window has): the code is a line of the fields (report of 10/12/2026: no window could fill it on storeys and spaces)
                    cell.CodeInFill = element is ProjectInfo || element is Level || element is SpatialElement || element is ElementType;
                    var current = state.Classifications.FirstOrDefault(c => requirement.Name == null
                                                                            || string.Equals(c.System, requirement.Name, StringComparison.OrdinalIgnoreCase));
                    string? code = current?.Values.FirstOrDefault();
                    cell.ModelValue = code == null ? null : StateValue.Of(code);
                    cell.Parameter = ParameterWriter.ClassificationSlot(element, requirement.Name);
                }
                else if (requirement.Kind == FacetKind.Attribute && requirement.Name != null
                         && AttributePaths.Find(context.SchemaCatalog, state.Entity, requirement.Name, context.Exporter.Year) is
                             { Kind: AttributePathKind.BuiltIn, Detail: { } builtIn }
                         && Enum.TryParse(builtIn, out BuiltInParameter field))
                {
                    // a Revit field the exporter reads (IfcProject Name, LongName and Phase from Project Information)
                    state.Attributes.TryGetValue(requirement.Name, out var attribute);
                    cell.ModelValue = attribute;
                    cell.BuiltIn = field;
                    cell.Parameter = element.get_Parameter(field)?.Definition.Name ?? field.ToString();
                    cell.Origin = new OriginResult(ValueOrigin.AttributeOverride, Tr.T("Informações do projeto: ") + cell.Parameter);
                }
                else if (requirement.Kind == FacetKind.Attribute && requirement.Name != null
                         && ModelReader.PathFor(element, AttributePaths.Find(context.SchemaCatalog, state.Entity, requirement.Name, context.Exporter.Year)) is
                             { Kind: AttributePathKind.Override, Spec: null or "length", Detail: { } overrideName } overridePath)
                {
                    cell.LengthOverride = overridePath.Spec == "length";
                    // read by the exporter on the Revit type (WINDOW_PARTITIONING_TYPE, plan I.16 V2): written there, for the whole type
                    cell.OnType = overridePath.OnType || element is ElementType; // on a type object the parameter is the type's own
                    if (overridePath.OnType && !(element is ElementType) && element.Document.GetElement(element.GetTypeId()) == null)
                    {
                        // the exporter reads it only on the Revit type and the element has none (plan, I.17 R4-06)
                        cell.NotWritten = Tr.T("O exportador lê ") + overrideName + Tr.T(" só no tipo da família, e este elemento não tem tipo no Revit.");
                    }

                    state.Attributes.TryGetValue(requirement.Name, out var attribute);
                    // the value the exporter writes by itself is not a value of the parameter (also the fallback of the path: the
                    // storey and room names, the site "Default", the building LongName)
                    string? byExporter = ModelReader.ExporterAttribute(element, requirement.Name)
                                         ?? ModelReader.Fallback(element, overridePath,
                                             a => state.Attributes.TryGetValue(a, out var other) && !other.IsEmpty ? other.ToString() : null);
                    if (byExporter != null && (attribute == null || attribute.IsEmpty || attribute.ToString() == byExporter))
                    {
                        cell.ExporterWrites = byExporter;
                        attribute = null;
                    }

                    cell.ModelValue = attribute;
                    cell.Parameter = overrideName;
                    // the parameter of this entity (SiteName on the site, IfcName on a storey): the facet alone only knows the generic one
                    cell.Origin = new OriginResult(ValueOrigin.AttributeOverride, Tr.T("parâmetro ") + string.Join(Tr.T(" ou "), overridePath.Parameters));
                    // the site from a model element with a Site* of Project Information filled: that one wins in the IFC, so the
                    // cell writes it there (on the element the value would never reach the IFC)
                    if (ModelReader.ProjectValue(element, overridePath) != null && element.Document.ProjectInformation is { } info
                        && overridePath.ProjectParameters.FirstOrDefault(p => ModelReader.Text(info, p) != null) is { } winning)
                    {
                        cell.ElementId = info.Id;
                        cell.OnType = false;
                        cell.Parameter = winning;
                        cell.Origin = new OriginResult(ValueOrigin.AttributeOverride, Tr.T("parâmetro ") + winning + Tr.T(" das Informações do projeto"));
                    }
                }
                else if (requirement.Kind == FacetKind.Attribute && requirement.Name != null
                         && requirement.Cardinality == FacetCardinality.Required
                         && AttributePaths.Find(context.SchemaCatalog, state.Entity, requirement.Name, context.Exporter.Year) is
                             { Kind: AttributePathKind.None } nonePath
                         && !(Prevalidator.FixedValue(nonePath) is { } written
                              && requirement.Values.All(v => ValueMatcher.Matches(v, written))))
                {
                    // measured: this Revit does not write the attribute (IfcWindowType.PartitioningType in 2027): the IFC fails
                    // whatever the model holds, so the cell is "not exportable", counted as pending (I.18 follow-up)
                    state.Attributes.TryGetValue(requirement.Name, out var attribute);
                    cell.ModelValue = attribute;
                    cell.NotWritten = Prevalidator.NotWrittenText(context.SchemaCatalog.Entity(state.Entity)?.Name ?? state.Entity,
                        requirement.Name, nonePath, context.Exporter.Year);
                }
                else if (requirement.Kind == FacetKind.Attribute && requirement.Name != null
                         && requirement.Cardinality == FacetCardinality.Required
                         && context.SchemaCatalog.Entity(state.Entity) is { } entityInfo
                         && context.SchemaCatalog.Attribute(state.Entity, requirement.Name) != null
                         && AttributePaths.Find(context.SchemaCatalog, state.Entity, requirement.Name, context.Exporter.Year) == null
                         && ExporterMap.For(context.Exporter.Year) is { } map
                         && !map.Writes(context.SchemaCatalog, state.Entity, requirement.Name))
                {
                    // no line, and no function of the exporter's code writes it for the entity (inventory, plan I.19 Z3): the IFC
                    // fails whatever the model holds, as with a measured "none"
                    state.Attributes.TryGetValue(requirement.Name, out var attribute);
                    cell.ModelValue = attribute;
                    cell.NotWritten = Prevalidator.NotInCodeText(entityInfo.Name, requirement.Name, map);
                }

                // the group lock first: the proposals below are only for writable cells (a value proposed in a locked cell was
                // never written and hid the exporter's calculation; Neon's audit of 07/12/2026)
                cell.GroupLocked = GroupLock(element, cell, context);

                // material calculated by the plugin (derived link): the user picks all the materials of the element or one of
                // them; the choice stays while it is a material of the element, otherwise "all" is proposed as "automatic"
                // copied link: the value of the Revit parameter, proposed as "automatic" while the copy differs
                if (cell.CopyFrom != null && cell.IsWritable)
                {
                    string? value = LinkedValue(element, cell.Link!, cell.DataType);
                    string? current = cell.ModelValue == null || cell.ModelValue.IsEmpty ? null : cell.ModelValue.ToString();
                    if (value != null && value != current)
                    {
                        cell.Typed = value;
                        cell.FromIds = true;
                    }
                }

                // weight calculated by the plugin: volume of each material × its density
                if (cell.WeightLink && cell.IsWritable)
                {
                    double? weight = RevitLinks.Weight(element, out string? problem);
                    cell.LinkProblem = problem == null ? null : Tr.T("peso calculado: ") + problem;
                    bool same = weight != null && cell.ModelValue != null && !cell.ModelValue.IsEmpty
                                && Math.Abs(cell.ModelValue.Number - weight.Value) <= 1e-6 * Math.Max(1, weight.Value);
                    if (weight != null && !same)
                    {
                        cell.Typed = weight.Value.ToString("R", CultureInfo.InvariantCulture);
                        cell.FromIds = true;
                    }
                }

                if (cell.Link?.Parameter == BIMinFormation.Core.Profile.ParameterMapping.DerivedMaterial && cell.IsWritable)
                {
                    var names = RevitLinks.Materials(element, element.Document.GetElement(element.GetTypeId()) as ElementType);
                    if (names.Count > 0)
                    {
                        string all = string.Join(" / ", names);
                        cell.MaterialOptions = names.Count > 1 ? new[] { all }.Concat(names).ToList() : names;
                        string? current = cell.ModelValue == null || cell.ModelValue.IsEmpty ? null : cell.ModelValue.ToString();
                        if (current == null || !cell.MaterialOptions.Contains(current))
                        {
                            cell.Typed = all;
                            cell.FromIds = true;
                        }
                    }
                }

                // single value required by the .ids and still missing in the model: proposed as "automatic"
                if (cell.IsWritable && (cell.ModelValue == null || cell.ModelValue.IsEmpty)
                    && requirement.AllowedValues != null && requirement.AllowedValues.Count == 1
                    && requirement.Cardinality != FacetCardinality.Prohibited)
                {
                    cell.Typed = requirement.AllowedValues[0];
                    cell.FromIds = true;
                }

                if (requirement.Kind == FacetKind.Property && origin.Origin == ValueOrigin.StandardParameter)
                {
                    var template = context.SchemaCatalog.PropertySet(requirement.PropertySet!)?.Property(requirement.Name!);
                    if (template != null && template.EnumerationValues.Count > 0)
                    {
                        cell.Choices = requirement.AllowedValues == null
                            ? template.EnumerationValues
                            : template.EnumerationValues.Where(v => requirement.AllowedValues.Contains(v)).ToList();
                    }
                }

                if (cell.Parameter != null && IfcDataTypes.Classify(cell.DataType) == IfcValueKind.Real) cell.Spec = TargetSpec(element, cell, context);
                cells.Add(cell);
            }

            // writable first; the non-writable ones (gray) at the end
            return cells.OrderBy(c => c.IsWritable ? 0 : 1).ToList();
        }

        /// <summary>
        /// Why the instance parameter of a grouped element cannot take a value of its own: Revit does not let length, angle,
        /// number, integer and yes/no parameters vary by group instance (the plugin makes the others vary when it writes).
        /// </summary>
        private static string? GroupLock(Element element, FillCellModel cell, PluginContext context)
        {
            if (cell.Parameter == null || cell.OnType || element.GroupId == ElementId.InvalidElementId) return null;
            // a quantity the exporter calculates: nothing to write, so no lock (it was counted as pending in groups)
            if (cell.Origin.Origin == ValueOrigin.ExporterQuantity && cell.ExporterCalculates) return null;
            var parameter = ModelReader.Lookup(element, cell.Parameter);
            ForgeTypeId? spec;
            if (parameter != null)
            {
                if (parameter.Definition is InternalDefinition definition && definition.VariesAcrossGroups) return null;
                spec = parameter.Definition.GetDataType();
            }
            else
            {
                string? name = cell.Origin.DataType?.RevitSpec
                               ?? (cell.DataType != null ? DataTypeMap.Resolve(cell.DataType, context.Exporter).RevitSpec : null);
                spec = name == null ? null : RevitSpecs.Resolve(name);
            }

            if (spec == null || RevitSpecs.VariesInGroups(spec)) return null;
            string group = element.Document.GetElement(element.GroupId)?.Name ?? "";
            if (cell.Origin.Origin == ValueOrigin.ExporterQuantity)
            {
                // a measure of each element: the type would give every element the same one
                return Tr.T("elemento do grupo ") + group + Tr.T(": o exportador não calculou esta quantidade para ele, e o Revit não deixa ")
                       + Tr.T("informá-la em cada cópia do grupo. Use \"Desagrupar...\" na janela Elementos ou informe em Editar grupo");
            }

            return Tr.T("elemento do grupo ") + group + Tr.T(": o Revit não deixa parâmetro de comprimento, ângulo, número, inteiro ou sim/não ")
                   + Tr.T("ter valor próprio em cada cópia do grupo. Use \"Desagrupar...\" na janela Elementos ou preencha em Editar grupo ")
                   + Tr.T("(vale para todas as cópias)");
        }

        /// <summary>Spec of the parameter that receives the value: the one in the model, or the one the plugin would create.</summary>
        private static ForgeTypeId? TargetSpec(Element element, FillCellModel cell, PluginContext context)
        {
            Element target = cell.OnType ? element.Document.GetElement(element.GetTypeId()) ?? element : element;
            var parameter = ModelReader.Lookup(target, cell.Parameter!);
            if (parameter != null && parameter.StorageType == StorageType.Double) return parameter.Definition.GetDataType();
            string? spec = cell.Origin.DataType?.RevitSpec
                           ?? (cell.DataType != null ? DataTypeMap.Resolve(cell.DataType, context.Exporter).RevitSpec : null);
            return spec == null ? null : RevitSpecs.Resolve(spec);
        }

        /// <summary>
        /// Value of the linked Revit parameter as the exporter would write it (text formatted as Revit shows it; numbers in IFC
        /// units), looked up like the exporter: by name on the instance and then on the type, or by the built-in identity.
        /// </summary>
        /// <summary>The source of a link is a parameter of the type (the same for every occurrence); a derived link never is.</summary>
        internal static bool LinkOnType(Element element, BIMinFormation.Core.Profile.ParameterMapping link)
        {
            if (link.IsDerived) return false;
            var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
            if (type == null) return false;
            var parameter = RevitLinks.Find(element, type, link.Parameter) ?? ModelReader.Lookup(element, link.Parameter)
                            ?? (link.BuiltIn != null && Enum.TryParse(link.BuiltIn, out BuiltInParameter builtIn)
                                ? element.get_Parameter(builtIn) ?? type.get_Parameter(builtIn) : null);
            return parameter != null && parameter.Element?.Id == type.Id;
        }

        internal static string? LinkedValue(Element element, BIMinFormation.Core.Profile.ParameterMapping link, string? dataType)
        {
            var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
            var parameter = RevitLinks.Find(element, type, link.Parameter) ?? ModelReader.Lookup(element, link.Parameter);
            if (parameter == null && link.BuiltIn != null && Enum.TryParse(link.BuiltIn, out BuiltInParameter builtIn))
            {
                parameter = element.get_Parameter(builtIn) ?? type?.get_Parameter(builtIn);
            }

            if (parameter == null || !parameter.HasValue) return null;
            bool text = dataType == null || IfcDataTypes.Classify(dataType) == IfcValueKind.String;
            var value = text && parameter.StorageType != StorageType.String
                ? (RevitLinks.ExportedText(parameter) is { } shown ? StateValue.Of(shown) : null)
                : ModelReader.Value(parameter);
            return value == null || value.IsEmpty ? null : value.ToString();
        }

        /// <summary>
        /// Copy values: the requirements the plugin writes, with a value, from one element (requirement key → value). The
        /// calculated material and the ones linked to Revit, which the model already provides, are left out.
        /// </summary>
        public static Dictionary<string, string> CopyValues(FillElementRow row) =>
            row.Cells.Where(c => c.IsWritable && !c.Derived && c.ValueText.Length > 0 && c.ValueText != FillCell.Mixed)
                .GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First().ValueText, StringComparer.Ordinal);

        /// <summary>
        /// Pastes values into the same requirements of the elements: they come in as "changed" (written on Apply). A value the
        /// target does not accept (outside the list, EOI of another specification, wrong type) does not go in and counts as rejected.
        /// </summary>
        public static (int Pasted, int Rejected) PasteValues(IEnumerable<FillElementRow> rows, IReadOnlyDictionary<string, string> values)
        {
            int pasted = 0, rejected = 0;
            foreach (var cell in rows.SelectMany(r => r.Cells).Where(c => c.IsWritable && !c.Derived))
            {
                if (!values.TryGetValue(cell.Key, out string? value)) continue;
                if (cell.ModelValue != null && !cell.ModelValue.IsEmpty && cell.ModelValue.ToString() == value)
                {
                    cell.Typed = null; // the element already has the value
                    cell.FromIds = false;
                    continue;
                }

                var (typed, fromIds) = (cell.Typed, cell.FromIds);
                cell.Typed = value;
                cell.FromIds = false;
                var status = cell.Evaluate().Status;
                if (status == CellStatus.Invalid || status == CellStatus.Prohibited)
                {
                    (cell.Typed, cell.FromIds) = (typed, fromIds);
                    rejected++;
                }
                else
                {
                    pasted++;
                }
            }

            return (pasted, rejected);
        }

        /// <summary>Writes, in a single transaction, every "automatic" or "changed" cell of every element.</summary>
        public static FillSummary Apply(Document document, PluginContext context, IReadOnlyList<FillElementRow> rows, string parametersFile)
        {
            var summary = new FillSummary
            {
                Pending = rows.Sum(r => r.Pending().Count),
                Invalid = rows.Sum(r => r.Cells.Count(c => c.Conflict == null && c.Evaluate().Status == CellStatus.Invalid)),
                Conflicts = rows.Sum(r => r.Cells.Count(c => c.Conflict != null)),
            };
            var cells = rows.SelectMany(r => r.Cells).Where(c => c.ToWrite()).ToList();
            if (cells.Count == 0)
            {
                return summary;
            }

            var writer = new ParameterWriter(document, parametersFile);
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: valores das fichas"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);

            // 1. definitions and bindings, with the union of the batch categories
            var requests = new Dictionary<string, ParameterRequest>(StringComparer.Ordinal);
            // (a parameter is never created only to stay empty)
            foreach (var group in cells.Where(c => c.BuiltIn == null && !c.ClearRequested).GroupBy(c => c.Parameter!))
            {
                var first = group.First();
                var categories = group.Select(c => document.GetElement(c.ElementId)?.Category).Where(c => c != null).Cast<Category>()
                    .GroupBy(c => c.Id.IdValue()).Select(g => g.First()).ToList();
                try
                {
                    var request = Request(first, context);
                    if (request != null)
                    {
                        writer.Ensure(request, categories);
                        requests[group.Key] = request;
                    }
                }
                catch (Exception ex)
                {
                    summary.Failures.Add(first.Parameter + ": " + ex.Message);
                }
            }

            // 2. values, in Revit internal units
            var types = new HashSet<(long Type, string Name)>();
            foreach (var cell in cells)
            {
                var element = document.GetElement(cell.ElementId);
                Element target = cell.OnType ? TypeOwner(document, element) : element;
                if (target is FamilySymbol && cell.BuiltIn == null && cell.Parameter != null) types.Add((target.Id.IdValue(), cell.Parameter));
                try
                {
                    if (cell.ClearRequested)
                    {
                        var parameter = cell.BuiltIn is { } builtIn ? target.get_Parameter(builtIn) : ModelReader.Lookup(target, cell.Parameter!);
                        if (parameter != null && parameter.StorageType == StorageType.String && cell.BuiltIn == null)
                        {
                            ParameterWriter.AllowValueInGroup(target, parameter, cell.Parameter!);
                        }

                        if (FieldService.Clear(parameter) > 0) summary.Cleared++; else summary.AlreadyCorrect++;
                        continue;
                    }

                    int changed = cell.BuiltIn is { } field ? SetField(target, field, Normalize(cell))
                        : requests.TryGetValue(cell.Parameter!, out var request)
                        ? writer.Set(target, request, Normalize(cell))
                        : writer.Set(target, cell.Parameter!, Normalize(cell));
                    if (changed > 0) summary.Written++; else summary.AlreadyCorrect++;
                }
                catch (Exception ex)
                {
                    summary.Failures.Add(element.Name + " · " + cell.Label + ": " + ex.Message);
                }
            }

            // the same values on the hidden symbols the exporter reads in 2027 (OriginalSymbols, plan I.18.2), also when the
            // visible type already had them (a value written before this fix)
            int mirrored = 0;
            foreach (var (type, name) in types)
            {
                try
                {
                    mirrored += OriginalSymbols.Mirror(document.GetElement(type.ToElementId()), name);
                }
                catch (Exception ex)
                {
                    summary.Failures.Add(name + ": " + ex.Message);
                }
            }

            // 3. commit if anything changed
            if (summary.Written + summary.Cleared + mirrored > 0)
            {
                string? undone = TransactionResult.Commit(transaction, watch);
                if (undone != null)
                {
                    summary.Failures.Insert(0, undone);
                    summary.Written = 0;
                    summary.Cleared = 0;
                }
            }
            else
            {
                transaction.RollBack();
            }

            return summary;
        }

        /// <summary>
        /// Where a type parameter is written: the Revit type of the element, or the element itself when it is a type. An element without
        /// type fails (it used to write on the instance, which the exporter never reads; plan, I.17 R4-06).
        /// </summary>
        internal static Element TypeOwner(Document document, Element element) =>
            element is ElementType ? element
            : document.GetElement(element.GetTypeId()) ?? throw new InvalidOperationException(Tr.T("o exportador lê este parâmetro só no tipo da família, e o elemento não tem tipo no Revit"));

        /// <summary>Writes a text field of Revit (Project Information); 1 when it changed.</summary>
        private static int SetField(Element element, BuiltInParameter field, string value)
        {
            var parameter = element.get_Parameter(field) ?? throw new InvalidOperationException(Tr.T("campo do Revit não encontrado: ") + field);
            if ((parameter.AsString() ?? "") == value) return 0;
            if (parameter.IsReadOnly || !parameter.Set(value)) throw new InvalidOperationException(Tr.T("o Revit não aceitou o valor em ") + parameter.Definition.Name);
            return 1;
        }

        private static ParameterRequest? Request(FillCellModel cell, PluginContext context)
        {
            var requirement = cell.Requirement;
            switch (cell.Origin.Origin)
            {
                case ValueOrigin.CustomParameter:
                    if (cell.Linked)
                    {
                        return null; // linked Revit parameter: the exporter reads it, the plugin does not write it
                    }

                    var spec = context.Profile.SpecOverrides.FirstOrDefault(o => o.PropertyType == cell.Origin.DataType!.PropertyType)?.RevitSpec;
                    return ParameterRequest.For(requirement.PropertySet!, requirement.Name!, cell.Origin.DataType!, cell.OnType, spec,
                        name: cell.Parameter);
                case ValueOrigin.StandardParameter:
                case ValueOrigin.ExporterQuantity:
                    // installed by Revit, or the name the exporter's own definition reads (plan I.19 Z4)
                    return Overrides.StandardRequest(cell.Parameter!, cell.Origin.Parameter, context.Exporter)
                           ?? throw new InvalidOperationException(Tr.T("parâmetro padrão não instalado: ") + cell.Parameter);
                case ValueOrigin.AttributeOverride:
                    return cell.LengthOverride ? Overrides.LengthRequest(cell.Parameter!)
                        : cell.OnType ? Overrides.TypeRequest(cell.Parameter!)
                        : Overrides.Request(cell.Parameter!);
                case ValueOrigin.ClassificationCode:
                    return Overrides.Request(cell.Parameter!);
                default:
                    return null;
            }
        }

        /// <summary>Text in IDS format (decimal point, lower-case boolean) for the ParameterWriter.</summary>
        private static string Normalize(FillCellModel cell)
        {
            string text = cell.Typed!.Trim();
            if (cell.Requirement.Kind == FacetKind.Classification)
            {
                // exporter format: [System]Code (the system as the IDS names it)
                return (cell.ClassificationSystem != null ? "[" + cell.ClassificationSystem + "]" : "") + text;
            }

            switch (IfcDataTypes.Classify(cell.DataType))
            {
                case IfcValueKind.Real:
                    return text.Replace(',', '.');
                case IfcValueKind.Boolean:
                    return LogicalText.Written(text);
                default:
                    return text;
            }
        }
    }
}
