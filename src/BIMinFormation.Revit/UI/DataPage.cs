using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// One tab of the Data window (plan, I.11 F6): Project, Spatial Elements or Elements. The window owns what is shared by
    /// the three (the Revit queue, the model and selection events, closing); the page shows its items and its fields.
    /// </summary>
    internal abstract class DataPage : UserControl
    {
        protected DataPage(IfcDataForm host)
        {
            Host = host;
            Dock = DockStyle.Fill;
            Font = UiKit.Font;
        }

        protected IfcDataForm Host { get; }

        /// <summary>The fields of the item shown.</summary>
        internal abstract FieldsPanel Fields { get; }

        /// <summary>Values typed and not applied in this tab (the window asks before closing).</summary>
        internal bool HasChanges => Fields.HasChanges;

        /// <summary>The window is on screen (not the tests): message boxes and questions are shown.</summary>
        protected bool Shown => Host.Visible;

        /// <summary>Title of the message boxes.</summary>
        protected string Caption => Host.Text;

        protected UIApplication RevitApplication => Host.RevitApplication;

        /// <summary>Runs what reads or writes the model through the queue of the window (plan, I.10 F1).</summary>
        protected void Run(string name, Action action) => Host.Run(name, action);

        /// <summary>Selects the elements in the view (<c>null</c> = those chosen in this page).</summary>
        protected void SendSelection(IReadOnlyCollection<ElementId>? ids = null) => Host.SendSelection(ids ?? SelectedIds());

        /// <summary>Zooms the view to the elements chosen in this page.</summary>
        protected void ShowInRevit() => Host.ShowInRevit(SelectedIds());

        /// <summary>A Close button for the footer of the fields (it closes the window).</summary>
        protected Button CloseButton()
        {
            var close = UiKit.Button(Ids.Tr.T("Fechar"), (s, e) => Host.Close());
            Closer = close;
            return close;
        }

        private Button? _colorButton;

        /// <summary>
        /// "Colorir a vista" in the footer of the window, before Fechar and Aplicar (plan, I.25 A1: above the list it was
        /// hidden by the total in a list of ~400 px). The items of this tab color the active view.
        /// </summary>
        protected Button ColorButton(DataTab tab)
        {
            _colorButton = UiKit.Button(Ids.Tr.T("Colorir a vista"), (s, e) => Host.ToggleColors(tab), 120);
            _colorButton.Tag = tab;
            return _colorButton;
        }

        /// <summary>
        /// The legend and the total of pendencies of the tab (<see cref="ShowTotal"/>) under the list, each on its own line,
        /// so neither covers the other in a narrow list (plan, I.25 A1 and A2 item 1).
        /// </summary>
        protected System.Windows.Forms.Control ListFooter()
        {
            var panel = new System.Windows.Forms.FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Padding = UiKit.Px(4, 4, 4, 4),
            };
            panel.Controls.Add(_legend);
            panel.Controls.Add(_total);
            // a long total wraps in a narrow list instead of being cut
            panel.Resize += (s, e) => _total.MaximumSize = new System.Drawing.Size(Math.Max(UiKit.Px(60), panel.ClientSize.Width - UiKit.Px(12)), 0);
            return panel;
        }

        private readonly Label _legend = StatusStyle.ListLegend();

        /// <summary>The context has specifications (<see cref="IdsMode"/>); the Visible of a control in a hidden tab is false.</summary>
        private bool _hasIds = true;

        /// <summary>
        /// Without .ids nothing is pending (plan, I.28): the legend, "Só os pendentes" and "Colorir a vista" are hidden; they
        /// come back with the .ids.
        /// </summary>
        protected void IdsMode(Services.PluginContext context, CheckBox onlyPending)
        {
            bool has = _hasIds = context.Library.Specifications.Count > 0;
            if (!has && onlyPending.Checked) onlyPending.Checked = false;
            onlyPending.Visible = _legend.Visible = has;
            // the view is colored by pendencies: without .ids there is nothing to color (a view already colored keeps
            // "Tirar as cores" to clean it)
            if (_colorButton != null) _colorButton.Visible = has || _colorButton.Text != Ids.Tr.T("Colorir a vista");
        }

        /// <summary>Total of pendencies of the tab, under the legend of the list (<see cref="ListFooter"/>).</summary>
        private readonly Label _total = new Label { AutoSize = true, Padding = UiKit.Px(0, 2, 8, 0) };

        /// <summary>
        /// Shows the total of pendencies of the tab (plan, I.18 lot X5), at the legend and at the tab's own title (so the user
        /// sees the total of the three tabs without switching). <paramref name="pending"/>: requirements not met, summed over
        /// every item loaded (not only the filter or the nodes open); <c>null</c> = nothing is required in the tab.
        /// <paramref name="items"/>: elements and type objects with a pendency (0 when <paramref name="pending"/> is 0 or
        /// <c>null</c>).
        /// </summary>
        protected void ShowTotal(int? pending, int items)
        {
            _total.Text = pending == null ? Ids.Tr.T("Total: nada exigido")
                : pending == 0 ? Ids.Tr.T("Total: tudo atendido")
                : Ids.Tr.T("Total: ") + pending + Ids.Tr.T(" pendente(s) em ") + items + Ids.Tr.T(" item(ns)");
            _total.ForeColor = pending > 0 ? UiKit.Pending : pending == 0 ? UiKit.Done : UiKit.Muted;
            Host.UpdateTabTitle(this, pending > 0 ? pending : null);
        }

        /// <summary>The tab that colors the view changed: the button says what a click does.</summary>
        internal void ShowColoring(DataTab? coloring)
        {
            if (_colorButton == null) return;
            bool on = coloring != null && _colorButton.Tag is DataTab mine ? coloring == mine : false;
            _colorButton.Text = on ? Ids.Tr.T("Tirar as cores") : Ids.Tr.T("Colorir a vista");
            if (!on && !_hasIds) _colorButton.Visible = false; // colors taken off without .ids: nothing left to do
        }

        /// <summary>The colors of the items of this tab (red pending, green ok); <c>null</c> = the tab does not color the view.</summary>
        internal virtual IReadOnlyDictionary<ElementId, Adapter.ViewColor>? ViewColors() => null;

        /// <summary>The colors from the pendencies (id → requirements not met; missing = nothing required).</summary>
        protected static Dictionary<ElementId, Adapter.ViewColor> ColorsOf(IEnumerable<KeyValuePair<long, int>> pending) =>
            pending.ToDictionary(p => p.Key.ToElementId(), p => p.Value > 0 ? Adapter.ViewColor.Fail : Adapter.ViewColor.Ok);

        /// <summary>
        /// The list on the left and the fields on the right (plan, I.16 V1). The width of the list is the window's
        /// (<see cref="IfcDataForm.ListWidth"/>): the same in Spatial Elements and Elements, the last one dragged. It is placed
        /// when the split has its real size: placed in <c>Load</c>, the page still had the default 150 px of a UserControl,
        /// Revit cut the distance to ~120 px and the fixed panel kept it when the window grew.
        /// </summary>
        protected SplitContainer ListSplit()
        {
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            bool placing = false;
            int placedAt = -1;
            void Place()
            {
                if (!Visible || split.Width < UiKit.Px(500) || placedAt == Host.ListWidth) return;
                placing = true;
                try
                {
                    int minimum = UiKit.Px(180);
                    if (split.Panel1MinSize != minimum) split.Panel1MinSize = Math.Min(minimum, split.Width / 3);
                    split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(Host.ListWidth, split.Width - UiKit.Px(420)));
                    placedAt = Host.ListWidth;
                }
                catch (Exception ex)
                {
                    Log.Info("Data window: list width not placed (" + ex.Message + ")");
                }
                finally
                {
                    placing = false;
                }
            }

            split.SizeChanged += (s, e) => Place();
            VisibleChanged += (s, e) => Place(); // the other tab may have changed the width
            split.SplitterMoved += (s, e) =>
            {
                if (placing || placedAt < 0) return;
                Host.ListWidth = split.SplitterDistance;
                placedAt = Host.ListWidth;
            };
            return split;
        }

        /// <summary>The Close button of the page (Esc closes the window while the page is in front).</summary>
        internal Button? Closer { get; private set; }

        /// <summary>The elements chosen in the page (to select in the view).</summary>
        internal abstract IReadOnlyCollection<ElementId> SelectedIds();

        /// <summary>The model changed with the window open: read again, keeping what was typed.</summary>
        internal abstract void Rebuild();

        /// <summary>
        /// The profile changed (a link, I.14 R3-02): the page and its fields read and write with the new context from now on
        /// (nothing is read here).
        /// </summary>
        internal abstract void SetContext(Services.PluginContext context);

        /// <summary>The fields saved links in the profile: the window takes the new context (and the other tabs read again).</summary>
        protected void LinksSaved(Services.PluginContext context) => Host.ProfileSaved(context);

        /// <summary>The Revit selection (groups not expanded), already inside the queue: the page chooses it.</summary>
        internal virtual void FollowRevit(ISet<long> ids)
        {
        }

        /// <summary>A request waits for Revit: what writes is disabled.</summary>
        internal virtual void OnBusy(bool busy) => Fields.SetBusy(busy);
    }
}
