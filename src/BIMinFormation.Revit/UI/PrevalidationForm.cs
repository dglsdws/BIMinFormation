using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMinFormation.Core.Prevalidation;
using BIMinFormation.Revit.Adapter;
using BIMinFormation.Revit.Commands;
using BIMinFormation.Revit.Services;
using Color = System.Drawing.Color;
using Panel = System.Windows.Forms.Panel;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Pre-validation: the specifications checked on the model, before exporting. On the left, each specification with the
    /// elements that pass, fail and are to check (what only the IFC confirms: quantities, material, what the exporter
    /// calculates); on the right, the elements of the specification with the reason. The selection follows Revit both ways.
    /// </summary>
    internal sealed class PrevalidationForm : SyncedForm
    {
        private const string OrphanRow = "\u0001orfaos";

        public static PrevalidationForm? Current { get; private set; }

        private readonly DataGridView _specs = UiKit.Grid();
        private readonly DataGridView _elements = UiKit.Grid();
        /// <summary>
        /// The top (plan, I.25 A3): "N de M fichas" and the specifications by their worst situation, in color; the whole
        /// summary (checks, identity without specification, IFC check) in the tooltip.
        /// </summary>
        private readonly Label _count = new Label { AutoSize = true, Padding = UiKit.Px(0, 5, 12, 0) };
        private readonly Label _failCount = new Label { AutoSize = true, Padding = UiKit.Px(0, 5, 8, 0) };
        private readonly Label _checkCount = new Label { AutoSize = true, Padding = UiKit.Px(0, 5, 8, 0) };
        private readonly Label _okCount = new Label { AutoSize = true, Padding = UiKit.Px(0, 5, 16, 0) };
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 20000 };
        private readonly System.Windows.Forms.TextBox _search = UiKit.SearchBox(200);
        private string _summary = "";

        /// <summary>The window colors the active view ("Colorir a vista" of the footer).</summary>
        private bool _coloring;
        private readonly Button _colorButton;
        // element detail: every requirement, with scrolling (the list of a specification goes over 30 lines)
        private readonly RichTextBox _detail = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            DetectUrls = false,
            BackColor = SystemColors.Window,
        };

        /// <summary>Detail text (tests).</summary>
        internal string DetailText => _detail.Text;
        private readonly CheckBox _onlyWithElements = new CheckBox { Text = Tr.T("Só com elementos"), AutoSize = true, Checked = true, Margin = UiKit.Px(0, 4, 12, 0) };
        private readonly Adapter.ViewColors _colors = new Adapter.ViewColors();

        /// <summary>Colors applied by the window (tests).</summary>
        internal Adapter.ViewColors ViewColors => _colors;
        private readonly Label _footer = new Label();
        private readonly Button _back;
        private PrevalidationResult _result;
        private string? _multistory; // stairs the exporter repeats per level, runs it writes twice (ExportService)

        private static string? Warnings(Document document)
        {
            var all = new[] { ExportService.MultistoryWarning(document), ExportService.RunsWarning(document) }.Where(w => w != null).ToList();
            return all.Count == 0 ? null : string.Join(" ", all);
        }
        private Dictionary<string, ElementInfo> _infos = new Dictionary<string, ElementInfo>();
        private readonly string _project;
        private bool _filling;

        /// <summary>
        /// The fields of the elements chosen in the list, filled here (plan I.30 F2b: "vejo item com falha, já preencho"): the
        /// same panel as the Data window, with the "Pending" filter; Apply writes and the check runs again on the model.
        /// </summary>
        private readonly FieldsPanel _fields;

        /// <summary>The fields panel (tests).</summary>
        internal FieldsPanel Fields => _fields;

        /// <summary>The rows (element ids) whose fields the panel shows.</summary>
        private List<string> _shownTags = new List<string>();

        /// <summary>The predefined type a specification asks and the elements shown lack (plan I.30 B3, user feedback).</summary>
        private readonly FlowLayoutPanel _predefinedRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Visible = false, Padding = UiKit.Px(0, 4, 0, 2),
        };

        private readonly System.Windows.Forms.ComboBox _predefinedBox = new System.Windows.Forms.ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(240), Margin = UiKit.Px(0, 3, 0, 2) };

        /// <summary>The entity the box lists the predefined types of, and the rows it was filled for.</summary>
        private string? _boxEntity;
        private string _boxRows = "";
        private bool _boxLoading;

        /// <summary>The box is shown (not the Visible of the control: false while the window is not shown, as in the tests).</summary>
        private bool _boxShown;

        /// <summary>The predefined type box is shown (tests).</summary>
        internal bool PredefinedShown => _boxShown;

        /// <summary>Chooses a predefined type in the box, as the user does (tests).</summary>
        internal void ChoosePredefined(string value) => _predefinedBox.SelectedItem = value;

        /// <summary>The "Pending" filter is set once, when the panel first shows fields; then it is the user's.</summary>
        private bool _filterSet;

        internal int SpecRowCount => _specs.Rows.Count;
        internal int ElementRowCount => _elements.Rows.Count;
        internal string SummaryText => _summary;

        public PrevalidationForm(UIApplication application, Document document, RevitQueue queue, PluginContext context, PrevalidationResult result)
            : base(application, document, queue, context)
        {
            _result = result;
            _multistory = Warnings(document);
            _project = document.Title;
            UiKit.Setup(this, Tr.T("BIMinFormation — Pré-validação — ") + Document.Title, new Size(1200, 820));
            StartPosition = FormStartPosition.CenterScreen;

            // three columns (plan, I.25 A3): the specification, how many elements, and the worst situation, with the numbers
            // of each situation in its tooltip
            _specs.Columns.Add(UiKit.TextColumn(Tr.T("Ficha"), 64, false));
            _specs.Columns.Add(UiKit.TextColumn(Tr.T("Elementos"), 14, false));
            _specs.Columns.Add(UiKit.TextColumn(Tr.T("Situação"), 22, false));
            _specs.MultiSelect = false;
            _specs.Columns[2].ToolTipText = Tr.T("A pior situação da ficha. A conferir: só o IFC confirma (material, Pset padrão vazio, classificação, atributos que o exportador preenche).");
            _elements.Columns.Add(UiKit.TextColumn(Tr.T("Elemento"), 46, false));
            _elements.Columns.Add(UiKit.TextColumn(Tr.T("Situação"), 16, false));
            _elements.Columns.Add(UiKit.TextColumn(Tr.T("Motivo"), 38, false));

            // tabs → filters and search → content → footer (plan, I.25)
            var top = UiKit.FilterBar();
            top.Controls.Add(_count);
            top.Controls.Add(_failCount);
            top.Controls.Add(_checkCount);
            top.Controls.Add(_okCount);
            top.Controls.Add(_onlyWithElements);
            top.Controls.Add(_search);
            _tips.SetToolTip(_search, UiKit.Wrap(Tr.T("Filtra as fichas pelo nome.")));
            var searchDelay = new System.Windows.Forms.Timer { Interval = 300 };
            Disposed += (s, e) => { searchDelay.Dispose(); _tips.Dispose(); };
            searchDelay.Tick += (s, e) => { searchDelay.Stop(); FillSpecs(); };
            _search.TextChanged += (s, e) => { searchDelay.Stop(); searchDelay.Start(); };
            var pane = UiKit.Button(Tr.T("Painel"), (s, e) => Queue.Enqueue(Tr.T("painel de conformidade"), app =>
            {
                bool shown = PaneController.Toggle(app);
                _footer.Text = shown ? Tr.T("Painel de conformidade aberto ao lado da vista.") : Tr.T("Painel de conformidade fechado.");
            }), 80);
            _tips.SetToolTip(pane, UiKit.Wrap(Tr.T("Mostra ou esconde o painel de conformidade ao lado da vista (atualiza enquanto você modela).")));
            _colorButton = UiKit.Button(Tr.T("Colorir a vista"), (s, e) =>
            {
                bool on = !_coloring;
                Queue.Enqueue(on ? Tr.T("colorir a vista") : Tr.T("limpar as cores"), app =>
                {
                    _coloring = on && UpdateColors(app, true);
                    if (!on) UpdateColors(app, false);
                    ShowColoring();
                });
            }, 120);
            _tips.SetToolTip(_colorButton, UiKit.Wrap(Tr.T("Colore a vista ativa: vermelho falha, laranja a conferir, verde ok. As cores saem ao fechar a janela.")));

            // the fields of the elements chosen, filled here (plan I.30 F2b)
            string parametersFile = string.IsNullOrEmpty(context.Profile.ParametersFile) ? ParameterWriter.DefaultParametersFile : context.Profile.ParametersFile!;
            _fields = new FieldsPanel(document, context, parametersFile, view => PanelView(_shownTags) ?? view,
                Tr.T("Grava nos parâmetros do elemento ou do tipo que o exportador lê."));
            _fields.Runner = Run;
            // values typed in one element wait while another is shown: one Apply writes all (plan I.30 F1)
            _fields.ItemReader = () =>
            {
                var tags = _shownTags.ToList();
                return () => PanelView(tags);
            };
            _fields.ContextChanged = changed => Context = changed;
            // the header is written before the box decides to show: the rule of the box, not its visibility
            _fields.EntityHint = view => view.EntityMismatch || view.Target is ElementType
                                         || (view.Members?.Select(m => m.Entity).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 1) > 1
                ? Tr.T("A entidade se escolhe em Dados: Abrir em Dados.")
                : Tr.T("Escolha o tipo predefinido acima.");
            // the predefined type a specification asks, chosen here too (user feedback of 16/12/2026: "não dá pra preencher
            // pelo pré-validação nesse caso"): the box shows only when it is missing; Apply writes it as the Elements do
            _fields.Replan = (view, typed) => ElementService.Replan(Document, Context, view, typed,
                _boxShown ? _boxEntity : null, _boxShown ? ChosenPredefined() : null);
            _fields.OwnerChanges = PredefinedChanged;
            _fields.OwnerApply = ApplyPredefined;
            _fields.Filled += ShowPredefinedRow;
            _predefinedBox.SelectedIndexChanged += (s, e) =>
            {
                if (!_boxLoading) _fields.RequestReplan();
            };
            _predefinedRow.Controls.Add(new Label { Text = Tr.T("Tipo predefinido"), AutoSize = true, ForeColor = UiKit.Pending, Margin = UiKit.Px(12, 7, 8, 2) });
            _predefinedRow.Controls.Add(_predefinedBox);
            // written: the check runs again on the model (what the IFC check said is from before the change)
            _fields.Applied += (s, e) => RequestRebuild();

            // elements on top, the detail in the middle, the fields below, with draggable splitters
            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = ClientSize.Height };
            right.SplitterDistance = ClientSize.Height * 30 / 100;
            right.Panel1MinSize = UiKit.Px(80);
            right.Panel2MinSize = UiKit.Px(160);
            right.Panel1.Controls.Add(_elements);
            var lower = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = ClientSize.Height * 70 / 100 };
            lower.SplitterDistance = lower.Height * 30 / 100;
            lower.Panel1MinSize = UiKit.Px(60);
            lower.Panel2MinSize = UiKit.Px(100);
            lower.Panel1.Padding = UiKit.Px(6, 4, 2, 2);
            lower.Panel1.BackColor = SystemColors.Window;
            lower.Panel1.Controls.Add(_detail);
            lower.Panel2.Controls.Add(_fields);
            lower.Panel2.Controls.Add(_predefinedRow);
            right.Panel2.Controls.Add(lower);
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, Width = ClientSize.Width };
            split.SplitterDistance = ClientSize.Width * 42 / 100;
            split.Panel1MinSize = UiKit.Px(300);
            split.Panel2MinSize = UiKit.Px(380);
            split.Panel1.Controls.Add(_specs);
            split.Panel2.Controls.Add(right);

            // the window follows the model changes by itself; after an IFC check, this goes back to the model-only result
            _back = UiKit.Button(Tr.T("Voltar ao modelo"), (s, e) => RequestRebuild(), 130);
            _back.Visible = false;
            var probe = UiKit.PrimaryButton(Tr.T("Conferir no IFC"), (s, e) => RequestProbe(), 130);
            // every element that fails the specification goes to the Data window, not only the one chosen (plan I.30 F2a)
            var toData = UiKit.Button(Tr.T("Abrir em Dados"), (s, e) => OpenInData(), 120);
            _tips.SetToolTip(toData, UiKit.Wrap(Tr.T("Abre a janela Dados nos Elementos com os elementos que falham na ficha escolhida (ou os escolhidos ")
                                             + Tr.T("na lista, quando são vários), no filtro Pendentes.")));
            _tips.SetToolTip(probe, UiKit.Wrap(Tr.T("Exporta um IFC temporário, como o botão Exportar, e avalia as fichas nele: o que está a conferir ")
                                            + Tr.T("vira passa ou falha. O modelo não muda. Em modelos grandes leva o tempo de uma exportação.")));
            // outputs in a menu: pending items, BCF, report and specification table for the BEP
            var menu = new ContextMenuStrip();
            menu.Items.Add(Tr.T("Pendências (CSV)..."), null, (s, e) => Save("csv"));
            menu.Items.Add(Tr.T("Falhas em BCF..."), null, (s, e) => Save("bcf"));
            menu.Items.Add(Tr.T("Relatório para o contratante..."), null, (s, e) => Save("html"));
            menu.Items.Add(Tr.T("Quadro de fichas para o BEP (CSV)..."), null, (s, e) => Save("bep"));
            Button? save = null;
            save = UiKit.Button(Tr.T("Salvar ▾"), (s, e) => menu.Show(save!, new System.Drawing.Point(0, save!.Height)), 100);
            var close = UiKit.Button(Tr.T("Fechar"), (s, e) => Close());
            Controls.Add(split);
            Controls.Add(top);
            // the main action at the right end (plan, I.25 A3)
            Controls.Add(UiKit.Footer(_footer, pane, _colorButton, save, toData, _back, close, probe));
            CancelButton = close;

            _onlyWithElements.CheckedChanged += (s, e) => FillSpecs();
            // the colors are saved in the view: when the window closes, the original appearance comes back
            FormClosed += (s, e) =>
            {
                if (_colors.IsActive && !DocumentClosed) Queue.Enqueue(Tr.T("limpar as cores"), app => UpdateColors(app, false));
            };
            _specs.SelectionChanged += (s, e) =>
            {
                if (!_filling) FillElements();
            };
            _elements.SelectionChanged += (s, e) =>
            {
                if (_filling) return;
                ShowDetail();
                ShowFields(false);
                SendSelection();
            };
            // values typed and not applied: one question when closing (as the Data window)
            FormClosing += (s, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing || !Visible || DocumentClosed || !_fields.HasChanges) return;
                if (MessageBox.Show(this, Tr.T("Há valores digitados e não aplicados. Fechar e descartá-los?"), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                }
            };
            _elements.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0) ShowInRevit();
            };
            FormClosed += (s, e) => Current = null;
            Current = this;
            _infos = PrevalidationService.Infos(document);
            FillSpecs();
        }

        /// <summary>
        /// The elements to open in the Data window (plan I.30 F2a): the ones chosen in the list when they are several,
        /// otherwise every element that fails the specification chosen (or is to check, when none fails).
        /// </summary>
        internal List<ElementId> ToOpenInData()
        {
            var chosen = _elements.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as string).Where(Listed).Select(t => t!).ToList();
            IEnumerable<string> tags = chosen;
            if (chosen.Count < 2)
            {
                string? spec = _specs.SelectedRows.Count > 0 ? _specs.SelectedRows[0].Tag as string : null;
                if (spec == OrphanRow) tags = _result.Orphans.Select(o => o.Element.Id);
                else if (spec != null && _result.Specifications.FirstOrDefault(s => s.Specification.Name == spec) is { } check)
                {
                    var failing = check.Elements.Where(e => e.Status == CheckStatus.Fail).ToList();
                    if (failing.Count == 0) failing = check.Elements.Where(e => e.Status == CheckStatus.Unknown && !e.OkInModel).ToList();
                    tags = failing.Count > 0 ? failing.Select(e => e.Element.Id) : chosen;
                }
            }

            return tags.Where(Listed).SelectMany(t => Adapter.ModelReader.SelectableIds(Document, t)).Distinct().ToList();
        }

        private static bool Listed(string? tag) => !string.IsNullOrEmpty(tag) && char.IsDigit(tag![0]);

        private void OpenInData()
        {
            var ids = ToOpenInData();
            if (ids.Count == 0)
            {
                _footer.Text = Tr.T("Nenhum elemento falha nesta ficha.");
                return;
            }

            Queue.Enqueue(Tr.T("abrir em Dados"), app => DataWindow.OpenElements(app, Document, Context, ids));
        }

        /// <summary>
        /// The fields of these rows (an element, a Revit type, several of them merged); <c>null</c> when none is filled here
        /// (levels, spaces and the project are in the Data window).
        /// </summary>
        private FieldView? PanelView(IReadOnlyList<string> tags)
        {
            var views = new List<FieldView>();
            foreach (var tag in tags)
            {
                try
                {
                    var element = Document.GetElement(Adapter.ModelReader.ElementIdOf(tag));
                    if (element == null || !element.IsValidObject || element is Level || element is SpatialElement || element is ProjectInfo) continue;
                    var view = element is ElementType type ? ElementService.TypeView(Document, Context, type) : ElementService.View(Document, Context, element);
                    if (view != null) views.Add(view);
                }
                catch (Exception ex)
                {
                    Log.Error("Pre-validation fields of " + tag, ex);
                }
            }

            return views.Count == 0 ? null : FieldService.Merge(views);
        }

        /// <summary>
        /// The panel follows the rows chosen; <paramref name="again"/> reads them again (the model changed), keeping what was
        /// typed when the rows are the same.
        /// </summary>
        private void ShowFields(bool again)
        {
            var tags = _elements.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index).Select(r => r.Tag as string).Where(Listed).Select(t => t!).ToList();
            bool same = tags.SequenceEqual(_shownTags);
            if (same && !again) return;
            _shownTags = tags;
            Run(Tr.T("mostrar os campos"), () =>
            {
                if (IsDisposed || !ReferenceEquals(tags, _shownTags)) return; // another row was chosen while this one waited
                var view = tags.Count == 0 ? null : PanelView(tags);
                if (view == null)
                {
                    _fields.Show(new FieldView { Entity = "IfcElement" }, tags.Count == 0
                        ? Tr.T("Escolha um elemento na lista para preencher aqui os campos da ficha. Ctrl+clique ou Shift+clique escolhem vários.")
                        : Tr.T("Os campos de pavimentos, ambientes e do projeto ficam na janela Dados."));
                    return;
                }

                string? extra = tags.Count > 1 ? tags.Count + Tr.T(" elementos escolhidos: os campos que eles têm em comum.") : null;
                _fields.Show(view, extra, same, tags.Count == 1 ? ElementName(tags[0]) : null);
                if (!_filterSet)
                {
                    _filterSet = true;
                    _fields.ShowPendingFilter();
                }
            });
        }

        /// <summary>The views of the elements shown (one, or each of several).</summary>
        private IReadOnlyList<FieldView> ShownViews() =>
            _fields.View.Members ?? (_fields.View.Target != null ? new[] { _fields.View } : Array.Empty<FieldView>());

        private string? ChosenPredefined() => _predefinedBox.SelectedItem is string chosen && chosen.Length > 0 ? chosen : null;

        /// <summary>
        /// The box shows when a specification asks a predefined type the elements lack (not the entity: that one is chosen in
        /// the Data window), for elements of one entity, not for a Revit type; it stays while a type is chosen in it.
        /// </summary>
        private void ShowPredefinedRow()
        {
            var views = ShownViews();
            string rows = string.Join(",", _shownTags);
            var entities = views.Select(v => v.Entity).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool fits = views.Count > 0 && entities.Count == 1 && views.All(v => v.Target != null && !(v.Target is ElementType));
            if (rows != _boxRows)
            {
                // other rows chosen: the box starts again from what they have
                _boxRows = rows;
                _boxEntity = fits ? entities[0] : null;
                _boxLoading = true;
                try
                {
                    _predefinedBox.Items.Clear();
                    _predefinedBox.Items.Add("");
                    if (_boxEntity != null && Context.SchemaCatalog.PredefinedTypes(_boxEntity) is { } values)
                    {
                        _predefinedBox.Items.AddRange(values.Cast<object>().ToArray());
                    }

                    _predefinedBox.SelectedIndex = 0;
                }
                finally
                {
                    _boxLoading = false;
                }
            }

            bool asked = fits && _fields.View.EntityFailures.Count > 0 && !_fields.View.EntityMismatch;
            bool show = _boxEntity != null && _predefinedBox.Items.Count > 1 && (asked || ChosenPredefined() != null);
            _boxShown = show;
            if (_predefinedRow.Visible != show) _predefinedRow.Visible = show;
            _tips.SetToolTip(_predefinedBox, show ? UiKit.Wrap(string.Join("\n", _fields.View.EntityDetails)) ?? "" : "");
        }

        /// <summary>A predefined type chosen in the box that differs from one of the elements shown.</summary>
        private bool PredefinedChanged() =>
            _boxShown && ChosenPredefined() is { } chosen
            && ShownViews().Any(v => !string.Equals(v.Row?.State?.PredefinedType, chosen, StringComparison.OrdinalIgnoreCase));

        /// <summary>Writes the predefined type chosen in each element that differs (one transaction, as the Elements).</summary>
        private (int Written, IReadOnlyList<string> Failures) ApplyPredefined()
        {
            if (!PredefinedChanged()) return (0, Array.Empty<string>());
            string chosen = ChosenPredefined()!;
            var empty = new Dictionary<string, string>();
            var items = ShownViews().Where(v => !string.Equals(v.Row?.State?.PredefinedType, chosen, StringComparison.OrdinalIgnoreCase))
                .Select(v => (v.Target!, (string?)(_boxEntity ?? v.Entity), (string?)chosen, (IReadOnlyDictionary<string, string>)empty))
                .ToList();
            var summary = ElementService.ClassifyMany(Document, Context, items, _fields.ParametersFile);
            Log.Info("Pre-validation: predefined type " + chosen + " in " + items.Count + " element(s): " + summary.Applied + " applied, "
                     + summary.Failures.Count + " failures");
            _boxRows = ""; // read again from the model after Apply
            return (summary.Applied, summary.Failures);
        }

        protected override void OnBusy(bool busy)
        {
            base.OnBusy(busy);
            _fields.SetBusy(busy);
        }

        /// <summary>Pending items (CSV), BCF or report for the client, from the result shown in the window.</summary>
        private void Save(string kind)
        {
            string name = string.Join("_", _project.Split(System.IO.Path.GetInvalidFileNameChars()));
            using var picker = new SaveFileDialog
            {
                Title = kind == "csv" ? Tr.T("Pendências da pré-validação") : kind == "bcf" ? Tr.T("Tópicos BCF das falhas")
                    : kind == "bep" ? Tr.T("Quadro de fichas do projeto para o BEP") : Tr.T("Relatório para o contratante"),
                Filter = kind == "csv" || kind == "bep" ? Tr.T("CSV (*.csv)|*.csv") : kind == "bcf" ? Tr.T("BCF 2.1 (*.bcf)|*.bcf") : Tr.T("Página (*.html)|*.html"),
                FileName = name + (kind == "csv" ? "-pendencias.csv" : kind == "bcf" ? "-falhas.bcf" : kind == "bep" ? "-fichas-bep.csv" : "-relatorio.html"),
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (kind == "bep")
                {
                    PrevalidationService.WriteSpecificationTable(_result, Context, picker.FileName);
                    _footer.Text = Tr.T("Gravado: ") + picker.FileName;
                    return;
                }

                int topics = PrevalidationService.WriteReports(_result, Context, _infos, _project,
                    kind == "csv" ? picker.FileName : null, kind == "bcf" ? picker.FileName : null, kind == "html" ? picker.FileName : null);
                _footer.Text = kind == "bcf" ? topics + Tr.T(" tópico(s) em ") + picker.FileName : Tr.T("Gravado: ") + picker.FileName;
                if (kind == "html") System.Diagnostics.Process.Start(picker.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Tr.T("Não deu para gravar: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Selects elements in the list of the current specification (tests).</summary>
        internal void SelectElements(ISet<long> ids) => SelectInGrid(ids);

        /// <summary>Selects the specification in the list (request from the conformity panel).</summary>
        internal void SelectSpecification(string name)
        {
            var row = _specs.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => (string)r.Tag! == name);
            if (row == null) return;
            _specs.ClearSelection();
            row.Selected = true;
            _specs.FirstDisplayedScrollingRowIndex = row.Index;
        }

        /// <summary>Check in the IFC: exports, reads the IFC and shows its result on top of the model.</summary>
        internal void RequestProbe()
        {
            _footer.Text = Tr.T("Exportando um IFC temporário para conferir… (o Revit fica ocupado durante a exportação; o arquivo não é o entregável)");
            _footer.Refresh();
            Queue.Enqueue(Tr.T("conferência no IFC"), application =>
            {
                string? problem = Probe(application);
                if (problem != null && !IsDisposed)
                {
                    MessageBox.Show(this, Tr.T("Não deu para conferir no IFC:") + "\n\n" + problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
        }

        /// <summary>Runs the check and shows the result; returns the reason when the check could not be done.</summary>
        internal string? Probe(UIApplication application)
        {
            Writing = true; // the preparation writes and undoes: not a user change
            PrevalidationResult? probed;
            string? problem;
            try
            {
                probed = ProbeService.Run(Document, Context, out problem);
            }
            catch (Exception ex)
            {
                Log.Error("Check in the IFC", ex);
                probed = null;
                problem = ex.Message;
            }
            finally
            {
                Writing = false;
            }

            if (IsDisposed) return problem;
            if (probed == null)
            {
                _footer.Text = Tr.T("Conferência no IFC não feita.");
                return problem ?? "";
            }

            Context = PluginContext.Create(Document, out _) ?? Context;
            _result = probed;
            _infos = PrevalidationService.Infos(Document);
            FillSpecs();
            if (_coloring) UpdateColors(application, true);
            return null;
        }

        protected override void Rebuild(UIApplication application)
        {
            Context = PluginContext.Create(Document, out _) ?? Context;
            _fields.SetContext(Context);
            _result = PrevalidationService.Run(Document, Context);
            _multistory = Warnings(Document);
            _infos = PrevalidationService.Infos(Document);
            FillSpecs();
            if (_coloring) UpdateColors(application, true);
        }

        /// <summary>Colors the active view (or clears the colors) in its own transaction, without triggering another refresh.</summary>
        internal bool UpdateColors(UIApplication application, bool on)
        {
            if (!Document.IsValidObject) return false;
            var view = application.ActiveUIDocument?.Document.Equals(Document) == true ? application.ActiveUIDocument.ActiveView : null;
            if (on && (view == null || !view.AreGraphicsOverridesAllowed()))
            {
                _footer.Text = Tr.T("A vista ativa não aceita cores (tabela, folha…): abra uma vista de planta, corte ou 3D.");
                return false;
            }

            Writing = true;
            try
            {
                using var transaction = new Transaction(Document, on ? Tr.T("BIMinFormation: cores da pré-validação") : Tr.T("BIMinFormation: limpar cores"));
                transaction.Start();
                int count = on ? _colors.Apply(view!, PrevalidationService.Colors(_result)) : _colors.Clear(Document);
                transaction.Commit();
                if (on && !IsDisposed) _footer.Text = count + Tr.T(" elemento(s) coloridos em \"") + view!.Name + Tr.T("\". As cores saem com \"Tirar as cores\" ou ao fechar a janela.");
                return true;
            }
            finally
            {
                Writing = false;
            }
        }

        /// <summary>The button says what a click does: Colorir a vista or Tirar as cores.</summary>
        private void ShowColoring()
        {
            if (IsDisposed) return;
            _colorButton.Text = _coloring ? Tr.T("Tirar as cores") : Tr.T("Colorir a vista");
        }

        private void FillSpecs()
        {
            string? selected = _specs.SelectedRows.Count > 0 ? _specs.SelectedRows[0].Tag as string : null;
            string search = _search.Text.Trim();
            _filling = true;
            try
            {
                _specs.Rows.Clear();
                if (_result.Orphans.Count > 0)
                {
                    int index = _specs.Rows.Add(Tr.T("Identidade sem ficha (EOI que não casa com nenhuma ficha)"), _result.Orphans.Count,
                        _result.Orphans.Count + Tr.T(" falham"));
                    _specs.Rows[index].Tag = OrphanRow;
                    _specs.Rows[index].DefaultCellStyle.ForeColor = UiKit.Pending;
                }

                foreach (var check in _result.Specifications.OrderBy(s => s.Specification.Name, Core.Classification.PortugueseComparer.Instance))
                {
                    if (_onlyWithElements.Checked && check.Elements.Count == 0) continue;
                    if (search.Length > 0 && check.Specification.Name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    string situation = check.Failed > 0 ? check.Failed + Tr.T(" falham")
                        : check.ToCheck > 0 ? check.ToCheck + Tr.T(" a conferir")
                        : check.Elements.Count > 0 ? "ok" : "";
                    int index = _specs.Rows.Add(check.Specification.Name + (check.MissingRequired ? Tr.T(" (obrigatória no .ids; nenhum elemento)") : ""),
                        check.Elements.Count, situation);
                    var row = _specs.Rows[index];
                    row.Tag = check.Specification.Name;
                    if (check.Elements.Count == 0) row.DefaultCellStyle.ForeColor = UiKit.Muted;
                    row.Cells[2].Style.ForeColor = check.Failed > 0 ? UiKit.Pending : check.ToCheck > 0 ? UiKit.Warning
                        : check.Elements.Count > 0 ? UiKit.Done : UiKit.Muted;
                    row.Cells[2].ToolTipText = "ok " + check.Ok + Tr.T(" · falham ") + check.Failed + Tr.T(" · a conferir ") + check.ToCheck;
                }

                _specs.ClearSelection();
                var again = _specs.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => (string)r.Tag! == selected)
                            ?? (_specs.Rows.Count > 0 ? _specs.Rows[0] : null);
                if (again != null) again.Selected = true;
            }
            finally
            {
                _filling = false;
            }

            var all = _result.Specifications.SelectMany(s => s.Elements).ToList();
            int missing = _result.Specifications.Count(s => s.MissingRequired);
            _summary = Tr.T("Fichas com elementos: ") + _result.Specifications.Count(s => s.Elements.Count > 0) + Tr.T(" de ") + _result.Specifications.Count
                            + Tr.T(" · verificações: ") + all.Count + " (ok " + all.Count(e => e.Status == CheckStatus.Pass || e.OkInModel)
                            + Tr.T(", falham ") + all.Count(e => e.Status == CheckStatus.Fail) + Tr.T(", a conferir ")
                            + all.Count(e => e.Status == CheckStatus.Unknown && !e.OkInModel) + ")"
                            + (_result.Orphans.Count > 0 ? Tr.T(" · identidade sem ficha: ") + _result.Orphans.Count : "")
                            + (missing > 0 ? " · " + missing + Tr.T(" ficha(s) obrigatória(s) no .ids sem elemento no modelo") : "");
            var probe = _result.Probe;
            _back.Visible = probe != null;
            if (probe != null)
            {
                // a temporary IFC, not the file delivered (usability adjustments, item 2)
                _summary += Tr.T(" · conferido num IFC temporário (") + Core.Profile.ProfileStatus.Name(probe.Schema)
                                 + ", " + probe.When.ToString("HH:mm") + Tr.T("; para entregar, use Exportar IFC)");
                var notes = new List<string>
                {
                    // no "(ões)": the footer broke the line inside the word (test report of 15/12/2026)
                    probe.Decided + (probe.Decided == 1 ? Tr.T(" verificação decidida pelo IFC (") : Tr.T(" verificações decididas pelo IFC ("))
                    + probe.Resolved + Tr.T(" estavam a conferir)"),
                };
                if (probe.NotExported > 0) notes.Add(probe.NotExported + Tr.T(" não saíram no IFC"));
                if (probe.NotApplicableInIfc > 0) notes.Add(probe.NotApplicableInIfc + Tr.T(" fora da ficha no IFC"));
                if (probe.Copies > 0) notes.Add(probe.Copies + Tr.T(" em cópias que o exportador faz (ex.: escada de vários pavimentos)"));
                if (probe.ExporterWarnings.Count > 0)
                {
                    notes.Add(Tr.T("avisos do exportador do Revit: ") + string.Join("; ", probe.ExporterWarnings.Take(3))
                              + (probe.ExporterWarnings.Count > 3 ? "…" : ""));
                }
                _footer.Text = Tr.T("Conferido num IFC temporário (o entregável sai pelo Exportar IFC): ") + string.Join("; ", notes)
                               + Tr.T(". \"Voltar ao modelo\" mostra o resultado só do modelo.");
            }
            else
            {
                _footer.Text = Tr.T("Ok no modelo: só faltam valores que o exportador calcula. Duplo clique aproxima.")
                               + (_multistory != null ? " " + _multistory : "");
            }
            // the top: "N de M fichas" and the specifications by their worst situation (plan, I.25 A3)
            var used = _result.Specifications.Where(c => c.Elements.Count > 0).ToList();
            _count.Text = used.Count + Tr.T(" de ") + _result.Specifications.Count + Tr.T(" fichas");
            int failing = used.Count(c => c.Failed > 0) + (_result.Orphans.Count > 0 ? 1 : 0);
            int toCheck = used.Count(c => c.Failed == 0 && c.ToCheck > 0);
            int ok = used.Count(c => c.Failed == 0 && c.ToCheck == 0);
            _failCount.Text = failing + Tr.T(" falham");
            _failCount.ForeColor = failing > 0 ? UiKit.Pending : UiKit.Muted;
            _checkCount.Text = toCheck + Tr.T(" a conferir");
            _checkCount.ForeColor = toCheck > 0 ? UiKit.Warning : UiKit.Muted;
            _okCount.Text = ok + " ok";
            _okCount.ForeColor = ok > 0 ? UiKit.Done : UiKit.Muted;
            foreach (var label in new[] { _count, _failCount, _checkCount, _okCount }) _tips.SetToolTip(label, UiKit.Wrap(_summary));
            FillElements();
        }

        private void FillElements()
        {
            // the rows chosen stay chosen when the list is filled again (the model changed, Apply)
            var chosen = new HashSet<string>(_elements.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as string).Where(Listed).Select(t => t!));
            _filling = true;
            try
            {
                _elements.Rows.Clear();
                string? spec = _specs.SelectedRows.Count > 0 ? _specs.SelectedRows[0].Tag as string : null;
                if (spec == OrphanRow)
                {
                    foreach (var orphan in _result.Orphans)
                    {
                        int index = _elements.Rows.Add(ElementName(orphan.Element.Id), Tr.T("sem ficha"), orphan.OrphanValue + Tr.T(" não é o nome de nenhuma ficha"));
                        _elements.Rows[index].Tag = orphan.Element.Id;
                        _elements.Rows[index].Cells[1].Style.ForeColor = UiKit.Pending;
                    }
                }
                else if (spec != null)
                {
                    var check = _result.Specifications.First(s => s.Specification.Name == spec);
                    if (check.Elements.Count == 0)
                    {
                        int index = _elements.Rows.Add(Tr.T("(nenhum elemento do modelo)"), "",
                            check.MissingRequired ? Tr.T("o .ids marca a ficha como obrigatória; vale se o BEP pede esta ficha no projeto") : "");
                        _elements.Rows[index].Tag = "";
                        _elements.Rows[index].DefaultCellStyle.ForeColor = UiKit.Muted;
                    }

                    foreach (var element in check.Elements.OrderBy(e => e.Status == CheckStatus.Fail ? 0 : e.Status == CheckStatus.Unknown && !e.OkInModel ? 1 : 2))
                    {
                        int index = _elements.Rows.Add(ElementName(element.Element.Id), PrevalidationService.StatusText(element),
                            PrevalidationService.Reason(element));
                        var row = _elements.Rows[index];
                        row.Tag = element.Element.Id;
                        row.Cells[1].Style.ForeColor = element.Status == CheckStatus.Pass || element.OkInModel ? UiKit.Done
                            : element.Status == CheckStatus.Fail ? UiKit.Pending : UiKit.Warning;
                    }
                }

                _elements.ClearSelection();
                foreach (DataGridViewRow row in _elements.Rows)
                {
                    if (row.Tag is string tag && chosen.Contains(tag)) row.Selected = true;
                }
            }
            finally
            {
                _filling = false;
            }

            ShowDetail();
            ShowFields(true);
        }

        private string ElementName(string id) =>
            _infos.TryGetValue(id, out var info) ? info.Name + " · " + info.Category + " · ID " + id : "ID " + id;

        private void ShowDetail()
        {
            string? spec = _specs.SelectedRows.Count > 0 ? _specs.SelectedRows[0].Tag as string : null;
            string? id = _elements.SelectedRows.Count > 0 ? _elements.SelectedRows[0].Tag as string : null;
            var check = spec == null || spec == OrphanRow ? null : _result.Specifications.FirstOrDefault(s => s.Specification.Name == spec);
            var element = check?.Elements.FirstOrDefault(e => e.Element.Id == id);
            _detail.Clear();
            if (element == null)
            {
                _detail.SelectionColor = UiKit.Muted;
                _detail.AppendText(check == null ? "" : check.Specification.Name + (check.Specification.Description != null ? "\n" + check.Specification.Description : ""));
                return;
            }

            _detail.SelectionColor = UiKit.Muted;
            _detail.AppendText(ElementName(element.Element.Id) + " — " + PrevalidationService.StatusText(element) + "\n");
            foreach (var requirement in element.Requirements.OrderBy(r => r.Status == CheckStatus.Fail ? 0 : r.Status == CheckStatus.Unknown && !r.ByExporter ? 1 : r.Status == CheckStatus.Unknown ? 2 : 3))
            {
                bool pass = requirement.Status == CheckStatus.Pass, fail = requirement.Status == CheckStatus.Fail;
                _detail.SelectionColor = pass ? UiKit.Done : fail ? UiKit.Pending : requirement.ByExporter ? UiKit.Muted : UiKit.Warning;
                _detail.AppendText(pass ? "✓ " : fail ? "✗ " : "? ");
                _detail.SelectionColor = UiKit.Theme.Text;
                // the official Portuguese name of an IFC property (bSDD) after the IFC one
                string? name = requirement.Facet is PropertyFacet { PropertySet: SimpleValue set, BaseName: SimpleValue property } facet
                    ? BsddNames.Property(set.Text, property.Text, facet.Uri)
                    : null;
                _detail.AppendText(BsddNames.WithName(requirement.Label, name) + (requirement.Reason != null ? ": " + requirement.Reason : "") + "\n");
            }

            _detail.SelectionStart = 0;
            _detail.ScrollToCaret();
        }

        protected override IReadOnlyCollection<ElementId> SelectedIds() =>
            _elements.SelectedRows.Cast<DataGridViewRow>().Where(r => ((string)r.Tag!).Length > 0)
                .SelectMany(r => Adapter.ModelReader.SelectableIds(Document, (string)r.Tag!)).Distinct().ToList();

        protected override void SelectInGrid(ISet<long> ids)
        {
            _filling = true;
            try
            {
                // a row of a type object is selected when an element of the type is (read once, not once per row)
                var typesSelected = new System.Lazy<HashSet<long>>(() => new HashSet<long>(Adapter.ModelReader.ModelElements(Document)
                    .Where(e => ids.Contains(e.Id.IdValue())).Select(e => e.GetTypeId().IdValue())));
                foreach (DataGridViewRow row in _elements.Rows)
                {
                    string tag = (string)row.Tag!;
                    bool isType = tag.Length > 0 && Adapter.ModelReader.IsTypeState(tag);
                    row.Selected = tag.Length > 0 && char.IsDigit(tag[0])
                                   && (isType ? typesSelected.Value.Contains(Adapter.ModelReader.ElementIdOf(tag).IdValue())
                                       : ids.Contains(Adapter.ModelReader.ElementIdOf(tag).IdValue()));
                }
            }
            finally
            {
                _filling = false;
            }

            ShowDetail();
            ShowFields(false);
        }
    }
}
