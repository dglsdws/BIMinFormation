using System;
using System.Collections.Generic;
using System.Linq;
using BIMinFormation.Ids;

namespace BIMinFormation.Exporter
{
    /// <summary>Where the value a requirement asks for comes from in the IFC.</summary>
    public enum ValueOrigin
    {
        /// <summary>Entity and predefined type: written by the Classification (<c>IFC_EXPORT_ELEMENT_AS</c>).</summary>
        Entity,

        /// <summary>Standard Qto: the exporter calculates it (with "Export base quantities") or reads the Qto parameter.</summary>
        ExporterQuantity,

        /// <summary>Standard Pset: the exporter reads the <c>Pset.Property</c> parameter that Revit installs.</summary>
        StandardParameter,

        /// <summary>User set: plugin parameter and a line in the PropertySets file.</summary>
        CustomParameter,

        /// <summary>Attribute with an exporter override parameter (<c>IfcName</c>, <c>IfcObjectType</c>…).</summary>
        AttributeOverride,

        /// <summary>Classification through the <c>ClassificationCode</c> parameter.</summary>
        ClassificationCode,

        /// <summary>Comes from modeling (material, containment, aggregation) or can only be checked by hand.</summary>
        Modeling,

        /// <summary>This exporter version cannot write what the IDS asks for.</summary>
        NotExportable,
    }

    public sealed class OriginResult
    {
        public ValueOrigin Origin { get; }
        public string? Detail { get; }
        public StandardParameter? Parameter { get; }
        public ExporterDataType? DataType { get; }

        public OriginResult(ValueOrigin origin, string? detail = null, StandardParameter? parameter = null,
            ExporterDataType? dataType = null)
        {
            Origin = origin;
            Detail = detail;
            Parameter = parameter;
            DataType = dataType;
        }

        public override string ToString() => Origin + (Detail != null ? ": " + Detail : "");
    }

    /// <summary>
    /// Classifies each requirement by where its value comes from in the IFC, using the target schema catalog (standard
    /// Psets) and the exporter catalog (installed parameters, accepted types).
    /// </summary>
    public static class ValueOrigins
    {
        /// <summary>
        /// Results already computed per facet (the origin depends only on the facet and the catalogs): Fill In Parameters and
        /// the pre-validation ask about the same facet for every element. The language is part of the key: the detail is text
        /// and the language can change in Settings while Revit is open.
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Facet, Dictionary<(IfcSchemaCatalog, ExporterCatalog, string), OriginResult>> Known =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Facet, Dictionary<(IfcSchemaCatalog, ExporterCatalog, string), OriginResult>>();

        /// <summary>
        /// Standard quantity the Revit exporter does not calculate: the weights (<c>IFCMASSMEASURE</c>: <c>NetWeight</c>,
        /// <c>GrossWeight</c>, <c>Weight</c>…), measured in Revit 2027 with the 210 BIM PR specifications (beams, columns,
        /// piles, ducts, equipment): no weight came out. The value only gets to the IFC through the <c>Qto_</c> parameter.
        /// A quantity the exporter calculates for some elements and not for others (<c>Qto_CoveringBaseQuantities.Width</c>:
        /// revit-ifc WidthCalculator takes it only from an extrusion; the 2027 suite got it for a floor as IfcCovering, the
        /// user's ceiling and floor of 16/12/2026 had none) stays "calculated": the IFC check tells, element by element, when
        /// it did not come out, and then the line is pending and editable (ProbeService, plan I.30 B1/B2).
        /// </summary>
        public static bool NotCalculatedByExporter(Facet facet, IfcSchemaCatalog schema)
        {
            if (!(facet is PropertyFacet property) || !(property.PropertySet is SimpleValue set) || !(property.BaseName is SimpleValue name)
                || !set.Text.StartsWith("Qto_", StringComparison.Ordinal))
            {
                return false;
            }

            return NotCalculatedReason(set.Text, name.Text, schema.PropertySet(set.Text)?.Property(name.Text)?.DataType ?? property.DataType) != null;
        }

