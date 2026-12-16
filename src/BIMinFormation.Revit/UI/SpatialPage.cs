using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;
using CheckBox = System.Windows.Forms.CheckBox;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Spatial Elements tab of the Data window (phase C2): the tree Site → Building → storeys (levels) → spaces, as the
    /// exporter writes it, and the fields of the item chosen (<see cref="FieldsPanel"/>). A level carries the building storey
    /// mark (whether it goes out as IfcBuildingStorey) and how many elements the storey contains. Apply writes in one undo
    /// step; the model is not saved. A level or space selected in the view is chosen in the tree, and the one chosen in the
    /// tree is selected in the view (plan, I.10 F1); everything that reads or writes the model goes through the Revit queue.
    /// </summary>
    internal sealed class SpatialPage : DataPage
    {
        private readonly Document _document;
        private PluginContext _context;
        private readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, DrawMode = TreeViewDrawMode.OwnerDrawText, ShowNodeToolTips = true };
        private readonly FieldsPanel _panel;
        private readonly CheckBox _storey = new CheckBox { AutoSize = true, Padding = UiKit.Px(12, 4, 12, 4) };
        private SpatialNode? _current;
        private bool _loading;

        /// <summary>The column on the left as in the Elements (plan, I.25 A2 item 1): Procurar and "Só os pendentes".</summary>
        private readonly System.Windows.Forms.TextBox _search = UiKit.SearchBox();
        private readonly CheckBox _onlyPending = new CheckBox { Dock = DockStyle.Top, AutoSize = true, Padding = UiKit.Px(4, 4, 4, 4) };

        /// <summary>Every item of the tree read (the filters hide some; the total and the colors count all of them).</summary>
        private List<SpatialNode> _all = new List<SpatialNode>();

        /// <summary>The tree follows the Revit selection now: the choice is not sent back to the view.</summary>
        private bool _followingRevit;

        internal override FieldsPanel Fields => _panel;

        public SpatialPage(IfcDataForm host, Document document, PluginContext context, string parametersFile)
            : base(host)
        {
            _document = document;
            _context = context;
            _panel = new FieldsPanel(document, context, parametersFile, view => Rebuild(view),
                Tr.T("Grava nos parâmetros que o exportador lê (Informações do projeto, nível, ambiente)."), ColorButton(DataTab.Spatial), CloseButton());
            _panel.Runner = Run;
            _panel.ContextChanged = LinksSaved;
            _panel.Applied += (s, e) => LoadTree();
            // how to read the item shown again later, for its values typed and not applied (plan I.30 F1)
            _panel.ItemReader = () =>
            {
                var node = _current;
                return () => node == null || !node.Element.IsValidObject ? null : SpatialService.View(_document, _context, node);
            };
            _storey.Text = Tr.T("Pavimento de construção (sai como IfcBuildingStorey)");
            _storey.CheckedChanged += (s, e) => { if (!_loading) Run(Tr.T("pavimento de construção"), ToggleStorey); };

            _onlyPending.Text = Tr.T("Só os pendentes");
            _onlyPending.CheckedChanged += (s, e) => Run(Tr.T("ler os elementos"), () => LoadTree(keepTyped: true));
            var searchDelay = new System.Windows.Forms.Timer { Interval = 300 };
            Disposed += (s, e) => searchDelay.Dispose();
            searchDelay.Tick += (s, e) =>
            {
                searchDelay.Stop();
                Run(Tr.T("ler os elementos"), () => LoadTree(keepTyped: true));
            };
            _search.TextChanged += (s, e) => { searchDelay.Stop(); searchDelay.Start(); };
            var searchRow = new System.Windows.Forms.Panel { Dock = DockStyle.Top, Height = _search.PreferredHeight + UiKit.Px(10), Padding = UiKit.Px(4, 6, 4, 2) };
            _search.Dock = DockStyle.Fill;
            searchRow.Controls.Add(_search);

            var split = ListSplit();
            split.Panel1.Controls.Add(_tree);
            split.Panel1.Controls.Add(ListFooter());
            split.Panel1.Controls.Add(_onlyPending);
            IdsMode(context, _onlyPending);
            split.Panel1.Controls.Add(searchRow);
            split.Panel2.Controls.Add(_panel);
            Controls.Add(split);

            _tree.BeforeSelect += (s, e) =>
            {
                if (!_loading && _panel.MustAskToLeave && Shown
                    && MessageBox.Show(this, Tr.T("Há um vínculo ou uma classificação escolhidos e não aplicados neste item. Trocar de item e descartá-los?"), Caption,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                }
            };
            _tree.AfterSelect += (s, e) =>
            {
                if (_loading) return;
                var node = e.Node?.Tag as SpatialNode;
                _panel.ShowNotice(null);
                Run(Tr.T("mostrar o item"), () => ShowNode(node));
                // the level or space chosen is selected in the view; site and building are Project Information
                if (!_followingRevit && SelectedIds().Count > 0) SendSelection();
            };
            _tree.NodeMouseDoubleClick += (s, e) => { if (SelectedIds().Count > 0) ShowInRevit(); };
            // copy and paste the filling of an item (plan, I.11 F4): menu of the node and Ctrl+C / Ctrl+V on the tree
            var menu = new ContextMenuStrip();
            menu.Items.Add(Tr.T("Copiar"), null, (s, e) => AfterShown(_panel.CopyFields));
            menu.Items.Add(Tr.T("Colar"), null, (s, e) => AfterShown(() => _panel.PasteFields(false)));
            menu.Items.Add(Tr.T("Colar especial..."), null, (s, e) => AfterShown(() => _panel.PasteFields(true)));
            menu.Opening += (s, e) =>
            {
                var node = _tree.GetNodeAt(_tree.PointToClient(Cursor.Position));
                if (node == null) e.Cancel = true;
                else if (node != _tree.SelectedNode)
                {
                    _tree.SelectedNode = node; // asks about values typed (BeforeSelect)
                    if (_tree.SelectedNode != node) e.Cancel = true;
                }

                menu.Items[1].Enabled = menu.Items[2].Enabled = FieldClipboard.Current != null;
            };
            _tree.ContextMenuStrip = menu;
            _tree.KeyDown += (s, e) =>
            {
                if (!e.Control) return;
                if (e.KeyCode == Keys.C) AfterShown(_panel.CopyFields);
                else if (e.KeyCode == Keys.V) { bool special = e.Shift; AfterShown(() => _panel.PasteFields(special)); }
                else return;
                e.Handled = e.SuppressKeyPress = true;
            };
            // the name and its situation to the right, as in the Elements (plan, I.10 F2)
            _tree.DrawNode += (s, e) => { if (e.Node != null) StatusStyle.DrawNode(_tree, e, (e.State & TreeNodeStates.Selected) != 0); };
            LoadTree();
        }

        /// <summary>Selects the node of an element (tests): the site and the building are Project Information, chosen by kind.</summary>
        internal void Select(SpatialKind kind, ElementId? id = null)
        {
            var node = Nodes(_tree.Nodes).FirstOrDefault(n => n.Tag is SpatialNode s && s.Kind == kind && (id == null || s.Element.Id == id));
            if (node != null) _tree.SelectedNode = node;
        }

        /// <summary>The item chosen in the tree (tests).</summary>
        internal SpatialNode? Chosen => _tree.SelectedNode?.Tag as SpatialNode;

        private static IEnumerable<TreeNode> Nodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                foreach (var child in Nodes(node.Nodes)) yield return child;
            }
        }

        /// <summary>
        /// Reads the tree again (after Apply, the storey mark or a change of the model) and keeps the item chosen;
        /// <paramref name="keepTyped"/>: what was typed in it stays (the model changed with the window open).
        /// </summary>
        private void LoadTree(bool keepTyped = false)
        {
            var keep = _current;
            _loading = true;
            try
            {
                _tree.BeginUpdate();
                _tree.Nodes.Clear();
                var root = SpatialService.Tree(_document);
                // what the .ids still ask of each item: storeys and spaces from the model, site and building from Project Information
                _pending = Pendencies.Of(_document, _context);
                _site = Pendencies.ProjectLevel(_document, _context, Adapter.ModelReader.SiteSuffix); // also from a site element
                _building = Pendencies.ProjectLevel(_document, _context, "");
                _all = Flatten(root).ToList();
                if (Add(root) is { } top) _tree.Nodes.Add(top);
                _tree.ExpandAll();
                var selected = keep == null ? null
                    : Nodes(_tree.Nodes).FirstOrDefault(n => n.Tag is SpatialNode s && s.Element.IsValidObject && keep.Element.IsValidObject
                                                             && s.Element.Id == keep.Element.Id
                                                             && (s.Kind == keep.Kind || s.Element is Level && keep.Element is Level));
                if (keep != null && selected == null) keepTyped = false; // the item left the model: its values with it
                _tree.SelectedNode = selected ?? (_tree.Nodes.Count > 0 ? _tree.Nodes[0] : null);
                _tree.SelectedNode?.EnsureVisible();
            }
            finally
            {
                _tree.EndUpdate();
                _loading = false;
            }

            ShowNode(_tree.SelectedNode?.Tag as SpatialNode, keepTyped);
            Host.RepaintColors(DataTab.Spatial);
            UpdateTotal();
        }

        /// <summary>Total of pendencies of the tree: terrain, building, storeys and spaces (plan, I.18 lot X5).</summary>
        private void UpdateTotal()
        {
            var shown = new HashSet<long>(_all
                .Where(s => s.Kind is SpatialKind.Storey or SpatialKind.Space && s.Element.IsValidObject).Select(s => s.Element.Id.IdValue()));
            var counts = _pending.Where(p => shown.Contains(p.Key)).Select(p => p.Value).ToList();
            if (_site != null) counts.Add(_site.Value);
            if (_building != null) counts.Add(_building.Value);
            ShowTotal(counts.Count == 0 ? (int?)null : counts.Sum(), counts.Count(c => c > 0));
        }

        /// <summary>The spaces (and storeys) something is required of: red pending, green ok (plan, I.10 F2, item 7).</summary>
        internal override IReadOnlyDictionary<ElementId, Adapter.ViewColor>? ViewColors()
        {
            var shown = new HashSet<long>(Nodes(_tree.Nodes).Select(n => n.Tag).OfType<SpatialNode>()
                .Where(s => s.Kind is SpatialKind.Storey or SpatialKind.Space && s.Element.IsValidObject).Select(s => s.Element.Id.IdValue()));
            return ColorsOf(_pending.Where(p => shown.Contains(p.Key)));
        }

        private Dictionary<long, int> _pending = new Dictionary<long, int>();
        private int? _site;
        private int? _building;

        private int? PendingOf(SpatialNode node) => node.Kind switch
        {
            SpatialKind.Site => _site,
            SpatialKind.Building => _building,
            SpatialKind.Level => null,
            _ => _pending.TryGetValue(node.Element.Id.IdValue(), out int count) ? count : (int?)null,
        };

        private static IEnumerable<SpatialNode> Flatten(SpatialNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));

        /// <summary>
        /// The node and its children that pass the filters (the search in the name, "Só os pendentes"); a node that does not
        /// pass stays when a child does, to keep the path. <c>null</c> = neither it nor its children.
        /// </summary>
        private TreeNode? Add(SpatialNode node)
        {
            var children = node.Children.Select(Add).Where(c => c != null).ToList();
            string filter = _search.Text.Trim();
            bool own = (filter.Length == 0 || node.Text.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0)
                       && (!_onlyPending.Checked || PendingOf(node) > 0);
            if (!own && children.Count == 0) return null;
            var tree = new TreeNode(node.Text) { Tag = node };
            if (node.Kind == SpatialKind.Level || !own) tree.ForeColor = UiKit.Muted;
            StatusStyle.Paint(tree, PendingOf(node));
            tree.ToolTipText = StatusStyle.LongStatusOf(tree);
            foreach (var child in children) tree.Nodes.Add(child!);
            return tree;
        }

        private FieldView Rebuild(FieldView view) =>
            _current == null ? view : SpatialService.View(_document, _context, _current) ?? view;

        private void ShowNode(SpatialNode? node, bool keepTyped = false)
        {
            _current = node;
            if (node == null)
            {
                // the filters left nothing (plan, I.25 A2 item 7: only one sentence)
                _panel.SetTop(null);
                _panel.Show(new FieldView { Entity = "IfcSpatialElement" }, Tr.T("Nenhum item com estes filtros."));
                return;
            }
            bool level = node.Element is Level;
            _loading = true;
            _storey.Checked = level && SpatialService.IsStorey((Level)node.Element);
            _loading = false;
            _panel.SetTop(level ? _storey : null);

            string? extra = null;
            if (level)
            {
                int spaces = node.Children.Count(c => c.Kind == SpatialKind.Space);
                extra = Tr.T("Cota: ") + (node.Elevation ?? "-") + ". "
                        + (node.Kind == SpatialKind.Storey
                            ? spaces + Tr.T(" ambiente(s) e ") + node.Contained + Tr.T(" elemento(s) neste pavimento (com os dos níveis acima que não são pavimento).")
                            : Tr.T("Este nível não sai no IFC: seus elementos vão para o pavimento abaixo."));
            }

            var view = SpatialService.View(_document, _context, node)
                       ?? new FieldView { Entity = Tr.T("nível"), GlobalId = null };
            _panel.Show(view, extra, keepTyped, node.Text);
        }

        private void ToggleStorey()
        {
            if (!(_current?.Element is Level level)) return;
            string? error = SpatialService.SetStorey(_document, level, _storey.Checked);
            if (error != null && Shown) MessageBox.Show(this, error, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            LoadTree();
        }

        /// <summary>
        /// Copy or paste after the item clicked is shown: the node is shown through the queue, so the action goes in the queue
        /// behind it (I.14 R3-10: right click on another node copied the fields of the item shown before).
        /// </summary>
        private void AfterShown(Action action) => Run(Tr.T("mostrar o item"), () => BeginInvoke(action));

        /// <summary>The model changed with the window open (the user models, Ctrl+Z): the tree and the item again, keeping what was typed.</summary>
        internal override void Rebuild() => LoadTree(keepTyped: true);

        internal override void SetContext(PluginContext context)
        {
            _context = context;
            _panel.SetContext(context);
            IdsMode(context, _onlyPending);
        }

        /// <summary>The level or space chosen (site and building are Project Information: nothing to select in the view).</summary>
        internal override IReadOnlyCollection<ElementId> SelectedIds() =>
            _tree.SelectedNode?.Tag is SpatialNode { Kind: SpatialKind.Storey or SpatialKind.Level or SpatialKind.Space } node
            && node.Element.IsValidObject
                ? new[] { node.Element.Id }
                : (IReadOnlyCollection<ElementId>)Array.Empty<ElementId>();

        /// <summary>A level or a space selected in the view: its node (plan, I.10 F1, item 4); other elements are ignored.</summary>
        internal override void FollowRevit(ISet<long> ids)
        {
            if (IsDisposed) return;
            var node = Nodes(_tree.Nodes).FirstOrDefault(n => n.Tag is SpatialNode { Kind: SpatialKind.Storey or SpatialKind.Level or SpatialKind.Space } s
                                                              && s.Element.IsValidObject && ids.Contains(s.Element.Id.IdValue()));
            if (node == null || node == _tree.SelectedNode) return;
            if (_panel.MustAskToLeave)
            {
                // no question inside the Revit event; the user decides here
                _panel.ShowNotice(Tr.T("A seleção do Revit mudou. Aplique ou descarte o vínculo ou a classificação escolhidos para acompanhar."), Tr.T("Acompanhar"),
                    () => Choose(node, ask: true));
                return;
            }

            Choose(node, ask: false);
        }

        /// <summary>Chooses a node that came from the Revit selection (not sent back to the view).</summary>
        private void Choose(TreeNode node, bool ask)
        {
            if (node.TreeView == null) return; // the tree was read again meanwhile
            _panel.ShowNotice(null);
            _followingRevit = true;
            bool loading = _loading;
            _loading = !ask; // ask: BeforeSelect asks about the values typed
            try
            {
                node.EnsureVisible();
                _tree.SelectedNode = node;
            }
            finally
            {
                _loading = loading;
                _followingRevit = false;
            }

            if (!ask && _tree.SelectedNode == node) Run(Tr.T("mostrar o item"), () => ShowNode(node.Tag as SpatialNode));
        }

        internal override void OnBusy(bool busy)
        {
            base.OnBusy(busy);
            _storey.Enabled = !busy;
        }
    }
}
