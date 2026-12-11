using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;
using CheckBox = System.Windows.Forms.CheckBox;
using ComboBox = System.Windows.Forms.ComboBox;
using Control = System.Windows.Forms.Control;
using Panel = System.Windows.Forms.Panel;
using TextBox = System.Windows.Forms.TextBox;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Elements tab of the Data window (phase C3): the elements of the model in the tree Entity → Revit type → element (plan,
    /// I.11 F5); for the element chosen, its classification (entity, predefined type, a code per system the .ids ask; the
    /// property that decides an identity specification, such as Sistema_Construtivo or the EOI, is a line of its set in the
    /// fields) and then every field of the entity (<see cref="FieldsPanel"/>). Changing the entity or the predefined type
    /// shows the fields they will have at once, before Apply (plan, I.11 F8). Apply writes the classification and then the
    /// fields (one undo step); the model is not saved. Choosing several elements (Ctrl+click, Shift+click or dragging over the
    /// list; Ctrl+click on an entity or a type takes all its elements) fills the fields they share at once. An element
    /// selected in the view is chosen in the list and the one chosen in the list is selected in the view (plan, I.10 F1).
    /// </summary>
    internal sealed class ElementsPage : DataPage
    {
        private readonly Document _document;
        private PluginContext _context;
        private readonly string _parametersFile;

        /// <summary>The Revit selection taken when the tab opened, or with "Isolar itens selecionados" (a fixed list, not live).</summary>
        private ICollection<ElementId> _selection;
        private readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, DrawMode = TreeViewDrawMode.OwnerDrawText };

        /// <summary>Elements chosen in the list (ids), the anchor of Shift+click and dragging, and whether a drag is on.</summary>
        private readonly HashSet<long> _chosen = new HashSet<long>();
        private long? _anchor;
        private bool _dragging;
        private readonly TextBox _search = new TextBox { Dock = DockStyle.Top };
        private readonly CheckBox _onlySelection = new CheckBox { Dock = DockStyle.Top, AutoSize = true, Padding = UiKit.Px(4, 4, 4, 4) };
        private readonly FieldsPanel _panel;
        private readonly TableLayoutPanel _classification = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Padding = UiKit.Px(12, 8, 12, 4),
        };
        private readonly ComboBox _entity = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        private readonly ComboBox _predefined = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Dictionary<string, TextBox> _codes = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        private readonly Label _classified = new Label { AutoSize = true, Margin = UiKit.Px(8, 8, 0, 4) };
        private readonly List<string> _entities;
        private List<ElementItem> _items = new List<ElementItem>();
        private Dictionary<long, int> _pending = new Dictionary<long, int>();
        private readonly CheckBox _onlyPending = new CheckBox { Dock = DockStyle.Top, AutoSize = true, Padding = UiKit.Px(4, 0, 4, 4) };
        private ElementItem? _current;

        /// <summary>Two or more elements checked: the window fills them together; <c>null</c> = one element.</summary>
        private List<ElementItem>? _many;
        private List<ClassificationRow> _manyRows = new List<ClassificationRow>();
        private ClassificationRow? _row;
        private bool _loading;

        /// <summary>The list was read at least once (afterwards, the nodes open stay open when it is read again).</summary>
        private bool _treeRead;

        /// <summary>
        /// Entity and predefined type shown when the element (or the elements) opened: Apply writes them only when the user
        /// changed them (report of 10/12/2026: a code alone wrote IfcExportAs and the stair run refused everything).
        /// </summary>
        private string? _shownEntity;
        private string? _shownPredefined;

        /// <summary>The entity in the box when the fields were last planned (the list and leaving the box both report a choice).</summary>
        private string? _plannedEntity;
        private readonly Font _bold = new Font(UiKit.Font, FontStyle.Bold);
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 20000 };
        private Button _ungroup = null!;
        private Button _clear = null!;
        private readonly Button _isolate;

        /// <summary>The model changed with the window open: the item shown is read again keeping what was typed.</summary>
        private bool _keepTyped;

        /// <summary>The filters are being reset by the window ("Mostrar todos"): their events do not read the list.</summary>
        private bool _quiet;

        private bool _showQueued;

        /// <summary>More elements than this in one choice: the panel of several waits for the user (it is slow to merge).</summary>
        private const int ManyLimit = 500;

        internal override FieldsPanel Fields => _panel;

        /// <summary>Elements chosen in the list (tests).</summary>
        internal IReadOnlyCollection<long> ChosenIds => _chosen;

        public ElementsPage(IfcDataForm host, Document document, PluginContext context, string parametersFile, ICollection<ElementId> selection)
            : base(host)
        {
            _document = document;
            _context = context;
            _parametersFile = parametersFile;
            _selection = selection;
            _entities = ElementService.Entities(context.SchemaCatalog);

            _panel = new FieldsPanel(document, context, parametersFile,
                view => _many != null ? FieldService.Merge(_many.Select(i => ElementService.View(_document, _context, i.Element)).ToList())
                    : _current == null ? view : ElementService.View(_document, _context, _current.Element),
                Tr.T("Grava nos parâmetros do elemento ou do tipo que o exportador lê."), CloseButton());

            _panel.Runner = Run;
            _panel.ContextChanged = LinksSaved;
            BuildClassification();

            _search.TextChanged += (s, e) => { if (!_quiet) LoadTree(); };
            SelectionText();
            _onlySelection.Checked = selection.Count > 0;
            _onlySelection.CheckedChanged += (s, e) => { if (!_quiet) Reload(); };
            // the list of the selection stays as taken (with the view selecting the item clicked, a live list would shrink to it)
            _isolate = new Button { Text = Tr.T("Isolar itens selecionados"), Dock = DockStyle.Top, AutoSize = true };
            _isolate.Click += (s, e) => Run(Tr.T("isolar os itens selecionados"), Isolate);
            _tips.SetToolTip(_isolate, Tr.T("Mostra na lista só o que está selecionado no Revit agora. A vista do Revit não muda."));
            _onlyPending.Text = Tr.T("Só os com pendências");
            _onlyPending.CheckedChanged += (s, e) => { if (!_quiet) LoadTree(); };
            _panel.Applied += (s, e) => Reload(ShownIds().ToList());
            _panel.OwnerChanges = ClassificationChanged;
            _panel.OwnerApply = ApplyClassification;
            // the entity and predefined type on screen are the base of the plan, as the identity typed (plan, I.11 F8)
            _panel.Replan = PlanScreen;
            // copy and paste with the classification (plan, I.11 F4)
            _panel.OwnerClassification = () => (ChosenEntity(), Predefined().Length > 0 ? Predefined() : null);
            _panel.ShowClassification = ShowPastedClassification;
            _panel.WriteClassification = WritePastedClassification;
            _panel.Unclassifiable = StairRun;
            _panel.ReadOne = element => ElementService.View(_document, _context, element);
            BuildTreeMenu();
            // ObjectType decides the effective type in USERDEFINED: a value typed plans again (I.13 R2-06)
            _panel.AlsoDecides = item => item.Ifc == "ObjectType" && Predefined() == "USERDEFINED";
            var searchLabel = new Label { Text = Tr.T("Procurar:"), Dock = DockStyle.Top, AutoSize = true, Padding = UiKit.Px(4, 6, 4, 2) };

            var right = new Panel { Dock = DockStyle.Fill };
            right.Controls.Add(_panel);
            right.Controls.Add(_classification);

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            split.Panel1.Controls.Add(_tree);
            split.Panel1.Controls.Add(_search);
            split.Panel1.Controls.Add(searchLabel);
            split.Panel1.Controls.Add(_onlyPending);
            split.Panel1.Controls.Add(_isolate);
            split.Panel1.Controls.Add(_onlySelection);
            split.Panel1.Controls.Add(LegendWithColors(DataTab.Elements));
            split.Panel2.Controls.Add(right);
            Controls.Add(split);
            Load += (s, e) => split.SplitterDistance = UiKit.Px(380);

            // several elements: Ctrl+click adds or removes one (an entity or a type: all its elements), Shift+click and dragging
            // take the elements between; the list draws them (the native selection is one node only)
            _tree.DrawNode += DrawNode;
            _tree.BeforeSelect += (s, e) =>
            {
                if (e.Action == TreeViewAction.ByMouse) e.Cancel = true; // the mouse is handled in MouseDown
                else if (!_loading && e.Action == TreeViewAction.ByKeyboard && !CanLeave()) e.Cancel = true;
            };
            _tree.AfterSelect += (s, e) =>
            {
                if (_loading || e.Action != TreeViewAction.ByKeyboard || !(e.Node?.Tag is ElementItem item)) return;
                Choose(new[] { Id(item) }, Id(item));
            };
            _tree.MouseDown += (s, e) => TreeMouseDown(e);
            _tree.MouseMove += (s, e) =>
            {
                if (!_dragging || e.Button != MouseButtons.Left || _anchor == null) return;
                if (_tree.GetNodeAt(e.Location)?.Tag is ElementItem item && !(_chosen.Count == Range(_anchor.Value, Id(item)).Count && _chosen.Contains(Id(item))))
                {
                    Choose(Range(_anchor.Value, Id(item)), _anchor, ask: false);
                }
            };
            _tree.MouseUp += (s, e) => _dragging = false;
            _tree.ItemDrag += (s, e) => { }; // no drag and drop: the move selects
            // double click: the view zooms to the element, as in the Pre-validation
            _tree.NodeMouseDoubleClick += (s, e) => { if (e.Node?.Tag is ElementItem) ShowInRevit(); };

            Reload();
        }

        private void SelectionText()
        {
            _onlySelection.Text = Tr.T("Só os selecionados no Revit") + " (" + _selection.Count + ")";
            _onlySelection.Enabled = _selection.Count > 0;
        }

        /// <summary>
        /// "Isolar itens selecionados" (plan, I.11 F7): the list shows only what is selected in Revit now (groups expanded).
        /// Only the list: the view of Revit does not change.
        /// </summary>
        private void Isolate()
        {
            var ids = RevitApplication.ActiveUIDocument?.Document.Equals(_document) == true
                ? RevitApplication.ActiveUIDocument.Selection.GetElementIds()
                : new List<ElementId>();
            _selection = ElementService.ExpandGroups(_document, ids);
            _quiet = true;
            try
            {
                SelectionText();
                _onlySelection.Checked = _selection.Count > 0;
            }
            finally
            {
                _quiet = false;
            }

            ReloadNow();
        }

        /// <summary>Reads the elements and what the .ids still ask of each one again (after Apply).</summary>
        private void Reload() => Run(Tr.T("ler os elementos"), ReloadNow);

        private void ReloadNow()
        {
            _items = ElementService.List(_document, _context, _onlySelection.Checked ? _selection : null);
            _pending = Pendencies.Of(_document, _context);
            LoadTree();
            Host.RepaintColors(DataTab.Elements);
        }

        /// <summary>The elements of the list that something is required of: red pending, green ok (plan, I.10 F2, item 7).</summary>
        internal override IReadOnlyDictionary<ElementId, Adapter.ViewColor>? ViewColors()
        {
            var listed = new HashSet<long>(_items.Select(Id));
            return ColorsOf(_pending.Where(p => listed.Contains(p.Key)));
        }

        /// <summary>
        /// After Apply: reads again only the elements written (their entity and what the .ids still ask) and, with them, the
        /// elements of the same Revit type (a value on the type reaches them); report of 10/12/2026: every Apply evaluated the
        /// whole model. Many elements: the whole model, as before.
        /// </summary>
        private void Reload(IEnumerable<long> changed)
        {
            var ids = new HashSet<long>(changed);
            var types = new HashSet<long>(_items.Where(i => ids.Contains(Id(i))).Select(i => i.Element.GetTypeId().IdValue())
                .Where(t => t > 0));
            ids.UnionWith(_items.Where(i => types.Contains(i.Element.GetTypeId().IdValue())).Select(Id));
            if (ids.Count > 200)
            {
                ReloadNow();
                return;
            }

            for (int i = 0; i < _items.Count; i++)
            {
                if (!ids.Contains(Id(_items[i]))) continue;
                var element = _document.GetElement(_items[i].Element.Id);
                if (element == null || !element.IsValidObject)
                {
                    _items.RemoveAt(i--);
                    continue;
                }

                _items[i] = ElementService.Item(_document, _context, element);
            }

            foreach (var pair in Pendencies.Of(_document, _context, ids))
            {
                if (pair.Value is { } count) _pending[pair.Key] = count;
                else _pending.Remove(pair.Key);
            }

            LoadTree();
            Host.RepaintColors(DataTab.Elements);
        }

        /// <summary>The elements shown in the panel now.</summary>
        private IEnumerable<long> ShownIds() => _many != null ? _many.Select(Id) : _current != null ? new[] { Id(_current) } : Array.Empty<long>();

        private int? PendingOf(ElementItem item) => _pending.TryGetValue(item.Element.Id.IdValue(), out int count) ? count : (int?)null;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bold.Dispose();
                _tips.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <summary>Ungroups the model groups of the elements chosen (GroupService), after asking; one undo step.</summary>
        private void Ungroup()
        {
            var ids = ShownIds().Select(i => i.ToElementId()).ToList();
            var groups = GroupService.GroupsOf(_document, ids);
            if (groups.Count == 0)
            {
                if (Shown) MessageBox.Show(this, Tr.T("Nenhum dos elementos escolhidos está num grupo de modelo."), Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!CanLeave()) return;
            if (Shown && MessageBox.Show(this, groups.Count + Tr.T(" grupo(s) de modelo serão desagrupados (com os grupos dentro deles). Os elementos ficam com o mesmo id e GlobalId; o modelo perde a propagação do grupo e o IFC o IfcGroup. Desfaz-se com Ctrl+Z no Revit. Continuar?"),
                    Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            var (count, error) = GroupService.Ungroup(_document, ids);
            Log.Info("Elements: ungroup " + count + (error != null ? ": " + error : ""));
            if (error != null && Shown) MessageBox.Show(this, error, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ReloadNow();
        }

        /// <summary>
        /// "Clear classification" (report of 10/12/2026: nothing could take a classification away since the Classification
        /// window left; stair runs with IfcExportAs could not be fixed): one undo step for the elements chosen.
        /// </summary>
        private void ClearClassification()
        {
            var rows = _many != null ? _manyRows : _row != null ? new List<ClassificationRow> { _row } : new List<ClassificationRow>();
            if (rows.Count == 0) return;
            if (Shown && MessageBox.Show(this, rows.Count + Tr.T(" elemento(s): apagar a entidade (IfcExportAs), o tipo predefinido, os códigos de classificação e o que as fichas gravaram? Desfaz-se com Ctrl+Z no Revit."),
                    Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                var summary = ClassificationService.ClearAll(_document, _context, rows, _parametersFile);
                Log.Info("Elements: clear classification of " + rows.Count + ": " + summary.Applied + " applied, " + summary.Failures.Count + " failures");
                Reload(rows.Select(r => r.Id.IdValue()));
                if (Shown) MessageBox.Show(this, summary.ToString(), Caption, MessageBoxButtons.OK,
                    summary.Failures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception ex) when (Shown)
            {
                Log.Error("Elements: clear classification", ex);
                MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void BuildClassification()
        {
            _classification.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiKit.Px(200)));
            _classification.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = new Label { Text = Tr.T("Classificação (o que o elemento é no IFC)"), AutoSize = true, Font = _bold, Margin = UiKit.Px(0, 0, 0, 4) };
            _classification.Controls.Add(title);
            _classification.SetColumnSpan(title, 2);

            _entity.Items.AddRange(_entities.Cast<object>().ToArray());
            _entity.SelectedIndexChanged += (s, e) => EntityChanged();
            _entity.Leave += (s, e) => EntityChanged();
            AddRow(Tr.T("Entidade (IfcExportAs)"), _entity);
            // the predefined type decides specifications and standard sets too: the fields follow it at once (plan, I.11 F8)
            _predefined.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || _current == null && _many == null) return;
                _fromIdentity = false; // chosen by hand: no longer what the identity wrote
                _panel.RequestReplan();
            };
            AddRow(Tr.T("Tipo predefinido"), _predefined);

            foreach (string system in ElementService.Systems(_context))
            {
                var box = new TextBox { Dock = DockStyle.Fill };
                _codes[system] = box;
                AddRow(Tr.T("Classificação: ") + (system.Length == 0 ? Tr.T("(sem sistema)") : system), box);
            }

            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var clear = _clear = UiKit.Button(Tr.T("Limpar classificação"), (s, e) => Run(Tr.T("Limpar classificação"), ClearClassification));
            _tips.SetToolTip(clear, Tr.T("Apaga a entidade (IfcExportAs), o tipo predefinido, os códigos de classificação e o que as fichas reconhecidas gravaram, nos elementos escolhidos."));
            line.Controls.Add(clear);
            // Revit only changes a length, number or yes/no of a grouped element in Edit Group (report of 10/12/2026: the
            // button left with Fill In Parameters and the messages still pointed to it)
            _ungroup = UiKit.Button(Tr.T("Desagrupar..."), (s, e) => Run(Tr.T("Desagrupar"), Ungroup));
            _tips.SetToolTip(_ungroup, Tr.T("Desagrupa os grupos de modelo dos elementos escolhidos (com os grupos dentro deles), para preencher cada elemento. Os elementos ficam com o mesmo id e o mesmo GlobalId."));
            line.Controls.Add(_ungroup);
            line.Controls.Add(_classified);
            _classification.Controls.Add(line);
            _classification.SetColumnSpan(line, 2);
        }

        private void AddRow(string label, Control control)
        {
            control.Margin = UiKit.Px(0, 2, 0, 2);
            _classification.Controls.Add(new Label { Text = label, AutoSize = true, Margin = UiKit.Px(0, 6, 8, 2) });
            _classification.Controls.Add(control);
        }

        /// <summary>
        /// Shows a value in a list. The selection is reset first: a list whose text was cleared still holds the old item,
        /// and choosing the same item again would leave the text empty (user report of 09/12/2026: IfcWall vanished after
        /// changing element and coming back).
        /// </summary>
        private static void Select(ComboBox combo, string? value)
        {
            combo.SelectedIndex = -1;
            if (string.IsNullOrEmpty(value))
            {
                // the list with an empty first line shows it; the entity (free text) shows nothing
                if (combo.DropDownStyle == ComboBoxStyle.DropDownList && combo.Items.Count > 0) combo.SelectedIndex = 0;
                else combo.Text = "";
                return;
            }

            if (!combo.Items.Contains(value!)) combo.Items.Add(value!);
            combo.SelectedItem = value;
            if (combo.DropDownStyle != ComboBoxStyle.DropDownList) combo.Text = value;
        }

        /// <summary>
        /// The tree Entity → "Family: Type" → elements (plan, I.11 F5); elements without a Revit type under "(sem tipo)". The
        /// text typed filters by name, type, id or entity. The nodes open stay open when the list is read again (Apply, a
        /// change of the model).
        /// </summary>
        private void LoadTree()
        {
            string filter = _search.Text.Trim();
            bool Has(string? text) => text != null && text.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
            var open = new HashSet<string>(AllNodes(_tree.Nodes).Where(n => n.IsExpanded).Select(n => n.Name), StringComparer.Ordinal);
            _loading = true;
            try
            {
                _tree.BeginUpdate();
                _tree.Nodes.Clear();
                var shown = _items.Where(i => (!_onlyPending.Checked || PendingOf(i) > 0)
                                              && (filter.Length == 0 || Has(i.Text) || Has(i.Entity) || Has(i.TypeText))).ToList();
                TreeNode? selected = null;
                foreach (var group in shown.GroupBy(i => i.Entity ?? Tr.T("(não sai no IFC)")).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var node = new TreeNode(group.Key + " (" + group.Count() + ")") { Name = group.Key };
                    foreach (var type in group.GroupBy(i => i.TypeId).OrderBy(t => t.First().TypeText == null).ThenBy(t => t.First().TypeText, StringComparer.CurrentCulture))
                    {
                        var typeNode = new TreeNode((type.First().TypeText ?? Tr.T("(sem tipo)")) + " (" + type.Count() + ")") { Name = group.Key + "|" + type.Key };
                        foreach (var item in type.OrderBy(i => i.Text, StringComparer.CurrentCulture))
                        {
                            var child = new TreeNode(item.Text + (item.PredefinedType is { Length: > 0 } p ? " · " + p : "")) { Tag = item };
                            StatusStyle.Paint(child, PendingOf(item));
                            typeNode.Nodes.Add(child);
                            if (selected == null && _chosen.Contains(Id(item))) selected = child;
                        }

                        PaintGroup(typeNode, type);
                        node.Nodes.Add(typeNode);
                    }

                    PaintGroup(node, group);
                    _tree.Nodes.Add(node);
                }

                if (!_treeRead || filter.Length > 0)
                {
                    // the first reading: up to 3 entities open (their types closed); a search opens what it found when it is little
                    foreach (TreeNode node in _tree.Nodes)
                    {
                        if (_tree.Nodes.Count <= 3 || filter.Length > 0 && shown.Count <= 200) node.Expand();
                        if (filter.Length > 0 && shown.Count <= 200) foreach (TreeNode type in node.Nodes) type.Expand();
                    }
                }

                foreach (var node in AllNodes(_tree.Nodes).Where(n => n.Nodes.Count > 0 && open.Contains(n.Name)).ToList()) node.Expand();
                _treeRead = true;
                // what was chosen and is no longer in the list (filter, Apply) leaves the choice
                _chosen.IntersectWith(ElementNodes().Select(n => Id((ElementItem)n.Tag!)));
                selected?.EnsureVisible();
            }
            finally
            {
                _tree.EndUpdate();
                _loading = false;
            }

            ShowChosen();
        }

        /// <summary>An entity or a type: the sum and in how many elements ("12 pendente(s) em 4"), ok when every element with requirements meets them.</summary>
        private void PaintGroup(TreeNode node, IEnumerable<ElementItem> items)
        {
            var counts = items.Select(PendingOf).Where(c => c != null).ToList();
            StatusStyle.Paint(node, counts.Count == 0 ? (int?)null : counts.Sum(c => c!.Value), counts.Count(c => c > 0));
        }

        private static long Id(ElementItem item) => item.Element.Id.IdValue();

        /// <summary>Every node, in the order of the list.</summary>
        private static IEnumerable<TreeNode> AllNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                foreach (var child in AllNodes(node.Nodes)) yield return child;
            }
        }

        /// <summary>The element lines of the list, in the order shown.</summary>
        private IEnumerable<TreeNode> ElementNodes() => AllNodes(_tree.Nodes).Where(n => n.Tag is ElementItem);

        /// <summary>The elements under a node of entity or type, at any depth.</summary>
        private static List<ElementItem> Leaves(TreeNode node) => AllNodes(node.Nodes).Select(n => n.Tag).OfType<ElementItem>().ToList();

        /// <summary>The node is on screen: every node above it is open.</summary>
        private static bool Showing(TreeNode node)
        {
            for (var parent = node.Parent; parent != null; parent = parent.Parent)
            {
                if (!parent.IsExpanded) return false;
            }

            return true;
        }

        /// <summary>Elements chosen, in the order of the list.</summary>
        private List<ElementItem> Chosen() => ElementNodes().Select(n => (ElementItem)n.Tag!).Where(i => _chosen.Contains(Id(i))).ToList();

        /// <summary>The elements between two (both included) among those visible (open nodes), in the order of the list.</summary>
        private List<long> Range(long from, long to)
        {
            var ids = ElementNodes().Where(Showing).Select(n => Id((ElementItem)n.Tag!)).ToList();
            int a = ids.IndexOf(from), b = ids.IndexOf(to);
            if (a < 0 || b < 0) return new List<long> { to };
            return ids.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1);
        }

        /// <summary>Values typed and not applied: asks before leaving them.</summary>
        private bool CanLeave() => !_panel.HasChanges || !Shown
            || MessageBox.Show(this, Tr.T("Há valores digitados e não aplicados neste item. Trocar de item e descartá-los?"), Caption,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        private void TreeMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var hit = _tree.HitTest(e.Location);
            if (hit.Node == null || hit.Location == TreeViewHitTestLocations.PlusMinus) return;
            bool control = (ModifierKeys & Keys.Control) != 0, shift = (ModifierKeys & Keys.Shift) != 0;
            if (hit.Node.Tag is ElementItem item)
            {
                long id = Id(item);
                if (control)
                {
                    var next = new HashSet<long>(_chosen);
                    if (!next.Remove(id)) next.Add(id);
                    Choose(next, id);
                }
                else if (shift && _anchor != null)
                {
                    Choose(Range(_anchor.Value, id), _anchor);
                }
                else
                {
                    if (!(_chosen.Count == 1 && _chosen.Contains(id))) Choose(new[] { id }, id);
                    _dragging = true;
                }
            }
            else if (control)
            {
                // Ctrl+click on an entity or a type: all its elements in or out (plan, I.11 F5)
                var ids = Leaves(hit.Node).Select(Id).ToList();
                var next = new HashSet<long>(_chosen);
                if (ids.All(next.Contains)) next.ExceptWith(ids);
                else next.UnionWith(ids);
                if (next.Count > ManyLimit && Shown)
                {
                    // the panel of many elements is slow to merge: the user asks for it (as a large selection in the view)
                    _panel.ShowNotice(next.Count + Tr.T(" elementos escolhidos."), Tr.T("Mostrar os ") + next.Count, () => Choose(next, _anchor));
                    return;
                }

                Choose(next, _anchor);
            }
            else
            {
                // a click on an entity or a type selects all its elements in the view (the window keeps what it shows)
                var ids = Leaves(hit.Node).Where(i => i.Element.IsValidObject).Select(i => i.Element.Id).ToList();
                if (ids.Count > 0) SendSelection(ids);
            }
        }

        /// <summary>Changes the elements chosen (asking first about values not applied) and shows them.</summary>
        private void Choose(IEnumerable<long> ids, long? anchor, bool ask = true)
        {
            var next = new HashSet<long>(ids);
            if (next.SetEquals(_chosen)) return;
            if (ask && !CanLeave()) return;
            if (!ask && _panel.HasChanges) return; // dragging does not throw away what was typed
            _chosen.Clear();
            _chosen.UnionWith(next);
            _anchor = anchor;
            _tree.Invalidate();
            _panel.ShowNotice(null);
            ShowChosen();
            if (_chosen.Count > 0) SendSelection(); // chosen in the list: selected in the view (plan, I.10 F1, item 5)
        }

        /// <summary>Draws the chosen elements as selected, and the situation of each node to its right (<see cref="StatusStyle"/>).</summary>
        private void DrawNode(object? sender, DrawTreeNodeEventArgs e)
        {
            if (e.Node == null) return;
            StatusStyle.DrawNode(_tree, e, e.Node.Tag is ElementItem item && _chosen.Contains(Id(item)));
        }

        /// <summary>
        /// Two or more chosen: those together; one: that one; none: nothing. Through the queue (it reads the model); requests
        /// made while one waits become one (dragging over the list).
        /// </summary>
        private void ShowChosen()
        {
            if (_showQueued) return;
            _showQueued = true;
            Run(Tr.T("mostrar o elemento"), () =>
            {
                _showQueued = false;
                var chosen = Chosen().Where(i => i.Element.IsValidObject).ToList();
                if (chosen.Count >= 2) ShowMany(chosen);
                else ShowItem(chosen.FirstOrDefault());
            });
        }

        /// <summary>
        /// Several elements: the classification shows what they share (empty where they differ, which Apply keeps as it is)
        /// and the panel the fields they all have.
        /// </summary>
        private void ShowMany(List<ElementItem> items)
        {
            // the same elements read again (the model changed): what was typed stays, the classification too when changed
            bool keep = _keepTyped && _many != null && new HashSet<long>(_many.Select(Id)).SetEquals(items.Select(Id));
            bool keepBox = keep && ClassificationChanged();
            _current = null;
            _many = items;
            _row = null;
            _manyRows = items.Select(i => ClassificationService.Row(_document, _context, i.Element)).ToList();
            var views = items.Select(i => ElementService.View(_document, _context, i.Element)).ToList();
            string extra = string.Join(", ", items.Select(i => i.Text).Take(5)) + (items.Count > 5 ? ", …" : "");
            if (keepBox)
            {
                _panel.Show(FieldService.Merge(views), extra, true);
                return;
            }

            static string? Common(IEnumerable<string?> values)
            {
                var distinct = values.Select(v => v ?? "").Distinct().ToList();
                return distinct.Count == 1 ? distinct[0] : null;
            }

            string? entity = Common(items.Select(i => i.Entity));
            string? predefined = Common(items.Zip(_manyRows, (i, r) => r.CurrentPredefined ?? i.PredefinedType));
            _classification.Enabled = true;
            _loading = true;
            _fromIdentity = false;
            _shownEntity = string.IsNullOrEmpty(entity) ? null : entity;
            _shownPredefined = string.IsNullOrEmpty(predefined) ? null : predefined;
            Select(_entity, entity);
            _plannedEntity = ChosenEntity();
            FillPredefined(string.IsNullOrEmpty(entity) ? null : entity, predefined);
            foreach (var code in _codes) code.Value.Text = Common(_manyRows.Select(r => r.CodeText(code.Key))) ?? "";
            _loading = false;
            _classified.ForeColor = UiKit.Theme.Text;
            _classified.Text = items.Count + Tr.T(" elementos escolhidos: um campo vazio aqui é deixado como está em cada um.");
            _panel.Show(FieldService.Merge(views), extra, keep);
        }

        private void ShowItem(ElementItem? item)
        {
            bool keep = _keepTyped && item != null && _current != null && _many == null && Id(_current) == Id(item);
            bool keepBox = keep && ClassificationChanged();
            _many = null;
            _current = item;
            _classification.Enabled = item != null;
            if (item == null)
            {
                _loading = true;
                Select(_entity, null);
                _predefined.Items.Clear();
                foreach (var code in _codes) code.Value.Text = "";
                _classified.Text = "";
                _loading = false;
                _panel.Show(new FieldView { Entity = "IfcElement" },
                    Tr.T("Escolha um elemento na lista. Ctrl+clique, Shift+clique ou arrastar escolhem vários, para preencher os campos que eles têm em comum."));
                return;
            }

            var row = ClassificationService.Row(_document, _context, item.Element);
            string extraText = row.Category + (row.Level.Length > 0 ? Tr.T(" · nível ") + row.Level : "");
            if (keepBox)
            {
                // the classification typed and not applied stays on screen; it is compared with the element as it was shown
                _panel.Show(ElementService.View(_document, _context, item.Element), extraText, true);
                return;
            }

            _row = row;
            _loading = true;
            _fromIdentity = false;
            _shownEntity = item.Entity;
            _shownPredefined = _row.CurrentPredefined ?? item.PredefinedType;
            Select(_entity, item.Entity);
            _plannedEntity = ChosenEntity();
            FillPredefined(item.Entity, _shownPredefined);
            foreach (var code in _codes) code.Value.Text = _row.CodeText(code.Key);
            _loading = false;
            _classified.ForeColor = UiKit.Theme.Text;
            _classified.Text = _row.Classifications.Count > 0 ? Tr.T("Fichas reconhecidas: ") + string.Join(", ", _row.Classifications.Select(s => s.Name)) : "";

            _panel.Show(ElementService.View(_document, _context, item.Element), extraText, keep);
        }

        /// <summary>
        /// The predefined types of the entity: its own attribute or, in IFC2X3 (IfcWall, IfcBeam…), the one of its type object
        /// (report of 10/12/2026: empty list in IFC2X3; the catalog has the rule, I.13 R2-10).
        /// </summary>
        private IReadOnlyList<string>? PredefinedValues(string? entity) => entity == null ? null : _context.SchemaCatalog.PredefinedTypes(entity);

        private void FillPredefined(string? entity, string? current)
        {
            _predefined.Items.Clear();
            _predefined.Items.Add("");
            var values = PredefinedValues(entity);
            if (values != null) _predefined.Items.AddRange(values.Cast<object>().ToArray());
            Select(_predefined, current);
        }

        /// <summary>
        /// The entity typed or chosen: a concrete IfcElement subtype of the target schema (report of 10/12/2026: abstract
        /// entities and IfcProject were accepted), or the one the element already has.
        /// </summary>
        private string? ChosenEntity()
        {
            string text = _entity.Text.Trim();
            if (text.Length == 0) return null;
            if (_shownEntity != null && string.Equals(text, _shownEntity, StringComparison.OrdinalIgnoreCase)) return _shownEntity;
            return _entities.FirstOrDefault(e => string.Equals(e, text, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The entity chosen on screen and not applied (several elements: the one chosen for all); <c>null</c> = as in the model.</summary>
        private string? ScreenEntity()
        {
            string? entity = ChosenEntity();
            if (entity == null) return null;
            return _many != null || !string.Equals(entity, _shownEntity, StringComparison.OrdinalIgnoreCase) ? entity : null;
        }

        /// <summary>
        /// The predefined type chosen on screen and not applied; <c>null</c> = as in the model; <c>""</c> = the box emptied
        /// where the model had one, or another entity chosen without one (I.13 R2-02: the type of before leaked into the plan).
        /// Several elements: an empty box leaves each one as it is, unless the entity changes.
        /// </summary>
        private string? ScreenPredefined()
        {
            string predefined = Predefined();
            if (predefined.Length == 0) return ScreenEntity() != null || _many == null && _shownPredefined != null ? "" : null;
            // USERDEFINED always goes: the ObjectType typed decides the effective type (I.13 R2-06)
            return _many != null || predefined == "USERDEFINED" || predefined != (_shownPredefined ?? "") || ScreenEntity() != null ? predefined : null;
        }

        /// <summary>
        /// The fields planned with what is on screen (the lines typed, the entity and the predefined type). An identity that
        /// wrote the boxes and was cleared (or became one that writes nothing there) gives them back what they had before it,
        /// and the plan is made again with them (I.13 R2-05: the entity of the identity left stayed, and the Apply of another
        /// field wrote it).
        /// </summary>
        private FieldView? PlanScreen(FieldView view, IReadOnlyDictionary<string, string> typed)
        {
            var result = ElementService.Replan(_document, _context, view, typed, ScreenEntity(), ScreenPredefined());
            var lead = result?.Members?.FirstOrDefault(m => m.IdentityEntity != null || m.IdentityPredefined != null) ?? result;
            bool identity = lead != null && (lead.IdentityEntity != null || lead.IdentityPredefined != null);
            if (!identity && _fromIdentity)
            {
                _fromIdentity = false;
                _loading = true;
                try
                {
                    Select(_entity, _beforeIdentity.Entity.Length == 0 ? null : _beforeIdentity.Entity);
                    _plannedEntity = ChosenEntity();
                    FillPredefined(_plannedEntity, _beforeIdentity.Predefined.Length == 0 ? null : _beforeIdentity.Predefined);
                }
                finally
                {
                    _loading = false;
                }

                result = ElementService.Replan(_document, _context, view, typed, ScreenEntity(), ScreenPredefined());
            }

            return ShowIdentityChoice(result);
        }

        /// <summary>The boxes show what an identity typed writes (<see cref="_beforeIdentity"/> holds what they had before).</summary>
        private bool _fromIdentity;

        private (string Entity, string Predefined) _beforeIdentity = ("", "");

        /// <summary>
        /// An identity typed that writes an entity or a predefined type: the classification boxes show what it writes (plan,
        /// I.11 F8, item 4), so the screen and the plan say the same.
        /// </summary>
        private FieldView? ShowIdentityChoice(FieldView? view)
        {
            var lead = view?.Members?.FirstOrDefault(m => m.IdentityEntity != null || m.IdentityPredefined != null) ?? view;
            if (lead == null || lead.IdentityEntity == null && lead.IdentityPredefined == null) return view;
            if (!_fromIdentity)
            {
                // what the boxes had before the first identity (A → B keeps the base of before A)
                _beforeIdentity = (_entity.Text, Predefined());
                _fromIdentity = true;
            }

            _loading = true;
            try
            {
                if (lead.IdentityEntity != null) Select(_entity, _context.SchemaCatalog.Entity(lead.IdentityEntity)?.Name ?? lead.IdentityEntity);
                string? entity = _plannedEntity = ChosenEntity();
                string? predefined = lead.IdentityPredefined ?? _predefined.SelectedItem as string;
                FillPredefined(entity, predefined != null && PredefinedValues(entity)?.Contains(predefined) == true ? predefined : null);
            }
            finally
            {
                _loading = false;
            }

            return view;
        }

        /// <summary>
        /// The entity chosen: the predefined types of the new one and, at once, its fields (plan, I.11 F8: before, "Aplique
        /// para gravar a classificação e ver os campos"); what was typed stays where the line exists in the new entity.
        /// </summary>
        private void EntityChanged()
        {
            if (_loading || (_current == null && _many == null)) return;
            string? entity = ChosenEntity();
            if (entity == null && _entity.Text.Trim().Length > 0) return; // not an entity (yet): Apply says so
            if (string.Equals(entity, _plannedEntity, StringComparison.Ordinal)) return;
            _plannedEntity = entity;
            _fromIdentity = false; // chosen by hand: no longer what the identity wrote
            _loading = true;
            // the predefined type of the entity before stays only when the new one has it (report of 10/12/2026: SOLIDWALL in IfcDoor)
            string? kept = _predefined.SelectedItem as string;
            FillPredefined(entity, kept != null && PredefinedValues(entity)?.Contains(kept) == true ? kept : null);
            _loading = false;
            _panel.RequestReplan();
        }

        /// <summary>The classification on screen differs from the element: entity, predefined type or a code.</summary>
        private bool ClassificationChanged()
        {
            if (_many != null) return ManyChanged();
            if (_current == null || _row == null) return false;
            string? entity = ChosenEntity();
            if (entity == null && _entity.Text.Trim().Length > 0) return true; // a name that is not an entity: Apply says so
            if (EntityCleared()) return true;
            if (entity != null && !string.Equals(entity, _shownEntity, StringComparison.OrdinalIgnoreCase)) return true;
            if (Predefined() != (_shownPredefined ?? "")) return true;
            return _codes.Any(c => c.Value.Text.Trim() != _row.CodeText(c.Key));
        }

        private string Predefined() => (_predefined.SelectedItem as string) ?? "";

        /// <summary>The entity box emptied on an element with IfcExportAs on the instance: Apply clears it.</summary>
        private bool EntityCleared() => _entity.Text.Trim().Length == 0 && _shownEntity != null && _row?.Origin == Adapter.EntityOrigin.Instance;

        /// <summary>
        /// Writes the classification chosen (Apply of the panel, before the fields; one undo step of its own): only what
        /// differs from the element.
        /// </summary>
        private (int Written, IReadOnlyList<string> Failures) ApplyClassification()
        {
            if (_many != null) return ApplyMany();
            if (_current == null || !ClassificationChanged()) return (0, Array.Empty<string>());
            string? entity = ChosenEntity();
            if (entity == null && _entity.Text.Trim().Length > 0)
            {
                return (0, new[] { _entity.Text.Trim() + Tr.T(" não é uma entidade do ") + _context.SchemaCatalog.Name + "." });
            }

            // only what the user changed: a code alone does not write the entity and predefined type shown (inferred), and an
            // emptied box clears its value (report of 10/12/2026)
            string predefined = Predefined();
            bool entityChanged = entity != null && !string.Equals(entity, _shownEntity, StringComparison.OrdinalIgnoreCase);
            bool predefinedChanged = predefined != (_shownPredefined ?? "");
            bool clearEntity = EntityCleared();
            bool clearPredefined = predefined.Length == 0 && (predefinedChanged || entityChanged || clearEntity);
            string? write = !clearEntity && (entityChanged || predefinedChanged && predefined.Length > 0) ? entity ?? _shownEntity : null;
            var summary = ElementService.Classify(_document, _context, _current.Element, write, predefined.Length > 0 ? predefined : null,
                null, _codes.ToDictionary(c => c.Key, c => c.Value.Text), _parametersFile, clearEntity, clearPredefined);
            Log.Info("Elements: classify " + _current.Element.Id.IdValue() + ": " + summary.Applied + " applied, " + summary.Failures.Count + " failures");
            if (summary.Notes.Count > 0 && Shown)
            {
                MessageBox.Show(this, string.Join("\n", summary.Notes.Distinct().Take(10)), Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            return (summary.Applied, summary.Failures);
        }

        /// <summary>Several elements: a value chosen (not empty) differs from one of them.</summary>
        private bool ManyChanged()
        {
            string? entity = ChosenEntity();
            if (entity == null && _entity.Text.Trim().Length > 0) return true;
            var items = _many!;
            if (entity != null && items.Any(i => !string.Equals(entity, i.Entity, StringComparison.OrdinalIgnoreCase))) return true;
            string predefined = (_predefined.SelectedItem as string) ?? "";
            if (predefined.Length > 0 && items.Zip(_manyRows, (i, r) => r.CurrentPredefined ?? i.PredefinedType ?? "").Any(p => p != predefined)) return true;
            return _codes.Any(c => c.Value.Text.Trim().Length > 0 && _manyRows.Any(r => r.CodeText(c.Key) != c.Value.Text.Trim()));
        }

        /// <summary>Several elements: what was chosen goes to each one; what is empty stays as each element has it.</summary>
        private (int Written, IReadOnlyList<string> Failures) ApplyMany()
        {
            if (!ManyChanged()) return (0, Array.Empty<string>());
            string? entity = ChosenEntity();
            if (entity == null && _entity.Text.Trim().Length > 0)
            {
                return (0, new[] { _entity.Text.Trim() + Tr.T(" não é uma entidade do ") + _context.SchemaCatalog.Name + "." });
            }

            string predefined = (_predefined.SelectedItem as string) ?? "";
            var items = new List<(Element Element, string? Entity, string? Predefined, IReadOnlyDictionary<string, string> Codes)>();
            foreach (var (item, row) in _many!.Zip(_manyRows, (i, r) => (i, r)))
            {
                var codes = _codes.ToDictionary(c => c.Key, c => c.Value.Text.Trim().Length > 0 ? c.Value.Text : row.CodeText(c.Key));
                // the entity and predefined type go only to an element that differs from what was chosen (a code alone writes
                // only the code, report of 10/12/2026)
                bool entityDiffers = entity != null && !string.Equals(entity, item.Entity, StringComparison.OrdinalIgnoreCase);
                bool predefinedDiffers = predefined.Length > 0 && predefined != (row.CurrentPredefined ?? item.PredefinedType ?? "");
                items.Add((item.Element, entityDiffers || predefinedDiffers ? entity ?? item.Entity : null, predefined.Length > 0 ? predefined : null, codes));
            }

            // all in one transaction (I.13 R5, P4: one per element); the failures already name the element
            var summary = ElementService.ClassifyMany(_document, _context, items, _parametersFile);
            Log.Info("Elements: classify " + _many!.Count + " elements: " + summary.Applied + " applied, " + summary.Failures.Count + " failures");
            if (summary.Notes.Count > 0 && Shown)
            {
                MessageBox.Show(this, string.Join("\n", summary.Notes.Distinct().Take(10)), Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            return (summary.Applied, summary.Failures);
        }

        /// <summary>
        /// A classification pasted in one element: the boxes show it (not written before Apply). The entity only when it is one
        /// the element can take (report of 10/12/2026, BUG-13), the predefined type only when the entity has it (BUG-10).
        /// </summary>
        private (bool Changed, string? Skipped) ShowPastedClassification(string? entity, string? predefined)
        {
            // a stair run takes only a code (ClassificationService.Apply refuses the rest): said now, not at Apply (I.14 R3-10)
            if (_row?.IsStairRun == true) return (false, Tr.T("classificação não colada: lance de escada (só o código)"));
            string? valid = entity == null ? null : _entities.FirstOrDefault(e => string.Equals(e, entity, StringComparison.OrdinalIgnoreCase));
            if (valid == null) return (false, Tr.T("classificação não colada: ") + entity + Tr.T(" não é uma entidade do ") + _context.SchemaCatalog.Name);
            string? kept = predefined != null && PredefinedValues(valid)?.Contains(predefined) == true ? predefined : null;
            if (string.Equals(valid, ChosenEntity(), StringComparison.OrdinalIgnoreCase) && (kept ?? "") == Predefined()) return (false, null);
            _loading = true;
            try
            {
                Select(_entity, valid);
                _plannedEntity = ChosenEntity();
                FillPredefined(valid, kept);
                _fromIdentity = false;
            }
            finally
            {
                _loading = false;
            }

            return (true, null);
        }

        /// <summary>
        /// A classification pasted in several elements: written in each one that differs (one transaction). Stair runs are left
        /// out with one line for all of them (I.14 R3-10: one failure per run at Apply).
        /// </summary>
        private (int Written, IReadOnlyList<string> Failures) WritePastedClassification(string? entity, string? predefined, IReadOnlyList<Element> targets)
        {
            string? valid = entity == null ? null : _entities.FirstOrDefault(e => string.Equals(e, entity, StringComparison.OrdinalIgnoreCase));
            if (valid == null) return (0, new[] { entity + Tr.T(" não é uma entidade do ") + _context.SchemaCatalog.Name + "." });
            string? kept = predefined != null && PredefinedValues(valid)?.Contains(predefined) == true ? predefined : null;
            int runs = targets.Count(StairRun);
            var items = targets.Where(t => !StairRun(t)).Select(t => (Element: t, Entity: (string?)valid, Predefined: kept,
                Codes: (IReadOnlyDictionary<string, string>)new Dictionary<string, string>())).ToList();
            var summary = items.Count > 0 ? ElementService.ClassifyMany(_document, _context, items, _parametersFile) : new ApplySummary();
            var failures = summary.Failures.ToList();
            if (runs > 0) failures.Insert(0, runs + Tr.T(" lance(s) de escada: a classificação não foi colada (no lance, só o código)."));
            return (summary.Applied, failures);
        }

        /// <summary>The element is a stair run (it takes only a classification code).</summary>
        private static bool StairRun(Element element) => element is Autodesk.Revit.DB.Architecture.StairsRun;

        /// <summary>
        /// The menu of the list (plan, I.11 F4): Copy, Paste, Paste special on the node clicked (an entity or a type: all its
        /// elements); Ctrl+C and Ctrl+V (Ctrl+Shift+V: Paste special) with the focus on the list.
        /// </summary>
        private void BuildTreeMenu()
        {
            var menu = new ContextMenuStrip();
            TreeNode? clicked = null;
            menu.Items.Add(Tr.T("Copiar"), null, (s, e) => OnNode(clicked, () => _panel.CopyFields()));
            menu.Items.Add(Tr.T("Colar"), null, (s, e) => OnNode(clicked, () => _panel.PasteFields(false)));
            menu.Items.Add(Tr.T("Colar especial..."), null, (s, e) => OnNode(clicked, () => _panel.PasteFields(true)));
            menu.Opening += (s, e) =>
            {
                clicked = _tree.GetNodeAt(_tree.PointToClient(Cursor.Position));
                menu.Items[1].Enabled = menu.Items[2].Enabled = FieldClipboard.Current != null;
                if (clicked == null) e.Cancel = true;
            };
            _tree.ContextMenuStrip = menu;
            _tree.KeyDown += (s, e) =>
            {
                if (!e.Control) return;
                if (e.KeyCode == Keys.C) _panel.CopyFields();
                else if (e.KeyCode == Keys.V) _panel.PasteFields(e.Shift);
                else return;
                e.Handled = e.SuppressKeyPress = true;
            };
        }

        /// <summary>Chooses the node clicked (an element, or all the elements of an entity or a type) and acts on it once it is shown.</summary>
        private void OnNode(TreeNode? node, Action action)
        {
            if (node == null) return;
            var ids = node.Tag is ElementItem item ? new List<long> { Id(item) } : Leaves(node).Select(Id).ToList();
            if (ids.Count == 0) return;
            Choose(ids, ids[0]); // asks about values typed and not applied
            if (!_chosen.SetEquals(ids)) return;
            // after the item is shown (through the queue, in order); the dialogs open outside the request
            Run(Tr.T("mostrar o elemento"), () => { if (IsHandleCreated) BeginInvoke(action); else action(); });
        }

        /// <summary>
        /// The model changed with the window open (the user models, Ctrl+Z): the list, the marks and the item shown again,
        /// keeping what was typed; an element deleted leaves the list (plan, I.10 F1, item 3).
        /// </summary>
        internal override void Rebuild()
        {
            var before = new HashSet<long>(_chosen);
            _keepTyped = true;
            try
            {
                ReloadNow();
            }
            finally
            {
                _keepTyped = false;
            }

            int gone = before.Count(id => !(_document.GetElement(id.ToElementId()) is { IsValidObject: true }));
            if (gone > 0) _panel.ShowNotice(gone + Tr.T(" elemento(s) escolhido(s) não estão mais no modelo."));
        }

        internal override void SetContext(PluginContext context)
        {
            _context = context;
            _panel.SetContext(context);
        }

        /// <summary>The elements chosen in the list.</summary>
        internal override IReadOnlyCollection<ElementId> SelectedIds() =>
            Chosen().Where(i => i.Element.IsValidObject).Select(i => i.Element.Id).ToList();

        /// <summary>
        /// The Revit selection in the list (inside the queue): the elements in it become the choice (one, or several as with
        /// Ctrl+click), groups expanded. What the list does not show or values typed and not applied are said in the notice
        /// line, with a button; no question inside the Revit event.
        /// </summary>
        internal override void FollowRevit(ISet<long> selected)
        {
            if (IsDisposed) return;
            var ids = new HashSet<long>(ElementService.ExpandGroups(_document, selected.Select(i => i.ToElementId()).ToList()).Select(i => i.IdValue()));
            var shown = new HashSet<long>(ElementNodes().Select(n => Id((ElementItem)n.Tag!)));
            var inList = ElementNodes().Select(n => Id((ElementItem)n.Tag!)).Where(ids.Contains).ToList();
            var listed = new HashSet<long>(_items.Select(Id));
            int hidden = ids.Count(id => !shown.Contains(id) && (listed.Contains(id) || _onlySelection.Checked && ElementService.IsListElement(_document, id.ToElementId())));

            if (inList.Count == 0)
            {
                if (hidden > 0) ShowHiddenNotice(hidden, selected);
                return;
            }

            if (new HashSet<long>(inList).SetEquals(_chosen)) return;
            if (_panel.HasChanges)
            {
                _panel.ShowNotice(Tr.T("A seleção do Revit mudou (") + inList.Count + Tr.T("). Aplique ou descarte o digitado para acompanhar."),
                    Tr.T("Acompanhar"), () => { if (CanLeave()) ChooseFromRevit(inList); });
                return;
            }

            if (inList.Count > ManyLimit)
            {
                // the panel of many elements is slow to merge: the user asks for it
                _panel.ShowNotice(inList.Count + Tr.T(" elementos selecionados no Revit."), Tr.T("Mostrar os ") + inList.Count,
                    () => ChooseFromRevit(inList));
                return;
            }

            ChooseFromRevit(inList);
            if (hidden > 0) ShowHiddenNotice(hidden, selected);
        }

        private void ShowHiddenNotice(int hidden, ISet<long> selected) =>
            _panel.ShowNotice(hidden + Tr.T(" elemento(s) selecionado(s) no Revit fora da lista (busca, \"Só os com pendências\" ou \"Só os selecionados\")."),
                Tr.T("Mostrar todos"), () =>
                {
                    _quiet = true;
                    try
                    {
                        _search.Text = "";
                        _onlyPending.Checked = false;
                        _onlySelection.Checked = false;
                    }
                    finally
                    {
                        _quiet = false;
                    }

                    _panel.ShowNotice(null);
                    Run(Tr.T("ler os elementos"), () =>
                    {
                        ReloadNow();
                        FollowRevit(selected);
                    });
                });

        /// <summary>Chooses in the list what was selected in the view (not sent back to it), opening its entity and type and scrolling to the first.</summary>
        private void ChooseFromRevit(IReadOnlyList<long> ids)
        {
            _panel.ShowNotice(null);
            _chosen.Clear();
            _chosen.UnionWith(ids);
            _anchor = ids.Count > 0 ? ids[0] : (long?)null;
            TreeNode? first = null;
            foreach (var node in ElementNodes().Where(n => _chosen.Contains(Id((ElementItem)n.Tag!))).ToList())
            {
                for (var parent = node.Parent; parent != null; parent = parent.Parent) parent.Expand();
                first ??= node;
            }

            first?.EnsureVisible();
            _tree.Invalidate();
            ShowChosen();
        }

        internal override void OnBusy(bool busy)
        {
            base.OnBusy(busy);
            _clear.Enabled = !busy;
            _ungroup.Enabled = !busy;
            _isolate.Enabled = !busy;
        }
    }
}