        /// <summary>
        /// Why the exporter does not calculate a standard quantity (a weight), or <c>null</c> when it does.
        /// </summary>
        public static string? NotCalculatedReason(string set, string property, string? dataType)
        {
            return IsWeight(dataType) ? Tr.T("o exportador do Revit não calcula pesos") : null;
        }

        /// <summary>
        /// Standard properties the exporter writes with no parameter, from the model: measured in Revit 2023, 2025, 2026 and
        /// 2027, IFC2x3 and IFC4 (MeasureSuite.Calculated, user feedback of 06/12/2026: 337 walls in model groups pending in
        /// Pset_WallCommon.LoadBearing and IsExternal, all of them with the values in the IFC). A value in the parameter
        /// replaces the calculation. Door ThermalTransmittance came out too, but from the family thermal data, which a family
        /// may not have: left out.
        /// </summary>
        private static readonly Dictionary<(string Set, string Property), string> Calculated = new Dictionary<(string, string), string>
        {
            [("Pset_WallCommon", "IsExternal")] = "IsExternalWall",
            [("Pset_WallCommon", "LoadBearing")] = "LoadBearing",
            [("Pset_WallCommon", "ExtendToStructure")] = "",
            [("Pset_WallCommon", "Reference")] = "Reference",
            [("Pset_SlabCommon", "IsExternal")] = "",
            [("Pset_SlabCommon", "LoadBearing")] = "LoadBearing",
            [("Pset_SlabCommon", "PitchAngle")] = "PitchAngle",
            [("Pset_SlabCommon", "Reference")] = "Reference",
            [("Pset_DoorCommon", "IsExternal")] = "",
            [("Pset_DoorCommon", "Reference")] = "Reference",
            [("Pset_ColumnCommon", "IsExternal")] = "",
            [("Pset_ColumnCommon", "Reference")] = "Reference",
        };

        /// <summary>
        /// Where the exporter takes a standard property it writes with no parameter (see <see cref="Calculated"/>);
        /// <c>null</c> = it does not write it by itself.
        /// </summary>
        public static string? CalculatedStandard(string propertySet, string property, IfcSchemaCatalog? schema = null,
            ExporterCatalog? exporter = null)
        {
            if (!Calculated.TryGetValue((propertySet, property), out string? kind))
            {
                // the exporter's own definition has a calculator for the empty parameter that always writes (IsExternalCalculator
                // of Pset_WindowCommon.IsExternal): the same source the fields panel locks the line with (test report of
                // 15/12/2026, the windows counted pending in Dados and "a conferir" in the pre-validation). A calculator that
                // reads a parameter (FireRatingCalculator) leaves the property out when it is empty: still pending.
                var definition = schema != null && exporter != null ? ExporterMap.For(exporter.Year)?.Property(schema, propertySet, property) : null;
                return definition?.CalculatorAlwaysWrites == true
                    ? definition.Calculator == "ReferenceCalculator" ? Tr.T("calculado pelo exportador (o nome do tipo)") : Tr.T("calculado pelo exportador")
                    : null;
            }

            switch (kind)
            {
                case "IsExternalWall": return Tr.T("calculado pelo exportador (da função do tipo: Exterior é verdadeiro)");
                case "LoadBearing": return Tr.T("calculado pelo exportador (do uso estrutural do elemento)");
                case "PitchAngle": return Tr.T("calculado pelo exportador (da inclinação)");
                case "Reference": return Tr.T("calculado pelo exportador (o nome do tipo)");
                default: return Tr.T("calculado pelo exportador");
            }
        }

