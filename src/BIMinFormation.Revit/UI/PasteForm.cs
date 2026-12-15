using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// The summary of a paste (plan, I.11 F4): each field copied, its value, in how many destinations it goes and why it is
    /// skipped. Paste special: a box per field to choose what goes (a field locked in the destination has no box). Several
    /// destinations: the button writes (Apply inside); one destination: the values go to the panel as typed.
    /// </summary>
    internal sealed class PasteForm : Form
    {
        /// <summary>One line of the summary.</summary>
        internal sealed class Row
        {
            public string Key { get; set; } = "";
            public string Field { get; set; } = "";
            public string Value { get; set; } = "";

            /// <summary>"colado", "em 37 de 40", "igual"...</summary>
            public string Where { get; set; } = "";

            public string Reason { get; set; } = "";

            /// <summary>Can be chosen (Paste special): nothing locked in every destination.</summary>
            public bool Checkable { get; set; } = true;

            public bool Checked { get; set; } = true;
        }

        /// <summary>The key of the classification line.</summary>
        internal const string ClassificationKey = "\u0002classification";

        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.None,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders,
        };

        private readonly IReadOnlyList<Row> _rows;

        /// <summary>The keys chosen (all that can go, without Paste special).</summary>
        public HashSet<string> Chosen { get; } = new HashSet<string>();

        public PasteForm(string title, string intro, IReadOnlyList<Row> rows, bool special, string accept)
        {
            _rows = rows;
            UiKit.Setup(this, title, new Size(900, 560));
            MinimizeBox = false;
            var check = new DataGridViewCheckBoxColumn { HeaderText = "", Width = UiKit.Px(32), Visible = special };
            _grid.Columns.Add(check);
            DataGridViewTextBoxColumn Column(string header, int width, bool fill = false) => new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                ReadOnly = true,
                Width = UiKit.Px(width),
                AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
            };
            _grid.Columns.Add(Column(Tr.T("Campo"), 220));
            _grid.Columns.Add(Column(Tr.T("Valor"), 200));
            _grid.Columns.Add(Column(Tr.T("Destino"), 120));
            _grid.Columns.Add(Column(Tr.T("Motivo"), 240, true));
            foreach (var row in rows)
            {
                int index = _grid.Rows.Add(row.Checkable && row.Checked, row.Field, row.Value, row.Where, row.Reason);
                var line = _grid.Rows[index];
                line.Tag = row;
                if (!row.Checkable)
                {
                    line.Cells[0].ReadOnly = true;
                    line.Cells[0].Value = false;
                    line.DefaultCellStyle.ForeColor = UiKit.Muted;
                }
            }

            var label = new Label { Text = intro, Dock = DockStyle.Top, AutoSize = false, Padding = UiKit.Px(12, 8, 12, 8) };
            label.Height = TextRenderer.MeasureText(intro, UiKit.Font, new Size(UiKit.Px(860), 0), TextFormatFlags.WordBreak).Height + UiKit.Px(20);
            var ok = UiKit.PrimaryButton(accept, (s, e) =>
            {
                _grid.EndEdit();
                Chosen.Clear();
                foreach (DataGridViewRow line in _grid.Rows)
                {
                    if (line.Tag is Row row && row.Checkable && (!special || line.Cells[0].Value is true)) Chosen.Add(row.Key);
                }

                DialogResult = DialogResult.OK;
            }, 130);
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => DialogResult = DialogResult.Cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            ok.Enabled = rows.Any(r => r.Checkable);
            Controls.Add(_grid);
            Controls.Add(label);
            Controls.Add(UiKit.Footer(new Label(), cancel, ok)); // the main action at the right end (plan, I.25)
            // the grid selects its first line by itself: in the selection color it was hard to read (usability adjustments,
            // item 2); the preview opens with nothing selected
            Shown += (s, e) =>
            {
                _grid.ClearSelection();
                _grid.CurrentCell = null;
            };
        }
    }
}
