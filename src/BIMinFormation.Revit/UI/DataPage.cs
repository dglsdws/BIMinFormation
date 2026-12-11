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

        /// <summary>"Colorir a vista" for the footer of the fields (plan, I.10 F2, item 7): the items of this tab color the active view.</summary>
        protected Button ColorButton(DataTab tab)
        {
            _colorButton = UiKit.Button(Ids.Tr.T("Colorir a vista"), (s, e) => Host.ToggleColors(tab), 130);
            _colorButton.Tag = tab;
            return _colorButton;
        }

        /// <summary>
        /// The legend of the list with "Colorir a vista" beside it, above the list (I.14 R3-09: in the footer of the fields it
        /// left ~120 px to the summary; here it is next to the colors it explains).
        /// </summary>
        protected System.Windows.Forms.Control LegendWithColors(DataTab tab)
        {
            var legend = StatusStyle.Legend();
            var button = ColorButton(tab);
            button.Margin = UiKit.Px(12, 0, 0, 2);
            legend.Controls.Add(button);
            return legend;
        }

        /// <summary>The tab that colors the view changed: the button says what a click does.</summary>
        internal void ShowColoring(DataTab? coloring)
        {
            if (_colorButton == null) return;
            bool on = coloring != null && _colorButton.Tag is DataTab mine ? coloring == mine : false;
            _colorButton.Text = on ? Ids.Tr.T("Tirar as cores") : Ids.Tr.T("Colorir a vista");
        }

        /// <summary>The colors of the items of this tab (red pending, green ok); <c>null</c> = the tab does not color the view.</summary>
        internal virtual IReadOnlyDictionary<ElementId, Adapter.ViewColor>? ViewColors() => null;

        /// <summary>The colors from the pendencies (id → requirements not met; missing = nothing required).</summary>
        protected static Dictionary<ElementId, Adapter.ViewColor> ColorsOf(IEnumerable<KeyValuePair<long, int>> pending) =>
            pending.ToDictionary(p => p.Key.ToElementId(), p => p.Value > 0 ? Adapter.ViewColor.Fail : Adapter.ViewColor.Ok);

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
