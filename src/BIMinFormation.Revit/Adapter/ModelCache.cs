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
        }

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

            foreach (var id in e.GetAddedElementIds()) entry.Dirty.Add(id.IdValue());
            foreach (var id in e.GetDeletedElementIds())
            {
                entry.States.Remove(id.IdValue());
                entry.TypeOf.Remove(id.IdValue());
            }

            var changedTypes = new HashSet<long>();
            foreach (var id in e.GetModifiedElementIds())
            {
                entry.Dirty.Add(id.IdValue());
                if (document.GetElement(id) is ElementType) changedTypes.Add(id.IdValue());
            }

            if (changedTypes.Count > 0)
            {
                foreach (var pair in entry.TypeOf.Where(p => changedTypes.Contains(p.Value))) entry.Dirty.Add(pair.Key);
            }
        }

        /// <summary>The model as the IFC will see it, reading again only what changed since the last read of this document.</summary>
        public static ModelState Read(Document document, PluginContext context)
        {
            string key = context.Profile.ToJson() + "|" + context.Schema + "|" + context.Format;
            var entry = Find(document);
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
            }

            var read = context.Reader.Read(toRead);
            for (int i = 0; i < toRead.Count; i++)
            {
                long id = toRead[i].Id.IdValue();
                entry.States[id] = read[i];
                entry.TypeOf[id] = toRead[i].GetTypeId().IdValue();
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
            entry.Last = new ModelState(context.Schema, elements.Select(e => entry.States[e.Id.IdValue()])
                .Concat(context.Reader.ReadProjectLevel(document)).Concat(context.Reader.ReadTypes(document, occurrences)).ToList(),
                context.Reader.ReadSystems(document));
            entry.Stale = false;
            return entry.Last;
        }
    }
}
