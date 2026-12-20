using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Fields;
using BIMinFormation.Core.Fill;
using BIMinFormation.Core.Prevalidation;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.Services
{
    /// <summary>One line of a fields window: a field of the entity (schema) or a requirement of the .ids, and its path in Revit.</summary>
    internal sealed class FieldItem
    {
        /// <summary>Group in the window: attributes, structure, standard sets, quantities, other requirements, authoring.</summary>
        public string Group { get; set; } = "";

        /// <summary>What it is in the IFC (e.g. <c>Name</c>, <c>Pset_ProjectCommon.FundingSource</c>, <c>Info_Projeto / Codigo</c>).</summary>
        public string Ifc { get; set; } = "";

        /// <summary>Where the exporter reads it in Revit (e.g. "Número do projeto"), or where it comes from.</summary>
        public string Source { get; set; } = "";

        /// <summary>Value in the model now (what the exporter writes).</summary>
        public string Value { get; set; } = "";

        /// <summary>The requirement of the .ids, when a specification asks for it; <c>null</c> = not required.</summary>
        public FillCellModel? Cell { get; set; }

        /// <summary>
        /// A specification asks for it, or it decides which specification applies (it shows with the "Required" filter). Several
        /// elements (<see cref="FieldService.Merge"/>) set it: required when it is in any of them, whatever the cell kept.
        /// </summary>
        public bool Required
        {
            get => _required ?? (Cell != null || Identities != null);
            set => _required = value;
        }

        private bool? _required;

        /// <summary>Several elements with different values (<see cref="Mixed"/>): some of them do not meet the requirement.</summary>
        public bool MixedPending { get; set; }

        /// <summary>
        /// The property decides an identity specification (applicability with a fixed value, e.g. Sistema_Construtivo =
        /// Alvenaria applies "Parede: Alvenaria"; the EOI of BIM PR): value → specification. A value of the list is written
        /// as the classification by that specification (entity, predefined type and the property), user feedback of
        /// 09/12/2026 (one line instead of the "Ficha por identidade" row). <c>null</c> = not an identity property.
        /// </summary>
        public Dictionary<string, Specification>? Identities { get; set; }

        /// <summary>
        /// A specification of the .ids applies by this property (e.g. <c>Sistema_Construtivo = 'Drywall'</c>): a value typed
        /// here plans the requirements again before Apply (report of 10/12/2026, improvement 2).
        /// </summary>
        public bool Condition { get; set; }

        /// <summary>A value typed in this line can change the specifications that apply (identity or condition).</summary>
        public bool Decides => Identities != null || Condition;

        /// <summary>Revit field written when no specification asks (the cell writes otherwise).</summary>
        public BuiltInParameter? Field { get; set; }

        /// <summary>Parameter written by name when no specification asks (IfcDescription, SiteName, Pset_…); <c>null</c> = none.</summary>
        public string? ParameterName { get; set; }

        /// <summary>The parameter is a standard one Revit installs (created with the Autodesk GUID), not an override.</summary>
        public bool StandardParameter { get; set; }

        /// <summary>The standard parameter (installed, or from the exporter's definition, plan I.19 Z4); <c>null</c> = none.</summary>
        public BIMinFormation.Exporter.StandardParameter? Definition { get; set; }

        /// <summary>
        /// The parameter is read by the exporter on the Revit type of the element (<c>on=type</c> in the paths file, e.g.
        /// <c>WINDOW_PARTITIONING_TYPE</c>, plan I.16 V2): read and written on the type.
        /// </summary>
        public bool OnType { get; set; }

        /// <summary>Revit spec of an override parameter that is not text (e.g. <c>length</c>), from the paths file.</summary>
        public string? Spec { get; set; }

        /// <summary>Values the schema accepts for the field (enumeration, boolean) when no specification gives a list.</summary>
        public IReadOnlyList<string>? SchemaChoices { get; set; }

        public bool Multiline { get; set; }

        /// <summary>Why the value cannot be edited here; <c>null</c> = editable.</summary>
        public string? ReadOnly { get; set; }

        /// <summary>Short text for the situation column of a line that is not required (e.g. "escrito pelo exportador").</summary>
        public string? Note { get; set; }

        /// <summary>
        /// The exporter of this Revit does not write the field (measured, or no path measured): nothing the plugin writes reaches
        /// the IFC. Hidden in the windows unless a .ids requires it or the user asks to see them (Settings).
        /// </summary>
        public bool NotExported { get; set; }

        /// <summary>
        /// What the window shows first: the value in the model or, when the .ids gives a single value (or a link proposes
        /// one), that value, written on Apply like in the fill service ("automatic").
        /// </summary>
        public string Initial => Mixed ? "" : Cell != null && Cell.Typed != null ? Cell.Typed : Value;

        /// <summary>IFC type of the value (e.g. <c>IfcBoolean</c>, <c>IfcLabel</c>), from the .ids or the schema.</summary>
        public string? DataType { get; set; }

        /// <summary>
        /// The exporter writes the value by itself (a quantity, a property it derives such as Pset_WallCommon.IsExternal,
        /// Name/Tag): the line is locked and a double click unlocks it after this warning (user feedback of 09/12/2026).
        /// <c>null</c> = not locked.
        /// </summary>
        public string? Locked { get; set; }

        /// <summary>
        /// The Revit parameter the line is linked to in the profile (plan, I.10 F3): the value comes from it, read-only in the
        /// window; <c>null</c> = not linked.
        /// </summary>
        public string? LinkedTo { get; set; }

        /// <summary>Several elements with different values in this line (the window shows it empty).</summary>
        public bool Mixed { get; set; }

        /// <summary>
        /// What the group is, whatever the entity shown: the title of the attributes group names the entity ("Atributos do
        /// IfcWall"), and a value typed in Description has to stay when the entity changes on screen (plan, I.11 F8) or be
        /// merged with an element of another entity. <c>null</c> = <see cref="Group"/>.
        /// </summary>
        public string? GroupKey { get; set; }

        /// <summary>The same line in another element or entity (several elements, F8): group and IFC name.</summary>
        public string Key => (GroupKey ?? Group) + "\n" + Ifc;

        public FieldItem Clone() => (FieldItem)MemberwiseClone();

        /// <summary>
        /// Values for a list in the window (user feedback of 09/12/2026: every enumeration a list): what the .ids accept, else
        /// the schema (enumeration), else true/false for a boolean or a logical.
        /// </summary>
        public IReadOnlyList<string>? Choices
        {
            get
            {
                var choices = Cell?.Choices ?? (Cell?.Requirement.AllowedValues is { Count: > 0 } allowed ? allowed : null)
                              ?? SchemaChoices ?? BooleanChoices(Cell?.DataType ?? DataType);
                return Identities == null ? choices : (choices ?? Array.Empty<string>()).Concat(Identities.Keys).Distinct().ToList();
            }
        }

        /// <summary>
        /// True/false for IfcBoolean and IfcLogical. No "unknown" for a logical (report of 14/12/2026, 1.2): its parameter is a
        /// Revit Yes/No, which holds only 0 or 1, so "unknown" could be chosen and never written.
        /// </summary>
        private static IReadOnlyList<string>? BooleanChoices(string? dataType) =>
            string.Equals(dataType, "IfcBoolean", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dataType, "IfcLogical", StringComparison.OrdinalIgnoreCase)
                ? new[] { "true", "false" }
                : null;
    }

    /// <summary>An IFC entity as it will be exported (one Revit element), and what the .ids ask of it.</summary>
    internal sealed class FieldView
    {
        /// <summary>The Revit element the values are written to (Project Information for project, building and site).</summary>
        public Element? Target { get; set; }

        /// <summary>The IFC entity (e.g. <c>IfcProject</c>, <c>IfcBuildingStorey</c>).</summary>
        public string Entity { get; set; } = "";

        public FillElementRow? Row { get; set; }
        public List<FieldItem> Items { get; } = new List<FieldItem>();
        public string? GlobalId { get; set; }

        /// <summary>Several elements in one window (<see cref="FieldService.Merge"/>): the view of each one; <c>null</c> = one element.</summary>
        public IReadOnlyList<FieldView>? Members { get; set; }

        /// <summary>Specifications of the .ids that apply to the entity.</summary>
        public IReadOnlyList<Specification> Specifications => Members != null
            ? Members.SelectMany(m => m.Specifications).Distinct().ToList()
            : Row?.Specifications ?? (IReadOnlyList<Specification>)Array.Empty<Specification>();

        /// <summary>
        /// The view was planned with values typed or a classification chosen on screen, not read from the model
        /// (<see cref="ElementService.Replan"/>): going back to what the model has needs a new reading.
        /// </summary>
        public bool Replanned { get; set; }

        /// <summary>Entity and predefined type the identity typed writes (the classification boxes show them, plan I.11 F8).</summary>
        public string? IdentityEntity { get; set; }

        public string? IdentityPredefined { get; set; }

        /// <summary>Entity requirements not met (<see cref="FillElementRow.EntityFailures"/>): pending, outside the fields.</summary>
        public IReadOnlyList<string> EntityFailures => Members != null
            ? Members.SelectMany(m => m.EntityFailures).Distinct().ToList()
            : Row?.EntityFailures ?? (IReadOnlyList<string>)Array.Empty<string>();

        /// <summary>What each of <see cref="EntityFailures"/> asks (for a tooltip).</summary>
        public IReadOnlyList<string> EntityDetails => Members != null
            ? Members.SelectMany(m => m.EntityDetails).Distinct().ToList()
            : Row?.EntityDetails ?? (IReadOnlyList<string>)Array.Empty<string>();

        /// <summary>One of <see cref="EntityFailures"/> is the entity itself, not only the predefined type.</summary>
        public bool EntityMismatch => Members != null ? Members.Any(m => m.EntityMismatch) : Row?.EntityMismatch == true;

        /// <summary>Notes of the plan (requirements the window cannot write, e.g. material or partOf).</summary>
        public IReadOnlyList<string> Notes => Members != null
            ? Members.SelectMany(m => m.Notes).Distinct().ToList()
            : Row?.Notes ?? (IReadOnlyList<string>)Array.Empty<string>();
    }

    /// <summary>
    /// The fields of one IFC entity in a window (plan, I.3.1 and I.8): every field the target schema defines for it
    /// (<see cref="EntityFields"/>: attributes, standard sets), each with its path in Revit from the paths file of the exporter
    /// (<see cref="AttributePaths"/>), and what the .ids ask of it. The Project window (IfcProject) and the Spatial Elements
    /// window (site, building, storeys, spaces) use it.
    /// </summary>
    internal static class FieldService
    {
        public static FieldView Build(Document document, PluginContext context, Element target, string entity, string? predefined,
            FillElementRow? row, string? globalId)
        {
            var view = new FieldView { Target = target, Entity = entity, Row = row, GlobalId = row?.State?.GlobalId ?? globalId };
            var cells = row?.Cells ?? new List<FillCellModel>();
            var byRequirement = cells.GroupBy(c => c.Requirement).ToDictionary(g => g.Key, g => g.First());
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            string? Attribute(string name) => values.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;

            foreach (var field in EntityFields.For(entity, predefined, context.SchemaCatalog, context.Exporter, cells.Select(c => c.Requirement)))
            {
                var cell = field.Requirement != null && byRequirement.TryGetValue(field.Requirement, out var found) ? found : null;
                var item = new FieldItem
                {
                    // a property under the name of its set (user feedback of 09/12/2026: "MaisEngBIM", then "Sistema_Construtivo")
                    Group = field.PropertySet ?? GroupText(field.Group, entity),
                    GroupKey = field.PropertySet ?? "\u0001" + field.Group,
                    Ifc = field.PropertySet != null && field.Property != null ? field.Property
                        : field.Group == FieldGroup.Other && cell != null ? cell.Label : field.Name,
                    DataType = cell?.DataType ?? field.DataType,
                    Cell = cell,
                    SchemaChoices = field.Choices,
                    Condition = field.PropertySet != null && field.Property != null && row?.Snapshot != null
                                && row.Snapshot.Conditions.Contains((field.PropertySet, field.Property)),
                    Multiline =field.DataType != null && string.Equals(field.DataType, "IfcText", StringComparison.OrdinalIgnoreCase),
                };

                switch (field.Source)
                {
                    case FieldSource.BuiltIn when Enum.TryParse(field.Parameter, out BuiltInParameter id) && target.get_Parameter(id) is { } parameter:
                        item.Source = parameter.Definition.Name;
                        item.Value = Text(parameter);
                        item.Field = id;
                        item.ReadOnly = parameter.IsReadOnly ? Tr.T("o Revit não deixa alterar este campo") : null;
                        break;
                    case FieldSource.Override:
                    case FieldSource.StandardParameter:
                    case FieldSource.ExporterQuantity when field.Parameter != null:
                        // the site from a model element reads its own parameters (IfcName…) after the Site* of Project Information
                        var path = ModelReader.PathFor(target, field.Path);
                        string name = path != null && path != field.Path && path.Detail != null ? path.Detail : field.Parameter!;
                        // a parameter the exporter reads on the Revit type (plan, I.16 V2): read and written there
                        // or the target is the Revit type itself (the IFC type object, plan I.17 lot T): its own parameter
                        var owner = target is ElementType ? target
                            : path?.OnType == true ? target.Document.GetElement(target.GetTypeId()) : null;
                        item.OnType = owner != null;
                        var existing = (owner ?? target).LookupParameter(name);
                        if (existing == null && target is ElementType && target.LookupParameter(name + "[Type]") is { } variant)
                        {
                            existing = variant; // the exporter reads the "[Type]" variant of an override on a type too
                            name += "[Type]";
                        }
                        else if (existing == null && target is ElementType && field.Source != FieldSource.Override)
                        {
                            // the exporter reads the "[Type]" variant on a type; a missing parameter is created as that variant,
                            // bound to the type (an instance binding of the plain name never reaches the type: "o Revit não
                            // aceitou o valor" writing Pset_WallCommon.Reference on a wall type, I.30)
                            name += "[Type]";
                        }

                        // the native parameter the exporter reads for this standard property (FireRating in "Classificação de
                        // incêndio"…): shown and written there, no Pset_X.Prop created (user decision of 15/12/2026)
                        if (existing == null && field.Source == FieldSource.StandardParameter && field.PropertySet != null && field.Property != null
                            && ModelReader.NativeStandard(target, field.PropertySet, field.Property, out var native, out bool nativeOnType) is { } nativeParameter)
                        {
                            item.Field = native;
                            item.OnType = nativeOnType || target is ElementType;
                            item.Source = Tr.T("parâmetro ") + nativeParameter.Definition.Name + Tr.T(" do Revit, que o exportador lê")
                                          + (nativeOnType ? Tr.T(" no tipo (vale para todos os elementos do tipo)") : "");
                            item.Value = Text(nativeParameter);
                            break;
                        }

                        item.ParameterName = name;
                        item.StandardParameter = field.Source != FieldSource.Override;
                        item.Definition = field.Standard;
                        item.Spec = path?.Spec;
                        item.Source = Tr.T("parâmetro ") + (path != null ? string.Join(Tr.T(" ou "), path.Parameters) : name)
                                      + (item.OnType ? Tr.T(" no tipo (vale para todos os elementos do tipo)") : "")
                                      + (path?.Fallback != null ? Tr.T(" (vazio: ") + FallbackText(target, path) + ")" : "");
                        // the value the exporter writes: the parameter, or what it writes with the parameter empty
                        item.Value = path != null && field.Source == FieldSource.Override
                            ? ModelReader.ValueOf(target, path, Attribute) ?? ""
                            : existing == null ? "" : Text(existing);
                        if (field.Source == FieldSource.ExporterQuantity && item.Value.Length == 0
                            && ValueOrigins.NotCalculatedReason(field.PropertySet ?? "", field.Property ?? "", field.DataType) == null)
                        {
                            item.Locked = Tr.T("O exportador calcula esta quantidade a partir da geometria do modelo.") + "\n"
                                          + Tr.T("Um valor informado aqui substitui o que o exportador escreve no IFC.");
                        }
                        else if (field.ExporterCalculator == "IsExternalCalculator" && existing == null && item.Value.Length == 0
                                 && ModelReader.IsExternalByExporter(target) is { } external)
                        {
                            // what the exporter writes, read as it reads it (user decision of 15/12/2026): shown as the value
                            item.Value = external ? "true" : "false";
                            item.Locked = Tr.T("O exportador escreve ") + LogicalText.Shown(item.Value)
                                          + Tr.T(": sem um parâmetro IsExternal, ele usa a Função do tipo (só Interior dá falso) ou, sem ela, o hospedeiro da porta ou janela; telhados são externos.")
                                          + "\n" + Tr.T("Um valor informado aqui substitui o que o exportador escreve no IFC.");
                        }
                        else if (field.ExporterCalculator != null && existing == null && item.Value.Length == 0)
                        {
                            // the exporter's definition has a calculator for the empty parameter (plan I.19 Z4)
                            item.Locked = Tr.T("Lido no código do exportador: com o parâmetro vazio, ele calcula este valor (") + field.ExporterCalculator
                                          + ").\n" + Tr.T("Um valor informado aqui substitui o que o exportador escreve no IFC.");
                        }

                        if (field.Standard is { IsInstalled: false })
                        {
                            item.Source += Tr.T(" (o Revit não instala; o plugin cria com o nome que o exportador lê)");
                        }

                        // without the parameter, Apply creates it (user feedback of 09/12/2026: Description could not be typed)
                        item.ReadOnly = existing != null && existing.IsReadOnly ? Tr.T("o Revit não deixa alterar este campo")
                            : existing == null && item.StandardParameter && Overrides.StandardRequest(name, field.Standard, context.Exporter) == null
                                ? Tr.T("o Revit não instala o parâmetro ") + name
                                : field.Source == FieldSource.Override && item.Spec == null && existing != null && existing.StorageType != StorageType.String
                                    ? Tr.T("o parâmetro ") + name + Tr.T(" não é de texto")
                                    : null;
                        // the exporter reads it only on the Revit type and the element has none (a DirectShape, modeled in place):
                        // nothing to write, and a parameter on the instance would never be read (plan, I.17 R4-06)
                        if (target is not ElementType && path?.OnType == true && owner == null)
                        {
                            item.ReadOnly = Tr.T("O exportador lê ") + name + Tr.T(" só no tipo da família, e este elemento não tem tipo no Revit.");
                        }

                        // the site from a model element: a Site* of Project Information filled wins over the element's parameter
                        if (path != null && path.ProjectParameters.Count > 0 && ModelReader.ProjectValue(target, path) != null)
                        {
                            string project = path.ProjectParameters.First(p => ModelReader.Text(target.Document.ProjectInformation, p) != null);
                            item.Source = Tr.T("parâmetro ") + project + Tr.T(" das Informações do projeto");
                            item.ReadOnly = Tr.T("O exportador escreve o ") + project + Tr.T(" das Informações do projeto, que vence o parâmetro ") + name
                                            + Tr.T(" do terreno. Para mudar, altere ou esvazie ") + project + Tr.T(" em Gerenciar → Informações do projeto.");
                        }

                        break;
                    case FieldSource.Exporter:
                        // a type's own GlobalId (FamilySymbol): the exporter calculates it only while exporting, so this
                        // Revit cannot show it ahead (plan, I.18 lot X1, R5-01)
                        bool uncalculatedTypeGuid = field.Name == "GlobalId" && view.GlobalId == null && target is FamilySymbol;
                        item.Source = Tr.T("escrito pelo exportador");
                        item.Value = field.Name == "GlobalId" ? view.GlobalId ?? "" : "";
                        item.Note = Tr.T("escrito pelo exportador");
                        item.ReadOnly = uncalculatedTypeGuid
                            ? Tr.T("O exportador do Revit calcula o GlobalId do tipo só na exportação: não se edita.")
                            : field.Path?.From is { } from
                                // what the exporter writes it from, read in its code (from=, plan I.19 Z2)
                                ? Tr.T("O exportador do Revit escreve este valor a partir de: ") + from + Tr.T(". Não se edita.")
                            : field.Group == FieldGroup.Structure
                                ? Tr.T("Estrutura do IFC que o exportador monta (") + field.DataType + Tr.T("): não se edita.")
                                : Tr.T("O exportador do Revit escreve este valor: não se edita.");
                        break;
                    case FieldSource.Classification:
                        item.Source = Tr.T("classificação do elemento (IfcExportAs)");
                        // the one given: a replan with another entity passes the one on screen (none = empty), not the model's
                        item.Value = predefined ?? "";
                        item.Note = Tr.T("pela classificação");
                        item.ReadOnly = Tr.T("A entidade e o tipo predefinido vêm da classificação do elemento (IfcExportAs e tipo predefinido).");
                        break;
                    case FieldSource.ExporterQuantity:
                        // the exporter calculates the base quantities (Export base quantities), not the weights; without a
                        // parameter a value typed cannot get to the IFC (report of 10/12/2026: "não calcula" on every quantity)
                        string? notCalculated = ValueOrigins.NotCalculatedReason(field.PropertySet ?? "", field.Property ?? "", field.DataType);
                        item.Source = notCalculated != null ? Tr.T("não calculada pelo exportador") : Tr.T("calculada pelo exportador");
                        item.Note = item.Source;
                        bool accepts = ValueOrigins.AcceptsQuantityValues(context.Exporter, field.PropertySet, field.Property);
                        item.ReadOnly = notCalculated != null
                            ? accepts
                                ? notCalculated + Tr.T(" e não há parâmetro instalado para esta quantidade")
                                : ValueOrigins.NoQuantityValues(context.Exporter)
                            : accepts ? Tr.T("calculada pelo exportador com 'Exportar quantidades base'") : ValueOrigins.CalculatedOnly(context.Exporter);
                        break;
                    case FieldSource.Requirement:
                        item.Source = cell?.Parameter ?? cell?.Origin.Detail ?? "";
                        item.Value = cell?.ModelValue == null || cell.ModelValue.IsEmpty ? "" : cell.ModelValue.ToString();
                        break;
                    case FieldSource.Unmapped:
                        // the exporter's code writes it, the plugin does not know from where yet (plan I.19 Z3): not a pending line
                        item.Source = Tr.T("escrito pelo exportador (a conferir no IFC)");
                        item.Note = Tr.T("a conferir no IFC");
                        item.ReadOnly = Tr.T("O exportador do Revit grava este atributo, mas o plugin ainda não mapeou de onde vem o valor: confira no IFC exportado.");
                        break;
                    default:
                        item.Source = Tr.T("não sai deste Revit");
                        item.NotExported = true;
                        item.Note = Tr.T("não sai deste Revit");
                        item.ReadOnly = NoneMessage(field, entity, target, context);
                        break;
                }

                // a field without requirement in an element of a model group: what Revit does not let vary by group instance
                // is locked here, as the cells are (I.14 R3-05: only the paste refused them, and all of them)
                if (cell == null && item.ReadOnly == null && !item.OnType && (item.Field != null || item.ParameterName != null))
                {
                    var parameter = item.Field is { } builtIn ? target.get_Parameter(builtIn) : target.LookupParameter(item.ParameterName!);
                    item.ReadOnly = GroupLock(target, parameter, item.Spec == null && IfcDataTypes.Classify(item.DataType) is IfcValueKind.String or IfcValueKind.Unknown);
                }

                // a requirement follows its cell: the value in the model and what the fill service can write
                if (cell != null)
                {
                    item.Value = cell.ModelValue == null || cell.ModelValue.IsEmpty ? item.Value : cell.ModelValue.ToString();
                    // empty in the model: what the exporter writes by itself (Name/Tag "Family:Type:Id", the quantity of the last
                    // check in the IFC), shown as the value (report of 10/12/2026: locked, empty and "pending" while the tree was green)
                    if (item.Value.Length == 0) item.Value = cell.ExporterWrites ?? cell.ExporterValue ?? "";

                    // a property the fill service writes in a plugin parameter (a standard set without an installed parameter in
                    // this Revit, or asked with another data type): the line follows the cell, not the standard path
                    if (cell.Origin.Origin == ValueOrigin.CustomParameter
                        && field.Source is FieldSource.NotExported or FieldSource.StandardParameter)
                    {
                        item.ReadOnly = null;
                        item.NotExported = false;
                        item.Note = null;
                        item.ParameterName = null;
                        item.StandardParameter = false;
                        item.Source = cell.Parameter ?? cell.Origin.Detail ?? "";
                    }
                    else if (field.Source == FieldSource.NotExported && cell.IsWritable)
                    {
                        item.ReadOnly = null;
                        item.NotExported = false;
                        item.Note = null;
                        item.Source = cell.Parameter ?? cell.Origin.Detail ?? "";
                    }

                    // what the exporter writes by itself (a quantity, a property it derives, Name/Tag): locked, a double click
                    // unlocks it in the window (the cell takes the typed value as unlocked)
                    bool empty = cell.ModelValue == null || cell.ModelValue.IsEmpty;
                    bool unlocked = cell.Unlocked;
                    cell.Unlocked = true;
                    bool writableUnlocked = cell.IsWritable;
                    cell.Unlocked = unlocked;
                    // never a pending line: what the exporter writes does not meet the .ids, so the value has to be typed (user
                    // report of 09/12/2026: Name pending and locked)
                    var cellStatus = cell.Evaluate().Status;
                    if (cellStatus is CellStatus.Pending or CellStatus.Invalid or CellStatus.Prohibited)
                    {
                        // the lock of the schema pass ("the exporter calculates…") does not hold here: the value has to be typed
                        // (user report of 16/12/2026: Qto_CoveringBaseQuantities.Width pending and locked)
                        item.Locked = null;
                    }
                    else if (empty && writableUnlocked
                              && (cell.CalculatedBy != null || cell.ExporterWrites != null || cell.Origin.Origin == ValueOrigin.ExporterQuantity))
                    {
                        item.Locked = (cell.CalculatedBy
                                       ?? (cell.ExporterWrites != null ? Tr.T("o exportador escreve: ") + cell.ExporterWrites
                                           : Tr.T("O exportador calcula esta quantidade a partir da geometria do modelo.")))
                                      + "\n" + Tr.T("Um valor informado aqui substitui o que o exportador escreve no IFC.");
                        if (cell.Origin.Origin == ValueOrigin.ExporterQuantity) item.ReadOnly = null;
                    }

                    // linked to a Revit parameter (plan, I.10 F3): the value comes from it, read-only here
                    if (cell.Link != null && (cell.Linked || cell.Derived))
                    {
                        item.LinkedTo = cell.Link.Parameter;
                        item.ReadOnly ??= Tr.T("Vinculado a \"") + LinkText(cell.Link.Parameter) + Tr.T("\": o valor vem de lá. Desfaça o vínculo para digitar.");
                        item.Locked = null;
                    }

                    if (item.ReadOnly == null && item.Locked == null && !cell.IsWritable && !cell.LockedAttribute) item.ReadOnly = cell.Evaluate().Message;
                    if (item.Source.Length == 0) item.Source = cell.Parameter ?? cell.Origin.Detail ?? "";
                }

                if (field.Property != null && field.PropertySet == null) values[field.Property] = item.Value;
                view.Items.Add(item);
            }

            return view;
        }

        /// <summary>
        /// Why a field without requirement cannot take a value of its own in an element of a model group; <c>null</c> = it
        /// can. A text parameter of the project or shared is made to vary by group instance when written (as the fill service
        /// does); a built-in one, or a number, length, integer or yes/no, only changes in Edit Group.
        /// </summary>
        /// <param name="parameter">The parameter in the element; <c>null</c> = Apply creates it.</param>
        /// <param name="text">The value is text (the parameter Apply would create is a text one).</param>
        private static string? GroupLock(Element target, Parameter? parameter, bool text)
        {
            if (target.GroupId == null || target.GroupId == ElementId.InvalidElementId) return null;
            if (parameter == null ? text
                    : !ParameterWriter.FixedInGroup(target, parameter)
                      || parameter.StorageType == StorageType.String && parameter.Definition is InternalDefinition definition
                      && definition.BuiltInParameter == BuiltInParameter.INVALID)
            {
                return null;
            }

            string group = target.Document.GetElement(target.GroupId)?.Name ?? "";
            return Tr.T("elemento do grupo ") + group + Tr.T(": o Revit não deixa este parâmetro ter valor próprio em cada cópia do grupo. ")
                   + Tr.T("Use \"Desagrupar...\" na janela Elementos ou preencha em Editar grupo (vale para todas as cópias)");
        }

        /// <summary>The source of a link as the user reads it (the calculated ones by what they are).</summary>
        internal static string LinkText(string parameter) =>
            parameter == Core.Profile.ParameterMapping.DerivedMaterial ? Tr.T("materiais do elemento")
            : parameter == Core.Profile.ParameterMapping.DerivedWeight ? Tr.T("peso calculado (volume × densidade)")
            : parameter;

        /// <summary>
        /// Several elements in one window (user feedback of 09/12/2026: three walls filled at once): the lines they all have
        /// (same group and IFC name), with the value when it is the same in all, or empty and marked "different values".
        /// A line is required when a specification asks it of any of them; read-only when it is in any of them.
        /// </summary>
        public static FieldView Merge(IReadOnlyList<FieldView> views)
        {
            if (views.Count == 1) return views[0];
            var lead = views[0];
            var byKey = views.Select(v => v.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First())).ToList();
            var entities = views.Select(v => v.Entity).Distinct().ToList();
            var merged = new FieldView
            {
                Target = lead.Target,
                Entity = entities.Count == 1 ? lead.Entity : string.Join(", ", entities),
                Members = views,
            };
            foreach (var item in lead.Items)
            {
                var same = byKey.Select(d => d.TryGetValue(item.Key, out var other) ? other : null).ToList();
                if (same.Any(o => o == null)) continue;
                var copy = item.Clone();
                var values = same.Select(o => o!.Initial.Replace("\r\n", "\n")).Distinct().ToList();
                copy.Mixed = values.Count > 1;
                copy.Value = copy.Mixed ? "" : item.Value;
                // the cell stays for the list of the .ids (the situation of a mixed line says "different values"); required
                // when any of them asks it (report of 10/12/2026: a required line left the "Required" filter)
                copy.Cell = same.Select(o => o!.Cell).FirstOrDefault(c => c != null);
                copy.Required = same.Any(o => o!.Required);
                copy.MixedPending = copy.Mixed && same.Select((o, i) => (Item: o!, views[i].Entity)).Any(m => m.Item.Cell != null
                    && Situation(m.Item, m.Item.Initial, m.Entity).Status is { } status && Pendencies.IsPending(status));
                copy.ReadOnly = same.Select(o => o!.ReadOnly).FirstOrDefault(r => r != null);
                // linked in any of them: read-only above, and the link of that one shown (report of 14/12/2026, EC-04: the
                // line kept the link of the first element only)
                copy.LinkedTo = same.Select(o => o!.LinkedTo).FirstOrDefault(l => l != null);
                copy.Locked = same.All(o => o!.Locked != null) ? item.Locked : null;
                merged.Items.Add(copy);
            }

            return merged;
        }

        private static string FallbackText(Element target, AttributePath path)
        {
            string fallback = path.Fallback!;
            if (fallback.StartsWith("=", StringComparison.Ordinal)) return "\"" + fallback.Substring(1) + "\"";
            if (fallback == "name") return Tr.T("nome no Revit");
            if (fallback == "typename") return Tr.T("Família:Tipo");
            if (fallback == "ifcname") return Tr.T("Família:Tipo:Id");
            if (fallback.StartsWith("project:", StringComparison.Ordinal))
            {
                // the site element with elementorder=first: SiteName of Project Information, then the element's IFC name
                string[] parts = fallback.Substring(8).Split(new[] { '|' }, 2);
                return parts[0].Replace(",", Tr.T(" ou ")) + Tr.T(" das Informações do projeto")
                       + (parts.Length > 1 ? Tr.T(", senão ") + FallbackText(target, path.WithFallback(parts[1])) : "");
            }
            if (fallback == "typeid") return Tr.T("id do tipo no Revit");
            if (fallback.StartsWith("attr:", StringComparison.Ordinal)) return fallback.Substring(5);
            return Enum.TryParse(fallback, out BuiltInParameter id) && target.get_Parameter(id) is { } parameter ? parameter.Definition.Name : fallback;
        }

        /// <summary>
        /// Why a field with no measured path (<see cref="AttributePathKind.None"/>) is read only (plan, I.18 lot X3, R5-02
        /// item 3, R5-05 and R5-08 item 1).
        /// </summary>
        private static string NoneMessage(EntityField field, string entity, Element target, PluginContext context)
        {
            if (field.Path is { Kind: AttributePathKind.None, TypeObject: { } typeObject })
            {
                if (target is not ElementType && target.GetTypeId() == ElementId.InvalidElementId)
                {
                    // the element has no Revit type: the typeObject the exporter creates for it is its own (Tag = the
                    // element id), and never receives this value (measured: a DirectShape as IfcWindow, R5-05)
                    return Tr.T("Medido: o exportador deste Revit grava este valor só no ") + typeObject
                           + Tr.T(" (o tipo da família). Este elemento não tem tipo no Revit, e o ") + typeObject
                           + Tr.T(" que o exportador cria para ele não recebe este valor.");
                }

                var typePath = AttributePaths.Find(context.SchemaCatalog, typeObject, field.Name, context.Exporter.Year);
                if (typePath is { Kind: AttributePathKind.None })
                {
                    // the type object's own line is also "none" (measured, R5-02: IfcWindowType.PartitioningType in 2027):
                    // neither the occurrence nor the type gets the value from this Revit
                    return Tr.T("Medido: o exportador deste Revit não escreve este valor nem no ") + entity
                           + Tr.T(" nem no ") + typeObject + ".";
                }

                return Tr.T("Medido: o exportador deste Revit grava este valor só no ") + typeObject
                       + Tr.T(" (o tipo da família), não no ") + entity
                       + Tr.T(". A faceta de atributo do .ids confere o ") + entity + Tr.T(", não o tipo.")
                       + Tr.T(" Preencha no nó do tipo (Família: Tipo), campo ") + field.Name + ".";
            }

            if (field.Path?.Kind == AttributePathKind.None)
            {
                // the cause read in the exporter's code (cause=, plan I.19 Z2)
                if (Prevalidator.FixedValue(field.Path) is { } written)
                    return Tr.T("Lido no código do exportador: ele escreve sempre ") + written + Tr.T(" neste atributo do ") + entity + ".";
                if (field.Path.Cause == "null")
                    return Tr.T("Lido no código do exportador: ele nunca escreve este atributo do ") + entity + ".";
                if (field.Path.Cause == "schema")
                    return Tr.T("Lido no código do exportador: ele não escreve este atributo do ") + entity + Tr.T(" neste esquema do IFC.");
                return Tr.T("Medido: o exportador do Revit não escreve este atributo do ") + entity + ".";
            }

            if (field.ProvenNotWritten && field.PropertySet != null && ExporterMap.For(context.Exporter.Year) is { } setMap)
            {
                // a standard property the exporter's own Pset definitions do not have (plan I.19 Z4)
                return Tr.T("Lido no código do exportador: o revit-ifc ") + setMap.Branch + Tr.T(" não define esta propriedade em ")
                       + field.PropertySet + Tr.T(" neste esquema. Só sai num conjunto do usuário com esse nome, quando um .ids a pede.");
            }

            if (field.ProvenNotWritten && ExporterMap.For(context.Exporter.Year) is { } map)
            {
                // no line, and no function of the exporter's code writes it (inventory, plan I.19 Z3)
                return Tr.T("Lido no código do exportador: nenhuma função do revit-ifc ") + map.Branch
                       + Tr.T(" grava este atributo do ") + entity + Tr.T(". Não sai no IFC exportado deste Revit.");
            }

            if (field.Group == FieldGroup.Structure)
            {
                return string.IsNullOrEmpty(field.DataType)
                    ? Tr.T("Estrutura do IFC: nenhum caminho medido no Revit.")
                    : Tr.T("Estrutura do IFC (") + field.DataType + Tr.T("): nenhum caminho medido no Revit.");
            }

            return Tr.T("Nenhum caminho medido no Revit para este campo: não sai no IFC exportado deste Revit.");
        }

        private static string GroupText(FieldGroup group, string entity) => group switch
        {
            FieldGroup.Attributes => Tr.T("Atributos do ") + entity,
            FieldGroup.Structure => Tr.T("Estrutura (escrita pelo exportador)"),
            FieldGroup.PropertySets => Tr.T("Psets padrão"),
            FieldGroup.Quantities => Tr.T("Quantidades"),
            _ => Tr.T("Outras exigências dos .ids"),
        };

        internal static string Text(Parameter parameter) => parameter.StorageType == StorageType.String
            ? parameter.AsString() ?? ""
            : !parameter.HasValue ? ""
            // yes/no as the IFC boolean (the list of the window), not the Revit text (Sim/Não)
            : parameter.StorageType == StorageType.Integer && parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo
                ? parameter.AsInteger() != 0 ? "true" : "false"
                : parameter.AsValueString() ?? "";

        /// <summary>Text of the situation column: the requirement's, or why the line is not required.</summary>
        public static (string Text, CellStatus? Status, string Detail) Situation(FieldItem item, string typed, string entity)
        {
            if (item.Mixed && typed.Length == 0)
            {
                return (Tr.T("valores diferentes"), item.MixedPending ? CellStatus.Pending : (CellStatus?)null,
                    Tr.T("Os elementos escolhidos têm valores diferentes aqui. Um valor informado vale para todos eles.")
                    + (item.MixedPending ? "\n" + Tr.T("Em algum deles a exigência não está atendida.") : ""));
            }

            // a value of the model emptied on screen (plan, I.15 U1): Apply clears it, not "pending"
            if (typed.Trim().Length == 0 && item.ReadOnly == null && !item.Mixed && item.LinkedTo == null
                && (item.Cell != null ? item.Cell.ModelValue != null && !item.Cell.ModelValue.IsEmpty : item.Value.Trim().Length > 0))
            {
                return (Tr.T("será apagado (falta Aplicar)"), CellStatus.Changed,
                    Tr.T("O valor foi apagado aqui. Aplicar deixa o parâmetro vazio no Revit."));
            }

            if (item.Cell == null)
            {
                return item.Note != null
                    ? (item.Note, null, item.ReadOnly ?? "")
                    : (Tr.T("não exigido"), null, Tr.T("Nenhuma ficha dos .ids pede este valor do ") + entity + ".");
            }

            var cell = item.Cell;
            string? before = cell.Typed;
            bool fromIds = cell.FromIds;
            bool unlocked = cell.Unlocked;
            string current = cell.ModelValue == null || cell.ModelValue.IsEmpty ? cell.ExporterWrites ?? cell.ExporterValue ?? "" : cell.ModelValue.ToString();
            cell.Typed = typed == current ? null : typed;
            if (cell.Typed != null) cell.Unlocked = true;
            try
            {
                var result = cell.Evaluate();
                return (cell.StatusText(), result.Status, cell.Specs + (string.IsNullOrEmpty(result.Message) ? "" : "\n" + result.Message));
            }
            finally
            {
                cell.Typed = before;
                cell.FromIds = fromIds;
                cell.Unlocked = unlocked;
            }
        }

        /// <summary>
        /// Why the requirement of the line refuses a value (pattern, range, positive, prohibited, outside the list), as the line
        /// would say it with the value typed; <c>null</c> = accepted, or no requirement (the paste, I.14 R3-04).
        /// </summary>
        public static string? Refusal(FieldItem item, string value)
        {
            if (item.Cell == null) return null;
            var cell = item.Cell;
            string? before = cell.Typed;
            bool fromIds = cell.FromIds;
            bool unlocked = cell.Unlocked;
            cell.Typed = value;
            cell.Unlocked = true;
            try
            {
                var result = cell.Evaluate();
                return result.Status is CellStatus.Invalid or CellStatus.Prohibited
                    ? string.IsNullOrEmpty(result.Message) ? Tr.T("valor recusado pela exigência dos .ids") : result.Message
                    : null;
            }
            finally
            {
                cell.Typed = before;
                cell.FromIds = fromIds;
                cell.Unlocked = unlocked;
            }
        }

        /// <summary>
        /// Writes the values typed (item → text), in one undo step: the requirements through the fill service (it creates
        /// the plugin parameters the .ids need), the other fields straight to the target element (the override or standard
        /// parameter is created when the project does not have it). Returns the number of values written and the failures.
        /// </summary>
        public static (int Written, List<string> Failures) Apply(Document document, PluginContext context, FieldView view,
            IReadOnlyDictionary<FieldItem, string> typed, string parametersFile, ApplyStats? stats = null)
        {
            // several elements: what changed in the window goes to each one (only where it differs), in one undo step
            if (view.Members != null)
            {
                // changed in the window, or a value shown (typed or proposed by the .ids) that some element does not have yet
                // (report of 10/12/2026: the value proposed for the empty element was never written when the first had it)
                var memberValues = view.Members.Select(m => m.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First().Value)).ToList();
                var asked = typed.Where(p => p.Key.ReadOnly == null
                                             && (Lines(p.Value) != Lines(p.Key.Initial)
                                                 || p.Value.Trim().Length > 0
                                                 && memberValues.Any(m => m.TryGetValue(p.Key.Key, out string? v) && Lines(v) != Lines(p.Value))))
                    .ToDictionary(p => p.Key.Key, p => p.Value);
                Log.Info(view.Entity + ": " + asked.Count + " changed for " + view.Members.Count + " elements");
                if (asked.Count == 0) return (0, new List<string>());
                var work = view.Members.Select(member => (View: member, Values: (IReadOnlyDictionary<FieldItem, string>)member.Items
                    .GroupBy(i => i.Key).Select(g => g.First()).Where(i => asked.ContainsKey(i.Key)).ToDictionary(i => i, i => asked[i.Key]))).ToList();
                return ApplyMany(document, context, work, parametersFile, view.Entity, stats);
            }

            return ApplyMany(document, context, new[] { (view, typed) }, parametersFile, view.Entity, stats);
        }

        /// <summary>What an Apply did besides the values written (plan, I.15 U1: the values emptied, said apart in the footer).</summary>
        internal sealed class ApplyStats
        {
            /// <summary>Values emptied (included in the count of written values).</summary>
            public int Cleared { get; set; }
        }

        /// <summary>
        /// Empties a parameter (plan, I.15 U1): text is set to "", any other storage is cleared only where Revit allows it
        /// (<c>ClearValue</c>, a shared parameter with HideWhenNoValue); never a 0 written as if it were empty. Returns 1 when
        /// it changed, 0 when it was already empty; throws with the reason when Revit does not let it be empty.
        /// </summary>
        internal static int Clear(Parameter? parameter)
        {
            if (parameter == null) return 0; // no parameter: nothing to empty
            if (parameter.IsReadOnly) throw new InvalidOperationException(Tr.T("o Revit não deixa alterar este campo"));
            if (parameter.StorageType == StorageType.String)
            {
                if ((parameter.AsString() ?? "").Length == 0) return 0;
                if (!parameter.Set("")) throw new InvalidOperationException(Tr.T("o Revit não aceitou o valor"));
                return 1;
            }

            if (!parameter.HasValue) return 0;
            bool cleared;
            try
            {
                cleared = parameter.ClearValue();
            }
            catch (Exception ex)
            {
                Log.Info("ClearValue " + parameter.Definition.Name + ": " + ex.Message);
                cleared = false;
            }

            if (!cleared)
            {
                throw new InvalidOperationException(Tr.T("o Revit não deixa este parâmetro (número, sim/não) ficar vazio: informe um valor"));
            }

            return 1;
        }

        /// <summary>The text with Windows line breaks as "\n", to compare a typed value with a stored one.</summary>
        internal static string Lines(string? text) => (text ?? "").Replace("\r\n", "\n");

        /// <summary>
        /// Writes the values of several items at once (I.14 P5: a paste in N elements made up to 4 transactions per element,
        /// each with its parameter creation and DocumentChanged): the identities in one classification, the identities emptied
        /// in one transaction, the requirements in one call of the fill service, the other fields in one transaction (each
        /// missing parameter created once, for the categories of every element). A batch that Revit undoes at the end (one
        /// element refused) is written element by element. Several items: the failures name the element.
        /// </summary>
        public static (int Written, List<string> Failures) ApplyMany(Document document, PluginContext context,
            IReadOnlyList<(FieldView View, IReadOnlyDictionary<FieldItem, string> Values)> work, string parametersFile, string? title = null,
            ApplyStats? stats = null)
        {
            var failures = new List<string>();
            int written = 0;
            int emptied = 0;
            bool many = work.Count > 1;
            string Prefix(Element target) => many ? target.Name + " [" + target.Id.IdValue() + "]: " : "";
            title ??= work.Count > 0 ? work[0].View.Entity : "";

            var identities = new List<(Element Element, string? Predefined, Specification Identity)>();
            var cleared = new List<(Element Target, FieldItem Item)>();
            var rows = new List<(FillElementRow Row, Element Target, List<(FieldItem Item, string Value)> Cells)>();
            var plain = new List<(Element Target, FieldItem Item, string Value)>();
            foreach (var (view, values) in work)
            {
                var target = view.Target;
                if (target == null || !target.IsValidObject) continue;
                // what differs from the model: typed, or given by the .ids (automatic), as in the fill service
                var changed = values.Where(p => p.Key.ReadOnly == null && Lines(p.Value) != Lines(p.Key.Value)).ToList();
                var cells = new List<(FieldItem Item, string Value)>();
                foreach (var (item, value) in changed.Select(p => (p.Key, p.Value)))
                {
                    if (item.Identities != null && item.Identities.ContainsKey(value.Trim()))
                    {
                        // the property that decides an identity specification: written as the classification by it (entity,
                        // predefined type and the property, with the plugin parameter created), with the predefined type of now
                        string? predefined = ClassificationService.Row(document, context, target).CurrentPredefined ?? view.Row?.State?.PredefinedType;
                        identities.Add((target, predefined, item.Identities[value.Trim()]));
                        Log.Info(view.Entity + ": " + item.Group + "." + item.Ifc + " = " + value.Trim() + " (" + item.Identities[value.Trim()].Name + ")");
                    }
                    else if (item.Identities != null && value.Trim().Length == 0)
                    {
                        cleared.Add((target, item)); // the identity emptied: the parameter is cleared
                    }
                    else if (item.Identities != null && item.Cell == null)
                    {
                        // a value outside the specifications, without a requirement to write it: nowhere to go
                        failures.Add(Prefix(target) + item.Group + "." + item.Ifc + ": " + Tr.T("escolha um valor da lista (cada um aplica uma ficha)"));
                    }
                    else if (item.Cell != null)
                    {
                        if (view.Row != null) cells.Add((item, value));
                    }
                    else
                    {
                        plain.Add((target, item, value));
                    }
                }

                if (cells.Count > 0) rows.Add((view.Row!, target, cells));
            }

            Log.Info(title + ": " + work.Count + " item(s), " + identities.Count + " identity(ies), " + cleared.Count + " cleared, "
                     + rows.Sum(r => r.Cells.Count) + " requirement(s), " + plain.Count + " other field(s)");
            if (identities.Count == 0 && cleared.Count == 0 && rows.Count == 0 && plain.Count == 0) return (0, failures);

            using var group = new TransactionGroup(document, Tr.T("BIMinFormation: ") + title);
            group.Start();
            if (identities.Count > 0)
            {
                var summary = ElementService.ClassifyIdentities(document, context, identities, parametersFile);
                written += summary.Applied;
                failures.AddRange(summary.Failures);
            }

            if (cleared.Count > 0)
            {
                using var transaction = new Transaction(document, Tr.T("BIMinFormation: ") + title);
                transaction.Start();
                var watch = TransactionResult.Watch(transaction);
                int count = cleared.Sum(c => ClassificationService.ClearIdentity(context, c.Target, c.Item.Group, c.Item.Ifc, c.Item.Identities!.Values));
                if (count > 0)
                {
                    string? undone = TransactionResult.Commit(transaction, watch);
                    if (undone != null) failures.Add(undone);
                    else {
                        written += count;
                        emptied += count; // the identity emptied is a clear: the footer says "apagado" (I.17 R4-03)
                    }
                }
                else
                {
                    transaction.RollBack();
                }
            }

            if (rows.Count > 0)
            {
                // the cells are those on screen: what Apply puts in them is taken back at the end, so a refused value still
                // counts as typed and not applied (it was taken as the value of the line: "nothing to write" the next time)
                var screen = rows.SelectMany(r => r.Row.Cells).Distinct().Select(c => (Cell: c, c.Typed, c.FromIds, c.Unlocked)).ToList();
                foreach (var (row, _, cells) in rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        cell.Typed = null;
                        cell.ClearRequested = false;
                    }

                    foreach (var (item, value) in cells)
                    {
                        item.Cell!.Typed = value.Replace("\r\n", "\n");
                        item.Cell.FromIds = false;
                        item.Cell.Unlocked = true;
                        // emptied on screen while the model has a value: a request to clear it (plan, I.15 U1)
                        item.Cell.ClearRequested = value.Trim().Length == 0 && item.Cell.ModelValue != null && !item.Cell.ModelValue.IsEmpty;
                    }
                }

                var summary = FillService.Apply(document, context, rows.Select(r => r.Row).ToList(), parametersFile);
                if (summary.Written + summary.Cleared == 0 && summary.Failures.Count > 0 && rows.Count > 1 && rows.Any(r => r.Row.Cells.Any(c => c.ToWrite())))
                {
                    // the batch was refused as a whole: each element alone, so one element does not stop the others
                    foreach (var (row, _, _) in rows)
                    {
                        var one = FillService.Apply(document, context, new[] { row }, parametersFile);
                        written += one.Written + one.Cleared;
                        emptied += one.Cleared;
                        failures.AddRange(one.Failures);
                    }
                }
                else
                {
                    written += summary.Written + summary.Cleared;
                    emptied += summary.Cleared;
                    failures.AddRange(summary.Failures);
                }

                foreach (var (_, target, cells) in rows)
                {
                    foreach (var (item, _) in cells.Where(p => !p.Item.Cell!.ToWrite() && p.Item.Cell.Evaluate().Status is CellStatus.Invalid or CellStatus.Prohibited))
                    {
                        failures.Add(Prefix(target) + item.Ifc + ": " + item.Cell!.Evaluate().Message);
                    }

                    // never in silence: a clear the fill service could not do (linked, locked) says why
                    foreach (var (item, _) in cells.Where(p => p.Item.Cell!.ClearRequested && !p.Item.Cell.ToWrite()))
                    {
                        var cell = item.Cell!;
                        string why = cell.Linked || cell.Derived || cell.CopyFrom != null ? Tr.T("vinculado: o valor vem do parâmetro vinculado")
                            : cell.NotWritten ?? cell.GroupLocked ?? cell.Conflict ?? Tr.T("o Revit não deixa alterar este campo");
                        failures.Add(Prefix(target) + item.Ifc + ": " + Tr.T("não apagado: ") + why);
                    }

                    foreach (var (item, _) in cells) item.Cell!.ClearRequested = false;
                }

                foreach (var (cell, typed, fromIds, unlocked) in screen)
                {
                    cell.Typed = typed;
                    cell.FromIds = fromIds;
                    cell.Unlocked = unlocked;
                }
            }

            if (plain.Count > 0)
            {
                var attempt = new List<string>();
                var (count, undone, plainCleared) = WritePlain(document, plain, parametersFile, context.Exporter, attempt, Prefix);
                if (undone != null && plain.Select(p => p.Target.Id).Distinct().Count() > 1)
                {
                    // one element refused at the end undid the batch: each element alone
                    foreach (var one in plain.GroupBy(p => p.Target.Id.IdValue()))
                    {
                        var (alone, refused, aloneCleared) = WritePlain(document, one.ToList(), parametersFile, context.Exporter, failures, Prefix);
                        written += alone;
                        emptied += aloneCleared;
                        if (refused != null) failures.Add(Prefix(one.First().Target) + refused);
                    }
                }
                else
                {
                    written += count;
                    emptied += plainCleared;
                    failures.AddRange(attempt);
                    if (undone != null) failures.Insert(0, undone);
                }
            }

            if (written > 0) group.Assimilate();
            else group.RollBack();
            if (stats != null) stats.Cleared += written > 0 ? emptied : 0;
            return (written, failures);
        }

        /// <summary>
        /// The fields without requirement, in one transaction: each parameter the project lacks is created once and bound to
        /// the categories of every element; a text parameter of a copy of a model group is made to vary by group instance
        /// (I.14 R3-05). Returns the values written, or the reason Revit undid the transaction.
        /// </summary>
        private static (int Written, string? Undone, int Cleared) WritePlain(Document document, IReadOnlyList<(Element Target, FieldItem Item, string Value)> plain,
            string parametersFile, ExporterCatalog exporter, List<string> failures, Func<Element, string> prefix)
        {
            int cleared = 0;
            using var transaction = new Transaction(document, Tr.T("BIMinFormation: valores"));
            transaction.Start();
            var watch = TransactionResult.Watch(transaction);
            var writer = new ParameterWriter(document, parametersFile);
            var problems = new Dictionary<string, string>(StringComparer.Ordinal);
            // where the parameter is: the element, or its Revit type when the exporter reads it there (plan, I.16 V2)
            Element Owner(Element target, FieldItem item) => item.OnType ? FillService.TypeOwner(document, target) : target;
            foreach (var missing in plain.Where(p => p.Item.Field == null && p.Item.ParameterName != null && p.Value.Trim().Length > 0
                                                     && Owner(p.Target, p.Item).LookupParameter(p.Item.ParameterName) == null)
                         .GroupBy(p => (Name: p.Item.ParameterName!, p.Item.OnType)))
            {
                var item = missing.First().Item;
                string missingName = missing.Key.Name; // one parameter per (name, on the type or not), I.17 R4-06
                try
                {
                    var request = item.StandardParameter ? Overrides.StandardRequest(missingName, item.Definition, exporter)
                        : item.Spec == "length" ? Overrides.LengthRequest(missingName)
                        : item.OnType ? Overrides.TypeRequest(missingName)
                        : Overrides.Request(missingName);
                    if (request == null) throw new InvalidOperationException(Tr.T("o Revit não instala o parâmetro ") + missingName);
                    var categories = missing.Select(p => p.Target.Category).Where(c => c != null)
                        .GroupBy(c => c.Id.IdValue()).Select(g => g.First()).ToList();
                    writer.Ensure(request, categories);
                }
                catch (Exception ex)
                {
                    problems[missingName] = ex.Message;
                }
            }

            int written = 0;
            var types = new HashSet<(long Type, string Name)>();
            foreach (var (target, item, value) in plain)
            {
                if (item.Field == null && item.ParameterName != null && !problems.ContainsKey(item.ParameterName))
                {
                    try
                    {
                        if (Owner(target, item) is FamilySymbol symbol) types.Add((symbol.Id.IdValue(), item.ParameterName));
                    }
                    catch (InvalidOperationException)
                    {
                        // no Revit type: the write below reports it
                    }
                }

                if (item.Field == null && item.ParameterName != null && problems.TryGetValue(item.ParameterName, out string? problem))
                {
                    failures.Add(prefix(target) + item.Ifc + ": " + problem);
                    continue;
                }

                var parameter = item.Field is { } field ? Owner(target, item).get_Parameter(field)
                    : item.ParameterName != null ? Owner(target, item).LookupParameter(item.ParameterName) : null;
                if (parameter != null && parameter.StorageType == StorageType.String && item.Field == null && !item.OnType
                    && target.GroupId != ElementId.InvalidElementId)
                {
                    // a copy of a model group: the text parameter varies by group instance, or Revit undoes the whole
                    // transaction ("only in Edit Group"; I.14 R3-05)
                    try
                    {
                        ParameterWriter.AllowValueInGroup(target, parameter, item.ParameterName ?? item.Ifc);
                    }
                    catch (InvalidOperationException ex)
                    {
                        failures.Add(prefix(target) + item.Ifc + ": " + ex.Message);
                        continue;
                    }
                }

                if (value.Trim().Length == 0)
                {
                    // emptied on screen (plan, I.15 U1): cleared, never a 0 written as if it were empty
                    try
                    {
                        if (Clear(parameter) > 0)
                        {
                            written++;
                            cleared++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add(prefix(target) + item.Ifc + ": " + ex.Message);
                    }

                    continue;
                }

                if (parameter == null || parameter.IsReadOnly || !Set(parameter, value.Replace("\r\n", "\n"), item.Spec))
                {
                    failures.Add(prefix(target) + item.Ifc + ": " + Tr.T("o Revit não aceitou o valor"));
                    continue;
                }

                written++;
            }

            // the same values on the hidden symbols the exporter reads in 2027 (OriginalSymbols, plan I.18.2)
            int mirrored = 0;
            foreach (var (type, name) in types)
            {
                try
                {
                    mirrored += OriginalSymbols.Mirror(document.GetElement(type.ToElementId()), name);
                }
                catch (Exception ex)
                {
                    failures.Add(name + ": " + ex.Message);
                }
            }

            if (written + mirrored == 0)
            {
                transaction.RollBack();
                return (0, null, 0);
            }

            string? undone = TransactionResult.Commit(transaction, watch);
            return undone != null ? (0, undone, 0) : (written, null, cleared);
        }

        /// <summary>Writes a typed text in a parameter of any storage: text as is, yes/no, integer, or a value in the project units.</summary>
        /// <param name="spec"><c>length</c>: the value is in metres, as the window shows it (read in metres from the paths file),
        /// with a decimal point or comma; converted to Revit units (report of 10/12/2026: written in the display units).</param>
        internal static bool Set(Parameter parameter, string value, string? spec = null)
        {
            if (spec == "length" && parameter.StorageType == StorageType.Double)
            {
                string text = value.Trim().Replace(',', '.');
                if (text.Length == 0) return false; // empty is a clear (Clear), never 0
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double metres)
                       && parameter.Set(UnitUtils.ConvertToInternalUnits(metres, UnitTypeId.Meters));
            }

            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.Set(value);
                case StorageType.Integer when parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo:
                    string flag = value.Trim().ToUpperInvariant();
                    if (flag is "TRUE" or "SIM" or "YES" or "1") return parameter.Set(1);
                    if (flag is "FALSE" or "NÃO" or "NAO" or "NO" or "0") return parameter.Set(0);
                    return false;
                case StorageType.Integer:
                    return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int number) && parameter.Set(number);
                case StorageType.Double:
                    return value.Trim().Length > 0 && parameter.SetValueString(value.Trim()); // empty: Clear, never 0
                default:
                    return false;
            }
        }
    }
}
