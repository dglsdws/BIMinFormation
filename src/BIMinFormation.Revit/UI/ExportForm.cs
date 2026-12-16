using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Ids;
using ComboBox = System.Windows.Forms.ComboBox;
using Form = System.Windows.Forms.Form;
using TextBox = System.Windows.Forms.TextBox;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Export IFC window (plan, I.27): IFC version (the target schema of the profile), clean export (the "only what the
    /// specifications ask for" option of the profile), base configuration (a configuration of the Revit export window saved
    /// in the project; the plugin decides only version, sets and quantities) and the file. "Advanced options..." opens the
    /// Revit window with the plugin configuration, as the button did before.
    /// </summary>
    internal sealed class ExportForm : Form
    {
        private static readonly string[] Schemas = { "", "IFC2X3", "IFC4", "IFC4X3_ADD2" };

        /// <summary>
        /// Name of the clean export option, the same here and in the settings. Revit 2026 cannot leave out a common set the
        /// specifications do not ask for (no parameter template): it only turns the common sets off when none is asked for
        /// (ExportSetup.CommonPropertySets), so the name does not promise "only what the specifications ask for" there.
        /// </summary>
        internal static string CleanLabel =>
#if REVIT2027
            Tr.T("Exportar higienizado (só os Pset_ e Qto_ que as fichas pedem)");
#else
            Tr.T("Exportar higienizado (sem os conjuntos internos, de material e de tabelas)");
#endif

        private readonly ComboBox _schema = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(220) };
        private readonly CheckBox _clean = new CheckBox { AutoSize = true };
        private readonly ComboBox _view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(220) };
        private readonly ComboBox _base = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly TextBox _path = new TextBox { Dock = DockStyle.Fill };
        private readonly List<string> _bases;

        /// <summary>Target schema chosen (<c>null</c> = automatic, from the .ids).</summary>
        public string? SchemaChoice => _schema.SelectedIndex <= 0 ? null : Schemas[_schema.SelectedIndex];

        /// <summary>IFC4 in the Reference View instead of the Design Transfer View (plan, I.29).</summary>
        public bool ReferenceView => _view.SelectedIndex == 1;

        /// <summary>Clean export: only the standard sets and quantities the specifications ask for.</summary>
        public bool Clean => _clean.Checked;

        /// <summary>Base configuration chosen.</summary>
        public string BaseName => _base.SelectedIndex >= 0 ? _bases[_base.SelectedIndex] : _bases[0];

        /// <summary>The IFC file to write.</summary>
        public string FilePath { get; private set; } = "";

        /// <summary>The user asked for the Revit export window instead.</summary>
        public bool Advanced { get; private set; }

        /// <param name="bases">Configurations saved in the project; the plugin one first.</param>
        /// <param name="asksLinks">Whether a base configuration asks for the linked files (they only go out by the Advanced options).</param>
        public ExportForm(string? schema, bool referenceView, bool clean, IReadOnlyList<string> bases, string chosenBase, string path,
            Func<string, bool> asksLinks)
        {
            UiKit.Setup(this, Tr.T("BIMinFormation — Exportar IFC"), new Size(760, 580));
            Disposed += (s, e) => _pathTip.Dispose(); // Neon R10-04
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;

            _schema.Items.AddRange(new object[] { Tr.T("Automático (dos .ids)"), "IFC2X3", "IFC4", "IFC4X3_ADD2" });
            _schema.SelectedIndex = Math.Max(0, Array.IndexOf(Schemas, schema ?? ""));
            _view.Items.AddRange(new object[] { "Design Transfer View", "Reference View" });
            _view.SelectedIndex = referenceView ? 1 : 0;
            // IFC4 has the two views in the Revit exporter, and IFC 4.3 too in the 2027 one; IFC2X3 goes out in the Coordination
            // View 2.0 (automatic may be IFC4, so the choice stays open there)
#if REVIT2027
            void ViewEnabled() => _view.Enabled = SchemaChoice is null or "IFC4" or "IFC4X3_ADD2";
#else
            void ViewEnabled() => _view.Enabled = SchemaChoice is null or "IFC4";
#endif
            _schema.SelectedIndexChanged += (s, e) => ViewEnabled();
            ViewEnabled();
            _clean.Text = CleanLabel;
            _clean.Checked = clean;
            _bases = bases.ToList();
            foreach (string name in _bases) _base.Items.Add(name);
            _base.SelectedIndex = Math.Max(0, _bases.IndexOf(chosenBase));
            _path.Text = path;
            Shown += (s, e) => ShowFileName();
            _path.Leave += (s, e) => ShowFileName();

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(UiKit.Px(10)), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiKit.Px(150)));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiKit.Px(140)));
            var notes = new List<Label>();

            void Row(string label, Control control, Control? extra = null)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiKit.Px(32)));
                layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
                layout.Controls.Add(control);
                layout.Controls.Add(extra ?? new Label());
            }

            Label Note(string text)
            {
                // the explanation right under the choice it describes, wrapped in the width of the column
                var note = new Label { Text = text, AutoSize = true, ForeColor = UiKit.Muted, Margin = UiKit.Px(3, 0, 3, 10) };
                notes.Add(note);
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(new Label());
                layout.Controls.Add(note);
                layout.Controls.Add(new Label());
                return note;
            }

            Row(Tr.T("Versão IFC:"), _schema);
            Note(Tr.T("Automático usa o esquema que os .ids pedem. A versão é a mesma das Configurações e vale para o projeto."));
