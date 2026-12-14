using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// The "original symbol" the IFC exporter reads for a family instance (<c>ExporterIFCUtils.GetOriginalSymbol</c>, revit-ifc
    /// <c>FamilyInstanceExporter</c>): measured in Revit 2027 (27.4.0.31, 11/12/2026) that a door and a window get a hidden
    /// <see cref="FamilySymbol"/> of their own (same family and name, another id, not in <c>Family.GetFamilySymbolIds</c>),
    /// whose parameters do not follow the visible type. The exporter reads from it the window <c>PartitioningType</c>
    /// (<c>WINDOW_PARTITIONING_TYPE</c>, on the type and the occurrence), the window operation (IFC2x3), the Uniformat
    /// classification, the door/window sizes and the type object key: a value written only on the visible type never reaches
    /// the IFC (plan, I.18.2). The plugin writes the type parameters on both and reads the value the exporter sees.
    /// </summary>
    internal static class OriginalSymbols
    {
        private static MethodInfo? _method;
        private static bool _searched;

        /// <summary><c>ExporterIFCUtils.GetOriginalSymbol</c>, by reflection: RevitAPIIFC.dll ships with Revit (no package).</summary>
        private static MethodInfo? Method
        {
            get
            {
                if (_searched) return _method;
                _searched = true;
                try
                {
                    var type = Type.GetType("Autodesk.Revit.DB.IFC.ExporterIFCUtils, RevitAPIIFC", false);
                    _method = type?.GetMethod("GetOriginalSymbol", BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(FamilyInstance) }, null);
                }
                catch (Exception)
                {
                    _method = null;
                }

                return _method;
            }
        }

        /// <summary>The symbol the exporter reads for the instance, when it is not the instance's own type; otherwise null.</summary>
        public static FamilySymbol? Of(Element element)
        {
            if (!(element is FamilyInstance instance) || Method == null) return null;
            try
            {
                var original = Method.Invoke(null, new object[] { instance }) as FamilySymbol;
                return original != null && original.Id != instance.Symbol?.Id ? original : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The hidden original symbols of the instances of a visible type (none for other types).</summary>
        public static IReadOnlyList<FamilySymbol> Hidden(Element type)
        {
            if (!(type is FamilySymbol symbol) || Method == null) return Array.Empty<FamilySymbol>();
            return new FilteredElementCollector(symbol.Document).WherePasses(new FamilyInstanceFilter(symbol.Document, symbol.Id))
                .Select(Of).Where(s => s != null).Cast<FamilySymbol>()
                .GroupBy(s => s.Id.IdValue()).Select(g => g.First()).ToList();
        }

        /// <summary>
        /// The parameter of the same definition (or name) on another element: the shared parameters by GUID, the others by name.
        /// </summary>
        public static Parameter? Same(Element element, Parameter source) =>
            source.IsShared ? element.get_Parameter(source.GUID) : element.LookupParameter(source.Definition.Name);

        /// <summary>
        /// Copies the parameter <paramref name="name"/> of a visible type to its hidden original symbols (inside the caller's
        /// transaction). Returns how many values changed; a read-only or missing parameter is skipped.
        /// </summary>
        public static int Mirror(Element type, string name)
        {
            var source = type.LookupParameter(name);
            if (source == null) return 0;
            int changed = 0;
            foreach (var hidden in Hidden(type))
            {
                var target = Same(hidden, source);
                if (target == null || target.IsReadOnly || target.StorageType != source.StorageType) continue;
                bool set;
                switch (source.StorageType)
                {
                    case StorageType.String:
                        string value = source.AsString() ?? "";
                        if ((target.AsString() ?? "") == value) continue;
                        set = target.Set(value);
                        break;
                    case StorageType.Integer:
                        if (target.HasValue == source.HasValue && target.AsInteger() == source.AsInteger()) continue;
                        set = source.HasValue ? target.Set(source.AsInteger()) : target.ClearValue();
                        break;
                    case StorageType.Double:
                        if (target.HasValue == source.HasValue && target.AsDouble() == source.AsDouble()) continue;
                        set = source.HasValue ? target.Set(source.AsDouble()) : target.ClearValue();
                        break;
                    case StorageType.ElementId:
                        if (target.AsElementId() == source.AsElementId()) continue;
                        set = target.Set(source.AsElementId());
                        break;
                    default:
                        continue;
                }

                if (set) changed++;
            }

            return changed;
        }
    }
}
