using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;
using Timer = System.Windows.Forms.Timer;

namespace BIMinFormation.Revit.UI
{
    /// <summary>The tabs of the Data window, in their order.</summary>
    internal enum DataTab
    {
        Project = 0,
        Spatial = 1,
        Elements = 2,
    }

    /// <summary>
    /// The Data button (plan, I.11 F6): one modeless window per document with three tabs, Project (IfcProject), Spatial
    /// Elements (IfcSpatialElement) and Elements (IfcElement), in place of three windows. Each tab is built the first time it
    /// opens (the list of the Elements reads the whole model) and keeps what was typed in it; one subscription to the model
    /// and selection events, one queue. A selection in the view takes the window to the tab of what was selected: an element
    /// of the list → Elements; only levels and spaces → Spatial Elements (decision of 10/12/2026). The window remembers the
    /// last tab and its size.
    /// </summary>
    internal sealed class IfcDataForm : SyncedForm
    {
        private string _parametersFile;
        private readonly TabControl _tabs = new HiddenTabs { Dock = DockStyle.Fill };
        private readonly TabPage[] _pages;
        private readonly string[] _baseTitles;
        private readonly DataPage?[] _built = new DataPage?[3];

        /// <summary>The Revit selection given when the window opened (groups expanded), for the list of the Elements.</summary>
        private ICollection<ElementId>? _selection;

        /// <summary>The Revit selection arrives in bursts (a window selection raises several events): it waits a moment.</summary>
        private readonly Timer _selectionDelay = new Timer { Interval = 200 };
        private ISet<long>? _revitSelection;

        /// <summary>The window changes the tab itself: the change does not build the page through the queue.</summary>
        private bool _switching;

        private bool _busy;

        internal ProjectPage? Project => _built[(int)DataTab.Project] as ProjectPage;
        internal SpatialPage? Spatial => _built[(int)DataTab.Spatial] as SpatialPage;
        internal ElementsPage? Elements => _built[(int)DataTab.Elements] as ElementsPage;

        /// <summary>
        /// Width of the list on the left of the Spatial Elements and Elements tabs (plan, I.16 V1): the same in both, the
        /// last one dragged, remembered with the window size.
        /// </summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal int ListWidth { get; set; }

        /// <summary>The tab in front.</summary>
        internal DataTab Tab => (DataTab)Math.Max(0, _tabs.SelectedIndex);

        /// <param name="selection">Elements selected in Revit (groups expanded) for the list of the Elements; <c>null</c> = read when the tab opens.</param>
        public IfcDataForm(UIApplication application, Document document, RevitQueue queue, PluginContext context, string parametersFile,
            ICollection<ElementId>? selection, DataTab tab)
            : base(application, document, queue, context)
        {
            _parametersFile = parametersFile;
            _selection = selection;
            UiKit.Setup(this, Tr.T("BIMinFormation — Dados"), new Size(1200, 720));
            // minimize stays (user request of 15/12/2026): the window is modeless, and the Dados button brings it back
            // (Commanding.Front restores it); the dialogs that block Revit (Exportar, Colar, Vincular, Limpar) keep it off
            MinimizeBox = true;
            var settings = PluginSettings.Load();
            if (settings.DataWidth > 0 && settings.DataHeight > 0)
            {
                var area = Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 4096, 4096);
                Size = new Size(Math.Max(MinimumSize.Width, Math.Min(settings.DataWidth, area.Width)),
                    Math.Max(MinimumSize.Height, Math.Min(settings.DataHeight, area.Height)));
            }

            ListWidth = settings.DataListWidth > 0 ? settings.DataListWidth : UiKit.Px(340);

            // short titles, the IFC name in the tooltip (plan, I.25 A2 item 8)
            _pages = new[]
            {
                new TabPage(Tr.T("Projeto")) { ToolTipText = "IfcProject" },
                new TabPage(Tr.T("Espaciais")) { ToolTipText = "IfcSpatialElement" },
                new TabPage(Tr.T("Elementos")) { ToolTipText = "IfcElement" },
            };
            _baseTitles = _pages.Select(p => p.Text).ToArray();
            foreach (var page in _pages)
            {
                page.Controls.Add(Reading());
                _tabs.TabPages.Add(page);
            }