        /// <summary>
        /// The base quantity sets whose values given in the <c>Qto_</c> parameter the Revit 2026 exporter writes (all but the
        /// weights). Measured on 19/12/2026 (harness CorporaSuite.GivenQuantities, -Only quantidades): a marker in each
        /// quantity of 14 entities. Slab, covering, door, window, beam, member (brace), space, railing, pipe, duct and cable
        /// carrier segments wrote the marker; wall and column wrote their own calculation; no weight came out. Roof and footing
        /// (IfcExportAs IfcFooting: a footing family goes out IfcSlab BASESLAB by the category mapping) measured on 20/12/2026:
        /// both wrote the marker, weights absent. The other entities stay with the exporter.
        /// </summary>
        private static readonly HashSet<string> Accepted2026 = new HashSet<string>(StringComparer.Ordinal)
        {
            "Qto_SlabBaseQuantities", "Qto_CoveringBaseQuantities", "Qto_DoorBaseQuantities", "Qto_WindowBaseQuantities", "Qto_BeamBaseQuantities",
            "Qto_MemberBaseQuantities", "Qto_SpaceBaseQuantities", "Qto_RailingBaseQuantities", "Qto_PipeSegmentBaseQuantities",
            "Qto_DuctSegmentBaseQuantities", "Qto_CableCarrierSegmentBaseQuantities", "Qto_RoofBaseQuantities", "Qto_FootingBaseQuantities",
        };

        /// <summary>
        /// The exporter writes a value given in the <c>Qto_</c> parameter of this quantity: from Revit 2027 on, any; in 2026,
        /// the measured sets (<see cref="Accepted2026"/>) except weights. Without the set (a field not asked), only 2027.
        /// </summary>
        public static bool AcceptsQuantityValues(ExporterCatalog exporter, string? set = null, string? property = null) =>
            exporter.Year >= 2027
            || exporter.Year == 2026 && set != null && Accepted2026.Contains(set)
               && !(property ?? "").EndsWith("Weight", StringComparison.Ordinal);

        /// <summary>The same, for a property facet of an <c>.ids</c>.</summary>
        public static bool AcceptsQuantityValues(ExporterCatalog exporter, Facet facet) =>
            facet is PropertyFacet { PropertySet: SimpleValue set, BaseName: SimpleValue name }
                ? AcceptsQuantityValues(exporter, set.Text, name.Text)
                : AcceptsQuantityValues(exporter);

        /// <summary>Why a quantity the exporter does not calculate cannot get to the IFC from this Revit.</summary>
        public static string NoQuantityValues(ExporterCatalog exporter) =>
            Tr.T("o exportador do Revit ") + exporter.Year + Tr.T(" não calcula esta quantidade nem aceita um valor informado: ")
            + Tr.T("só sai exportando do Revit 2027");

        /// <summary>A quantity the exporter calculates and whose value given does not get to the IFC from this Revit.</summary>
        public static string CalculatedOnly(ExporterCatalog exporter) =>
            Tr.T("calculada pelo exportador com 'Exportar quantidades base'; o exportador do Revit ") + exporter.Year
            + Tr.T(" ignora um valor informado nesta quantidade (só sai exportando do Revit 2027)");

