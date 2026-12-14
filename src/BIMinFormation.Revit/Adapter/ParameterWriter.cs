using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Classification;
using BIMinFormation.Core.Fill;
using BIMinFormation.Exporter;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>A parameter the plugin creates (or reuses) and binds to categories.</summary>
    public sealed class ParameterRequest
    {
        public string Name { get; }
        public ForgeTypeId Spec { get; }
        public Guid Guid { get; }
        public bool IsType { get; }

        public ParameterRequest(string name, ForgeTypeId spec, Guid guid, bool isType)
        {
            Name = name;
            Spec = spec;
            Guid = guid;
            IsType = isType;
        }

        /// <summary>Parameter for <c>Set.Property</c> with the exporter type and a deterministic GUID.</summary>
        public static ParameterRequest For(string propertySet, string property, ExporterDataType dataType, bool isType,
            string? specOverride = null, string? name = null)
        {
            string specName = specOverride ?? dataType.RevitSpec
                ?? throw new InvalidOperationException(Tr.T("Sem especificação do Revit para ") + dataType.IdsDataType);
            var spec = RevitSpecs.Resolve(specName) ?? throw new InvalidOperationException(Tr.T("Especificação desconhecida: ") + specName);
            string parameterName = name ?? propertySet + "." + property + (isType ? "[Type]" : "");
            // one name, one GUID (plan I.22): Revit refuses a second definition of a name, and a standard property that the
            // view of one schema leaves out (user set read by the same name) is the standard parameter in the other schema
            var installed = InstalledParameters.Current.Request(parameterName);
            Guid guid = installed != null && installed.Spec == spec && installed.IsType == isType
                ? installed.Guid
                : ParameterGuid.For(propertySet, property, dataType.PropertyType!, isType);
            return new ParameterRequest(parameterName, spec, guid, isType);
        }
    }

    /// <summary>
    /// Every write of the plugin to the model: creates and binds shared parameters, writes values and the export
    /// parameters. Does not open a transaction: the caller groups everything in a single transaction (undo in one step).
    /// Each write only changes what differs (applying again changes nothing) and returns how many values changed.
    /// </summary>
    public sealed class ParameterWriter
    {
        public const string GroupName = "BIMinFormation";

        private readonly Document _document;
        private readonly Application _application;
        private readonly string _parametersFile;

        public ParameterWriter(Document document, string parametersFile)
        {
            _document = document;
            _application = document.Application;
            _parametersFile = parametersFile;
        }

        /// <summary>Default plugin parameter file, in %AppData%\BIMinFormation.</summary>
        public static string DefaultParametersFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIMinFormation",
                "BIMinFormation-parametros.txt");

        /// <summary>Makes sure the parameter exists in the project and is bound to the requested categories.</summary>
        public void Ensure(ParameterRequest request, IEnumerable<Category> categories)
        {
            // binding happens with the plugin parameter file open and alive: in Revit 2025+ (.NET 8/10) the definition becomes
            // invalid ("The referenced object is not valid") when the user's file comes back or when the DefinitionFile is
            // collected by .NET before the binding (intermittent in 2027)
            string previous = _application.SharedParametersFilename;
            DefinitionFile? file = null;
            try
            {
                // the project already has the name under another GUID (created before I.22, or by someone else): use it
                var bound = Bound(request);
                if (bound != null)
                {
                    Bind(bound.Value.Definition, bound.Value.Guid, request, categories);
                    return;
                }

                file = Open();
                var definition = Definition(file, request);
                Bind(definition, definition.GUID, request, categories);
            }
            finally
            {
                GC.KeepAlive(file);
                _application.SharedParametersFilename = previous;
            }
        }

        /// <summary>The shared parameter of the project with the name of the request, the requested GUID first.</summary>
        private (Definition Definition, Guid Guid)? Bound(ParameterRequest request)
        {
            (Definition Definition, Guid Guid)? other = null;
            bool otherSpec = false;
            for (var iterator = _document.ParameterBindings.ForwardIterator(); iterator.MoveNext();)
            {
                if (iterator.Key is not InternalDefinition definition || definition.Name != request.Name
                    || _document.GetElement(definition.Id) is not SharedParameterElement shared) continue;
                if (shared.GuidValue == request.Guid) return (definition, shared.GuidValue);
                if (definition.GetDataType() == request.Spec && iterator.Current is TypeBinding == request.IsType)
                    other = (definition, shared.GuidValue);
                else otherSpec = true;
            }

            if (other == null && otherSpec) throw Clash(request.Name);
            return other;
        }

        private static InvalidOperationException Clash(string name) =>
            new InvalidOperationException(Tr.T("Parâmetro '") + name + Tr.T("' já existe com outro tipo de dado: apague ou renomeie o existente"));

        private void Bind(Definition definition, Guid guid, ParameterRequest request, IEnumerable<Category> categories)
        {
            var map = _document.ParameterBindings;
            var existing = map.get_Item(definition) as ElementBinding;
            var set = _application.Create.NewCategorySet();
            if (existing != null)
            {
                foreach (Category category in existing.Categories)
                {
                    set.Insert(category);
                }
            }

            bool changed = existing == null;
            foreach (var category in categories.Where(c => c.AllowsBoundParameters))
            {
                if (!set.Contains(category))
                {
                    set.Insert(category);
                    changed = true;
                }
            }

            if (!changed)
            {
                AllowVaryBetweenGroups(guid, request);
                return;
            }

            Binding binding = request.IsType
                ? (Binding)_application.Create.NewTypeBinding(set)
                : _application.Create.NewInstanceBinding(set);
            if (existing == null)
            {
                map.Insert(definition, binding, GroupTypeId.Ifc);
            }
            else
            {
                // ReInsert can erase the values already written: in the Snowdon Towers sample (workshared, 32 categories) the
                // codes of every category but walls vanished, with either definition; kept here and written back
                var kept = Values(existing, guid, request.IsType);
                map.ReInsert(definition, binding, GroupTypeId.Ifc);
                AllowVaryBetweenGroups(guid, request);
                Restore(kept, guid, request.Name);
                return;
            }

            AllowVaryBetweenGroups(guid, request);
        }

        /// <summary>The values of the parameter in the elements (or types) of the categories bound so far.</summary>
        private List<KeptValue> Values(ElementBinding binding, Guid guid, bool isType)
        {
            var categories = binding.Categories.Cast<Category>().Select(c => c.Id).ToList();
            var kept = new List<KeptValue>();
            if (categories.Count == 0) return kept;
            var collector = new FilteredElementCollector(_document).WherePasses(new ElementMulticategoryFilter(categories));
            collector = isType ? collector.WhereElementIsElementType() : collector.WhereElementIsNotElementType();
            foreach (var element in collector)
            {
                var parameter = element.get_Parameter(guid);
                if (parameter == null || !parameter.HasValue) continue;
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        if (!string.IsNullOrEmpty(parameter.AsString())) kept.Add(new KeptValue(element.Id, parameter.AsString()));
                        break;
                    case StorageType.Integer:
                        kept.Add(new KeptValue(element.Id, parameter.AsInteger()));
                        break;
                    case StorageType.Double:
                        kept.Add(new KeptValue(element.Id, parameter.AsDouble()));
                        break;
                    case StorageType.ElementId:
                        kept.Add(new KeptValue(element.Id, parameter.AsElementId()));
                        break;
                }
            }

            return kept;
        }

        /// <summary>Writes back the values the ReInsert erased (a grouped element whose parameter cannot vary is skipped and logged).</summary>
        private void Restore(List<KeptValue> kept, Guid guid, string name)
        {
            int restored = 0, skipped = 0, failed = 0;
            foreach (var value in kept)
            {
                var element = _document.GetElement(value.Id);
                var parameter = element?.get_Parameter(guid);
                if (parameter == null || parameter.IsReadOnly || value.Same(parameter)) continue;
                if (element!.GroupId != ElementId.InvalidElementId && parameter.Definition is InternalDefinition { VariesAcrossGroups: false })
                {
                    skipped++;
                    continue;
                }

                try
                {
                    value.Set(parameter);
                    restored++;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    // one element that refuses (e.g. borrowed by another user in a workshared model) does not stop the others
                    failed++;
                    Log.Info("Binding of " + name + ": value of element " + value.Id.IdValue() + " not written back: " + ex.Message);
                }
            }

            if (restored > 0 || skipped > 0 || failed > 0)
            {
                Log.Info("Binding of " + name + " extended: " + restored + " values the Revit erased written back"
                         + (skipped > 0 ? ", " + skipped + " in groups not restored" : "") + (failed > 0 ? ", " + failed + " refused" : ""));
            }
        }

        /// <summary>A parameter value kept apart from the parameter object (which does not survive the ReInsert).</summary>
        private sealed class KeptValue
        {
            private readonly object _value;

            public KeptValue(ElementId id, object value)
            {
                Id = id;
                _value = value;
            }

            public ElementId Id { get; }

            public bool Same(Parameter parameter) => _value switch
            {
                string text => parameter.StorageType == StorageType.String && parameter.AsString() == text,
                int integer => parameter.StorageType == StorageType.Integer && parameter.HasValue && parameter.AsInteger() == integer,
                double number => parameter.StorageType == StorageType.Double && parameter.HasValue && parameter.AsDouble() == number,
                ElementId id => parameter.StorageType == StorageType.ElementId && parameter.AsElementId() == id,
                _ => true,
            };

            public void Set(Parameter parameter)
            {
                switch (_value)
                {
                    case string text: parameter.Set(text); break;
                    case int integer: parameter.Set(integer); break;
                    case double number: parameter.Set(number); break;
                    case ElementId id: parameter.Set(id); break;
                }
            }
        }

        /// <summary>
        /// A grouped element only takes a value of its own in a parameter that varies by group instance: otherwise Revit
        /// refuses the change when the transaction ends ("changes to groups are only allowed in group edit mode"). Makes the
        /// parameter vary, or refuses the write with the reason (length, angle, number, integer and yes/no cannot vary).
        /// </summary>
        internal static void AllowValueInGroup(Element element, Parameter parameter, string parameterName)
        {
            if (element.GroupId == ElementId.InvalidElementId || !(parameter.Definition is InternalDefinition definition)
                || definition.VariesAcrossGroups)
            {
                return;
            }

            try
            {
                definition.SetAllowVaryBetweenGroups(element.Document, true);
                Log.Info("Parameter now varies by group instance: " + parameterName);
            }
            catch (Exception exception) when (exception is Autodesk.Revit.Exceptions.InvalidOperationException
                                                  || exception is Autodesk.Revit.Exceptions.ArgumentException)
            {
                throw new InvalidOperationException(Tr.T("Parâmetro '") + parameterName + Tr.T("' não pode ter valor próprio em cada cópia do grupo: ")
                                                    + Tr.T("preencha em Editar grupo ou desagrupe o elemento"));
            }
        }

        /// <summary>
        /// Instance parameters of the plugin may vary by group instance: elements in model groups (a stair, repeated rooms)
        /// get their own value, and a group copy does not take the value of another. Without it the parameter is read-only
        /// in grouped elements and the value is the same in every copy of the group.
        /// </summary>
        private void AllowVaryBetweenGroups(Guid guid, ParameterRequest request)
        {
            if (request.IsType) return;
            var internalDefinition = SharedParameterElement.Lookup(_document, guid)?.GetDefinition();
            if (internalDefinition == null || internalDefinition.VariesAcrossGroups) return;
            try
            {
                internalDefinition.SetAllowVaryBetweenGroups(_document, true);
            }
            catch (Exception exception) when (exception is Autodesk.Revit.Exceptions.InvalidOperationException
                                                  || exception is Autodesk.Revit.Exceptions.ArgumentException)
            {
                Log.Info("Vary between groups refused for " + request.Name + ": " + exception.Message);
            }
        }

        /// <summary>Opens the plugin parameter file (the caller restores the user's previous file).</summary>
        private DefinitionFile Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_parametersFile)!);
            if (!File.Exists(_parametersFile))
            {
                File.WriteAllText(_parametersFile, "");
            }

            _application.SharedParametersFilename = _parametersFile;
            return _application.OpenSharedParameterFile()
                   ?? throw new InvalidOperationException(Tr.T("O Revit não abriu o arquivo de parâmetros ") + _parametersFile);
        }

        /// <summary>Definition of the request in the plugin parameter file (created if missing).</summary>
        private static ExternalDefinition Definition(DefinitionFile file, ParameterRequest request)
        {
            var group = file.Groups.get_Item(GroupName) ?? file.Groups.Create(GroupName);
            foreach (var definitionGroup in file.Groups)
            {
                foreach (var definition in definitionGroup.Definitions.OfType<ExternalDefinition>())
                {
                    if (definition.GUID == request.Guid)
                    {
                        return definition;
                    }
                }
            }

            // the file already has the name (one file for all projects): the same parameter, or a clash
            var named = file.Groups.SelectMany(g => g.Definitions.OfType<ExternalDefinition>()).FirstOrDefault(d => d.Name == request.Name);
            if (named != null) return named.GetDataType() == request.Spec ? named : throw Clash(request.Name);

            var options = new ExternalDefinitionCreationOptions(request.Name, request.Spec)
            {
                GUID = request.Guid,
                Description = Tr.T("Criado pelo BIMinFormation"),
            };
            return (ExternalDefinition)group.Definitions.Create(options);
        }

        /// <summary>Writes to the shared parameter of the request, found by GUID (does not depend on the name in the project).</summary>
        public int Set(Element element, ParameterRequest request, string text) =>
            Set(element, element.get_Parameter(request.Guid) ?? element.LookupParameter(request.Name), request.Name, text);

        /// <summary>Writes the value text (in IDS format, SI) to the parameter. Returns 1 if it changed, 0 if it was already the same.</summary>
        public int Set(Element element, string parameterName, string text) =>
            Set(element, ModelReader.Lookup(element, parameterName), parameterName, text);

        private static int Set(Element element, Parameter? parameter, string parameterName, string text)
        {
            if (parameter == null)
            {
                throw new InvalidOperationException(Tr.T("Parâmetro '") + parameterName + Tr.T("' não existe em ") + element.Id);
            }

            AllowValueInGroup(element, parameter, parameterName);
            if (parameter.IsReadOnly)
            {
                throw new InvalidOperationException(Tr.T("Parâmetro '") + parameterName + Tr.T("' é somente leitura em ") + element.Id);
            }

            switch (parameter.StorageType)
            {
                case StorageType.String:
                    if (parameter.AsString() == text) return 0;
                    parameter.Set(text);
                    return 1;
                case StorageType.Integer:
                    int integer = parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo
                        ? (text == "true" || text == "1" ? 1 : text == "false" || text == "0" ? 0
                            : throw new FormatException(Tr.T("um parâmetro Sim/Não do Revit só guarda sim ou não, não: ") + text))
                        : int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
                    if (parameter.HasValue && parameter.AsInteger() == integer) return 0;
                    parameter.Set(integer);
                    return 1;
                case StorageType.Double:
                    double si = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                    double value = RevitSpecs.FromSi(si, parameter.Definition.GetDataType());
                    if (parameter.HasValue && Math.Abs(parameter.AsDouble() - value) <= 1e-9 * Math.Max(1, Math.Abs(value))) return 0;
                    parameter.Set(value);
                    return 1;
                default:
                    throw new InvalidOperationException(Tr.T("Parâmetro '") + parameterName + Tr.T("' não guarda valor simples."));
            }
        }

        /// <summary>
        /// Applies the Classification: entity and predefined type on the instance (<c>IFC_EXPORT_ELEMENT_AS</c>,
        /// <c>IFC_EXPORT_PREDEFINEDTYPE</c>), <c>IfcObjectType</c> in the fallback and the identity properties. The identity
        /// parameters must exist (see <see cref="Ensure"/>).
        /// </summary>
        /// <param name="entityOnType">Entity and predefined type on the element type (an element of a model group, see
        /// ClassificationService); the element itself keeps them empty.</param>
        public int Apply(Element element, ClassificationAction action, Func<IdentityWrite, ParameterRequest>? identity = null, bool entityOnType = false)
        {
            if (!action.CanApply || action.NeedsPredefinedChoice)
            {
                throw new InvalidOperationException(Tr.T("A ficha ") + action.Label + Tr.T(" não pode ser aplicada: ")
                                                    + string.Join(" ", action.Problems));
            }

            int changes = 0;
            var type = entityOnType ? element.Document.GetElement(element.GetTypeId()) : null;
            if (action.ExportAs != null)
            {
                changes += type != null
                    ? SetBuiltIn(type, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS, action.ExportAs)
                    : SetBuiltIn(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS, action.ExportAs);
            }

            if (action.PredefinedType != null)
            {
                changes += type != null
                    ? SetBuiltIn(type, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE_TYPE, action.PredefinedType)
                    : SetBuiltIn(element, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE, action.PredefinedType);
            }

            if (action.ObjectType != null)
            {
                changes += Set(element, "IfcObjectType", action.ObjectType);
            }

            foreach (var write in action.Properties)
            {
                changes += identity != null
                    ? Set(element, identity(write), write.Value)
                    : Set(element, write.PropertySet + "." + write.Property, write.Value);
            }

            foreach (var attribute in action.Attributes)
            {
                if (AttributePaths.OverrideParameter(attribute.Key) is { } parameter)
                {
                    changes += Set(element, parameter, attribute.Value);
                }
            }

            // one parameter per system: the one that already holds the system, else the first free one
            foreach (string code in action.ClassificationCodes)
            {
                changes += Set(element, ClassificationSlot(element, ClassificationAction.SystemOf(code)), code);
            }

            return changes;
        }

        /// <summary>The parameters the exporter reads classification codes from: ClassificationCode, ClassificationCode(2)… (10).</summary>
        private static readonly IReadOnlyList<string> ClassificationSlots =
            new[] { "ClassificationCode" }.Concat(Enumerable.Range(2, 9).Select(i => "ClassificationCode(" + i + ")")).ToList();

        /// <summary>
        /// The ClassificationCode parameter for the system: the one that already holds it, else the first free one
        /// (ClassificationCode, ClassificationCode(2)…), else the first.
        /// </summary>
        public static string ClassificationSlot(Element element, string? system)
        {
            var names = ClassificationSlots;
            string? Value(string name) => element.LookupParameter(name)?.AsString() is { Length: > 0 } text ? text : null;
            if (system != null)
            {
                string prefix = "[" + system + "]";
                string? holding = names.FirstOrDefault(n => Value(n)?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true);
                if (holding != null) return holding;
            }

            return names.FirstOrDefault(n => Value(n) == null) ?? names[0];
        }

        /// <summary>
        /// Undoes the Classification of a specification: clears what <see cref="Apply"/> writes for it, only where the element
        /// still has exactly that value (a value changed by hand since then stays). Text parameters become empty, which the
        /// exporter treats as no value; the entity and predefined type go back to the category default. Returns how many
        /// parameters were cleared.
        /// </summary>
        public int Clear(Element element, ClassificationAction action, Func<IdentityWrite, ParameterRequest>? identity = null)
        {
            int changes = 0;
            // in an element of a model group the entity stays (Revit only changes it in Edit Group); the identity goes
            var exportAs = element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS);
            var predefined = element.get_Parameter(BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE);
            if (action.ExportAs != null && !FixedInGroup(element, exportAs)) changes += ClearIf(exportAs, action.ExportAs);
            if (action.PredefinedType != null && !FixedInGroup(element, predefined)) changes += ClearIf(predefined, action.PredefinedType);
            if (action.ObjectType != null) changes += ClearIf(element.LookupParameter("IfcObjectType"), action.ObjectType);
            foreach (var write in action.Properties)
            {
                var request = identity?.Invoke(write);
                var parameter = request == null
                    ? element.LookupParameter(write.PropertySet + "." + write.Property)
                    : element.get_Parameter(request.Guid) ?? element.LookupParameter(request.Name);
                changes += ClearIf(parameter, write.Value);
            }

            foreach (var attribute in action.Attributes)
            {
                if (AttributePaths.OverrideParameter(attribute.Key) is { } parameter)
                {
                    changes += ClearIf(ModelReader.Lookup(element, parameter), attribute.Value);
                }
            }

            // in whichever slot Apply put it (report of 14/12/2026, 1.6: only the first slot was cleared)
            foreach (string code in action.ClassificationCodes)
            {
                foreach (string slot in ClassificationSlots) changes += ClearIf(element.LookupParameter(slot), code);
            }

            return changes;
        }

        private static int ClearIf(Parameter? parameter, string value)
        {
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String) return 0;
            string? current = parameter.AsString();
            if (string.IsNullOrEmpty(current) || !string.Equals(current, value, StringComparison.Ordinal)) return 0;
            parameter.Set("");
            return 1;
        }

        private static int SetBuiltIn(Element element, BuiltInParameter id, string value)
        {
            var parameter = element.get_Parameter(id)
                ?? throw new InvalidOperationException(Tr.T("Parâmetro ") + id + Tr.T(" não existe em ") + element.Id);
            if (parameter.AsString() == value) return 0;
            if (FixedInGroup(element, parameter))
            {
                throw new InvalidOperationException(Tr.T("elemento de grupo: o Revit só muda ") + parameter.Definition.Name
                                                    + Tr.T(" em Editar grupo (vale para todas as cópias)"));
            }

            parameter.Set(value);
            return 1;
        }

        /// <summary>
        /// The parameter of an element of a model group cannot take a value of its own (it does not vary by group instance):
        /// Revit refuses the change when the transaction ends and undoes the whole transaction.
        /// </summary>
        public static bool FixedInGroup(Element element, Parameter? parameter) =>
            element.GroupId != ElementId.InvalidElementId && parameter != null
            && !(parameter.Definition is InternalDefinition definition && definition.VariesAcrossGroups);
    }
}
