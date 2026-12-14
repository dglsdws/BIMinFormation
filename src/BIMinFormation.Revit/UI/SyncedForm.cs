using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Form = System.Windows.Forms.Form;
using Timer = System.Windows.Forms.Timer;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMinFormation.Revit.Services;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Base of the modeless windows: talks to Revit only through the <see cref="RevitQueue"/>, rebuilds the grid when the
    /// model changes (several changes in a row become a single rebuild) and syncs the selection both ways.
    /// </summary>
    internal abstract class SyncedForm : Form
    {
        private readonly Timer _debounce = new Timer { Interval = 600 };
        private readonly UIApplication _application;
        private bool _applyingRevitSelection;
        private bool _closing;

        protected RevitQueue Queue { get; }

        /// <summary>The Revit application (its active document and selection), read only inside the queue.</summary>
        internal UIApplication RevitApplication => _application;
        protected Document Document { get; }
        protected PluginContext Context { get; set; }

        /// <summary>The window is closing because its document closed: nothing more to ask or to undo in the model.</summary>
        protected bool DocumentClosed { get; private set; }

        /// <summary>The plugin itself is writing: model changes do not trigger an extra rebuild.</summary>
        protected bool Writing { get; set; }

        private bool _subscribed;

        protected SyncedForm(UIApplication application, Document document, RevitQueue queue, PluginContext context)
        {
            _application = application;
            Queue = queue;
            Document = document;
            Context = context;
            _profileStorage = Adapter.ProfileStorage.Id(document);
            _debounce.Tick += (s, e) =>
            {
                _debounce.Stop();
                if (_profileDirty)
                {
                    // the profile changed in the model (Ctrl+Z of a link, I.14 R3-02): the context first, then the window reads again
                    _profileDirty = false;
                    Queue.Enqueue(Tr.T("atualizar a grade"), app =>
                    {
                        if (_closing || !Document.IsValidObject) return;
                        try
                        {
                            ProfileChanged(Context.WithProfile(Document, PluginContext.LoadProfile(Document)), own: false);
                        }
                        catch (Exception ex)
                        {
                            Log.Error(Text + ": profile read again", ex);
                            Rebuild(app);
                        }
                    });
                }
                else
                {
                    RequestRebuild();
                }
            };
            application.Application.DocumentChanged += OnDocumentChanged;
            application.Application.DocumentClosing += OnDocumentClosing;
            application.SelectionChanged += OnSelectionChanged;
            _subscribed = true;
            Opened.Add(this);
            FormClosed += (s, e) =>
            {
                _closing = true;
                _debounce.Stop();
                Opened.Remove(this);
                Queue.Enqueue(Tr.T("fechar janela"), Unsubscribe);
            };
        }

        /// <summary>The windows open now (one of each kind per document; plan, I.10 F1).</summary>
        private static readonly List<SyncedForm> Opened = new List<SyncedForm>();

        /// <summary>The window of this kind already open for the document, to bring to the front instead of opening another.</summary>
        internal static T? OpenFor<T>(Document document) where T : SyncedForm =>
            Opened.OfType<T>().FirstOrDefault(f => !f._closing && f.Document.IsValidObject && f.Document.Equals(document));

        /// <summary>
        /// The Settings are about to be saved for the document: each window open for it may ask about values typed and not
        /// applied (<see cref="CanChangeSettings"/>); <c>false</c> = the user went back to the Settings (I.13 R2-03).
        /// </summary>
        internal static bool CanChangeSettingsFor(Document document) =>
            Opened.Where(f => !f._closing && f.Document.IsValidObject && f.Document.Equals(document)).ToList().All(f => f.CanChangeSettings());

        /// <summary>
        /// The Settings were saved: the windows open for the document take the new context (.ids, schema, "show the fields not
        /// written", language) without being closed (I.13 R2-03: they kept the context of when they opened).
        /// </summary>
        internal static void SettingsChangedFor(Document document, PluginContext context)
        {
            foreach (var form in Opened.Where(f => !f._closing && f.Document.IsValidObject && f.Document.Equals(document)).ToList())
            {
                try
                {
                    form.SettingsChanged(context);
                }
                catch (Exception ex)
                {
                    Log.Error(form.Text + ": settings changed", ex);
                }
            }
        }

        /// <summary>Asks about what was typed and not applied before the Settings rebuild the window; <c>false</c> = cancel.</summary>
        protected virtual bool CanChangeSettings() => true;

        /// <summary>The new context after the Settings were saved; by default the window reads the model again.</summary>
        protected virtual void SettingsChanged(PluginContext context)
        {
            Context = context;
            RequestRebuild();
        }

        /// <summary>
        /// The profile of the document changed (a link saved or undone; plan I.14 R3-02): the window takes the context with the
        /// new mapping and reads again. <paramref name="own"/>: the window itself saved it (it has read its item already). By
        /// default as after the Settings.
        /// </summary>
        internal virtual void ProfileChanged(PluginContext context, bool own) => SettingsChanged(context);

        /// <summary>The window saved the profile (links applied, inside its request): it takes the new context at once.</summary>
        internal void ProfileSaved(PluginContext context)
        {
            _profileStorage = Adapter.ProfileStorage.Id(Document); // created by the first link: a Ctrl+Z deletes it
            ProfileChanged(context, own: true);
        }

        /// <summary>The element that keeps the profile (a change in it is seen even when deleted by Ctrl+Z).</summary>
        private ElementId? _profileStorage;

        /// <summary>The profile changed in the model outside the window (Ctrl+Z): the next rebuild reads it first.</summary>
        private bool _profileDirty;

        /// <summary>The window closes because its document closed: it does not ask about values not applied.</summary>
        internal bool IsDocumentClosed => DocumentClosed;

        private int _busy;

        /// <summary>
        /// Runs something that reads or writes the document (plan, I.10 F1: outside a command there is no API context): through
        /// the queue while the window is shown, at once when the queue is already running (a request calling another) or the
        /// window is not shown yet (the constructor, inside the command; the tests). While a request waits, the window is busy
        /// (<see cref="OnBusy"/>); what the plugin writes does not count as a change of the model (<see cref="Writing"/>).
        /// </summary>
        internal void Run(string name, Action action)
        {
            if (!Visible || RevitQueue.Executing)
            {
                action();
                return;
            }

            if (_busy++ == 0) OnBusy(true);
            Queue.Enqueue(name, app =>
            {
                try
                {
                    if (_closing || !Document.IsValidObject) return;
                    bool writing = Writing;
                    Writing = true;
                    try
                    {
                        action();
                    }
                    finally
                    {
                        Writing = writing;
                    }
                }
                finally
                {
                    if (--_busy == 0 && !_closing) OnBusy(false);
                }
            });
        }

        /// <summary>A request waits for Revit (<paramref name="busy"/>) or all were run: the window disables what writes.</summary>
        protected virtual void OnBusy(bool busy) => UseWaitCursor = busy;

        private void Unsubscribe(UIApplication application)
        {
            if (!_subscribed) return;
            application.Application.DocumentChanged -= OnDocumentChanged;
            application.Application.DocumentClosing -= OnDocumentClosing;
            application.SelectionChanged -= OnSelectionChanged;
            _subscribed = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _closing = true;
                Opened.Remove(this); // disposed without being closed (tests): not left in the list (I.13 R2-13)
                _debounce.Dispose();
                if (_subscribed)
                {
                    // disposed without being closed (tests): tries to unhook now, otherwise through the queue
                    try
                    {
                        Unsubscribe(_application);
                    }
                    catch (Exception)
                    {
                        Queue.Enqueue(Tr.T("fechar janela"), Unsubscribe);
                    }
                }
            }

            base.Dispose(disposing);
        }

        /// <summary>Reads the model again and fills the grid (called inside the API context).</summary>
        protected abstract void Rebuild(UIApplication application);

        /// <summary>Elements selected in the grid.</summary>
        protected abstract IReadOnlyCollection<ElementId> SelectedIds();

        /// <summary>Selects in the grid the elements selected in Revit.</summary>
        protected abstract void SelectInGrid(ISet<long> ids);

        /// <summary>The window selected these in Revit (inside the queue): the view sends no event for it.</summary>
        protected virtual void SelectionSent(ICollection<ElementId> ids)
        {
        }

        public void RequestRebuild()
        {
            if (_closing)
            {
                return;
            }

            Queue.Enqueue(Tr.T("atualizar a grade"), app =>
            {
                if (!_closing && Document.IsValidObject)
                {
                    Rebuild(app);
                }
            });
        }

        private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            if (_closing || Writing || !e.GetDocument().Equals(Document))
            {
                return;
            }

            try
            {
                var document = e.GetDocument();
                foreach (var id in e.GetAddedElementIds().Concat(e.GetModifiedElementIds()))
                {
                    if (!Adapter.ProfileStorage.IsProfile(document.GetElement(id))) continue;
                    _profileStorage = id;
                    _profileDirty = true;
                    break;
                }

                if (_profileStorage != null && e.GetDeletedElementIds().Contains(_profileStorage))
                {
                    _profileStorage = null;
                    _profileDirty = true;
                }
            }
            catch (Exception ex)
            {
                Log.Error(Text + ": profile change", ex);
            }

            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>The window belongs to one document: it closes with it (a click afterwards would act on a closed document).</summary>
        private void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
        {
            if (_closing || !e.Document.Equals(Document))
            {
                return;
            }

            _closing = true;
            DocumentClosed = true;
            _debounce.Stop();
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(Close)); // after the event: Close unhooks the events through the queue
            }
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_closing || !e.GetDocument().Equals(Document) || _sendingSelection)
            {
                return;
            }

            var ids = new HashSet<long>(e.GetSelectedElements().Select(id => id.IdValue()));
            // the selection the window sent comes back later (the event is not always raised inside SetElementIds): not a
            // choice of the user in the view (plan, I.10 F1, item 6)
            if (_lastSent != null && ids.SetEquals(_lastSent)) return;
            _lastSent = null;
            _applyingRevitSelection = true;
            try
            {
                SelectInGrid(ids);
            }
            finally
            {
                _applyingRevitSelection = false;
            }
        }

        private bool _sendingSelection;

        /// <summary>The last selection sent to Revit (ids), ignored when the view sends it back.</summary>
        private HashSet<long>? _lastSent;

        /// <summary>Highlights in Revit the elements selected in the grid (or <paramref name="only"/>, e.g. a group of the list).</summary>
        internal void SendSelection(IReadOnlyCollection<ElementId>? only = null)
        {
            if (_applyingRevitSelection || _closing)
            {
                return;
            }

            var ids = (only ?? SelectedIds()).ToList();
            _lastSent = new HashSet<long>(ids.Select(i => i.IdValue()));
            Queue.Enqueue(Tr.T("selecionar no Revit"), app =>
            {
                var uiDocument = app.ActiveUIDocument;
                if (uiDocument == null || !uiDocument.Document.Equals(Document))
                {
                    return;
                }

                _sendingSelection = true;
                try
                {
                    uiDocument.Selection.SetElementIds(ids);
                }
                finally
                {
                    _sendingSelection = false;
                }

                SelectionSent(ids);
            });
        }

        /// <summary>Zooms the view to the elements (double-click).</summary>
        internal void ShowInRevit(IReadOnlyCollection<ElementId>? only = null)
        {
            var ids = (only ?? SelectedIds()).ToList();
            if (ids.Count == 0)
            {
                return;
            }

            Queue.Enqueue(Tr.T("aproximar a vista"), app =>
            {
                var uiDocument = app.ActiveUIDocument;
                if (uiDocument != null && uiDocument.Document.Equals(Document))
                {
                    uiDocument.ShowElements(ids);
                }
            });
        }

        protected string ParametersFile =>
            string.IsNullOrEmpty(Context.Profile.ParametersFile) ? Adapter.ParameterWriter.DefaultParametersFile : Context.Profile.ParametersFile!;

        public void ShowNonModal()
        {
            Show(new RevitWindow(_application.MainWindowHandle));
        }
    }
}
