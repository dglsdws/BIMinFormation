using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Color = System.Drawing.Color;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using BIMinFormation.Core.Classification;
using BIMinFormation.Revit.Services;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Classification window: modeless, one row per modeled element. What the element is, with columns that depend on the
    /// .ids (see <see cref="ClassificationScheme"/>): the identity specification when the .ids picks its specifications by
    /// one (BIM PR EOI), the IFC entity and predefined type, one column per classification system the .ids asks (e.g.
    /// NL/SfB), and the specifications that then apply (read only).
    /// </summary>
    internal sealed class ClassificationForm : SyncedForm
    {
        private const int ElementColumn = 0;
        private int SpecColumn = -1;
        private int ExportAsColumn = 1;
        private int AppliesColumn = 2;
        private readonly Dictionary<int, ClassificationSystemDemand> _systemColumns = new Dictionary<int, ClassificationSystemDemand>();
        private ClassificationScheme _scheme = null!;
        private Recognizer? _recognizer;

        private readonly DataGridView _grid = UiKit.Grid();
        private readonly Label _summary = new Label();
        private readonly Button _classifySelection;
        private readonly Button _apply;
        private readonly Button _remove;
        private List<ClassificationRow> _rows = new List<ClassificationRow>();
        private int _sortColumn = -1;
        private bool _ascending = true;
        private bool _filling;

        public static ClassificationForm? Current { get; private set; }

        /// <summary>For the tests inside Revit.</summary>
        internal int GridRowCount => _grid.Rows.Count;

        internal string SummaryText => _summary.Text;

        internal (string Text, string Tip) SpecHeader => SpecColumn < 0 ? ("", "") : (_grid.Columns[SpecColumn].HeaderText, _grid.Columns[SpecColumn].ToolTipText);

        public ClassificationForm(UIApplication application, Document document, RevitQueue queue, PluginContext context, List<ClassificationRow> rows)
            : base(application, document, queue, context)
        {
            UiKit.Setup(this, Tr.T("BIMinFormation — Classificação — ") + Document.Title, new Size(1100, 640));
            StartPosition = FormStartPosition.CenterScreen;

            Columns();

            _classifySelection = UiKit.Button(Tr.T("Classificar seleção"), (s, e) =>
            {
                if (SpecColumn >= 0) Pick(SelectedRows());
                else PickEntity(SelectedRows());
            }, 160);
            _remove = UiKit.Button(Tr.T("Remover classificação"), (s, e) => Remove(), 170);
            _apply = UiKit.Button(Tr.T("Aplicar"), (s, e) => Apply());
            var close = UiKit.Button(Tr.T("Fechar"), (s, e) => Close());
            Controls.Add(_grid);
            Controls.Add(UiKit.Footer(_summary, _remove, _classifySelection, _apply, close));

            _grid.ColumnHeaderMouseClick += (s, e) => Sort(e.ColumnIndex);
            _grid.CellClick += OnCellClick;
            _grid.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == ElementColumn) ShowInRevit();
            };
            _grid.SelectionChanged += (s, e) =>
            {
                if (_filling) return;
                UpdateSummary();
                SendSelection();
            };
            FormClosing += OnClosing;
            FormClosed += (s, e) => Current = null;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
            };

            Current = this;
            SetRows(rows);
        }

        /// <summary>The columns the .ids asks (rebuilt when the specifications change).</summary>
        private void Columns()
        {
            _scheme = ClassificationScheme.From(Context.Library.Specifications, Context.SchemaCatalog);
            _recognizer = null;
            _grid.Columns.Clear();
            _systemColumns.Clear();
            var systems = _scheme.Systems;
            int share = 100 - 30 - 18;
            _grid.Columns.Add(UiKit.TextColumn(Tr.T("ELEMENTO"), 30));
            SpecColumn = -1;
            if (_scheme.IdentitySpecifications.Count > 0)
            {
                // one identity fits in the header; many (a library with several Info_Group conditions) made it many lines tall: they go
                // in the tooltip (user feedback of 07/12/2026)
                var identities = _scheme.Identities.ToList();
                string header = identities.Count == 1 ? Tr.T("FICHA (") + identities[0] + ")" : Tr.T("FICHA");
                SpecColumn = _grid.Columns.Add(UiKit.TextColumn(header, 22));
                _grid.Columns[SpecColumn].ToolTipText = Tr.T("Fichas reconhecidas por: ") + string.Join(", ", identities);
                _grid.Columns[SpecColumn].DefaultCellStyle.ForeColor = Color.FromArgb(0, 84, 147);
                share -= 22;
            }

            ExportAsColumn = _grid.Columns.Add(UiKit.TextColumn(Tr.T("ENTIDADE IFC"), 18));
            foreach (var system in systems)
            {
                int column = _grid.Columns.Add(UiKit.TextColumn((system.System.Length == 0 ? Tr.T("CLASSIFICAÇÃO") : system.System.ToUpperInvariant()),
                    Math.Max(10, share / Math.Max(1, systems.Count + 1))));
                _systemColumns[column] = system;
            }

            AppliesColumn = _grid.Columns.Add(UiKit.TextColumn(Tr.T("FICHAS QUE VALEM"), Math.Max(12, share - _systemColumns.Count * 10)));
            _grid.Columns[AppliesColumn].DefaultCellStyle.ForeColor = UiKit.Muted;
        }

        protected override void Rebuild(UIApplication application)
        {
            var previous = Context.Library;
            Context = PluginContext.Create(Document, out _) ?? Context;
            if (!ReferenceEquals(previous, Context.Library)) Columns();
            _recognizer = null;
            var fresh = ClassificationService.BuildRows(Document, Context);
            var pending = _rows.Where(r => r.HasPending).ToDictionary(r => r.Id.IdValue());
            foreach (var row in fresh)
            {
                // choices not applied yet survive the refresh
                if (!pending.TryGetValue(row.Id.IdValue(), out var old)) continue;
                row.Chosen = old.Chosen;
                row.ChosenEntity = old.ChosenEntity;
                foreach (var code in old.ChosenCodes) row.ChosenCodes[code.Key] = code.Value;
            }

            SetRows(fresh);
        }

        /// <summary>The specifications that apply to the element: as it is, or as it will be with the choices not applied yet.</summary>
        private string Applies(ClassificationRow row)
        {
            IReadOnlyList<Specification> specifications = row.Recognition?.Specifications ?? (IReadOnlyList<Specification>)Array.Empty<Specification>();
            if (row.HasPending && row.Recognition != null)
            {
                _recognizer ??= new Recognizer(Context.Library.Specifications);
                specifications = ClassificationService.Preview(Document, Context, _recognizer, row) ?? specifications;
            }

            return string.Join("; ", specifications.Select(s => s.Name + (_scheme.RoleOf(s) == SpecificationRole.Data ? "*" : "")));
        }

        private void SetRows(List<ClassificationRow> rows)
        {
            long? anchor = _grid.FirstDisplayedScrollingRowIndex >= 0 && _grid.FirstDisplayedScrollingRowIndex < _rows.Count
                ? DisplayedRow(_grid.FirstDisplayedScrollingRowIndex)?.Id.IdValue()
                : null;
            var selected = new HashSet<long>(SelectedRows().Select(r => r.Id.IdValue()));
            _rows = rows;
            Fill(selected, anchor);
        }

        private IEnumerable<ClassificationRow> Ordered()
        {
            if (_sortColumn < 0)
            {
                return _rows.OrderBy(r => r.Order);
            }

            Func<ClassificationRow, string> key = _sortColumn switch
            {
                ElementColumn => r => r.ElementText,
                _ when _sortColumn == SpecColumn => r => r.SpecText,
                _ when _sortColumn == ExportAsColumn => r => r.ExportAsText,
                _ when _systemColumns.TryGetValue(_sortColumn, out var system) => r => r.CodeText(system.System),
                _ => r => Applies(r),
            };
            var comparer = PortugueseComparer.Instance;
            // ascending: rows without a specification first; ties follow the model order
            return _ascending
                ? _rows.OrderBy(r => r.HasSpec ? 1 : 0).ThenBy(key, comparer).ThenBy(r => r.Order)
                : _rows.OrderByDescending(key, comparer).ThenBy(r => r.Order);
        }

        private void Fill(ISet<long> selected, long? anchor)
        {
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (var row in Ordered())
                {
                    var values = new object[_grid.Columns.Count];
                    values[ElementColumn] = row.ElementText;
                    if (SpecColumn >= 0) values[SpecColumn] = row.SpecText;
                    values[ExportAsColumn] = row.ExportAsText;
                    foreach (var pair in _systemColumns)
                    {
                        string code = row.CodeText(pair.Value.System);
                        values[pair.Key] = row.ChosenCodes.ContainsKey(pair.Value.System) && row.Codes.TryGetValue(pair.Value.System, out var old) && old != code
                            ? old + " → " + code
                            : code;
                    }

                    string applies = Applies(row);
                    values[AppliesColumn] = applies;
                    int index = _grid.Rows.Add(values);
                    var gridRow = _grid.Rows[index];
                    gridRow.Tag = row;
                    gridRow.Cells[ElementColumn].ToolTipText = row.ToolTip;
                    if (SpecColumn >= 0) gridRow.Cells[SpecColumn].ToolTipText = row.ToolTip;
                    gridRow.Cells[AppliesColumn].ToolTipText = applies.Replace("; ", "\n")
                                                               + (applies.Contains("*") ? "\n" + Tr.T("* vale conforme os dados (Preencher Parâmetros) ou para todo objeto") : "");
                    if (row.HasPending)
                    {
                        gridRow.DefaultCellStyle.BackColor = Color.FromArgb(255, 248, 220);
                    }

                    if (SpecColumn >= 0 && row.Recognition?.Status == RecognitionStatus.OrphanIdentity)
                    {
                        gridRow.Cells[SpecColumn].Style.ForeColor = UiKit.Pending;
                    }

                    gridRow.Selected = selected.Contains(row.Id.IdValue());
                }

                if (anchor != null)
                {
                    var target = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => ((ClassificationRow)r.Tag!).Id.IdValue() == anchor);
                    if (target != null) _grid.FirstDisplayedScrollingRowIndex = target.Index;
                }

                UiKit.ShowSort(_grid, _sortColumn, _ascending);
            }
            finally
            {
                _filling = false;
            }

            UpdateSummary();
        }

        private ClassificationRow? DisplayedRow(int index) =>
            index >= 0 && index < _grid.Rows.Count ? _grid.Rows[index].Tag as ClassificationRow : null;

        private List<ClassificationRow> SelectedRows() =>
            _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (ClassificationRow)r.Tag!).ToList();

        private void UpdateSummary()
        {
            int selected = _grid.SelectedRows.Count;
            int toApply = _rows.Count(r => r.HasPending);
            int byEntity = _rows.Count(r => !r.HasSpec && r.ByEntity.Count > 0);
            _summary.Text = Tr.T("Elementos: ") + _rows.Count + Tr.T(" · Fichas: ") + Context.Library.Specifications.Count
                            + Tr.T(" · Com ficha: ") + _rows.Count(r => r.HasSpec)
                            + (byEntity > 0 ? Tr.T(" · Sem ficha, mas conferidos pela entidade: ") + byEntity : "")
                            + Tr.T(" · A aplicar: ") + toApply
                            + Tr.T(" · Selecionados: ") + selected;
            _classifySelection.Text = Tr.T("Classificar seleção (") + selected + ")";
            _classifySelection.Enabled = selected >= 2;
            _apply.Enabled = toApply > 0 && !Writing;
            _remove.Enabled = !Writing && SelectedRows().Any(Removable);
        }

        /// <summary>
        /// Row with an applied specification (recognized in the model) that can be removed, or a stair run with an entity
        /// (it goes out twice: see ModelReader.HasExportAs).
        /// </summary>
        private static bool Removable(ClassificationRow row) => row.Classifications.Count > 0 || row.RunWithEntity;

        /// <summary>
        /// Removes the applied Classification of the selected elements (identity, entity, predefined type), after confirmation.
        /// Values filled in Fill In Parameters stay.
        /// </summary>
        private void Remove()
        {
            var rows = SelectedRows().Where(Removable).ToList();
            if (rows.Count == 0) return;
            var names = rows.SelectMany(r => r.Classifications.Select(s => s.Name)).Distinct().ToList();
            string message = Tr.T("Remover a classificação de ") + rows.Count + Tr.T(" elemento(s)?") + "\n\n"
                             + string.Join("\n", names.Take(8)) + (names.Count > 8 ? "\n…" : "") + "\n\n"
                             + Tr.T("Apaga a identidade (ex.: EOI), a entidade e o tipo predefinido gravados pela Classificação; ")
                             + Tr.T("os valores do Preencher Parâmetros ficam. Dá para desfazer no Revit (Ctrl+Z).");
            if (MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            foreach (var row in rows)
            {
                row.Chosen = null;
                row.ChosenEntity = null;
                row.ChosenCodes.Clear();
            }

            Writing = true;
            _remove.Enabled = false;
            Queue.Enqueue(Tr.T("remover a Classificação"), app =>
            {
                try
                {
                    var summary = ClassificationService.Remove(Document, Context, rows, ParametersFile);
                    Log.Info("Classification removed: " + summary.ToString().Replace("\n", " "));
                    Rebuild(app);
                    TaskDialog.Show(Tr.T("BIMinFormation — Classificação"),
                        Tr.T("Classificação removida: ") + summary.Applied + Tr.T("\nSem alterações: ") + summary.Unchanged
                        + (summary.Failures.Count > 0 ? "\n\n" + string.Join("\n", summary.Failures.Take(20)) : "")
                        + (summary.Notes.Count > 0 ? "\n\n" + string.Join("\n", summary.Notes.Distinct().Take(10)) : ""));
                }
                finally
                {
                    Writing = false;
                    UpdateSummary();
                }
            });
        }

        private void Sort(int column)
        {
            _ascending = _sortColumn != column || !_ascending;
            _sortColumn = column;
            Fill(new HashSet<long>(SelectedRows().Select(r => r.Id.IdValue())), null);
        }

        private void OnCellClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || (ModifierKeys & Keys.Control) != 0) return;
            var clicked = (ClassificationRow)_grid.Rows[e.RowIndex].Tag!;
            var selection = SelectedRows();
            // clicking a row outside the selection applies only to that row
            var rows = selection.Count > 1 && selection.Contains(clicked) ? selection : new List<ClassificationRow> { clicked };
            if (e.ColumnIndex == SpecColumn) Pick(rows);
            else if (e.ColumnIndex == ExportAsColumn) PickEntity(rows);
            else if (_systemColumns.TryGetValue(e.ColumnIndex, out var system)) PickCode(rows, system);
        }

        /// <summary>What the element is in the IFC (entity and predefined type), chosen by itself.</summary>
        private void PickEntity(List<ClassificationRow> rows)
        {
            if (rows.Count == 0) return;
            using var picker = new EntityPickerForm(_scheme, Context.Schema, rows.Count, rows[0].ChosenEntity?.Entity ?? rows[0].CurrentEntity);
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            foreach (var row in rows)
            {
                row.ChosenEntity = picker.Cleared ? null : picker.Result;
            }

            Fill(new HashSet<long>(rows.Select(r => r.Id.IdValue())), null);
        }

        /// <summary>The code of a classification system for the rows.</summary>
        private void PickCode(List<ClassificationRow> rows, ClassificationSystemDemand system)
        {
            if (rows.Count == 0) return;
            using var form = new CodeForm(system, rows.Count, rows[0].CodeText(system.System));
            if (form.ShowDialog(this) != DialogResult.OK) return;
            foreach (var row in rows)
            {
                if (form.Cleared || form.Result == null) row.ChosenCodes.Remove(system.System);
                else if (row.Codes.TryGetValue(system.System, out var current) && current == form.Result) row.ChosenCodes.Remove(system.System);
                else row.ChosenCodes[system.System] = form.Result;
            }

            Fill(new HashSet<long>(rows.Select(r => r.Id.IdValue())), null);
        }

        private void Pick(List<ClassificationRow> rows)
        {
            if (rows.Count == 0)
            {
                return;
            }

            var current = rows[0].Chosen?.Specification
                          ?? (rows[0].Classifications.Count == 1 ? rows[0].Classifications[0] : null);
            // only the specifications picked by identity: the others apply by entity, code or data
            using var picker = new SpecPickerForm(_scheme.IdentitySpecifications, Context.Schema, rows.Count, current);
            if (picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            foreach (var row in rows)
            {
                row.Chosen = picker.Cleared ? null : picker.Result;
            }

            Fill(new HashSet<long>(rows.Select(r => r.Id.IdValue())), null);
        }

        private void Apply()
        {
            if (!_rows.Any(r => r.HasPending))
            {
                return;
            }

            Writing = true;
            _apply.Enabled = false;
            Queue.Enqueue(Tr.T("aplicar a Classificação"), app =>
            {
                try
                {
                    var summary = ClassificationService.Apply(Document, Context, _rows, ParametersFile);
                    Log.Info("Classification: " + summary.ToString().Replace("\n", " "));
                    var failed = new HashSet<string>(summary.Failures);
                    foreach (var row in _rows.Where(r => r.HasPending))
                    {
                        if (!summary.Failures.Any(f => f.StartsWith(row.ElementText, StringComparison.Ordinal)))
                        {
                            row.Chosen = null;
                            row.ChosenEntity = null;
                            row.ChosenCodes.Clear();
                        }
                    }

                    Rebuild(app);
                    TaskDialog.Show(Tr.T("BIMinFormation — Classificação"), summary.ToString());
                }
                finally
                {
                    Writing = false;
                    UpdateSummary();
                }
            });
        }

        private void OnClosing(object? sender, FormClosingEventArgs e)
        {
            if (!DocumentClosed && _rows.Any(r => r.HasPending)
                && MessageBox.Show(this, Tr.T("Há escolhas não aplicadas. Fechar descarta essas escolhas. Continuar?"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
            }
        }

        protected override IReadOnlyCollection<ElementId> SelectedIds() => SelectedRows().Select(r => r.Id).ToList();

        protected override void SelectInGrid(ISet<long> ids)
        {
            _filling = true;
            try
            {
                DataGridViewRow? first = null;
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    bool select = ids.Contains(((ClassificationRow)row.Tag!).Id.IdValue());
                    row.Selected = select;
                    if (select && first == null) first = row;
                }

                if (first != null && !first.Displayed) _grid.FirstDisplayedScrollingRowIndex = first.Index;
            }
            finally
            {
                _filling = false;
            }

            UpdateSummary();
        }
    }
}