            _tabs.SelectedIndexChanged += (s, e) =>
            {
                if (_switching) return;
                var chosen = Tab;
                if (_built[(int)chosen] != null) Front(chosen);
                else Run(Tr.T("abrir a aba"), () => Open(chosen));
            };
            Controls.Add(_tabs);
            // a strip of its own above the pages: the tab chosen stands out (plan, I.15 U5)
            Controls.Add(UiKit.TabStrip(_tabs));
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && CancelButton == null) Close();
            };

            FormClosing += (s, e) =>
            {
                // values typed in any tab: one question for all of them (report of 10/12/2026, BUG-18)
                if (e.CloseReason != CloseReason.UserClosing || !Visible || IsDocumentClosed) return;
                var dirty = Enumerable.Range(0, _built.Length).Where(i => _built[i]?.HasChanges == true).Select(i => _pages[i].Text).ToList();
                if (dirty.Count == 0) return;
                if (MessageBox.Show(this, Tr.T("Há valores digitados e não aplicados em: ") + string.Join(", ", dirty) + Tr.T(". Fechar e descartá-los?"),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                }
            };
            FormClosed += (s, e) =>
            {
                Remember();
                // the colors are saved in the view: they leave with the window (as in the Pre-validation)
                if (_colors.IsActive && !IsDocumentClosed) Queue.Enqueue(Tr.T("limpar as cores"), app => PaintView(false));
            };
            _selectionDelay.Tick += (s, e) =>
            {
                _selectionDelay.Stop();
                if (_revitSelection is { } ids) Run(Tr.T("seguir a seleção do Revit"), () => Follow(ids));
            };
            // a size remembered from a bigger screen, or CenterParent off screen (Revit minimized or on another monitor),
            // can leave the window (and its buttons) partly hidden (plan, I.18 lot X3, R5-06)
            Shown += (s, e) => UiKit.FitToScreen(this);

            Open(tab);
        }

        /// <summary>What a tab shows before its page is built.</summary>
        private static Label Reading() =>
            new Label { Text = Tr.T("Lendo o modelo..."), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = UiKit.Muted };

        protected override void Dispose(bool disposing)
        {
            if (disposing) _selectionDelay.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>The last tab and the size, for the next time (<see cref="PluginSettings"/>).</summary>
        private void Remember()
        {
            try
            {
                var settings = PluginSettings.Load();
                settings.DataTab = Tab.ToString();
                var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
                settings.DataWidth = size.Width;
                settings.DataHeight = size.Height;
                settings.DataListWidth = ListWidth;
                settings.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Data window: settings not saved", ex);
            }
        }

        /// <summary>
        /// Brings a tab to the front, building its page the first time (it reads the model: inside the queue, or before the
        /// window is shown).
        /// </summary>
        internal DataPage Open(DataTab tab)
        {
            var page = Build(tab);
            Front(tab);
            return page;
        }

        private void Front(DataTab tab)
        {
            _switching = true;
            try
            {
                _tabs.SelectedIndex = (int)tab;
            }
            finally
            {
                _switching = false;
            }

            CancelButton = _built[(int)tab]?.Closer;
        }

        private DataPage Build(DataTab tab)
        {
            int index = (int)tab;
            if (_built[index] is { } built) return built;
            DataPage page;
            switch (tab)
            {
                case DataTab.Project:
                    page = new ProjectPage(this, Document, Context, _parametersFile);
                    break;
                case DataTab.Spatial:
                    page = new SpatialPage(this, Document, Context, _parametersFile);
                    break;
                default:
                    page = new ElementsPage(this, Document, Context, _parametersFile, _selection ?? CurrentSelection());
                    // used by the Elements only: opened first by the Project or the Spatial Elements, the window keeps the
                    // selection it was given (I.13 R2-12)
                    _selection = null;
                    break;
            }

            _built[index] = page;
            _pages[index].Controls.Clear();
            _pages[index].Controls.Add(page);
            if (_busy) page.OnBusy(true);
            page.ShowColoring(_coloring);
            return page;
        }

        /// <summary>
        /// The tab's title gets its pending count, so the three totals show without switching tabs (plan, I.18 lot X5):
        /// "Elementos (IfcElement) · 31"; <paramref name="pending"/> <c>null</c> or 0 = the title alone. A tab not built yet
        /// (never opened) keeps its plain title until it opens.
        /// </summary>
        internal void UpdateTabTitle(DataPage page, int? pending)
        {
            int index = Array.IndexOf(_built, page);
            if (index < 0) return;
            _pages[index].Text = pending is { } n && n > 0 ? _baseTitles[index] + " · " + n : _baseTitles[index];
        }

        /// <summary>What is selected in Revit now, groups expanded.</summary>
        private ICollection<ElementId> CurrentSelection()
        {
            var uiDocument = RevitApplication.ActiveUIDocument;
            return uiDocument != null && uiDocument.Document.Equals(Document)
                ? ElementService.ExpandGroups(Document, uiDocument.Selection.GetElementIds())
                : new List<ElementId>();
        }

        /// <summary>
        /// A ribbon button pressed with the window open: the tab asked comes to the front; the Elements follow what is selected
        /// in Revit now (<paramref name="selection"/>).
        /// </summary>
        /// <summary>
        /// The Elements with these elements only, all chosen, and the "Pending" filter (Pre-validation "Abrir em Dados", plan
        /// I.30 F2a).
        /// </summary>
        internal void ShowElements(ICollection<ElementId> ids)
        {
            var expanded = ElementService.ExpandGroups(Document, ids);
            if (_built[(int)DataTab.Elements] == null) _selection = expanded;
            Front(DataTab.Elements);
            Run(Tr.T("abrir as falhas da pré-validação"), () =>
            {
                var page = Elements ?? (ElementsPage)Open(DataTab.Elements);
                page.CutTo(expanded);
                page.Fields.ShowPendingFilter();
            });
        }

        internal void ShowTab(DataTab tab, ICollection<ElementId>? selection = null)
        {
            if (_built[(int)tab] == null)
            {
                // the Elements not built yet open with the selection of now (I.13 R2-12: it was ignored)
                if (tab == DataTab.Elements && selection != null) _selection = ElementService.ExpandGroups(Document, selection);
                Front(tab);
                Run(Tr.T("abrir a aba"), () => Open(tab));
                return;
            }

            Front(tab);
            if (selection != null)
            {
                var ids = new HashSet<long>(selection.Select(i => i.IdValue()));
                Run(Tr.T("seguir a seleção do Revit"), () =>
                {
                    // the list cut to the selection follows it (plan, I.24), before the tab chooses
                    bool held = Elements?.FollowCut(ids) == true; // typed and not applied: the notice stays
                    if (ids.Count > 0 && !(held && tab == DataTab.Elements)) _built[(int)tab]!.FollowRevit(ids);
                });
            }
        }

        /// <summary>
        /// The Revit selection: the tab of what was selected (an element of the list → Elements; only levels and spaces →
        /// Spatial Elements; anything else, the tab in front), which chooses it. The Project is never chosen this way (Project
        /// Information is not selected in a view).
        /// </summary>
        private void Follow(ISet<long> ids)
        {
            if (IsDisposed) return;
            var expanded = ElementService.ExpandGroups(Document, ids.Select(i => i.ToElementId()).ToList());
            // "Só os selecionados no Revit" checked: the list of the Elements follows the selection, always (plan, I.24);
            // nothing or no element of the list selected (Esc, a room, a level) leaves it empty
            bool held = Elements?.FollowCut(new HashSet<long>(expanded.Select(i => i.IdValue()))) == true;
            bool element = expanded.Any(id => ElementService.IsListElement(Document, id));
            // some level or space (a room with its tag goes to the Spatial Elements; I.13 R2-08)
            bool spatial = !element && expanded.Any(id => Document.GetElement(id) is Level or SpatialElement);
            var tab = element ? DataTab.Elements : spatial ? DataTab.Spatial : Tab;
            if (tab == DataTab.Project) return;
            // typed and not applied in the list cut to the selection: its notice ("Acompanhar") stays, nothing is chosen
            if (held && tab == DataTab.Elements)
            {
                Front(tab);
                return;
            }

            // the members of the groups: the Spatial Elements do not expand them (a group with a room)
            Open(tab).FollowRevit(new HashSet<long>(expanded.Select(i => i.IdValue())));
        }

        protected override bool CanChangeSettings()
        {
            var dirty = Enumerable.Range(0, _built.Length).Where(i => _built[i]?.HasChanges == true).Select(i => _pages[i].Text).ToList();
            return dirty.Count == 0 || !Visible
                   || MessageBox.Show(this, Tr.T("Há valores digitados e não aplicados em: ") + string.Join(", ", dirty)
                                            + Tr.T(". As Configurações refazem as abas da janela Dados. Descartá-los?"),
                       Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        /// <summary>
        /// The Settings were saved with the window open (I.13 R2-03): the pages are made again with the new context (.ids,
        /// schema, the fields not written, language) and the tab in front opens on the same item.
        /// </summary>
        protected override void SettingsChanged(PluginContext context)
        {
            Context = context;
            _parametersFile = ParametersFile;
            var tab = Tab;
            var chosen = new HashSet<long>((_built[(int)tab]?.SelectedIds() ?? Array.Empty<ElementId>()).Select(i => i.IdValue()));
            for (int i = 0; i < _built.Length; i++)
            {
                if (_built[i] is { } page)
                {
                    _pages[i].Controls.Remove(page);
                    page.Dispose();
                    _built[i] = null;
                }

                _pages[i].Controls.Clear();
                _pages[i].Controls.Add(Reading());
            }

            // the language may have changed
            Text = Tr.T("BIMinFormation — Dados");
            _baseTitles[(int)DataTab.Project] = _pages[(int)DataTab.Project].Text = Tr.T("Projeto");
            _baseTitles[(int)DataTab.Spatial] = _pages[(int)DataTab.Spatial].Text = Tr.T("Espaciais");
            _baseTitles[(int)DataTab.Elements] = _pages[(int)DataTab.Elements].Text = Tr.T("Elementos");
            Run(Tr.T("abrir a aba"), () =>
            {
                var page = Open(tab);
                if (chosen.Count > 0) page.FollowRevit(chosen);
                // the colors of the old .ids (I.14 R3-08): the tab in front paints again with the new one; the colors of a tab
                // not built now leave the view
                if (_coloring is { } coloring)
                {
                    if (coloring != tab || !PaintView(true, quiet: true))
                    {
                        PaintView(false);
                        _coloring = null;
                    }

                    foreach (var built in _built) built?.ShowColoring(_coloring);
                }
            });
        }

        /// <summary>
        /// The profile changed (a link saved or undone, I.14 R3-02): every page built takes the context with the new mapping,
        /// without being made again (what is typed stays). The pages read again, keeping what was typed; the tab that saved the
        /// links (<paramref name="own"/>) has read its item already.
        /// </summary>
        internal override void ProfileChanged(PluginContext context, bool own)
        {
            Context = context;
            var again = new List<DataPage>();
            for (int i = 0; i < _built.Length; i++)
            {
                if (!(_built[i] is { } page)) continue;
                page.SetContext(context);
                if (!own || i != (int)Tab) again.Add(page);
            }

            if (again.Count == 0) return;
            if (own)
            {
                // inside the Apply of the tab in front: the others after it
                Queue.Enqueue(Tr.T("atualizar a grade"), app =>
                {
                    foreach (var page in again.Where(p => !p.IsDisposed)) page.Rebuild();
                });
            }
            else
            {
                foreach (var page in again) page.Rebuild();
            }
        }

        /// <summary>The colors of the view (plan, I.10 F2, item 7): red pending, green ok, no color nothing required.</summary>
        private readonly Adapter.ViewColors _colors = new Adapter.ViewColors();

        /// <summary>The tab whose items color the view; <c>null</c> = the view is not colored.</summary>
        private DataTab? _coloring;

        /// <summary>The tab colors the view now.</summary>
        internal bool IsColoring(DataTab tab) => _coloring == tab;

        /// <summary>"Colorir a vista" of a tab: colors the active view with what the .ids still ask of its items, or takes the colors away.</summary>
        internal void ToggleColors(DataTab tab) => Run(Tr.T("colorir a vista"), () =>
        {
            if (_coloring == tab)
            {
                _coloring = null;
                PaintView(false);
            }
            else
            {
                // a failure (the active view is a schedule or a sheet) keeps what was there: the colors of the other tab and
                // its "Tirar as cores" (I.14 R3-08: the button was lost with the colors still in the view)
                var before = _coloring;
                _coloring = tab;
                if (!PaintView(true)) _coloring = before;
            }

            foreach (var page in _built) page?.ShowColoring(_coloring);
        });

        /// <summary>
        /// The items of a tab were read again (Apply, a change of the model, the Settings): the colors follow them in the view
        /// that was colored, without a message when it cannot (inside the queue; I.14 R3-08: a message at every Apply with a
        /// schedule active).
        /// </summary>
        internal void RepaintColors(DataTab tab)
        {
            if (_coloring == tab && _built[(int)tab] != null) PaintView(true, quiet: true);
        }

        /// <summary>The view the colors were put in (the repaints go there, not to the view active now).</summary>
        private ElementId? _coloredView;

        /// <summary>
        /// Colors (or clears) a view, in a transaction of its own (not an undo step of the fields). The click colors the active
        /// view (the colors of another view or tab leave it first) and says when it cannot; <paramref name="quiet"/>: a repaint
        /// of the view colored before, silent.
        /// </summary>
        private bool PaintView(bool on, bool quiet = false)
        {
            if (!Document.IsValidObject) return false;
            Autodesk.Revit.DB.View? view;
            if (quiet)
            {
                view = _coloredView != null ? Document.GetElement(_coloredView) as Autodesk.Revit.DB.View : null;
            }
            else
            {
                var uiDocument = RevitApplication.ActiveUIDocument;
                view = uiDocument?.Document.Equals(Document) == true ? uiDocument.ActiveView : null;
            }

            var colors = on && _coloring is { } tab ? _built[(int)tab]?.ViewColors() : null;
            if (on && (view == null || !view.IsValidObject || !view.AreGraphicsOverridesAllowed() || colors == null))
            {
                if (!quiet && Visible)
                {
                    MessageBox.Show(this, Tr.T("A vista ativa não aceita cores (tabela, folha…): abra uma vista de planta, corte ou 3D."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                return false;
            }

            if (!on && !_colors.IsActive) return true;
            bool writing = Writing;
            Writing = true;
            try
            {
                using var transaction = new Transaction(Document, on ? Tr.T("BIMinFormation: cores das pendências") : Tr.T("BIMinFormation: limpar cores"));
                transaction.Start();
                if (on && !quiet) _colors.Clear(Document); // another tab or another view colored before
                int count = on ? _colors.Apply(view!, colors!) : _colors.Clear(Document);
                transaction.Commit();
                if (on) _coloredView = view!.Id;
                else _coloredView = null;
                Log.Info("Data: " + (on ? count + " element(s) colored in " + view!.Name : count + " color(s) cleared"));
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Data: colors of the view", ex);
                return false;
            }
            finally
            {
                Writing = writing;
            }
        }

        protected override void Rebuild(UIApplication application)
        {
            foreach (var page in _built) page?.Rebuild();
        }

        protected override IReadOnlyCollection<ElementId> SelectedIds() =>
            _built[(int)Tab]?.SelectedIds() ?? (IReadOnlyCollection<ElementId>)Array.Empty<ElementId>();

        /// <summary>Elements selected in the view: followed after a moment (plan, I.10 F1, item 4).</summary>
        protected override void SelectInGrid(ISet<long> ids)
        {
            SelectionCount(ids); // at once, also when the selection was cleared
            // Esc in Revit does not clear the window, except the list cut to the selection, which follows it (plan, I.24)
            if (ids.Count == 0 && Elements?.Cutting != true) return;
            _revitSelection = ids;
            _selectionDelay.Stop();
            _selectionDelay.Start();
        }

        protected override void SelectionSent(ICollection<ElementId> ids) =>
            SelectionCount(new HashSet<long>(ids.Select(i => i.IdValue())));

        /// <summary>The count of "only the selected in Revit" follows every selection, the window's own too.</summary>
        private void SelectionCount(ISet<long> ids) =>
            (_built[(int)DataTab.Elements] as ElementsPage)?.UpdateRevitSelection(ids.Select(i => i.ToElementId()).ToList());

        protected override void OnBusy(bool busy)
        {
            base.OnBusy(busy);
            _busy = busy;
            foreach (var page in _built) page?.OnBusy(busy);
        }
    }
}