#if REVIT2027
            Row(Tr.T("Vista:"), _view);
            Note(Tr.T("Reference View: geometria simplificada, para coordenação e consulta. Design Transfer View: geometria mais completa, para levar o modelo a outro programa. Vale para o IFC4 e o IFC 4.3; o IFC2X3 sai na Coordination View 2.0."));
#else
            Row(Tr.T("Vista (IFC4):"), _view);
            Note(Tr.T("Reference View: geometria simplificada, para coordenação e consulta. Design Transfer View: geometria mais completa, para levar o modelo a outro programa. Aqui a escolha vale para o IFC4; IFC2X3 sai na Coordination View 2.0 e o IFC 4.3 na Design Transfer View."));
#endif
            Row("", _clean);
#if REVIT2027
            Note(Tr.T("Deixa no IFC só os Pset_ e Qto_ que as fichas pedem ou que estão preenchidos no modelo, sem os conjuntos internos do Revit, de material e de tabelas. A geometria e as informações obrigatórias ficam."));
#else
            Note(Tr.T("O exportador do Revit 2026 não escolhe os conjuntos um a um: se alguma ficha pede um Pset_ comum, saem todos os Pset_ comuns. Ficam fora os conjuntos internos do Revit, de material e de tabelas, e os Pset_ comuns quando as fichas só pedem quantidades. A geometria e as informações obrigatórias ficam."));
#endif
            Row(Tr.T("Configuração base:"), _base);
            string baseText = Tr.T("Coordenadas, fase, vista, nível de detalhe e o resto vêm da configuração escolhida (as do projeto, criadas na janela de exportação do Revit). O plugin define a versão, os conjuntos e as quantidades.");
            var baseNote = Note(baseText);
            // the note follows the base chosen (live test of 14/12/2026: it was computed only for the base at open)
            void BaseNote() => baseNote.Text = baseText + (asksLinks(BaseName) ? " " + Tr.T("Os vínculos só saem pelas Opções avançadas.") : "");
            _base.SelectedIndexChanged += (s, e) => BaseNote();
            BaseNote();
            Row(Tr.T("Arquivo:"), _path, UiKit.Button(Tr.T("Selecionar..."), (s, e) => PickFile()));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(new Label());
            layout.Resize += (s, e) =>
            {
                int width = Math.Max(UiKit.Px(200), layout.ClientSize.Width - UiKit.Px(320));
                foreach (var note in notes) note.MaximumSize = new Size(width, 0);
            };

            var export = UiKit.PrimaryButton(Tr.T("Exportar"), (s, e) => Confirm(), 110);
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => Close());
            var advanced = UiKit.Button(Tr.T("Opções avançadas..."), (s, e) =>
            {
                Advanced = true;
                DialogResult = DialogResult.OK;
                Close();
            }, 150);
            Controls.Add(layout);
            Controls.Add(UiKit.Footer(new Label { Text = Tr.T("Opções avançadas abre a janela de exportação do Revit.") }, advanced, cancel, export));
            AcceptButton = export;
            CancelButton = cancel;
        }

        private readonly ToolTip _pathTip = new ToolTip();

        /// <summary>
        /// A long path shows its end, the .ifc name, and the whole path in the tip (test report of 15/12/2026: the box showed the
        /// start of the path and cut the file name).
        /// </summary>
        private void ShowFileName()
        {
            _pathTip.SetToolTip(_path, _path.Text);
            if (!_path.IsHandleCreated) return;
            _path.SelectionStart = _path.Text.Length;
            _path.SelectionLength = 0;
            _path.ScrollToCaret();
        }

        private void PickFile()
        {
            string current = _path.Text.Trim().Trim('"');
            using var picker = new SaveFileDialog
            {
                Title = Tr.T("Arquivo IFC"),
                Filter = Tr.T("Arquivos IFC (*.ifc)|*.ifc"),
                FileName = current.Length > 0 ? Path.GetFileName(current) : "",
                InitialDirectory = current.Length > 0 && Directory.Exists(Path.GetDirectoryName(current)) ? Path.GetDirectoryName(current) : "",
                OverwritePrompt = true,
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            _path.Text = picker.FileName;
            ShowFileName();
        }

        private void Confirm()
        {
            string path = _path.Text.Trim().Trim('"');
            try
            {
                if (path.Length == 0 || Path.GetFileNameWithoutExtension(path).Length == 0) throw new ArgumentException(Tr.T("escolha o arquivo IFC."));
                if (!path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)) path += ".ifc";
                path = Path.GetFullPath(path);
                string? folder = Path.GetDirectoryName(path);
                if (folder == null || !Directory.Exists(folder)) throw new ArgumentException(Tr.T("a pasta não existe: ") + folder);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                MessageBox.Show(this, Tr.T("Arquivo inválido: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (File.Exists(path) && MessageBox.Show(this, Tr.T("O arquivo já existe. Substituir?") + Environment.NewLine + path, Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            FilePath = path;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