        private static bool IsWeight(string? dataType) => string.Equals(dataType, "IFCMASSMEASURE", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A weight given in the Qto parameter that the exporter leaves out: measured in Revit 2027 (column, beam and brace, with
        /// the weight asked alone and with the quantities the exporter calculates), the column Qto_ColumnBaseQuantities is built
        /// from what the exporter calculates when the specifications ask any of it (Length, CrossSectionArea, NetVolume…), and
        /// then the given NetWeight/GrossWeight does not come out (BIM PR PILAR asks both; Snowdon Towers sample); asked alone,
        /// it comes out. A beam keeps it in both cases. <paramref name="askedInSet"/>: the properties of the set the
        /// specifications in use ask (the 2027 parameter template is per set for the whole model). The reason, or <c>null</c>.
        /// </summary>
        public static string? DropsGivenWeight(ExporterCatalog exporter, string? entity, string propertySet, string property, IEnumerable<string> askedInSet)
        {
            if (exporter.Year < 2027 || !Dropped2027.TryGetValue(propertySet, out var dropped)
                || !string.Equals(entity, dropped.Entity, StringComparison.OrdinalIgnoreCase) || !dropped.Properties.Contains(property))
            {
                return null;
            }

            var calculated = askedInSet.Where(p => !dropped.Properties.Contains(p)).Distinct().ToList();
            return calculated.Count == 0
                ? null
                : Tr.T("o exportador do Revit ") + exporter.Year + Tr.T(" monta ") + propertySet + Tr.T(" com o que ele calcula (")
                  + string.Join(", ", calculated) + Tr.T(", também pedidos) e deixa de fora o valor dado no parâmetro: esta quantidade não sai no IFC");
        }

        /// <summary>
        /// The sets the 2027 exporter builds from its own calculation when the specifications ask any quantity it calculates,
        /// and the quantities given in the parameter it then leaves out. Column weights: measured with the BIM PR PILAR; wall
        /// footprint areas and weights and column NetSurfaceArea: measured 19/12/2026 (harness -Only quantidades, directly and
        /// through Fill In Parameters).
        /// </summary>
        private static readonly Dictionary<string, (string Entity, HashSet<string> Properties)> Dropped2027 = new Dictionary<string, (string, HashSet<string>)>
        {
            ["Qto_ColumnBaseQuantities"] = ("IfcColumn", new HashSet<string> { "GrossWeight", "NetWeight", "NetSurfaceArea" }),
            ["Qto_WallBaseQuantities"] = ("IfcWall", new HashSet<string> { "GrossFootprintArea", "NetFootprintArea", "GrossWeight", "NetWeight" }),
        };

        /// <summary>The sets of <see cref="Dropped2027"/> (the context collects what the specifications ask of each).</summary>
        public static IReadOnlyCollection<string> SetsBuiltByExporter => Dropped2027.Keys;

        public static OriginResult Classify(Facet facet, IfcSchemaCatalog schema, ExporterCatalog exporter)
        {
            var known = Known.GetOrCreateValue(facet);
            var key = (schema, exporter, Tr.Language);
            lock (known)
            {
                if (known.TryGetValue(key, out var cached)) return cached;
            }

            var result = Compute(facet, schema, exporter);
            lock (known)
            {
                known[key] = result;
            }

            return result;
        }

        private static OriginResult Compute(Facet facet, IfcSchemaCatalog schema, ExporterCatalog exporter)
        {
            switch (facet)
            {
                case EntityFacet _:
                    return new OriginResult(ValueOrigin.Entity, Tr.T("classificação dos Elementos (IFC_EXPORT_ELEMENT_AS e tipo predefinido)"));
                case PropertyFacet property:
                    return Property(property, schema, exporter);
                case AttributeFacet attribute:
                    return Attribute(attribute);
                case ClassificationFacet _:
                    return new OriginResult(ValueOrigin.ClassificationCode, Tr.T("parâmetro ClassificationCode ([Sistema]Código:Descrição)"));
                case MaterialFacet _:
                    return new OriginResult(ValueOrigin.Modeling, Tr.T("material do elemento no Revit"));
                case PartOfFacet _:
                    return new OriginResult(ValueOrigin.Modeling, Tr.T("relação do modelo (nível, montagem, grupo, hospedeiro)"));
                default:
                    return new OriginResult(ValueOrigin.Modeling);
            }
        }

        private static OriginResult Attribute(AttributeFacet facet)
        {
            if (!(facet.Name is SimpleValue name) || name.Text.Length == 0)
            {
                return new OriginResult(ValueOrigin.Modeling, Tr.T("atributo sem nome definido: conferir pelo texto de instructions"));
            }

            // the facet does not know the entity: the generic override line of the paths file (AttributePaths)
            if (AttributePaths.OverrideParameter(name.Text) is { } parameter)
            {
                return new OriginResult(ValueOrigin.AttributeOverride, Tr.T("parâmetro ") + parameter + Tr.T(" (ou ") + parameter + "[Type])");
            }

            if (name.Text == "PredefinedType")
            {
                return new OriginResult(ValueOrigin.Entity, Tr.T("classificação dos Elementos (tipo predefinido)"));
            }

            return new OriginResult(ValueOrigin.Modeling, Tr.T("atributo ") + name.Text + Tr.T(" escrito pelo exportador"));
        }

        private static OriginResult Property(PropertyFacet facet, IfcSchemaCatalog schema, ExporterCatalog exporter)
        {
            if (!(facet.PropertySet is SimpleValue pset) || !(facet.BaseName is SimpleValue property))
            {
                return new OriginResult(ValueOrigin.Modeling, Tr.T("nome de conjunto ou propriedade por restrição: conferir à mão"));
            }

            if (schema.Version == IfcSchemaVersion.Ifc2X3 && pset.Text == "BaseQuantities")
            {
                // in IFC2X3 the base quantities go in an IfcElementQuantity called "BaseQuantities"
                return new OriginResult(ValueOrigin.ExporterQuantity, Tr.T("calculada com 'Exportar quantidades base' (BaseQuantities do IFC2X3)"));
            }

            bool isPset = pset.Text.StartsWith("Pset_", StringComparison.Ordinal);
            bool isQto = pset.Text.StartsWith("Qto_", StringComparison.Ordinal);
            var template = schema.PropertySet(pset.Text);

            // a Pset_ the exporter does not generate as the IDS asks (a Pset it does not know, a missing property, a type
            // different from the standard, a non-standard name) goes in a user set with the same name: checked in Revit 2023,
            // 2025, 2026 and 2027 that the name stays as it is (without the "e" prefix) and that a set with the same name as the
            // exporter's comes out separately and is read together by IfcOpenShell/IfcTester. The mapping leaves out the entities
            // where the exporter writes the standard set (ExportSetup.StandardSetWritten): two sets of one name go against openBIM.
            string sameName = Tr.T("sai num conjunto do usuário com esse nome");
            if (isPset || isQto)
            {
                if (template == null)
                {
                    return Custom(facet, exporter, "'" + pset.Text + Tr.T("' não é um ") + (isPset ? "Pset" : "Qto") + Tr.T(" padrão de ")
                                                   + schema.Name + "; " + sameName);
                }

                var propertyTemplate = template.Property(property.Text);
                if (propertyTemplate == null)
                {
                    return isPset
                        ? Custom(facet, exporter, "'" + property.Text + Tr.T("' não faz parte de ") + pset.Text + Tr.T(" em ") + schema.Name
                                                  + "; " + sameName)
                        : new OriginResult(ValueOrigin.NotExportable,
                            "'" + property.Text + Tr.T("' não faz parte de ") + pset.Text + Tr.T(" em ") + schema.Name
                            + Tr.T(": o exportador só calcula as quantidades do conjunto padrão"));
                }

                if (facet.DataType != null && propertyTemplate.DataType != null
                    && !string.Equals(facet.DataType, propertyTemplate.DataType, StringComparison.OrdinalIgnoreCase))
                {
                    return isPset
                        ? Custom(facet, exporter, pset.Text + "." + property.Text + Tr.T(" é ") + propertyTemplate.DataType
                                                  + Tr.T(" no padrão, mas o IDS pede ") + facet.DataType + "; " + sameName)
                        : new OriginResult(ValueOrigin.NotExportable,
                            pset.Text + "." + property.Text + Tr.T(" sai como ") + propertyTemplate.DataType
                            + Tr.T(" (padrão), mas o IDS pede ") + facet.DataType);
                }

                // a Pset_ property Revit does not install, but that the exporter's own definition reads by name: the plugin
                // creates that parameter (inventory of the code, plan I.19 Z4)
                var parameter = isQto
                    ? exporter.FindStandardParameter(pset.Text, property.Text, ParameterScope.Instance)
                      ?? exporter.FindStandardParameter(pset.Text, property.Text, ParameterScope.Type)
                    : ExporterMap.FindStandardParameter(schema, exporter, pset.Text, property.Text);
                if (isQto)
                {
                    string? notCalculated = NotCalculatedReason(pset.Text, property.Text, propertyTemplate.DataType ?? facet.DataType);
                    return new OriginResult(ValueOrigin.ExporterQuantity,
                        notCalculated != null && !AcceptsQuantityValues(exporter, pset.Text, property.Text)
                            ? NoQuantityValues(exporter)
                            : (notCalculated != null
                                  ? notCalculated + Tr.T(": vincule ou informe")
                                  : Tr.T("calculada com 'Exportar quantidades base'"))
                              + (parameter != null && AcceptsQuantityValues(exporter, pset.Text, property.Text) ? Tr.T(", ou pelo parâmetro ") + parameter.ParameterName : ""),
                        parameter);
                }

                // the installed parameters mirror the exporter Pset definitions: without a parameter (or without the type in the
                // PropertyType enum), the version does not write the property
                bool exporterType = propertyTemplate.DataType == null
                                    || DataTypeMap.Resolve(propertyTemplate.DataType, exporter).PropertyType != null;
                if (parameter == null || !exporterType)
                {
                    return Custom(facet, exporter, Tr.T("o exportador do Revit ") + exporter.Year + Tr.T(" não gera ") + pset.Text + "."
                                                   + property.Text + "; " + sameName, propertyTemplate.DataType);
                }

                if (isPset && !exporter.WritesInExportView(schema.Version, pset.Text))
                {
                    // outside the certified list of the view: the exporter leaves the standard set out, and the user set with
                    // the same name reads the same parameter (ExportMapping does not rename it, see clashes)
                    return Custom(facet, exporter, Tr.T("o exportador do Revit não grava ") + pset.Text + Tr.T(" na vista ")
                                                   + exporter.ViewVersion(schema.Version) + Tr.T(" (fora da lista certificada); ")
                                                   + sameName + Tr.T(", lido do parâmetro ") + parameter.ParameterName,
                        propertyTemplate.DataType);
                }

                return new OriginResult(ValueOrigin.StandardParameter, Tr.T("parâmetro ") + parameter.ParameterName, parameter);
            }

            return Custom(facet, exporter, null);
        }

        /// <summary>User set property; without a dataType in the IDS, the standard Pset's type or text applies.</summary>
        private static OriginResult Custom(PropertyFacet facet, ExporterCatalog exporter, string? note, string? standardType = null)
        {
            if (facet.DataType == null && standardType != null)
            {
                var standard = DataTypeMap.Resolve(standardType, exporter);
                if (standard.IsSupported)
                {
                    return new OriginResult(ValueOrigin.CustomParameter, Join(note, standard.Note), dataType: standard);
                }
            }

            if (facet.DataType == null)
            {
                return new OriginResult(ValueOrigin.CustomParameter,
                    Join(note, Tr.T("sem dataType no IDS: sai como texto (Label)")),
                    dataType: DataTypeMap.Resolve("IFCLABEL", exporter));
            }

            var dataType = DataTypeMap.Resolve(facet.DataType, exporter);
            return dataType.IsSupported
                ? new OriginResult(ValueOrigin.CustomParameter, Join(note, dataType.Note), dataType: dataType)
                : new OriginResult(ValueOrigin.NotExportable, Join(note, dataType.Note), dataType: dataType);
        }

        private static string? Join(string? a, string? b) =>
            a == null ? b : b == null ? a : a + "; " + b;
    }
}
