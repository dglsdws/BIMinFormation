using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using BIMinFormation.Core.Fill;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;
using ComboBox = System.Windows.Forms.ComboBox;
using Control = System.Windows.Forms.Control;
using Panel = System.Windows.Forms.Panel;
using TextBox = System.Windows.Forms.TextBox;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// The fields of one IFC entity (<see cref="FieldService"/>): each attribute and requirement in one line, with the Revit
    /// field the exporter reads, the value (editable) and the situation against the .ids; filter Required (default) / All
    /// (decision 8 of I.6). Apply writes in one undo step; the model is not saved. Used by the Project and Spatial Elements
    /// windows.
    /// </summary>
    internal sealed class FieldsPanel : UserControl
    {
        private readonly Document _document;
        private PluginContext _context;
        private readonly string _parametersFile;
        private readonly Func<FieldView, FieldView> _rebuild;
        private readonly string _writesTo;
        /// <summary>
        /// The lines: a grid, one window handle for every field (report of 10/12/2026, P3: a table of labels, boxes and lists
        /// made 600 to 830 controls in "All", slow to lay out and close to the handle limit of the process).
        /// </summary>
        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToOrderColumns = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            MultiSelect = false,
            EditMode = DataGridViewEditMode.EditOnEnter,
            BackgroundColor = UiKit.Theme.Window,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = UiKit.Theme.Border,
            ShowCellToolTips = true,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            EnableHeadersVisualStyles = false,
        };

        private const int NameColumn = 0, ValueColumn = 1, SituationColumn = 2;
        private readonly Label _empty = new Label { Dock = DockStyle.Top, AutoSize = false, Padding = UiKit.Px(12, 8, 12, 4), Visible = false };

        /// <summary>The rows are being built: the grid events do not count as typing.</summary>
        private bool _filling;
        /// <summary>
        /// The header of the item (plan, I.25 A2 item 3): one line with the name (and level), and at the right "N fichas" (the
        /// names in the tooltip) and the GlobalId with a link to copy it; a muted line under it only when there is something
        /// to say (several elements, a note of the owner, what is set in the modelling).
        /// </summary>
        private readonly Panel _headerRow = new Panel { Dock = DockStyle.Top, Padding = UiKit.Px(12, 8, 12, 0) };
        private readonly Label _title = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly FlowLayoutPanel _headerRight = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        private readonly Label _specsLabel = new Label { AutoSize = true, Padding = UiKit.Px(0, 4, 12, 0) };
        private readonly Label _guidLabel = new Label { AutoSize = true, Padding = UiKit.Px(0, 4, 4, 0) };
        private readonly LinkLabel _copyGuid = new LinkLabel { AutoSize = true, Padding = UiKit.Px(0, 4, 0, 0) };
        private readonly Label _header = new Label { Dock = DockStyle.Top, AutoSize = false, Padding = UiKit.Px(12, 2, 12, 4) };

        /// <summary>The filter bar (Exigidos/Pendentes/Todos, Procurar, Copiar, Colar ▾, Vincular): hidden with no item.</summary>
        private FlowLayoutPanel _filter = null!;
        private readonly Panel _top = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Label _footer = new Label();

        /// <summary>The situation of the entity and the legend, above the fields (<see cref="ShowSummaryLine"/>; hidden by default).</summary>
        private readonly FlowLayoutPanel _summary = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = UiKit.Px(12, 0, 12, 4), Visible = false,
        };

        private readonly Label _summaryText = new Label { AutoSize = true, Padding = UiKit.Px(0, 3, 16, 0) };
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 20000 };
        private readonly Font _bold = new Font(UiKit.Font, FontStyle.Bold);
        private readonly Dictionary<FieldItem, DataGridViewRow> _rows = new Dictionary<FieldItem, DataGridViewRow>();
        private readonly RadioButton _required = new RadioButton { AutoSize = true, Checked = true, Margin = UiKit.Px(0, 0, 12, 0) };
        private readonly RadioButton _pending = new RadioButton { AutoSize = true, Margin = UiKit.Px(0, 0, 12, 0) };
        private readonly RadioButton _all = new RadioButton { AutoSize = true };

        /// <summary>"Show only the pending ones" in the footer, when there are pending lines (plan, I.15 U3).</summary>
        private readonly LinkLabel _pendingLink = new LinkLabel { AutoSize = true, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleLeft, Visible = false };

        /// <summary>The filter chosen in one panel: the other panels open take it (the three tabs share it; plan, I.15 U3).</summary>
        private static event Action<string>? FilterChosen;

        private bool _filterFromOther;
        private readonly Button _apply;
        private readonly Button _copy;
        private readonly Button _paste;
        private readonly ToolStripMenuItem _pasteItem;
        private readonly ToolStripMenuItem _pasteSpecialItem;
        private readonly Button _link;
        private readonly TextBox _search = UiKit.SearchBox(200);
        private readonly Timer _searchDelay = new Timer { Interval = 300 };

        /// <summary>What was typed in each line, kept when the filter hides it (Apply writes them all).</summary>
        private readonly Dictionary<FieldItem, string> _typed = new Dictionary<FieldItem, string>();

        /// <summary>Values the exporter writes that the user unlocked (double click) in this item.</summary>
        private readonly HashSet<FieldItem> _unlocked = new HashSet<FieldItem>();

        /// <summary>Lines the exporter calculates, with nothing typed (the value cell shows "calculado na exportação").</summary>
        private readonly HashSet<FieldItem> _calculated = new HashSet<FieldItem>();
        private FieldView _view = new FieldView();

        /// <summary>
        /// The grid was resized while a cell's list was open (maximize/restore, plan I.18 lot X3, R5-07): the classification
        /// panel beside it (<c>ElementsPage</c>) may have a leftover box drawn too and needs repainting.
        /// </summary>
        internal event Action? GridResized;

        /// <summary>Shows the fields the exporter of this Revit does not write (Settings; hidden by default, user feedback of 09/12/2026).</summary>
        private readonly bool _showNotExported = PluginSettings.Load().ShowNotExported;

        /// <summary>Something was written (the owner reads the model again, e.g. the tree of the Spatial Elements).</summary>
        public event EventHandler? Applied;

        internal FieldView View => _view;

        internal int LineCount => _rows.Count;

        /// <summary>Failures of the last Apply (tests: the window not shown does not open message boxes).</summary>
        internal IReadOnlyList<string> LastFailures { get; private set; } = Array.Empty<string>();

        /// <summary>The whole header (tests): name, specifications, GlobalId and notes.</summary>
        internal string HeaderText => _specsTip + "\n" + _title.Text + "\n" + _guidLabel.Text + (_header.Text.Length > 0 ? "\n" + _header.Text : "");

        private string _specsTip = "";

        /// <summary>The situation shown for an IFC name (tests).</summary>
        internal string SituationOf(string ifc) => _rows.First(l => l.Key.Ifc == ifc).Value.Cells[SituationColumn].Value as string ?? "";

        /// <summary>Types a value as the user would (tests).</summary>
        internal void TypeValue(string ifc, string value)
        {
            var cell = _rows.First(l => l.Key.Ifc == ifc).Value.Cells[ValueColumn];
            if (cell is DataGridViewComboBoxCell list && !list.Items.Contains(value)) list.Items.Add(value);
            cell.Value = value; // CellValueChanged: as typed
        }

        /// <summary>Values typed and not applied yet: in the item shown or kept from other items (<see cref="_stash"/>).</summary>
        internal bool HasChanges => HasTyped || _links.Count > 0 || OwnerChanges?.Invoke() == true || _stash.Count > 0;

        /// <summary>Values typed in the item shown and not applied.</summary>
        private bool HasTyped => _typed.Any(p => p.Key.ReadOnly == null && Lines(p.Value) != Lines(p.Key.Initial));

        /// <summary>
        /// Changes of the item shown that do not go with it to another item (a link chosen, the classification of the owner):
        /// leaving the item asks before throwing them away. Typed values do not ask: they are kept (<see cref="_stash"/>).
        /// </summary>
        internal bool MustAskToLeave => _links.Count > 0 || OwnerChanges?.Invoke() == true || HasTyped && _viewReader == null;

        /// <summary>
        /// Given by the owner: called when an item is shown, it returns how to read that item again later (its element, type,
        /// elements or spatial node), so its values can wait for Apply while another item is shown.
        /// </summary>
        internal Func<Func<FieldView?>>? ItemReader;

        /// <summary>Where the values are written when a parameter is missing (the shared parameters file).</summary>
        internal string ParametersFile => _parametersFile;

        /// <summary>
        /// Where the entity and predefined type are chosen, said after an entity requirement not met (the Elements: the boxes
        /// above; the Pre-validation: the Data window).
        /// </summary>
        internal Func<FieldView, string>? EntityHint;

        /// <summary>The fields were listed again (another item, the plan of a typed value or of the classification).</summary>
        internal event Action? Filled;

        /// <summary>How to read the item shown again (<see cref="ItemReader"/>); <c>null</c> = its values cannot wait.</summary>
        private Func<FieldView?>? _viewReader;

        /// <summary>A typed item kept when the user went to another one: the view, the values by line key and the lines unlocked.</summary>
        private sealed class Stashed
        {
            public FieldView View = null!;
            public Func<FieldView?> Read = null!;
            public Dictionary<string, string> ByKey = null!;
            public HashSet<string> Unlocked = null!;
        }

        /// <summary>
        /// Values typed in other items and not applied (user feedback of 16/12/2026, plan I.30 F1): changing the item keeps
        /// them, without asking; Apply writes all of them in one undo step; coming back to the item shows them again.
        /// </summary>
        private readonly Dictionary<string, Stashed> _stash = new Dictionary<string, Stashed>(StringComparer.Ordinal);

        /// <summary>While Apply shows the item written again: what was typed was written, not kept.</summary>
        private bool _noStash;

        /// <summary>The items kept with values not applied changed (the owner marks them in its list).</summary>
        internal event Action? StashChanged;

        /// <summary>Ids of the elements (or types) with values kept and not applied, the item shown excluded.</summary>
        internal HashSet<long> StashedIds => new HashSet<long>(_stash.Values.SelectMany(s =>
            s.View.Members != null ? s.View.Members.Select(m => m.Target?.Id.IdValue() ?? -1) : new[] { s.View.Target?.Id.IdValue() ?? -1 }));

        /// <summary>Items with values kept (tests).</summary>
        internal int StashCount => _stash.Count;

        /// <summary>The key of an item: its element or type, or the elements of a multiple choice; <c>null</c> = nothing to keep.</summary>
        private static string? StashKey(FieldView view) =>
            view.Members != null ? "m:" + string.Join(",", view.Members.Select(m => m.Target?.Id.IdValue() ?? -1).OrderBy(i => i))
            : view.Target != null ? "e:" + view.Target.Id.IdValue()
            : null;

        /// <summary>Keeps what was typed in the item shown (or forgets it, when nothing differs any more).</summary>
        private void StashShown()
        {
            if (_noStash || _viewReader == null || StashKey(_view) is not { } key) return;
            var byKey = new Dictionary<string, string>(_away, StringComparer.Ordinal);
            foreach (var pair in _typed.Where(p => p.Key.ReadOnly == null && Lines(p.Value) != Lines(p.Key.Initial))) byKey[pair.Key.Key] = pair.Value;
            if (byKey.Count > 0)
            {
                _stash[key] = new Stashed { View = _view, Read = _viewReader, ByKey = byKey, Unlocked = new HashSet<string>(_unlocked.Select(i => i.Key), StringComparer.Ordinal) };
            }
            else
            {
                _stash.Remove(key);
            }
        }

        /// <summary>The owner has changes of its own not applied yet (the classification of the Elements window).</summary>
        internal Func<bool>? OwnerChanges;

        /// <summary>
        /// Writes the changes of the owner, before the fields, in the same Apply (user feedback of 09/12/2026: the predefined
        /// type chosen in Elements was not written by Apply, only by a Classify button of its own).
        /// </summary>
        internal Func<(int Written, IReadOnlyList<string> Failures)>? OwnerApply;

        /// <summary>
        /// Plans the fields again with the text typed per line (<see cref="FieldItem.Key"/>) when a line that decides a
        /// specification changes (identity, condition): the requirements of the specification chosen show before Apply
        /// (report of 10/12/2026, improvement 2). <c>null</c> back = nothing changes.
        /// </summary>
        internal Func<FieldView, IReadOnlyDictionary<string, string>, FieldView?>? Replan;

        /// <summary>
        /// The owner says a line decides the plan too, besides <see cref="FieldItem.Decides"/> (the ObjectType of the Elements in
        /// USERDEFINED, I.13 R2-06: not a condition property, so not marked in the item).
        /// </summary>
        internal Func<FieldItem, bool>? AlsoDecides;

        /// <summary>
        /// Runs what reads or writes the document (Apply, a new plan): the window passes its queue (plan, I.10 F1, modeless
        /// windows); by default at once.
        /// </summary>
        internal Action<string, Action> Runner = (name, action) => action();

        /// <summary>The work handed to <see cref="Runner"/> is running (Revit took it): a box it shows is not Revit waiting.</summary>
        private bool _running;

        /// <summary>
        /// Hands work to <see cref="Runner"/>, marked as running while it runs (usage test of 14/12/2026: the footer said
        /// "Aguardando o Revit" while the window's own message about an invalid value was open).
        /// </summary>
        private void RunQueued(string name, Action action) => Runner(name, () =>
        {
            _running = true;
            try
            {
                action();
            }
            finally
            {
                _running = false;
            }
        });

        /// <summary>
        /// The links applied changed the profile (I.14 R3-02): the owner passes the new context to the window (every tab reads
        /// and writes with the new mapping). Without an owner the panel takes it alone.
        /// </summary>
        internal Action<PluginContext>? ContextChanged;

        /// <summary>The context with a new profile (a link saved or undone, here or in another tab, or Ctrl+Z).</summary>
        internal void SetContext(PluginContext context)
        {
            bool had = _context.Library.Specifications.Count > 0;
            _context = context;
            if (had == (context.Library.Specifications.Count > 0)) return;
            _filterFromOther = true; // the .ids came or went (Settings): neither saved nor passed to the other panels
            try
            {
                IdsMode();
            }
            finally
            {
                _filterFromOther = false;
            }
        }

        /// <summary>
        /// Without .ids nothing is required (plan, I.28): every field, the other filters off; the setting stays, and comes
        /// back with the .ids.
        /// </summary>
        private void IdsMode()
        {
            bool none = _context.Library.Specifications.Count == 0;
            _required.Enabled = _pending.Enabled = !none;
            if (none) _all.Checked = true;
            else SetFilter(PluginSettings.Load().FieldFilter);
            _tips.SetToolTip(_required, UiKit.Wrap(none ? Tr.T("Sem .ids configurado, nada é exigido.") : null));
        }

        /// <summary>A line above the footer: a notice of the window and, optionally, a button (e.g. "Mostrar todos").</summary>
        private readonly FlowLayoutPanel _notice = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = UiKit.Px(12, 4, 12, 4), Visible = false,
            BackColor = UiKit.Theme.Info,
        };

        private readonly Label _noticeText = new Label { AutoSize = true, Padding = UiKit.Px(0, 5, 8, 0), ForeColor = UiKit.Theme.Text };
        private readonly Button _noticeButton = new Button { AutoSize = true, Visible = false };
        private Action? _noticeAction;
        private readonly Timer _waiting = new Timer { Interval = 1000 };
        private string? _footerBeforeWaiting;

        /// <summary>
        /// Values typed in lines a new plan took away (another Sistema_Construtivo): they come back with the line, as in the
        /// old Fill In Parameters ("the block typed comes back"), and are not written while hidden.
        /// </summary>
        private readonly Dictionary<string, string> _away = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>A link chosen in the window and not applied yet (plan, I.10 F3); <c>Source == null</c> = undo the link.</summary>
        private sealed class PendingLink
        {
            public string PropertySet { get; set; } = "";
            public string Property { get; set; } = "";
            public Adapter.LinkCandidate? Source { get; set; }
            public string? Entity { get; set; }
            public string? Specification { get; set; }

            /// <summary>The scope of the link being undone (the one that holds for this element).</summary>
            public Core.Profile.ParameterMapping? Old { get; set; }
        }

        /// <summary>The links chosen and not applied, by line key (they survive a new plan of the item).</summary>
        private readonly Dictionary<string, PendingLink> _links = new Dictionary<string, PendingLink>(StringComparer.Ordinal);

        private static string SearchTip =>Tr.T("Filtra pelo nome IFC, pelo conjunto, pela origem no Revit ou pelo valor.");

        /// <summary>The "All" filter: every field of the schema, not only what the .ids require.</summary>
        private bool ShowAll => _all.Checked;

        /// <summary>The "Pending" filter: only what the .ids require and is not met yet (plan, I.15 U3).</summary>
        private bool ShowPending => _pending.Checked;

        /// <summary>
        /// Pending: required and empty, invalid or prohibited. One rule for the "Pending" filter and the count of the footer, so
        /// they never disagree (plan, I.15 U3); what the exporter writes, what is ok, locked or linked is not pending.
        /// </summary>
        private bool IsPending(FieldItem item) => item.Required
            && FieldService.Situation(item, Typed(item), _view.Entity).Status is { } status && Pendencies.IsPending(status);

        private string FilterName => _all.Checked ? "all" : _pending.Checked ? "pending" : "required";

        /// <summary>A filter chosen by the user: kept in the settings and passed to the other panels open.</summary>
        private void FilterChanged(RadioButton button)
        {
            if (!button.Checked) return;
            Fill();
            if (_filterFromOther) return;
            try
            {
                var settings = PluginSettings.Load();
                settings.FieldFilter = FilterName;
                settings.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Field filter", ex);
            }

            FilterChosen?.Invoke(FilterName);
        }

        /// <summary>
        /// The "Pending" filter chosen by the window that shows the panel (Pre-validation, plan I.30 F2): not kept in the
        /// settings and not passed to the other panels, as a choice of the user is.
        /// </summary>
        internal void ShowPendingFilter()
        {
            if (IsDisposed || !_required.Enabled) return;
            _filterFromOther = true;
            try
            {
                SetFilter("pending");
            }
            finally
            {
                _filterFromOther = false;
            }
        }

        private void OtherFilterChosen(string filter)
        {
            if (IsDisposed || filter == FilterName || !_required.Enabled) return;
            _filterFromOther = true;
            try
            {
                SetFilter(filter);
            }
            finally
            {
                _filterFromOther = false;
            }
        }

        /// <summary>
        /// The three set one by one: in the constructor they are not in the same bar yet, so checking one did not uncheck
        /// "Exigidos" (it stayed painted as chosen beside "Todos" until the next click; live test of 14/12/2026).
        /// </summary>
        private void SetFilter(string filter)
        {
            var chosen = filter == "all" ? _all : filter == "pending" ? _pending : _required;
            chosen.Checked = true;
            foreach (var other in new[] { _required, _pending, _all }) if (other != chosen) other.Checked = false;
        }

        /// <param name="rebuild">Reads the entity again after Apply.</param>
        /// <param name="writesTo">Footer text: where Apply writes (e.g. Manage → Project Information).</param>
        /// <param name="buttons">Buttons of the owner, after Apply (e.g. Close).</param>
        public FieldsPanel(Document document, PluginContext context, string parametersFile, Func<FieldView, FieldView> rebuild,
            string writesTo, params Button[] buttons)
        {
            _document = document;
            _context = context;
            _parametersFile = parametersFile;
            _rebuild = rebuild;
            _writesTo = writesTo;
            Dock = DockStyle.Fill;
            Font = UiKit.Font;

            BuildGrid();

            _required.Text = Tr.T("Exigidos");
            _pending.Text = Tr.T("Pendentes");
            _all.Text = Tr.T("Todos");
            _tips.SetToolTip(_pending, UiKit.Wrap(Tr.T("Só o que os .ids exigem e ainda não está atendido (vazio, inválido ou proibido).")));
            SetFilter(PluginSettings.Load().FieldFilter);
            IdsMode();

            _required.CheckedChanged += (s, e) => FilterChanged(_required);
            _pending.CheckedChanged += (s, e) => FilterChanged(_pending);
            _all.CheckedChanged += (s, e) => FilterChanged(_all);
            FilterChosen += OtherFilterChosen;
            _pendingLink.Text = Tr.T("mostrar só as pendentes");
            _pendingLink.LinkClicked += (s, e) => _pending.Checked = true;
            // one bar (plan, I.25 A2 item 5): Exigidos | Pendentes | Todos, Procurar, Copiar, Colar ▾, Vincular
            var filter = _filter = UiKit.FilterBar(); // wraps at 150% or in a narrow window
            filter.Controls.Add(UiKit.Segmented(_required, _pending, _all));
            _search.Margin = UiKit.Px(0, 2, 12, 0);
            filter.Controls.Add(_search);
            _tips.SetToolTip(_search, UiKit.Wrap(SearchTip));
            // typing waits a moment before rebuilding the lines (hundreds of fields in Todos)
            _search.TextChanged += (s, e) => { _searchDelay.Stop(); _searchDelay.Start(); };
            _searchDelay.Tick += (s, e) => { _searchDelay.Stop(); Fill(); };

            _apply = UiKit.PrimaryButton(Tr.T("Aplicar"), (s, e) => RunQueued(Tr.T("Aplicar"), Apply));
            // copy and paste the filling of an item (plan, I.11 F4); paste and paste special in one menu
            _copy = UiKit.Button(Tr.T("Copiar"), (s, e) => CopyFields(), 80);
            var pasteMenu = new ContextMenuStrip();
            _pasteItem = new ToolStripMenuItem(Tr.T("Colar"), null, (s, e) => PasteFields(false))
            {
                ToolTipText = Tr.T("Cola os campos copiados que existem aqui; o que não cabe é dito, não gravado. Nada é gravado antes de Aplicar."),
            };
            _pasteSpecialItem = new ToolStripMenuItem(Tr.T("Colar especial..."), null, (s, e) => PasteFields(true))
            {
                ToolTipText = Tr.T("Escolhe campo a campo o que colar."),
            };
            pasteMenu.Items.Add(_pasteItem);
            pasteMenu.Items.Add(_pasteSpecialItem);
            _paste = UiKit.MenuButton(Tr.T("Colar ▾"), pasteMenu, 80);
            _tips.SetToolTip(_copy, UiKit.Wrap(Tr.T("Copia os valores preenchidos deste item (sem o que é só leitura, escrito pelo exportador ou vinculado).")));
            _copy.Margin = UiKit.Px(0, 0, 0, 2);
            _paste.Margin = UiKit.Px(6, 0, 0, 2);
            filter.Controls.Add(_copy);
            filter.Controls.Add(_paste);
            pasteMenu.Opening += (s, e) => _pasteItem.Enabled = _pasteSpecialItem.Enabled = FieldClipboard.Current != null && _apply.Enabled;
            // link / unlink the line chosen, besides the menu of the right click (plan, I.15 U4)
            _link = UiKit.Button(Tr.T("Vincular..."), (s, e) => LinkButtonClick(), 100);
            _link.Margin = UiKit.Px(6, 0, 0, 2);
            filter.Controls.Add(_link);
            _grid.CurrentCellChanged += (s, e) => UpdateLinkButton();
            // maximizing/restoring with a cell's list open leaves it drawn twice (plan, I.18 lot X3, R5-07): close the
            // editor (the value chosen stays, as leaving the cell does) and ask the window to repaint what else may show it
            _grid.Resize += (s, e) =>
            {
                if (_grid.IsCurrentCellInEditMode) _grid.EndEdit();
                GridResized?.Invoke();
            };
            _noticeButton.Click += (s, e) => _noticeAction?.Invoke();
            _notice.Controls.Add(_noticeText);
            _notice.Controls.Add(_noticeButton);
            _waiting.Tick += (s, e) =>
            {
                // the request still waits: Revit does not run it with a command, an edit mode (sketch) or a dialog open
                _waiting.Stop();
                if (_running) return; // it runs: what is open is this window's own message
                _footerBeforeWaiting = _footer.Text;
                _footer.Text = Tr.T("Aguardando o Revit (ele não atende com um comando, um modo de edição ou outra caixa aberta)...");
            };
            _summary.Controls.Add(_summaryText);
            _title.Font = _bold;
            _copyGuid.Text = Tr.T("copiar");
            _copyGuid.LinkClicked += (s, e) =>
            {
                if (_view.GlobalId is { Length: > 0 } guid)
                {
                    try
                    {
                        Clipboard.SetText(guid);
                        ShowNotice(Tr.T("GlobalId copiado: ") + guid);
                    }
                    catch (Exception ex)
                    {
                        Log.Info("GlobalId not copied: " + ex.Message);
                    }
                }
            };
            _tips.SetToolTip(_copyGuid, UiKit.Wrap(Tr.T("Copia o GlobalId para a área de transferência.")));
            _headerRight.Controls.Add(_specsLabel);
            _headerRight.Controls.Add(_guidLabel);
            _headerRight.Controls.Add(_copyGuid);
            _headerRow.Height = Math.Max(TextRenderer.MeasureText("Ag", _bold).Height, UiKit.Px(20)) + UiKit.Px(14);
            _headerRow.Controls.Add(_title);
            _headerRow.Controls.Add(_headerRight);
            _header.ForeColor = UiKit.Muted;
            Controls.Add(_grid);
            Controls.Add(_empty);
            // the sentence wraps to the width it has now, also after the panel narrows (Phase C UI test of 13/12/2026)
            _empty.SizeChanged += (s, e) => FitEmpty();
            Controls.Add(filter);
            Controls.Add(_top);
            Controls.Add(_summary);
            Controls.Add(_header);
            Controls.Add(_headerRow);
            Controls.Add(_notice);
            // the main action last, at the right end (plan, I.25): the owner's buttons (Colorir a vista, Fechar), then Aplicar
            var footer = UiKit.Footer(_footer, buttons.Concat(new[] { _apply }).ToArray());
            // the link between the text and the buttons (docked after the buttons, before the text that fills)
            footer.Controls.Add(_pendingLink);
            footer.Controls.SetChildIndex(_pendingLink, 1);
            Controls.Add(footer);
        }

        /// <summary>Columns field / value / situation and the events of the grid.</summary>
        private void BuildGrid()
        {
            DataGridViewTextBoxColumn Column(string header, bool readOnly, int width) => new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                Width = width,
                MinimumWidth = UiKit.Px(60),
                DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
            };

            _grid.Columns.Add(Column(Tr.T("Campo"), true, UiKit.Px(250)));
            var value = Column(Tr.T("Valor"), false, UiKit.Px(300));
            value.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns.Add(value);
            _grid.Columns.Add(Column(Tr.T("Situação"), true, UiKit.Px(110)));
            // the gray "calculado na exportação" of an empty value the exporter calculates (only drawn: the cell stays empty)
            _grid.CellPainting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != ValueColumn || e.Graphics == null) return;
                var row = _grid.Rows[e.RowIndex];
                if (!(row.Tag is FieldItem item) || !_calculated.Contains(item) || CellText(e.Value).Length > 0) return;
                if (_grid.IsCurrentCellInEditMode && _grid.CurrentCell?.RowIndex == e.RowIndex && _grid.CurrentCell.ColumnIndex == ValueColumn) return;
                e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
                var area = new System.Drawing.Rectangle(e.CellBounds.X + UiKit.Px(4), e.CellBounds.Y, Math.Max(0, e.CellBounds.Width - UiKit.Px(8)), e.CellBounds.Height);
                TextRenderer.DrawText(e.Graphics, Tr.T("calculado na exportação"), _grid.Font, area, UiKit.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.Handled = true;
            };
            _grid.DefaultCellStyle.SelectionBackColor = UiKit.Theme.Selection;
            _grid.DefaultCellStyle.SelectionForeColor = UiKit.Theme.Text;
            _grid.DefaultCellStyle.Padding = UiKit.Px(2, 3, 2, 3);
            _grid.ColumnHeadersDefaultCellStyle.BackColor = UiKit.Theme.Surface;
            _grid.ColumnHeadersDefaultCellStyle.Font = _bold;

            // a value chosen in a list counts at once, not only when the cell is left (as the old list did)
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewComboBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += (s, e) =>
            {
                if (_filling || e.RowIndex < 0 || e.ColumnIndex != ValueColumn) return;
                var row = _grid.Rows[e.RowIndex];
                if (!(row.Tag is FieldItem item)) return;
                string text = CellText(row.Cells[ValueColumn].Value);
                if (row.Cells[ValueColumn] is DataGridViewComboBoxCell && IsLogical(item)) text = Written(text);
                Changed(item, row, text);
                // a value with its unit is shown in SI once the cell is left (plan, I.16 V3), and the footer says the conversion
                string kept = ToSi(item, text, out string? note);
                if (kept != text && row.Cells[ValueColumn] is DataGridViewTextBoxCell)
                {
                    _filling = true;
                    try { row.Cells[ValueColumn].Value = kept; }
                    finally { _filling = false; }
                }

                // the unit notice goes away when the next value is right; a notice of another kind (a selection with a button) stays
                // (plan, I.17 R4-04)
                if (note != null)
                {
                    ShowNotice(note);
                    _unitNotice = true;
                }
                else if (_unitNotice)
                {
                    ShowNotice(null);
                }
                // a value committed (a list chosen, a cell left) in a line that decides a specification: the plan follows it
                if (item.Decides || AlsoDecides?.Invoke(item) == true) RequestReplan();
            };
            // the situation follows the typing, as before (not only when the cell is left)
            _grid.EditingControlShowing += (s, e) =>
            {
                // the editing control and its panel are reused and leave the grid when the edit ends: they keep the wait cursor
                // of a request that ended while they were out (plan, I.15 U2), so they take the state of now
                e.Control.UseWaitCursor = _busy;
                _grid.EditingPanel.UseWaitCursor = _busy;
                if (!(e.Control is TextBox box)) return;
                box.TextChanged -= EditingTextChanged;
                box.TextChanged += EditingTextChanged;
                bool multiline = _grid.CurrentRow?.Tag is FieldItem { Multiline: true };
                box.AcceptsReturn = multiline; // Shift+Enter: a new line in an IfcText
            };
            _grid.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != ValueColumn || !(_grid.Rows[e.RowIndex].Tag is FieldItem item)) return;
                if (IsLocked(item)) Unlock(item);
            };
            _grid.DataError += (s, e) => e.ThrowException = false; // a value outside the list stays as text

            // link a line to a Revit parameter (plan, I.10 F3)
            var menu = new ContextMenuStrip();
            var link = new ToolStripMenuItem(Tr.T("Vincular a um parâmetro do Revit..."), null, (s, e) => LinkCurrent());
            var unlink = new ToolStripMenuItem(Tr.T("Desfazer vínculo"), null, (s, e) => UnlinkCurrent());
            menu.Items.Add(link);
            menu.Items.Add(unlink);
            _grid.CellMouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0) _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
            };
            menu.Opening += (s, e) =>
            {
                var item = _grid.CurrentRow?.Tag as FieldItem;
                if (item == null || _busy)
                {
                    e.Cancel = true;
                    return;
                }

                var state = LinkState(item);
                link.Enabled = state.CanLink;
                link.ToolTipText = state.Why ?? "";
                unlink.Enabled = state.CanUnlink;
            };
            _grid.ContextMenuStrip = menu;
        }

        private void EditingTextChanged(object? sender, EventArgs e)
        {
            if (_filling || !(sender is TextBox box) || _grid.CurrentCell?.ColumnIndex != ValueColumn) return;
            var row = _grid.CurrentRow;
            if (row?.Tag is FieldItem item) Changed(item, row, box.Text);
        }

        private static string CellText(object? value) => (value as string ?? value?.ToString() ?? "").Replace("\r\n", "\n");

        private static bool IsLogical(FieldItem item) => LogicalText.IsLogical(item);

        private static string Shown(string value) => LogicalText.Shown(value);

        private static string Written(string shown) => LogicalText.Written(shown);

        private void Changed(FieldItem item, DataGridViewRow row, string text)
        {
            // kept in SI: the situation, the counts and Apply read the value the IFC will have (plan, I.16 V3)
            _typed[item] = ToSi(item, text.Replace("\r\n", "\n"), out _);
            RefreshProjectUnitTip(item, row);
            ShowSituation(item, row);
            UpdateCounts();
        }

        /// <summary>
        /// The "Na unidade do projeto" line of the value tooltip follows what is typed (plan, I.17 W3 item 2): it used to be built
        /// only when the line was filled.
        /// </summary>
        private void RefreshProjectUnitTip(FieldItem item, DataGridViewRow row)
        {
            var cell = row.Cells[ValueColumn];
            string prefix = Tr.T("Na unidade do projeto: ");
            var lines = cell.ToolTipText.Split(new[] { Environment.NewLine }, StringSplitOptions.None).ToList();
            int at = lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
            if (at < 0 && !(item.Cell?.Spec != null)) return;
            string shown = Typed(item);
            string? now = item.Cell?.Spec is { } spec && shown.Length > 0 ? Adapter.RevitSpecs.InProject(_document, spec, shown) : null;
            if (at >= 0) lines.RemoveAt(at);
            if (now != null)
            {
                int unit = lines.FindIndex(l => l.StartsWith(Tr.T("Instrução do .ids: "), StringComparison.Ordinal));
                lines.Insert(unit >= 0 ? unit : lines.Count, prefix + now);
            }

            cell.ToolTipText = string.Join(Environment.NewLine, lines);
        }

        /// <summary>What the exporter writes by itself: locked until a double click (user feedback of 09/12/2026).</summary>
        private bool IsLocked(FieldItem item) => item.ReadOnly == null && item.Locked != null && !_unlocked.Contains(item);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bold.Dispose();
                _searchDelay.Dispose();
                _waiting.Dispose();
                _tips.Dispose();
                FilterChosen -= OtherFilterChosen;
            }

            base.Dispose(disposing);
        }

        /// <summary>A control of the owner above the filter (e.g. the building storey mark of a level); <c>null</c> = none.</summary>
        internal void SetTop(Control? control)
        {
            _top.Controls.Clear();
            if (control != null)
            {
                control.Dock = DockStyle.Top;
                _top.Controls.Add(control);
            }
        }

        /// <summary>
        /// Shows an entity. The window opens with what the .ids require (decision 8 of I.6); "All" shows every field of the
        /// schema, editable the same way. It always opens in "Required" (user feedback of 09/12/2026, also with nothing required:
        /// the empty line says to choose All); changing the item keeps the filter chosen.
        /// </summary>
        /// <param name="keepTyped">
        /// The same item read again (the model changed with the window open, plan I.10 F1): what was typed and not applied
        /// stays in its line (by the key, as after the classification in Apply), and a value typed in a line that decides a
        /// specification plans it again.
        /// </param>
        /// <param name="title">The first line of the header (name and level); <c>null</c> = the name of the item.</param>
        internal void Show(FieldView view, string? extraHeader = null, bool keepTyped = false, string? title = null)
        {
            var byKey = keepTyped ? TypedByKey() : null;
            var unlocked = keepTyped ? new HashSet<string>(_unlocked.Select(i => i.Key), StringComparer.Ordinal) : null;
            int stashed = _stash.Count;
            if (!keepTyped)
            {
                // another item (or the same one shown again): what was typed here is kept, and what was kept for the new one
                // comes back, only where it still differs from the model (plan I.30 F1)
                StashShown();
                if (!_noStash && StashKey(view) is { } key && _stash.TryGetValue(key, out var back))
                {
                    _stash.Remove(key);
                    var initial = view.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First().Initial, StringComparer.Ordinal);
                    byKey = back.ByKey.Where(p => !initial.TryGetValue(p.Key, out string? value) || Lines(p.Value) != Lines(value))
                        .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                    unlocked = back.Unlocked;
                }
            }

            if (_stash.Count != stashed || stashed > 0) StashChanged?.Invoke();
            if (_keepAfterApply != null)
            {
                // read again after an Apply with failures: only what still differs from the model stays typed (what was
                // written leaves, what was refused stays; I.13 R2-04)
                var initial = view.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First().Initial, StringComparer.Ordinal);
                byKey = _keepAfterApply.Where(p => initial.TryGetValue(p.Key, out string? value) && Lines(p.Value) != Lines(value))
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                unlocked ??= new HashSet<string>(_unlocked.Select(i => i.Key), StringComparer.Ordinal);
                _keepAfterApply = null;
            }
            // the classification of the owner typed and not applied counts too (plan, I.11 F8)
            if (byKey != null && (byKey.Count > 0 || OwnerChanges?.Invoke() == true) && Replan != null && view.Target != null)
            {
                try
                {
                    view = Replan(view, byKey) ?? view;
                }
                catch (Exception ex)
                {
                    Log.Error(view.Entity + ": replan", ex);
                }
            }

            _view = view;
            _typed.Clear();
            _unlocked.Clear();
            _away.Clear();
            if (byKey == null) _links.Clear(); // the links not applied leave with the item
            if (byKey != null)
            {
                var keys = new HashSet<string>(view.Items.Select(i => i.Key), StringComparer.Ordinal);
                foreach (var item in view.Items)
                {
                    if (byKey.TryGetValue(item.Key, out string? text)) _typed[item] = text;
                    if (unlocked!.Contains(item.Key)) _unlocked.Add(item);
                }

                foreach (var pair in byKey.Where(p => !keys.Contains(p.Key))) _away[pair.Key] = pair.Value;
            }

            if (!keepTyped || _viewReader == null) _viewReader = view.Target != null || view.Members != null ? ItemReader?.Invoke() : null;
            _extra = extraHeader;
            _apply.Enabled = view.Target != null && !_busy;
            _copy.Enabled = _paste.Enabled = _apply.Enabled;
            _title.Text = title ?? DefaultTitle(view);
            Fill();
        }

        /// <summary>The name of the item for the header, when the owner gives none.</summary>
        private static string DefaultTitle(FieldView view)
        {
            if (view.Members != null) return view.Members.Count + Tr.T(" elementos");
            return view.Target switch
            {
                null or ProjectInfo => view.Entity,
                ElementType type => (string.IsNullOrEmpty(type.FamilyName) ? type.Name : type.FamilyName + ": " + type.Name) + " (" + view.Entity + ")",
                { } element => element.Name + " [" + element.Id.IdValue() + "]",
            };
        }

        private bool _busy;

        /// <summary>What was typed before an Apply that wrote with failures: the next <see cref="Show"/> keeps what failed (I.13 R2-04).</summary>
        private Dictionary<string, string>? _keepAfterApply;

        /// <summary>
        /// A request of the window waits for Revit: Apply is disabled and, after a moment, the footer says it is waiting (plan,
        /// I.10 F1).
        /// </summary>
        internal void SetBusy(bool busy)
        {
            _busy = busy;
            _grid.EditingPanel.UseWaitCursor = busy;
            if (_grid.EditingControl != null) _grid.EditingControl.UseWaitCursor = busy;
            _apply.Enabled = !busy && _view.Target != null;
            _copy.Enabled = _paste.Enabled = _apply.Enabled;
            _waiting.Stop();
            UpdateLinkButton();
            if (busy)
            {
                _waiting.Start();
            }
            else if (_footerBeforeWaiting != null)
            {
                if (_footer.Text.StartsWith(Tr.T("Aguardando o Revit"), StringComparison.Ordinal)) _footer.Text = _footerBeforeWaiting;
                _footerBeforeWaiting = null;
            }
        }

        /// <summary>The notice shown is the one of a value typed with a unit (<see cref="ToSi"/>): the next right value clears it.</summary>
        private bool _unitNotice;

        /// <summary>The notice line above the footer (e.g. the Revit selection the window did not follow); <c>null</c> hides it.</summary>
        internal void ShowNotice(string? text, string? button = null, Action? click = null)
        {
            _unitNotice = false; // any other notice is not the unit one (the call of the unit sets it again)
            _notice.Visible = text != null;
            _noticeText.Text = text ?? "";
            _noticeButton.Text = button ?? "";
            _noticeButton.Visible = button != null;
            _noticeAction = click;
        }

        /// <summary>The notice shown (tests).</summary>
        internal string NoticeText => _noticeText.Text; // not _notice.Visible: false in a window not shown

        private string? _extra;

        /// <summary>What was typed, per line key: the lines shown and those a new plan took away.</summary>
        private Dictionary<string, string> TypedByKey()
        {
            var byKey = new Dictionary<string, string>(_away, StringComparer.Ordinal);
            foreach (var pair in _typed) byKey[pair.Key.Key] = pair.Value;
            return byKey;
        }

        /// <summary>
        /// Plans the fields again (<see cref="Replan"/>) after the event that asked it, through the queue of the window (it reads
        /// the model): a line that decides a specification changed, or the owner changed what the plan depends on (the entity
        /// or predefined type of the Elements, plan I.11 F8).
        /// </summary>
        internal void RequestReplan()
        {
            if (Replan == null || _view.Target == null) return;
            if (IsHandleCreated) BeginInvoke(new Action(() => RunQueued(Tr.T("refazer as exigências"), ReplanNow)));
            else ReplanNow();
        }

        /// <summary>
        /// Plans the fields again with what was typed (<see cref="Replan"/>), keeping each value typed in its line (by the
        /// key) and the values unlocked; a line taken away keeps its value in <see cref="_away"/>. Nothing is written.
        /// </summary>
        private void ReplanNow()
        {
            if (Replan == null || _view.Target == null) return;
            var byKey = TypedByKey();
            FieldView? view;
            try
            {
                view = Replan(_view, byKey);
            }
            catch (Exception ex)
            {
                Log.Error(_view.Entity + ": replan", ex);
                return;
            }

            if (view == null) return;
            Log.Info(_view.Entity + ": replanned with the values typed, " + view.Specifications.Count + " specification(s)");
            var unlocked = new HashSet<string>(_unlocked.Select(i => i.Key), StringComparer.Ordinal);
            _view = view;
            _typed.Clear();
            _unlocked.Clear();
            _away.Clear();
            var keys = new HashSet<string>(view.Items.Select(i => i.Key), StringComparer.Ordinal);
            foreach (var item in view.Items)
            {
                if (byKey.TryGetValue(item.Key, out string? text)) _typed[item] = text;
                if (unlocked.Contains(item.Key)) _unlocked.Add(item);
            }

            foreach (var pair in byKey.Where(p => !keys.Contains(p.Key))) _away[pair.Key] = pair.Value;
            Fill();
        }

        private void Fill()
        {
            _filling = true;
            // the scroll stays where it was (the double click that unlocks a value, the filter and the search rebuild the rows)
            int first = _grid.FirstDisplayedScrollingRowIndex;
            _grid.SuspendLayout();
            if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
            _grid.CurrentCell = null;
            _grid.Rows.Clear();
            _rows.Clear();

            string entity = _view.Entity;
            var specs = _view.Specifications;
            // the header (plan, I.25 A2 item 3): "N fichas" with the names in the tooltip, the GlobalId with copy, and a muted
            // line only for what has to be said
            _specsLabel.Text = specs.Count == 0 ? Tr.T("nenhuma ficha") : specs.Count == 1 ? Tr.T("1 ficha") : specs.Count + Tr.T(" fichas");
            _specsLabel.ForeColor = specs.Count == 0 ? UiKit.Muted : UiKit.Theme.Text;
            _specsTip = specs.Count == 0
                ? Tr.T("Nenhuma ficha dos .ids vale para o ") + entity + Tr.T(": os campos abaixo saem no IFC como estão.")
                : specs.Count + Tr.T(" ficha(s) dos .ids valem para o ") + entity + ": " + string.Join(", ", specs.Select(s => s.Name));
            _tips.SetToolTip(_specsLabel, UiKit.Wrap(_specsTip));
            bool single = _view.Members == null && _view.Target != null;
            _guidLabel.Visible = single;
            _copyGuid.Visible = single && _view.GlobalId != null;
            _guidLabel.Text = "GlobalId " + (_view.GlobalId
                                             ?? (_view.Target is Autodesk.Revit.DB.FamilySymbol ? Tr.T("calculado na exportação") : "-"));
            _guidLabel.ForeColor = UiKit.Muted;
            var notes = new List<string>();
            if (_view.Members != null) notes.Add(_view.Members.Count + Tr.T(" elementos: só os campos que todos têm; o valor informado vale para todos."));
            if (_extra != null) notes.Add(_extra);
            if (_view.Notes.Count > 0) notes.Add(string.Join(" ", _view.Notes.Distinct()));
            // an entity requirement not met (plan I.30 B3): pending, outside the fields
            var entityFailures = _view.EntityFailures;
            if (entityFailures.Count > 0) notes.Insert(0, "● " + string.Join("\n● ", entityFailures) + (EntityHint?.Invoke(_view) is { Length: > 0 } hint ? "\n" + hint : ""));
            _header.ForeColor = entityFailures.Count > 0 ? UiKit.Pending : UiKit.Muted;
            _header.Text = string.Join("\n", notes);
            _header.Visible = notes.Count > 0;
            // wrapped at the width of the panel: a sentence of an entity requirement is long (plan I.30 B3)
            int headerWidth = Math.Max(UiKit.Px(200), (_header.ClientSize.Width > 0 ? _header.ClientSize.Width : ClientSize.Width) - _header.Padding.Horizontal);
            _header.Height = notes.Count == 0 ? 0
                : TextRenderer.MeasureText(_header.Text, UiKit.Font, new Size(headerWidth, int.MaxValue), TextFormatFlags.WordBreak).Height + UiKit.Px(8);

            // no item (plan, I.25 A2 item 7): only one sentence; header, bar and grid hidden
            bool none = _view.Target == null && _view.Members == null && _view.Items.Count == 0;
            _headerRow.Visible = _filter.Visible = !none;
            if (none) _header.Visible = false;

            var rows = new List<DataGridViewRow>();
            foreach (var group in _view.Items.Where(i => (ShowAll || (ShowPending ? IsPending(i) : i.Required)) && Listed(i) && Found(i)).GroupBy(i => i.Group))
            {
                rows.Add(TitleRow(group.Key));
                foreach (var item in group) rows.Add(Line(item));
            }

            _grid.Rows.AddRange(rows.ToArray());
            foreach (var row in rows)
            {
                if (row.Tag is FieldItem item) ShowSituation(item, row);
            }

            _empty.Visible = _rows.Count == 0;
            _empty.ForeColor = ShowPending && _search.Text.Trim().Length == 0 && _view.Items.Any(i => i.Required) ? UiKit.Done : ForeColor;
            _empty.Text = none
                ? _extra ?? Tr.T("Escolha um item na lista.")
                : ShowPending && _search.Text.Trim().Length == 0 && entityFailures.Count > 0
                ? Tr.T("Nenhum campo pendente; falta o que está acima, na entidade ou no tipo predefinido.")
                : ShowPending && _search.Text.Trim().Length == 0 && _view.Items.Any(i => i.Required)
                ? Tr.T("Nada pendente no ") + entity + Tr.T(": tudo o que os .ids exigem está atendido.")
                : _search.Text.Trim().Length > 0
                ? Tr.T("Nenhum campo com \"") + _search.Text.Trim() + "\"" + (ShowAll ? "." : (ShowPending ? Tr.T(" entre os pendentes. Escolha Todos para procurar em todos os campos do ") : Tr.T(" entre os exigidos. Escolha Todos para procurar em todos os campos do ")) + entity + ".")
                : Tr.T("Nenhum campo exigido pelos .ids. Escolha Todos para ver os campos do ") + entity + ".";
            _empty.ForeColor = none ? UiKit.Muted
                : ShowPending && _search.Text.Trim().Length == 0 && entityFailures.Count > 0 ? UiKit.Pending : _empty.ForeColor;
            FitEmpty();
            _grid.Visible = _rows.Count > 0;
            _grid.ResumeLayout();
            if (first > 0 && first < _grid.Rows.Count) _grid.FirstDisplayedScrollingRowIndex = first;
            _filling = false;
            _footerApplied = false;
            UpdateCounts();
            UpdateLinkButton();
            Filled?.Invoke();
        }

        /// <summary>The footer shows the result of the last Apply ("N valor(es) gravado(s)"): typing does not rewrite it.</summary>
        private bool _footerApplied;

        /// <summary>
        /// The requirements not met (with what is typed now), in the footer and in the summary line: after the lines are built
        /// and at each value typed (I.13 R2-07: they only followed a rebuild). The result of Apply and the "Aguardando o Revit"
        /// of the footer stay.
        /// </summary>
        private void UpdateCounts()
        {
            int pending = _view.Items.Count(IsPending) + _view.EntityFailures.Count;
            _pendingLink.Visible = pending > 0 && !ShowPending;
            string text = (_stash.Count > 0 ? _stash.Count + Tr.T(" outro(s) item(ns) com valores não aplicados: Aplicar grava todos. ") : "")
                          + (pending > 0 ? pending + Tr.T(" exigência(s) sem atender. ") : "") + _writesTo + " " + Tr.T("O modelo não é salvo.");
            if (_footerBeforeWaiting != null)
            {
                if (!_footerApplied) _footerBeforeWaiting = text; // shown when the wait ends
            }
            else if (!_footerApplied)
            {
                _footer.Text = text;
                // muted: the count is red in the lists and the summary; the whole sentence in red read as an error (test
                // report of 15/12/2026)
                _footer.ForeColor = UiKit.Muted;
            }

            ShowSummary(pending, _view.Specifications.Count > 0);
            RefreshApply();
        }

        /// <summary>Apply in the accent color only with something to write (a value typed, a link, the classification).</summary>
        internal void RefreshApply() => UiKit.Emphasize(_apply, HasChanges);

        /// <summary>
        /// The situation of the entity shown above the fields, with the legend of the lists (the Project window, which has no
        /// list; plan, I.10 F2): "● 2 pendente(s)", "ok" or "nada exigido".
        /// </summary>
        internal void ShowSummaryLine(bool show)
        {
            _showSummary = show; // not the Visible of the control: false while the window is not shown
            _summary.Visible = show;
        }

        private bool _showSummary;

        /// <summary>The situation text above the fields (tests).</summary>
        internal string SummaryText => _summaryText.Text;

        /// <summary>The pending count changed where the summary line shows (the Project tab, I.18 lot X5): for the tab title.</summary>
        internal event Action<int>? PendingChanged;

        private void ShowSummary(int pending, bool required)
        {
            if (!_showSummary) return;
            // the mark of the lists (plan, I.25): the dot only for what is pending
            _summaryText.Text = pending > 0 ? "● " + pending + Tr.T(" pendente(s)") : required ? "ok" : Tr.T("nada exigido");
            _summaryText.ForeColor = pending > 0 ? UiKit.Pending : required ? UiKit.Done : UiKit.Muted;
            PendingChanged?.Invoke(required ? pending : -1); // -1: nothing required in the tab (the Project has no "em N")
        }

        /// <summary>The height of the sentence shown instead of the grid, for the width the label has now.</summary>
        private void FitEmpty()
        {
            int width = Math.Max(UiKit.Px(40), _empty.ClientSize.Width - _empty.Padding.Horizontal);
            int height = string.IsNullOrEmpty(_empty.Text) ? 0
                : TextRenderer.MeasureText(_empty.Text, _empty.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;
            int needed = height + _empty.Padding.Vertical + UiKit.Px(4);
            if (_empty.Height != needed) _empty.Height = needed;
        }

        /// <summary>The title of a group of lines (the attributes, a property set, the quantities).</summary>
        private DataGridViewRow TitleRow(string title)
        {
            var row = new DataGridViewRow { ReadOnly = true };
            row.CreateCells(_grid, title, "", "");
            row.DefaultCellStyle.Font = _bold;
            row.DefaultCellStyle.BackColor = UiKit.Theme.Surface;
            row.DefaultCellStyle.SelectionBackColor = UiKit.Theme.Surface;
            return row;
        }

        /// <summary>
        /// A field the exporter does not write is hidden, unless a .ids requires it (the requirement will fail: hiding it would
        /// look like everything is met) or the Settings ask to show them.
        /// </summary>
        private bool Listed(FieldItem item) => !item.NotExported || item.Required || _showNotExported;

        /// <summary>The line matches the search: IFC name, group (e.g. the property set), source in Revit or value.</summary>
        private bool Found(FieldItem item)
        {
            string text = _search.Text.Trim();
            if (text.Length == 0) return true;
            bool In(string? value) => value != null && value.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0;
            return In(item.Ifc) || In(item.Group) || In(item.Source) || In(Typed(item));
        }

        private static string Lines(string? text) => FieldService.Lines(text);

        /// <summary>The text of a line: what was typed, or what the window shows first.</summary>
        private string Typed(FieldItem item) => _typed.TryGetValue(item, out string? text) ? text : item.Initial;

        /// <summary>
        /// The source only repeats the IFC name (a parameter named as the property, e.g. "MaisEngBIM / Sistema_Construtivo" read
        /// from "MaisEngBIM.Sistema_Construtivo"): the line shows the name once (user feedback of 09/12/2026); the source stays in
        /// the tooltip.
        /// </summary>
        private static bool Repeats(FieldItem item)
        {
            string source = item.Source;
            string prefix = Tr.T("parâmetro ");
            if (source.StartsWith(prefix, StringComparison.Ordinal)) source = source.Substring(prefix.Length);
            string Plain(string text) => text.Replace(" ", "").Replace("/", ".");
            return source.Length == 0 || string.Equals(Plain(source), Plain(item.Ifc), StringComparison.OrdinalIgnoreCase)
                   || string.Equals(Plain(source), Plain(item.Group + "." + item.Ifc), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>One field: name (and source in Revit), value (text, list or locked) and situation.</summary>
        private DataGridViewRow Line(FieldItem item)
        {
            var row = new DataGridViewRow { Tag = item };
            string initial = Typed(item);
            var choices = item.Choices;
            bool locked = IsLocked(item);
            DataGridViewCell value;
            if (!locked && item.ReadOnly == null && choices != null && choices.Count > 0 && !item.Multiline)
            {
                var list = new DataGridViewComboBoxCell
                {
                    DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
                    FlatStyle = FlatStyle.Flat,
                };
                // a yes/no shows Sim/Não and keeps writing true/false (plan, I.25 A2 item 6)
                bool logical = IsLogical(item);
                list.Items.Add("");
                foreach (string choice in choices) list.Items.Add(logical ? Shown(choice) : choice);
                string shown = logical ? Shown(initial) : initial;
                if (shown.Length > 0 && !list.Items.Contains(shown)) list.Items.Add(shown); // a value outside the list stays visible
                list.Value = shown;
                value = list;
            }
            else
            {
                // a locked yes/no (the IsExternal the exporter calculates) reads Sim/Não like the list does
                string text = locked && IsLogical(item) ? Shown(initial) : initial;
                value = new DataGridViewTextBoxCell { Value = text.Replace("\r\n", "\n").Replace("\n", "\r\n") };
            }

            // what the .ids expect (plan, I.16 V3): the unit beside the name ("Width (m)"); the source in Revit and the range
            // in the tooltip of the name (plan, I.25 A2 item 6), the rest in the tooltip of the value
            var hint = item.ReadOnly == null ? Hint(item) : null;
            string nameText = item.Ifc + (hint?.Unit != null ? " (" + hint.Unit + ")" : "");
            var name = new DataGridViewTextBoxCell { Value = nameText };
            var nameTips = new List<string>();
            if (!Repeats(item) && item.Source.Length > 0) nameTips.Add(item.Source);
            if (hint?.Short != null) nameTips.Add(hint.Short);
            name.ToolTipText = string.Join(Environment.NewLine, nameTips);
            row.Cells.Add(name);
            row.Cells.Add(value);
            row.Cells.Add(new DataGridViewTextBoxCell());
            if (locked)
            {
                // what the exporter writes by itself: locked until a double click (user feedback of 09/12/2026)
                value.ReadOnly = true;
                value.Style.BackColor = UiKit.Theme.Locked;
                value.ToolTipText = item.Locked + Environment.NewLine + Tr.T("Duplo clique para informar outro valor.");
            }
            else if (item.ReadOnly != null || _links.TryGetValue(item.Key, out var link) && link.Source != null)
            {
                // read-only, or linked in the window and not applied (the value will come from the parameter)
                value.ReadOnly = true;
                value.Style.BackColor = UiKit.Theme.Locked;
                value.ToolTipText = item.ReadOnly ?? Tr.T("Vinculado: o valor virá do parâmetro escolhido.");
            }

            if (hint != null && hint.Lines.Count > 0)
            {
                var tips = new List<string>(hint.Lines);
                // the value in SI as the project shows it (the user may work in mm, cm, degrees…)
                string shown = Typed(item);
                if (hint.Unit != null && shown.Length > 0 && item.Cell?.Spec is { } spec
                    && Adapter.RevitSpecs.InProject(_document, spec, shown) is { } inProject)
                {
                    tips.Add(Tr.T("Na unidade do projeto: ") + inProject);
                }

                string? instructions = item.Cell?.Requirement.Facets.Select(f => f.Instructions).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i));
                if (instructions != null) tips.Add(Tr.T("Instrução do .ids: ") + instructions);
                value.ToolTipText = (value.ToolTipText.Length > 0 ? value.ToolTipText + Environment.NewLine : "") + string.Join(Environment.NewLine, tips);
            }

            _rows[item] = row;
            return row;
        }

        /// <summary>
        /// What the line expects (plan, I.16 V3): unit, range, size and pattern of the .ids. The SI unit only where the window
        /// takes the value in SI (a requirement, a length override in metres); a Revit parameter written as is takes the
        /// project units.
        /// </summary>
        private static ValueHint? Hint(FieldItem item)
        {
            if (item.Cell != null)
            {
                return ValueHint.For(item.Cell.DataType ?? item.DataType, item.Cell.Requirement.Values, item.Cell.Positive);
            }

            return item.DataType == null ? null : ValueHint.For(item.DataType, null, si: item.Spec == "length");
        }

        /// <summary>
        /// The typed text as the window keeps it (plan, I.16 V3, as the Fill In Parameters did until the 0.9.5): a value with
        /// its unit in SI ("200 mm" → 0.2), a decimal comma as a point. Only where the value is in SI (<see cref="Hint"/>);
        /// <paramref name="note"/> says the conversion or why the unit was not understood.
        /// </summary>
        private static string ToSi(FieldItem item, string text, out string? note)
        {
            note = null;
            string? dataType = item.Cell?.DataType ?? item.DataType;
            bool si = item.Cell != null || item.Spec == "length";
            if (!si || IfcDataTypes.Classify(dataType) != IfcValueKind.Real || text.Trim().Length == 0) return text;
            string? converted = UnitInput.ToSi(text, dataType, out string? problem);
            if (converted != null)
            {
                note = text.Trim() + " = " + converted + " " + UnitInput.SiUnit(dataType) + Tr.T(" (SI, como o .ids pede)");
                return converted;
            }

            note = problem;
            return text.Trim().Replace(',', '.');
        }

        /// <summary>Unlocks a value the exporter writes, after the warning: the line becomes editable.</summary>
        private void Unlock(FieldItem item)
        {
            if (Visible && MessageBox.Show(this, item.Locked + Environment.NewLine + Environment.NewLine + Tr.T("Informar outro valor?"), FindForm()?.Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            _unlocked.Add(item);
            // after the double click returns: Fill rebuilds the rows of the grid that raised it
            if (IsHandleCreated) BeginInvoke(new Action(Fill));
            else Fill();
        }

        private void ShowSituation(FieldItem item, DataGridViewRow row)
        {
            var (text, status, detail) = FieldService.Situation(item, Typed(item), _view.Entity);
            if (!item.Mixed && item.Cell == null && item.Locked != null && Typed(item).Length == 0)
            {
                (text, status, detail) = (Tr.T("escrito pelo exportador"), null, item.Locked);
            }

            if (_links.TryGetValue(item.Key, out var pending))
            {
                (text, status, detail) = pending.Source != null
                    ? (Tr.T("vinculado (falta Aplicar)"), CellStatus.Manual,
                        Tr.T("Vinculado a \"") + FieldService.LinkText(pending.Source.Name) + "\" "
                        + (pending.Specification != null ? Tr.T("nos elementos da ficha ") + pending.Specification
                            : pending.Entity != null ? Tr.T("em todo ") + pending.Entity : Tr.T("em todos os elementos"))
                        + Tr.T(". Gravado no perfil ao Aplicar."))
                    : (Tr.T("vínculo desfeito (falta Aplicar)"), CellStatus.Manual, Tr.T("O valor volta a ser digitado aqui depois de Aplicar."));
            }
            else if (item.LinkedTo != null)
            {
                detail = Tr.T("Vinculado a \"") + FieldService.LinkText(item.LinkedTo) + "\".\n" + detail;
            }

            // calculated by the exporter and nothing typed: the value cell says so in gray, the situation stays empty (plan,
            // I.25 A2 item 6); the reason stays in the tooltip of the value
            bool calculated = status == CellStatus.Automatic && Typed(item).Length == 0 && !_links.ContainsKey(item.Key);
            if (calculated) _calculated.Add(item);
            else _calculated.Remove(item);
            if (calculated)
            {
                var value = row.Cells[ValueColumn];
                if (detail != null && !value.ToolTipText.Contains(detail)) value.ToolTipText = detail + (value.ToolTipText.Length > 0 ? Environment.NewLine + value.ToolTipText : "");
                text = "";
            }

            var cell = row.Cells[SituationColumn];
            cell.Value = text;
            // the colors of the Pre-validation: "a conferir" orange, "alterado" blue (plan, I.10 F2)
            cell.Style.ForeColor = StatusStyle.ColorOf(status);
            cell.Style.SelectionForeColor = cell.Style.ForeColor;
            cell.ToolTipText = detail ?? "";
        }

        /// <summary>
        /// Why the line cannot be linked; <c>null</c> = it can. A property the .ids ask for (a set of the user, a Pset_ or a
        /// Qto_): not an attribute the exporter takes from Revit, nor a field it does not export (plan, I.10 F3).
        /// </summary>
        private string? LinkBlock(FieldItem item)
        {
            if (_view.Target == null) return Tr.T("nenhum item escolhido");
            if (item.Cell == null || item.Cell.Requirement.Kind != FacetKind.Property || item.Cell.Requirement.PropertySet == null
                || item.Cell.Requirement.Name == null)
            {
                return Tr.T("só propriedades pedidas pelos .ids podem ser vinculadas");
            }

            if (item.NotExported) return Tr.T("o exportador deste Revit não exporta este campo");
            if (item.Cell.Conflict != null) return item.Cell.Conflict;
            // the same rule the reading uses (I.14 R3-03): a link elsewhere would be saved and never read
            if (!item.Cell.AcceptsLink)
            {
                return item.Cell.Origin.Origin == BIMinFormation.Exporter.ValueOrigin.ExporterQuantity
                    ? Tr.T("neste Revit o exportador não lê a quantidade informada: o vínculo não chegaria ao IFC")
                    : Tr.T("o exportador deste Revit não lê um parâmetro para este campo");
            }

            return null;
        }

        /// <summary>The line is linked now (in the model or chosen and not applied).</summary>
        private bool IsLinkedNow(FieldItem item) =>
            _links.TryGetValue(item.Key, out var pending) ? pending.Source != null : item.LinkedTo != null;

        /// <summary>
        /// What the line allows: link (no reason against it), unlink (linked now, in the model or chosen here), and why it cannot
        /// be linked. One rule for the menu and the button (plan, I.15 U4).
        /// </summary>
        private (bool CanLink, bool CanUnlink, string? Why) LinkState(FieldItem? item)
        {
            if (item == null) return (false, false, Tr.T("Escolha uma linha."));
            if (_busy) return (false, false, Tr.T("Aguardando o Revit."));
            string? why = LinkBlock(item);
            return (why == null, IsLinkedNow(item), why);
        }

        private static string LinkTip => Tr.T("Liga este campo a um parâmetro que já existe no Revit; o valor sai de lá ao exportar.");

        /// <summary>The button follows the line chosen: "Vincular...", "Desvincular" or off with the reason in the tooltip.</summary>
        private void UpdateLinkButton()
        {
            if (_link == null) return;
            var state = LinkState(_grid.CurrentRow?.Tag as FieldItem);
            _link.Text = state.CanUnlink ? Tr.T("Desvincular") : Tr.T("Vincular...");
            _link.Enabled = state.CanUnlink || state.CanLink;
            _tips.SetToolTip(_link, UiKit.Wrap(state.CanUnlink ? Tr.T("Desfaz o vínculo desta linha (vale ao Aplicar).")
                : state.Why != null ? state.Why + "\n" + LinkTip : LinkTip));
        }

        private void LinkButtonClick()
        {
            var state = LinkState(_grid.CurrentRow?.Tag as FieldItem);
            if (state.CanUnlink) UnlinkCurrent();
            else if (state.CanLink) LinkCurrent();
        }

        /// <summary>The Revit element whose parameters are offered (several elements: the first one).</summary>
        private Element? LinkTarget => _view.Members != null ? _view.Members.FirstOrDefault()?.Target : _view.Target;

        /// <summary>
        /// "Vincular a um parâmetro do Revit...": the candidates are read from the model through the queue of the window (I.14
        /// R3-01: they were read in the click, outside the API context), and the window opens after the request.
        /// </summary>
        private void LinkCurrent()
        {
            if (!(_grid.CurrentRow?.Tag is FieldItem item) || LinkBlock(item) != null) return;
            var view = _view;
            RunQueued(Tr.T("vincular parâmetro"), () =>
            {
                if (_view != view) return; // another item meanwhile
                var candidates = LinkCandidates(item);
                if (candidates == null) return;
                void Open()
                {
                    if (_view == view && !IsDisposed) ChooseLink(item, candidates);
                }

                if (IsHandleCreated) BeginInvoke(new Action(Open));
                else Open();
            });
        }

        /// <summary>The parameters of the element and of its type that can feed the line, and the sources the plugin calculates (inside the queue).</summary>
        private List<Adapter.LinkCandidate>? LinkCandidates(FieldItem item)
        {
            var target = LinkTarget;
            if (target == null || !target.IsValidObject) return null;
            var requirement = item.Cell!.Requirement;
            var type = _document.GetElement(target.GetTypeId()) as ElementType;
            var candidates = Adapter.RevitLinks.Candidates(target, type, requirement, _context.Exporter);
            if (item.Cell.OnType)
            {
                // a property of the type: the copy goes to the type, so the source is a parameter of the type too (an
                // instance value would put the last element's value on every element of the type)
                return candidates.Where(c => c.OnType).ToList();
            }

            // the sources the plugin calculates
            string? material = Adapter.RevitLinks.MaterialNames(target, type);
            candidates.Add(new Adapter.LinkCandidate
            {
                Name = Core.Profile.ParameterMapping.DerivedMaterial, Value = material ?? "", Compatible = IfcDataTypes.Classify(item.DataType) == IfcValueKind.String,
            });
            double? weight = Adapter.RevitLinks.Weight(target, out _);
            var numeric = IfcDataTypes.Classify(item.Cell.DataType ?? item.DataType);
            candidates.Add(new Adapter.LinkCandidate
            {
                Name = Core.Profile.ParameterMapping.DerivedWeight,
                Value = weight == null ? "" : weight.Value.ToString("0.###") + " kg",
                Compatible = numeric == IfcValueKind.Real,
            });
            return candidates;
        }

        /// <summary>
        /// The entity of the link "by entity": several elements of different entities have none (I.14 R3-07: "IfcCovering,
        /// IfcWall" was saved and never matched).
        /// </summary>
        private string? LinkEntity()
        {
            if (_view.Members == null) return _view.Entity;
            var entities = _view.Members.Select(m => m.Entity).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return entities.Count == 1 ? entities[0] : null;
        }

        /// <summary>The link window (outside the request: nothing is read from the model here).</summary>
        private void ChooseLink(FieldItem item, IReadOnlyList<Adapter.LinkCandidate> candidates)
        {
            var requirement = item.Cell!.Requirement;
            string? specification = requirement.Sources.Select(s => s.Name).FirstOrDefault(n => _view.Specifications.Any(v => v.Name == n));
            string? current = _links.TryGetValue(item.Key, out var pending) ? pending.Source?.Name : item.LinkedTo;
            using var form = new LinkForm(item.Group + " · " + item.Ifc, candidates, specification, LinkEntity(), _view.Entity, current);
            if (form.ShowDialog(this) != DialogResult.OK || form.Chosen == null) return;
            _links[item.Key] = new PendingLink
            {
                PropertySet = requirement.PropertySet!,
                Property = requirement.Name!,
                Source = form.Chosen,
                Entity = form.Entity,
                Specification = form.Specification,
            };
            _typed.Remove(item);
            Log.Info(_view.Entity + ": link " + requirement.PropertySet + "." + requirement.Name + " → " + form.Chosen.Name
                     + " (" + (form.Specification ?? form.Entity ?? "all") + "), pending");
            Fill();
            UpdateCounts();
        }

        private void UnlinkCurrent()
        {
            if (!(_grid.CurrentRow?.Tag is FieldItem item) || !IsLinkedNow(item)) return;
            if (_links.TryGetValue(item.Key, out var pending) && pending.Old == null && item.LinkedTo == null)
            {
                _links.Remove(item.Key); // a link chosen here and not applied: just forgotten
            }
            else
            {
                var requirement = item.Cell!.Requirement;
                _links[item.Key] = new PendingLink
                {
                    PropertySet = requirement.PropertySet!,
                    Property = requirement.Name!,
                    Old = item.Cell.Link,
                };
            }

            Fill();
            UpdateCounts();
        }

        /// <summary>
        /// Saves the links chosen in the profile (one transaction, inside the undo step of Apply) and copies the linked values
        /// to the parameters the exporter reads (<see cref="ExportService.RefreshDerived"/>). Returns how many links changed.
        /// </summary>
        private int ApplyLinks(List<string> failures)
        {
            if (_links.Count == 0) return 0;
            var profile = Core.Profile.ProjectProfile.FromJson(_context.Profile.ToJson());
            void Change(Core.Profile.ProjectProfile p)
            {
                foreach (var link in _links.Values)
                {
                    if (link.Source == null)
                    {
                        var old = link.Old;
                        if (old != null) p.SetLink(old.PropertySet, old.Property, old.Entity, null, specification: old.Specification);
                        continue;
                    }

                    p.SetLink(link.PropertySet, link.Property, link.Entity, link.Source.Name, link.Source.BuiltIn, link.Source.SharedGuid,
                        link.Source.Category, link.Specification);
                }
            }

            Change(profile);
            using (var transaction = new Transaction(_document, Tr.T("BIMinFormation: vínculo")))
            {
                transaction.Start();
                Adapter.ProfileStorage.Save(_document, profile);
                transaction.Commit();
            }

            // the window reads and writes with the new profile from now on: mapping and reader built again from it (I.14 R3-02:
            // the old mapping kept reading the parameter of before, and after undoing a link Apply wrote in the Revit one)
            var fresh = _context.WithProfile(_document, profile);
            _context = fresh;
            ContextChanged?.Invoke(fresh);
            int count = _links.Count;
            _links.Clear();
            try
            {
                ExportService.RefreshDerived(_document, _context);
            }
            catch (Exception ex)
            {
                Log.Error("Links: copy of the values", ex);
                failures.Add(Tr.T("Vínculo gravado, mas os valores não foram copiados: ") + ex.Message);
            }

            Log.Info(_view.Entity + ": " + count + " link(s) saved in the profile");
            return count;
        }

        /// <summary>The classification on screen, to copy with the fields (the Elements); <c>null</c> = the owner has none.</summary>
        internal Func<(string? Entity, string? Predefined)>? OwnerClassification;

        /// <summary>Puts a classification copied in the boxes of the owner (one destination, not written); <c>true</c> = it changed.</summary>
        internal Func<string?, string?, (bool Changed, string? Skipped)>? ShowClassification;

        /// <summary>An element that does not take a classification pasted (a stair run, I.14 R3-10); <c>null</c> = all take it.</summary>
        internal Func<Element, bool>? Unclassifiable;

        /// <summary>Writes a classification copied in several elements (inside the undo step of the paste).</summary>
        internal Func<string?, string?, IReadOnlyList<Element>, (int Written, IReadOnlyList<string> Failures)>? WriteClassification;

        /// <summary>Reads one element again (several destinations, after the classification or the fields that decide).</summary>
        internal Func<Element, FieldView>? ReadOne;

        /// <summary>Text of the item for the messages of copy and paste.</summary>
        private string ItemText => _view.Members != null ? _view.Members.Count + Tr.T(" elementos")
            : _view.Target is { } target ? _view.Entity + " " + target.Name + " [" + target.Id.IdValue() + "]" : _view.Entity;

        /// <summary>
        /// Copy (plan, I.11 F4): the values filled in the item shown go to the clipboard of the plugin (and as text to the
        /// Windows one), with the classification on screen when the owner has one.
        /// </summary>
        internal void CopyFields()
        {
            if (_view.Target == null) return;
            var clip = FieldPaste.Copy(_view, Typed, i => _unlocked.Contains(i), ItemText);
            if (OwnerClassification?.Invoke() is { Entity: { } entity } classification)
            {
                clip.Entity = entity;
                clip.Predefined = string.IsNullOrEmpty(classification.Predefined) ? null : classification.Predefined;
            }

            FieldClipboard.Current = clip;
            try
            {
                Clipboard.SetText(clip.ToText().Length > 0 ? clip.ToText() : " ");
            }
            catch (Exception ex)
            {
                Log.Error("Copy: Windows clipboard", ex);
            }

            Log.Info("Copy: " + clip.Fields.Count + " field(s) of " + clip.Source);
            ShowNotice(clip.Fields.Count + Tr.T(" campo(s) copiado(s) de ") + clip.Source
                       + (clip.HasClassification ? Tr.T(", com a classificação ") + clip.Entity + (clip.Predefined != null ? "/" + clip.Predefined : "") : "") + ".");
        }

        /// <summary>
        /// Paste (plan, I.11 F4) in the item shown: one element takes the values as typed (nothing written before Apply);
        /// several open a summary with Apply inside. <paramref name="special"/>: a box per field.
        /// </summary>
        internal void PasteFields(bool special)
        {
            var clip = FieldClipboard.Current;
            if (clip == null || clip.Fields.Count == 0 && !clip.HasClassification)
            {
                ShowNotice(Tr.T("Nada copiado: use Copiar num item preenchido."));
                return;
            }

            if (_view.Target == null) return;
            if (_view.Members != null) PasteMany(clip, special);
            else PasteOne(clip, special);
        }

        private bool CanClassify(FieldClipboard clip) =>
            clip.HasClassification && (_view.Members != null ? WriteClassification != null : ShowClassification != null);

        /// <summary>The summary rows of one destination.</summary>
        private List<PasteForm.Row> RowsOf(FieldClipboard clip, IReadOnlyList<PasteLine> lines)
        {
            var rows = new List<PasteForm.Row>();
            if (CanClassify(clip))
            {
                rows.Add(new PasteForm.Row
                {
                    Key = PasteForm.ClassificationKey,
                    Field = Tr.T("Classificação (entidade e tipo predefinido)"),
                    Value = clip.Entity + (clip.Predefined != null ? "/" + clip.Predefined : ""),
                    Where = Tr.T("colada"),
                });
            }

            bool changes = Changes(clip, new[] { lines });
            foreach (var line in lines)
            {
                // a field the classification or the identity pasted may bring (Tipo_Placa of the Drywall): it can be chosen and
                // is checked again after them (I.14 R3-06)
                bool later = changes && line.Missing;
                rows.Add(new PasteForm.Row
                {
                    Key = line.Field.Key,
                    Field = line.Field.Group + " · " + line.Field.Ifc,
                    Value = line.Field.Logical ? Shown(line.Field.Value) : line.Field.Value,
                    Where = line.Outcome == PasteOutcome.Pasted ? Tr.T("colado") : line.Outcome == PasteOutcome.Same ? Tr.T("igual")
                        : later ? Tr.T("depois da identidade/classificação") : Tr.T("pulado"),
                    Reason = later ? Tr.T("conferido depois de colar a identidade ou a classificação (agora: ") + line.Reason + ")" : line.Reason ?? "",
                    // Name and Tag: unchecked; a field locked here: no box
                    Checkable = line.Outcome != PasteOutcome.Skipped || later || line.Field.Identifies && line.Item != null && Locks(line.Item) == null,
                    Checked = !line.Field.Identifies,
                });
            }

            return rows;
        }

        /// <summary>
        /// The paste may change the destinations before the other fields: a classification, or a field that decides a
        /// specification (identity, condition) pasted in some destination.
        /// </summary>
        private bool Changes(FieldClipboard clip, IEnumerable<IEnumerable<PasteLine>> plans) =>
            CanClassify(clip) || plans.Any(p => p.Any(l => l.Outcome == PasteOutcome.Pasted && l.Item!.Decides));

        /// <summary>Why a line of this item cannot take a paste (the same lock the line is drawn with); <c>null</c> = it can.</summary>
        private string? Locks(FieldItem item) =>
            item.ReadOnly ?? (item.Locked != null && !_unlocked.Contains(item) ? item.Locked : null) ?? (FieldPaste.IsLinked(item) ? Tr.T("vinculado") : null);

        /// <summary>One destination: the fields that decide a specification first (the plan follows them), then the others.</summary>
        private void PasteOne(FieldClipboard clip, bool special)
        {
            HashSet<string>? chosen = null;
            if (special)
            {
                var preview = FieldPaste.Plan(_view, clip, Typed, i => _unlocked.Contains(i), names: true);
                using var form = new PasteForm(Tr.T("Colar especial"), Tr.T("Copiado de ") + clip.Source + Tr.T(". Escolha o que colar em ") + ItemText
                                                                     + Tr.T(". Os valores entram como digitados; nada é gravado antes de Aplicar."),
                    RowsOf(clip, preview), true, Tr.T("Colar"));
                if (form.ShowDialog(this) != DialogResult.OK) return;
                chosen = form.Chosen;
            }

            RunQueued(Tr.T("colar"), () =>
            {
                bool names = chosen != null;
                bool Wanted(PasteLine l) => chosen == null || chosen.Contains(l.Field.Key);
                bool replan = false;
                string? classification = null;
                if (CanClassify(clip) && (chosen == null || chosen.Contains(PasteForm.ClassificationKey)))
                {
                    (replan, classification) = ShowClassification!(clip.Entity, clip.Predefined);
                }

                // identity and conditions first: the fields they bring (Tipo_Placa of the Drywall) are pasted next
                var first = FieldPaste.Plan(_view, clip, Typed, i => _unlocked.Contains(i), names)
                    .Where(l => Wanted(l) && l.Outcome == PasteOutcome.Pasted && l.Item!.Decides).ToList();
                foreach (var line in first) _typed[line.Item!] = line.Field.Value;
                if ((replan || first.Count > 0) && Replan != null) ReplanNow();

                var lines = FieldPaste.Plan(_view, clip, Typed, i => _unlocked.Contains(i), names).Where(Wanted).ToList();
                foreach (var line in lines.Where(l => l.Outcome == PasteOutcome.Pasted)) _typed[line.Item!] = line.Field.Value;
                // the decisive ones typed above read "same" now: they were pasted
                foreach (var line in lines.Where(l => first.Any(f => f.Field.Key == l.Field.Key))) line.Outcome = PasteOutcome.Pasted;
                Fill();
                Log.Info("Paste in " + ItemText + ": " + FieldPaste.Summary(lines));
                string skipped = FieldPaste.Skipped(lines);
                if (classification != null) skipped = classification + (skipped.Length > 0 ? "\n" + skipped : "");
                ShowNotice(FieldPaste.Summary(lines) + Tr.T(" de ") + clip.Source + (classification != null ? "; " + classification : "")
                           + Tr.T(". Confira e clique em Aplicar."),
                    skipped.Length > 0 ? Tr.T("Ver pulados") : null,
                    skipped.Length > 0 ? () => MessageBox.Show(this, skipped, FindForm()?.Text, MessageBoxButtons.OK, MessageBoxIcon.Information) : null);
            });
        }

        /// <summary>
        /// Several destinations (or a type node): a summary (field, value, "em 37 de 40", why skipped) with Apply inside, which
        /// writes in each element only what fits it, in one undo step.
        /// </summary>
        private void PasteMany(FieldClipboard clip, bool special)
        {
            var members = _view.Members!;
            var plans = members.Select(m => FieldPaste.Plan(m, clip, i => i.Initial, _ => false, names: special)).ToList();
            var rows = new List<PasteForm.Row>();
            if (CanClassify(clip))
            {
                // stair runs take only a code: left out and said here (I.14 R3-10)
                int runs = Unclassifiable == null ? 0 : members.Count(m => m.Target != null && Unclassifiable(m.Target));
                // the ones already of this classification are counted as equal, as the fields are (usage test of 14/12/2026)
                int same = members.Count(m => m.Target != null && (Unclassifiable == null || !Unclassifiable(m.Target)) && SameClassification(m, clip));
                rows.Add(new PasteForm.Row
                {
                    Key = PasteForm.ClassificationKey,
                    Field = Tr.T("Classificação (entidade e tipo predefinido)"),
                    Value = clip.Entity + (clip.Predefined != null ? "/" + clip.Predefined : ""),
                    Where = Tr.T("em ") + (members.Count - runs - same) + Tr.T(" de ") + members.Count + (same > 0 ? " (" + same + Tr.T(" igual(is)") + ")" : ""),
                    Reason = runs > 0 ? Tr.T("lance de escada: só o código") + " (" + runs + ")" : "",
                    Checkable = runs < members.Count,
                });
            }

            bool changes = Changes(clip, plans);
            foreach (var field in clip.Fields)
            {
                var lines = plans.Select(p => p.First(l => l.Field == field)).ToList();
                int pasted = lines.Count(l => l.Outcome == PasteOutcome.Pasted), same = lines.Count(l => l.Outcome == PasteOutcome.Same);
                // missing now in some destination, which the classification or the identity pasted may bring (I.14 R3-06):
                // chosen and checked again in each element after them
                int later = changes ? lines.Count(l => l.Missing) : 0;
                rows.Add(new PasteForm.Row
                {
                    Key = field.Key,
                    Field = field.Group + " · " + field.Ifc,
                    Value = field.Logical ? Shown(field.Value) : field.Value,
                    Where = Tr.T("em ") + pasted + Tr.T(" de ") + members.Count + (same > 0 ? " (" + same + Tr.T(" igual(is)") + ")" : "")
                            + (later > 0 ? Tr.T(", mais ") + later + Tr.T(" depois da identidade/classificação") : ""),
                    Reason = string.Join("; ", lines.Where(l => l.Outcome == PasteOutcome.Skipped).GroupBy(l => l.Reason)
                        .Select(g => g.Key + (g.Count() < members.Count ? " (" + g.Count() + ")" : ""))),
                    Checkable = pasted > 0 || later > 0 || lines.Any(l => l.Item != null && l.Item.Decides),
                    Checked = !field.Identifies,
                });
            }

            using var form = new PasteForm(special ? Tr.T("Colar especial") : Tr.T("Colar"),
                Tr.T("Copiado de ") + clip.Source + ". " + members.Count + Tr.T(" destinos: cada um recebe só o que existe nele e não está travado. ")
                + Tr.T("Os campos que dependem da ficha colada (identidade) são conferidos de novo ao gravar. Um Ctrl+Z desfaz tudo."),
                rows, special, Tr.T("Aplicar"));
            if (form.ShowDialog(this) != DialogResult.OK) return;
            if (members.Count > 500 && MessageBox.Show(this, members.Count + Tr.T(" elementos vão receber os valores. Continuar?"), FindForm()?.Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            var chosen = form.Chosen;
            RunQueued(Tr.T("colar"), () => WriteMany(clip, chosen, special));
        }

        /// <summary>
        /// The element is already of the classification copied, as this window reads it (entity, and the predefined type
        /// when one was copied): nothing to write (usage test of 14/12/2026: three doors already IfcDoor/DOOR were rewritten).
        /// </summary>
        private static bool SameClassification(FieldView member, FieldClipboard clip) =>
            clip.Entity != null && string.Equals(member.Entity, clip.Entity, StringComparison.OrdinalIgnoreCase)
            && (clip.Predefined == null || string.Equals(member.Row?.State?.PredefinedType, clip.Predefined, StringComparison.OrdinalIgnoreCase));

        /// <summary>Writes a paste in several elements: classification, then the fields that decide, then the others; one undo step.</summary>
        private void WriteMany(FieldClipboard clip, ISet<string> chosen, bool names)
        {
            var targets = _view.Members!.Select(m => m.Target).Where(t => t != null && t.IsValidObject).Cast<Element>().ToList();
            FieldView Shown(Element t) => _view.Members!.First(m => m.Target == t);
            Func<Element, FieldView> read = ReadOne ?? Shown;
            var failures = new List<string>();
            int written = 0;
            var form = FindForm();
            if (form != null) form.Cursor = Cursors.WaitCursor;
            try
            {
                using var group = new TransactionGroup(_document, Tr.T("BIMinFormation: colar"));
                group.Start();
                if (CanClassify(clip) && chosen.Contains(PasteForm.ClassificationKey))
                {
                    var differ = targets.Where(t => !_view.Members!.Any(m => m.Target == t && SameClassification(m, clip))).ToList();
                    (int Written, IReadOnlyList<string> Failures) own = differ.Count == 0
                        ? (0, Array.Empty<string>())
                        : WriteClassification!(clip.Entity, clip.Predefined, differ);
                    written += own.Written;
                    failures.AddRange(own.Failures);
                }

                // read again only after something was written (Neon OPT-03): the views of the window are the model as it is
                bool changed = written > 0;
                var views = targets.Select(t => changed ? read(t) : Shown(t)).ToList();

                // the fields that decide first, all the elements in one batch; the elements read again; then the others, in one
                // batch (I.14 P5: one write per element and per pass, up to 2 × N transactions)
                int pasted = 0, skipped = 0;
                IReadOnlyDictionary<FieldItem, string> Values(FieldView view, bool decides) =>
                    FieldPaste.Plan(view, clip, i => i.Initial, _ => false, names)
                        .Where(l => chosen.Contains(l.Field.Key) && l.Outcome == PasteOutcome.Pasted && l.Item!.Decides == decides)
                        .ToDictionary(l => l.Item!, l => l.Field.Value);
                var first = views.Select(v => (View: v, Values: Values(v, true))).Where(w => w.Values.Count > 0).ToList();
                if (first.Count > 0)
                {
                    var (count, problems) = FieldService.ApplyMany(_document, _context, first, _parametersFile, Tr.T("colar"));
                    written += count;
                    pasted += first.Sum(w => w.Values.Count);
                    failures.AddRange(problems);
                    changed |= count > 0;
                }

                var second = new List<(FieldView View, IReadOnlyDictionary<FieldItem, string> Values)>();
                for (int i = 0; i < targets.Count; i++)
                {
                    // read after the classification and the fields that decide: the fields they bring are there now (R3-06);
                    // the same view when nothing was written; one plan per element
                    var view = changed ? read(targets[i]) : views[i];
                    var plan = FieldPaste.Plan(view, clip, item => item.Initial, _ => false, names);
                    skipped += plan.Count(l => chosen.Contains(l.Field.Key) && l.Outcome == PasteOutcome.Skipped);
                    var values = plan.Where(l => chosen.Contains(l.Field.Key) && l.Outcome == PasteOutcome.Pasted && !l.Item!.Decides)
                        .ToDictionary(l => l.Item!, l => l.Field.Value);
                    if (values.Count > 0) second.Add((view, values));
                }

                if (second.Count > 0)
                {
                    var (count, problems) = FieldService.ApplyMany(_document, _context, second, _parametersFile, Tr.T("colar"));
                    written += count;
                    pasted += second.Sum(w => w.Values.Count);
                    failures.AddRange(problems);
                }

                if (written > 0) group.Assimilate();
                else group.RollBack();
                Log.Info("Paste in " + targets.Count + " elements: " + pasted + " pasted, " + written + " written, " + skipped + " skipped, " + failures.Count + " failures");
                LastFailures = failures;
                if (written > 0 && Applied != null) Applied(this, EventArgs.Empty);
                _footer.Text = written + Tr.T(" valor(es) gravado(s) em ") + targets.Count + Tr.T(" elementos")
                               + (skipped > 0 ? ", " + skipped + Tr.T(" pulado(s)") : "") + ". " + Tr.T("O modelo não foi salvo.");
                _footer.ForeColor = UiKit.Muted;
                _footerApplied = true;
                if (failures.Count > 0 && Visible)
                {
                    MessageBox.Show(this, string.Join("\n", failures.Take(12)), form?.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex) when (Visible)
            {
                Log.Error("Paste", ex);
                MessageBox.Show(this, ex.Message, form?.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (form != null) form.Cursor = Cursors.Default;
            }
        }

        /// <summary>Writes what changed and reads the entity again.</summary>
        internal void Apply()
        {
            if (_view.Target == null) return;
            var typed = _view.Items.ToDictionary(i => i, Typed);
            // what the window received in each line touched (user report of 09/12/2026: values not written, "0 changed")
            Log.Info(_view.Entity + ": typed " + _typed.Count + " line(s)" + string.Concat(_typed.Where(p => Lines(p.Value) != Lines(p.Key.Value))
                .Take(20).Select(p => "; " + p.Key.Group + "." + p.Key.Ifc + " = '" + p.Value + "' (model '" + p.Key.Value + "'"
                                      + (p.Key.ReadOnly != null ? ", read-only" : "") + (_view.Items.Contains(p.Key) ? "" : ", not in view") + ")")));
            var form = FindForm();
            if (form != null) form.Cursor = Cursors.WaitCursor;
            try
            {
                var failures = new List<string>();
                int written = 0;
                var view = _view;
                // the classification of the owner and the fields: one undo step (report of 10/12/2026)
                using var group = new TransactionGroup(_document, Tr.T("BIMinFormation: ") + _view.Entity);
                group.Start();
                if (OwnerApply != null)
                {
                    var own = OwnerApply();
                    written += own.Written;
                    failures.AddRange(own.Failures);
                    if (own.Written > 0)
                    {
                        // the entity or predefined type changed: the fields are read again and what was typed goes to the same
                        // lines (report of 10/12/2026: an identity chosen in the same Apply used the predefined type of before)
                        view = _rebuild(_view);
                        var byKey = TypedByKey();
                        // read from the model, the plan lost the specification chosen in a line (identity, condition)
                        if (Replan != null) view = Replan(view, byKey) ?? view;
                        typed = view.Items.ToDictionary(i => i, i => byKey.TryGetValue(i.Key, out string? text) ? text : i.Initial);
                    }
                }

                // the links chosen (plan, I.10 F3): the profile first, then the fields are read again (the linked lines leave)
                int links = ApplyLinks(failures);
                if (links > 0)
                {
                    written += links;
                    var byKey = TypedByKey();
                    view = _rebuild(view);
                    if (Replan != null) view = Replan(view, byKey) ?? view;
                    typed = view.Items.ToDictionary(i => i, i => i.ReadOnly == null && byKey.TryGetValue(i.Key, out string? text) ? text : i.Initial);
                }

                var stats = new FieldService.ApplyStats();
                var fields = FieldService.Apply(_document, _context, view, typed, _parametersFile, stats);
                written += fields.Written;
                failures.AddRange(fields.Failures);

                // the other items typed and not applied (plan I.30 F1): each one read again and written in the same undo step
                int others = _stash.Count;
                foreach (var kept in _stash.Values.ToList())
                {
                    try
                    {
                        var other = kept.Read() ?? throw new InvalidOperationException(Tr.T("o item não existe mais"));
                        if (Replan != null) other = Replan(other, kept.ByKey) ?? other;
                        var values = other.Items.ToDictionary(i => i, i => i.ReadOnly == null && kept.ByKey.TryGetValue(i.Key, out string? text) ? text : i.Initial);
                        var result = FieldService.Apply(_document, _context, other, values, _parametersFile, stats);
                        written += result.Written;
                        failures.AddRange(result.Failures.Select(f => DefaultTitle(other) + ": " + f));
                    }
                    catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.InvalidObjectException || ex is InvalidOperationException)
                    {
                        // the element was deleted while its values waited
                        failures.Add(DefaultTitle(kept.View) + ": " + ex.Message);
                    }
                }

                _stash.Clear();
                if (others > 0) StashChanged?.Invoke();
                if (written > 0) group.Assimilate();
                else group.RollBack();
                Log.Info(_view.Entity + ": " + written + " written, " + failures.Count + " failures");
                LastFailures = failures;
                // something written: the owner reads the model again and shows the item (one rebuild of the panel, not two;
                // report of 10/12/2026: the second one erased the "N value(s) written" of the footer). Nothing written: the
                // model did not change and the panel stays as it is, with everything typed (I.13 R2-04: a refused value
                // erased what was typed). Written with failures: what failed stays typed, to be corrected.
                if (written > 0)
                {
                    if (failures.Count > 0) _keepAfterApply = TypedByKey();
                    _noStash = true;
                    try
                    {
                        if (Applied != null) Applied(this, EventArgs.Empty);
                        else Show(_rebuild(_view), _extra);
                    }
                    finally
                    {
                        _keepAfterApply = null;
                        _noStash = false;
                    }
                }

                _footer.Text = (written == 0 && failures.Count == 0 ? Tr.T("Nada a gravar. ")
                                  : stats.Cleared > 0 ? (written - stats.Cleared) + Tr.T(" valor(es) gravado(s), ") + stats.Cleared + Tr.T(" apagado(s). ")
                                  : written + Tr.T(" valor(es) gravado(s). "))
                               + Tr.T("O modelo não foi salvo.");
                _footer.ForeColor = UiKit.Muted;
                _footerApplied = true;
                if (failures.Count > 0 && Visible)
                {
                    MessageBox.Show(this, string.Join("\n", failures.Take(12)), form?.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex) when (Visible)
            {
                Log.Error(_view.Entity + ": apply", ex);
                MessageBox.Show(this, ex.Message, form?.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (form != null) form.Cursor = Cursors.Default;
            }
        }
    }
}
