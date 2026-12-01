using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Project Information, opened from Fill In Parameters: the Revit fields the exporter writes in every IFC (project,
    /// building, authoring), with where each one goes. Edits the Revit parameters themselves (Manage → Project Information).
    /// </summary>
    internal sealed class ProjectInformationForm : Form
    {
        private readonly List<(ProjectInformationField Field, TextBox Box)> _boxes = new List<(ProjectInformationField, TextBox)>();

        /// <summary>The fields with the values typed.</summary>
        public IReadOnlyList<ProjectInformationField> Fields =>
            _boxes.Select(b => new ProjectInformationField
            {
                Parameter = b.Field.Parameter,
                Group = b.Field.Group,
                Label = b.Field.Label,
                InIfc = b.Field.InIfc,
                Value = b.Box.Text.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                Multiline = b.Field.Multiline,
                ReadOnly = b.Field.ReadOnly,
            }).ToList();

        internal int FieldCount => _boxes.Count;

        private readonly Font _bold = new Font(UiKit.Font, FontStyle.Bold);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _bold.Dispose();
            base.Dispose(disposing);
        }

        public ProjectInformationForm(IReadOnlyList<ProjectInformationField> fields)
        {
            UiKit.Setup(this, Tr.T("BIMinFormation — Informações do projeto"), new Size(820, 560));
            MinimizeBox = false;
            MaximizeBox = false;

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                AutoScroll = true,
                Padding = UiKit.Px(12, 8, 12, 0),
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foreach (var group in fields.GroupBy(f => f.Group))
            {
                var title = new Label { Text = group.Key, AutoSize = true, Font = _bold, Margin = UiKit.Px(0, 10, 0, 4) };
                table.Controls.Add(title);
                table.SetColumnSpan(title, 3);
                foreach (var field in group)
                {
                    var box = new TextBox
                    {
                        Text = field.Value.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                        Dock = DockStyle.Fill,
                        Multiline = field.Multiline,
                        Height = field.Multiline ? UiKit.Px(60) : UiKit.Px(24),
                        ScrollBars = field.Multiline ? ScrollBars.Vertical : ScrollBars.None,
                        ReadOnly = field.ReadOnly,
                    };
                    table.Controls.Add(new Label { Text = field.Label, AutoSize = true, Margin = UiKit.Px(0, 6, 8, 0) });
                    table.Controls.Add(box);
                    table.Controls.Add(new Label { Text = field.InIfc, AutoSize = true, ForeColor = UiKit.Muted, Margin = UiKit.Px(8, 6, 0, 0) });
                    _boxes.Add((field, box));
                }
            }

            var ok = UiKit.Button(Tr.T("OK"), (s, e) => { DialogResult = DialogResult.OK; Close(); });
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => Close());
            Controls.Add(table);
            Controls.Add(UiKit.Footer(new Label { Text = Tr.T("Grava nos parâmetros de Gerenciar → Informações do projeto, que o exportador lê.") }, ok, cancel));
            CancelButton = cancel;
        }
    }
}
