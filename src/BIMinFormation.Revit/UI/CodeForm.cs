using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Core.Classification;
using BIMinFormation.Ids;
using BIMinFormation.Rules;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// The code of a classification system (e.g. NL/SfB) for the selected elements: a list when the .ids gives the codes,
    /// free text checked against the pattern otherwise. OK / Cancel / Clear.
    /// </summary>
    internal sealed class CodeForm : Form
    {
        private readonly ClassificationSystemDemand _system;
        private readonly ComboBox _code = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = UiKit.Px(320) };
        private readonly Label _problem = new Label { AutoSize = true, ForeColor = UiKit.Pending };

        /// <summary>The code typed (trimmed); <c>null</c> with Clear.</summary>
        public string? Result { get; private set; }

        public bool Cleared { get; private set; }

        internal void Type(string text) => _code.Text = text;

        internal void Confirm() => OnOk();

        public CodeForm(ClassificationSystemDemand system, int rows, string? current)
        {
            _system = system;
            UiKit.Setup(this, Tr.T("BIMinFormation — Código de classificação"), new Size(560, 260));
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;

            var list = (system.Codes as RestrictionValue)?.ClosedList() ?? (system.Codes is SimpleValue single ? new[] { single.Text } : null);
            if (list != null) _code.Items.AddRange(list.Cast<object>().ToArray());
            _code.Text = current ?? "";

            string accepted = system.Codes switch
            {
                null => Tr.T("qualquer código"),
                SimpleValue simple => simple.Text,
                RestrictionValue restriction when restriction.ClosedList() is { } closed => string.Join(", ", closed.Take(8)) + (closed.Count > 8 ? "…" : ""),
                RestrictionValue restriction => Tr.T("padrão ") + string.Join(" | ", restriction.Patterns),
                _ => "",
            };
            var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = UiKit.Px(12, 10, 12, 0), WrapContents = false };
            body.Controls.Add(new Label { Text = Tr.T("Sistema: ") + (system.System.Length == 0 ? Tr.T("(o .ids não diz)") : system.System), AutoSize = true });
            body.Controls.Add(new Label { Text = Tr.T("O .ids aceita: ") + accepted, AutoSize = true, ForeColor = UiKit.Muted, MaximumSize = new Size(UiKit.Px(520), 0) });
            body.Controls.Add(new Label
            {
                Text = Tr.T("Pedido por: ") + string.Join(", ", system.RequiredBy.Concat(system.SelectedBy).Select(s => s.Name).Distinct().Take(4)),
                AutoSize = true,
                ForeColor = UiKit.Muted,
                MaximumSize = new Size(UiKit.Px(520), 0),
            });
            body.Controls.Add(_code);
            body.Controls.Add(_problem);

            var ok = UiKit.Button(Tr.T("OK"), (s, e) => OnOk());
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => Close());
            var clear = UiKit.Button(Tr.T("Limpar"), (s, e) => { Cleared = true; DialogResult = DialogResult.OK; Close(); });
            Controls.Add(body);
            Controls.Add(UiKit.Footer(new Label { Text = rows > 1 ? Tr.T("Aplicar a ") + rows + Tr.T(" linhas selecionadas") : "" }, clear, ok, cancel));
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += (s, e) => _code.Focus();
        }

        private void OnOk()
        {
            string code = _code.Text.Trim();
            if (code.Length == 0)
            {
                _problem.Text = Tr.T("Informe o código (ou Limpar).");
                return;
            }

            if (_system.Codes != null && !ValueMatcher.Matches(_system.Codes, code))
            {
                _problem.Text = Tr.T("O .ids não aceita este código.");
                return;
            }

            Result = code;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
