using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using BIMinFormation.Revit.Services;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// State of each element kept between reads: going through the parameters of every element costs ~1 ms per element in
    /// the Revit API, and the panel and windows read the model again on every change. Through DocumentChanged only the
    /// elements that were changed, created or had their type changed are read again; a different profile, specification
    /// set, schema or format (the way of reading changes) reads everything again. The specification set is the library
    /// instance: PluginContext loads it again when a .ids file changes on disk, and the data types read come from it.
    /// </summary>
    public static class ModelCache
    {
        private sealed class Entry
        {
            public Document Document = null!;
            public string Key = "";
            public object? Library;
            public bool AllDirty = true;
            public readonly Dictionary<long, ElementState> States = new Dictionary<long, ElementState>();
            public readonly Dictionary<long, long> TypeOf = new Dictionary<long, long>();
            public readonly HashSet<long> Dirty = new HashSet<long>();

            /// <summary>Levels and materials seen in the last read: one of them deleted reads everything again (I.13 R2-11).</summary>
            public readonly HashSet<long> LevelsAndMaterials = new HashSet<long>();

            /// <summary>The last model read, and whether the document changed since (any transaction).</summary>
            public ModelState? Last;
            public bool Stale = true;

            /// <summary>The context of the last read: unchanged and nothing changed in the document, the same model (OPT-04).</summary>
            public PluginContext? Context;

            /// <summary>
            /// Type objects of the last read by Revit type, and the types to read again (a type changed, or an occurrence of
            /// it): editing one wall no longer reads every type of the model again (Neon OPT-04).
            /// </summary>
            public readonly Dictionary<long, ElementState?> Types = new Dictionary<long, ElementState?>();
            public readonly HashSet<long> DirtyTypes = new HashSet<long>();

            /// <summary>The systems of the last read, read again only when a system was added, changed or deleted.</summary>
            public List<ElementState>? Systems;
            public readonly HashSet<long> SystemIds = new HashSet<long>();
        }

        /// <summary>Changes seen in any document: a value computed from the model stays valid while it is the same (SiteElement).</summary>
        internal static int Generation { get; private set; }

        private static readonly List<Entry> Entries = new List<Entry>();

        /// <summary>Elements read again in the last read (tests).</summary>
        internal static int LastReadCount { get; private set; }

        public static void Subscribe(ControlledApplication application)
        {
            application.DocumentChanged += OnChanged;
            application.DocumentClosing += (s, e) => Entries.RemoveAll(x => x.Document.Equals(e.Document));
        }

        private static Entry? Find(Document document) => Entries.FirstOrDefault(e => e.Document.Equals(document));

        private static void OnChanged(object? sender, DocumentChangedEventArgs e)
        {
            Generation++;
            var entry = Find(e.GetDocument());
            if (entry == null) return;
            entry.Stale = true;
            if (entry.AllDirty) return;
            var document = e.GetDocument();
            // a level (building storey mark, elevation) or a material (name, density) reaches elements that did not change: the
            // container and the material read stayed old (I.13 R2-11). Rare events: everything is read again
            if (e.GetAddedElementIds().Concat(e.GetModifiedElementIds()).Any(id => document.GetElement(id) is Level || document.GetElement(id) is Material)
                || e.GetDeletedElementIds().Any(id => entry.LevelsAndMaterials.Contains(id.IdValue())))
            {
                entry.AllDirty = true;
                return;
            }

            foreach (var id in e.GetAddedElementIds())
            {
                entry.Dirty.Add(id.IdValue());
                var added = document.GetElement(id);
                if (added is MEPSystem) entry.Systems = null;
                MarkPhysical(entry, document, added);
            }

            foreach (var id in e.GetDeletedElementIds())
            {
                long deleted = id.IdValue();
                if (entry.TypeOf.TryGetValue(deleted, out long deletedType)) entry.DirtyTypes.Add(deletedType);
                entry.States.Remove(deleted);
                entry.TypeOf.Remove(deleted);
                entry.Types.Remove(deleted);
                if (entry.SystemIds.Contains(deleted)) entry.Systems = null;
            }

            var changedTypes = new HashSet<long>();
            foreach (var id in e.GetModifiedElementIds())
            {
                entry.Dirty.Add(id.IdValue());
                var changed = document.GetElement(id);
                if (changed is ElementType) changedTypes.Add(id.IdValue());
                if (changed is MEPSystem) entry.Systems = null;
                MarkPhysical(entry, document, changed);
                // the occurrence may now have another type: the old one is read again too
                if (entry.TypeOf.TryGetValue(id.IdValue(), out long oldType)) entry.DirtyTypes.Add(oldType);
            }

            entry.DirtyTypes.UnionWith(changedTypes);

            if (changedTypes.Count > 0)
            {
                foreach (var pair in entry.TypeOf.Where(p => changedTypes.Contains(p.Value))) entry.Dirty.Add(pair.Key);
            }
        }

        /// <summary>
        /// An analytical element changed (its Analyze As, for one): the physical element it belongs to is read again, because
        /// the predefined type of a floor comes from it (BASESLAB, <see cref="ModelReader"/>). Before, the floor kept FLOOR
        /// until it changed itself (PLANO.md I.20, known limit).
        /// </summary>
        private static void MarkPhysical(Entry entry, Document document, Element? element)
        {
            if (element is not Autodesk.Revit.DB.Structure.AnalyticalElement) return;
            try
            {
                var manager = Autodesk.Revit.DB.Structure.AnalyticalToPhysicalAssociationManager.GetAnalyticalToPhysicalAssociationManager(document);
                var physical = manager?.GetAssociatedElementId(element.Id);
                if (physical != null && physical != ElementId.InvalidElementId) entry.Dirty.Add(physical.IdValue());
            }
            catch (Exception ex)
            {
                Log.Info("Model cache: physical element of analytical " + element.Id.IdValue() + ": " + ex.Message);
            }
        }

        /// <summary>The model as the IFC will see it, reading again only what changed since the last read of this document.</summary>
        public static ModelState Read(Document document, PluginContext context)
        {
            // the same context and no change in the document since: the same model, without serializing the profile (Neon
            // OPT-04). A profile saved changes the document (extensible storage), so it never hides behind this
            var known = Find(document);
            if (known is { AllDirty: false, Stale: false, Last: not null } && ReferenceEquals(known.Context, context))
            {
                LastReadCount = 0;
                return known.Last;
            }

            string key = context.Profile.ToJson() + "|" + context.Schema + "|" + context.Format;
            var entry = known;
            if (entry == null)
            {
                entry = new Entry { Document = document };
                Entries.Add(entry);
            }

            if (entry.Key != key || !ReferenceEquals(entry.Library, context.Library))
            {
                entry.Key = key;
                entry.Library = context.Library;
                entry.AllDirty = true;
            }

            // the reader belongs to the context: another context reads the types and systems again with its own
            if (!ReferenceEquals(entry.Context, context))
            {
                entry.Types.Clear();
                entry.Systems = null;
            }

            entry.Context = context;

            // nothing changed in the document since the last read: the same model (report of 10/12/2026: every element shown in
            // the Elements window went through the whole model again, several times)
            if (!entry.AllDirty && !entry.Stale && entry.Last != null)
            {
                LastReadCount = 0;
                return entry.Last;
            }

            var model = ModelReader.ProductElements(document, ModelReader.ModelElements(document), context.Schema);
            var elements = model.Concat(ModelReader.Storeys(document, model)).ToList();
            var toRead = elements.Where(e => entry.AllDirty || entry.Dirty.Contains(e.Id.IdValue()) || !entry.States.ContainsKey(e.Id.IdValue()))
                .ToList();
            if (entry.AllDirty)
            {
                entry.States.Clear();
                entry.TypeOf.Clear();
                entry.Types.Clear();
                entry.Systems = null;
            }

            var read = context.Reader.Read(toRead);
            for (int i = 0; i < toRead.Count; i++)
            {
                long id = toRead[i].Id.IdValue();
                entry.States[id] = read[i];
                long typeId = toRead[i].GetTypeId().IdValue();
                entry.TypeOf[id] = typeId;
                entry.DirtyTypes.Add(typeId);
            }

            entry.Dirty.Clear();
            entry.AllDirty = false;
            entry.LevelsAndMaterials.Clear();
            entry.LevelsAndMaterials.UnionWith(new FilteredElementCollector(document).OfClass(typeof(Level)).ToElementIds().Select(i => i.IdValue()));
            entry.LevelsAndMaterials.UnionWith(new FilteredElementCollector(document).OfClass(typeof(Material)).ToElementIds().Select(i => i.IdValue()));
            LastReadCount = toRead.Count;
            var present = new HashSet<long>(elements.Select(e => e.Id.IdValue()));
            foreach (long gone in entry.States.Keys.Where(k => !present.Contains(k)).ToList())
            {
                entry.States.Remove(gone);
                entry.TypeOf.Remove(gone);
            }

            // project, building and site from Project Information: few, read every time; so are the type objects (IfcDoorType…:
            // one state per Revit type with an exported occurrence, plan I.17 lot T2; a stair run without IfcExportAs has none)
            var occurrences = elements.Where(e => !ModelReader.IsPlainRun(e))
                .Select(e => (State: entry.States[e.Id.IdValue()], TypeId: entry.TypeOf.TryGetValue(e.Id.IdValue(), out long typeId) ? typeId : 0L))
                .ToList();
            // only the types changed or with an occurrence read again (Neon OPT-04); the rest as in the last read
            var groups = occurrences.Where(o => o.TypeId > 0).GroupBy(o => o.TypeId).ToList();
            var toType = groups.Where(g => !entry.Types.ContainsKey(g.Key) || entry.DirtyTypes.Contains(g.Key)).SelectMany(g => g).ToList();
            foreach (var group in toType.GroupBy(o => o.TypeId)) entry.Types[group.Key] = null;
            foreach (var state in context.Reader.ReadTypes(document, toType, out var readTypes))
            {
                entry.Types[readTypes[state]] = state;
            }

            var present2 = new HashSet<long>(groups.Select(g => g.Key));
            foreach (long gone in entry.Types.Keys.Where(k => !present2.Contains(k)).ToList()) entry.Types.Remove(gone);
            entry.DirtyTypes.Clear();
            if (entry.Systems == null)
            {
                entry.Systems = context.Reader.ReadSystems(document);
                entry.SystemIds.Clear();
                entry.SystemIds.UnionWith(new FilteredElementCollector(document).OfClass(typeof(MEPSystem)).ToElementIds().Select(i => i.IdValue()));
            }

            entry.Last = new ModelState(context.Schema, elements.Select(e => entry.States[e.Id.IdValue()])
                .Concat(context.Reader.ReadProjectLevel(document))
                .Concat(groups.Select(g => entry.Types[g.Key]).Where(s => s != null).Cast<ElementState>()).ToList(),
                entry.Systems);
            entry.Stale = false;
            return entry.Last;
        }
    }
}
