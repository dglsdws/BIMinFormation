using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Core.Profile;
using BIMinFormation.Exporter;
using ComboBox = System.Windows.Forms.ComboBox;
using Form = System.Windows.Forms.Form;
using TextBox = System.Windows.Forms.TextBox;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Settings window: the source of the .ids (one file, or one folder read with its subfolders), target schema, parameter
    /// file, language, standalone PropertySets file and parameter cleanup; imports and exports the profile as JSON. "Save to
    /// project" writes the profile to the .rvt (without saving the file). The plugin only reads the .ids files.
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private readonly ExporterCatalog _exporter;
        // a single source (feedback of 09/12/2026): an .ids file or a folder read recursively
        private readonly TextBox _source = new TextBox { Dock = DockStyle.Fill };
        // files chosen one by one in a profile saved before the single source: kept while the source is not changed
        private List<string> _legacyFiles = new List<string>();
        private string? _legacyFolder;
        private readonly ComboBox _schema = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(200) };
        private readonly TextBox _parameters = new TextBox { Dock = DockStyle.Fill };
        private readonly CheckBox _mapAll = new CheckBox
        {
            Text = Tr.T("Mapear todas as fichas da fonte (por padrão, só as fichas em uso no modelo)"),
            AutoSize = true,
        };
        private readonly CheckBox _onlyRequested = new CheckBox
        {
            Text = Tr.T("Exportar só os Pset_ e Qto_ que as fichas pedem"),
            AutoSize = true,
        };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = false };

        // interface language: a user preference, not a project one
        private readonly ComboBox _language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(260) };
        // a view preference of the user: the field windows show what the exporter of this Revit does not write
        private readonly CheckBox _showNotExported = new CheckBox { AutoSize = true };

        /// <summary>The field windows show the fields the exporter does not write.</summary>
        public bool ShowNotExported => _showNotExported.Checked;

        private static readonly string[] Languages = { PluginSettings.Auto, Tr.Portuguese, Tr.English };

        // theme of the windows: a user preference (plan, I.15 U6)
        private readonly ComboBox _theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(260) };

        private static readonly string[] Themes = { PluginSettings.Auto, "light", "dark" };

        /// <summary>Theme choice: <c>auto</c> (follow Revit), <c>light</c> or <c>dark</c>.</summary>
        public string ThemeChoice => Themes[Math.Max(0, _theme.SelectedIndex)];

        /// <summary>Language choice: <c>auto</c>, <c>pt-BR</c> or <c>en</c>.</summary>
        public string LanguageChoice => Languages[Math.Max(0, _language.SelectedIndex)];

        private bool _loading;

        public ProjectProfile Profile { get; private set; }

        /// <summary>The user asked for the parameter cleanup (the window closes and the command opens the list).</summary>
        public bool CleanupRequested { get; private set; }

        /// <summary>The user asked for the standalone PropertySets file (the window closes and the command asks where to save).</summary>
        public bool PropertySetsFileRequested { get; private set; }

        public SettingsForm(ProjectProfile profile, ExporterCatalog exporter, string language = PluginSettings.Auto, bool showNotExported = false,
            string theme = PluginSettings.Auto)
        {
            _theme.Items.AddRange(new object[] { Tr.T("Seguir o Revit"), Tr.T("Claro"), Tr.T("Escuro") });
            _theme.SelectedIndex = Math.Max(0, Array.IndexOf(Themes, theme));
            _showNotExported.Text = Tr.T("Mostrar campos que o exportador não escreve");
            _showNotExported.Checked = showNotExported;
            // language names always in their own language, so that whoever does not read the other one finds theirs
            _language.Items.AddRange(new object[] { Tr.T("Automático (idioma do Revit)"), "Português (Brasil)", "English" });
            _language.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, language));
            Profile = ProjectProfile.FromJson(profile.ToJson());
            _exporter = exporter;
            UiKit.Setup(this, Tr.T("BIMinFormation — Configurações"), new Size(820, 640));

            _schema.Items.AddRange(new object[] { Tr.T("Automático (dos .ids)"), "IFC2X3", "IFC4", "IFC4X3_ADD2" });

            // three tabs (plan, I.25 A4): Projeto, Aparência, Manutenção
            var tabs = new HiddenTabs { Dock = DockStyle.Fill };
            TableLayoutPanel Page(string title)
            {
                var page = new TabPage(title);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(UiKit.Px(10)), AutoScroll = true };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiKit.Px(150)));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiKit.Px(140)));
                page.Controls.Add(layout);
                tabs.TabPages.Add(page);
                return layout;
            }

            void Row(TableLayoutPanel layout, string label, Control control, Control? extra = null, float height = 32)
            {
                layout.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, UiKit.Px((int)height)) : new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
                layout.Controls.Add(control);
                layout.Controls.Add(extra ?? new Label());
            }

            void Fill(TableLayoutPanel layout)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.Controls.Add(new Label());
            }

            var project = Page(Tr.T("Projeto"));
            // one button: a file or a folder (the folder dialog does not show the files, so the choice comes first)
            var sourceMenu = new ContextMenuStrip();
            sourceMenu.Items.Add(Tr.T("Um arquivo .ids..."), null, (s, e) => PickFile());
            sourceMenu.Items.Add(Tr.T("Uma pasta (com subpastas)..."), null, (s, e) => PickFolder());
            Button? sourceButton = null;
            sourceButton = UiKit.Button(Tr.T("Fonte..."), (s, e) => sourceMenu.Show(sourceButton!, new Point(0, sourceButton!.Height)));
            Row(project, Tr.T("Fonte dos .ids:"), _source, sourceButton);
            // the summary and the warnings right under the source they describe (no "Situação:" label)
            _status.AutoSize = true;
            _status.Dock = DockStyle.Top;
            _status.Margin = UiKit.Px(3, 0, 3, 8);
            Row(project, "", _status, null, 0);
            // the warnings wrap in the width of the column
            project.Resize += (s, e) => _status.MaximumSize = new Size(Math.Max(UiKit.Px(200), project.ClientSize.Width - UiKit.Px(320)), 0);
            Row(project, Tr.T("Esquema IFC alvo:"), _schema);
            Row(project, Tr.T("Parâmetros:"), _parameters, UiKit.Button(Tr.T("Selecionar..."), (s, e) => PickParameters()));
            Row(project, "", _onlyRequested);
            Row(project, "", _mapAll);
            Fill(project);
            new ToolTip { AutoPopDelay = 20000 }.SetToolTip(_onlyRequested,
                Tr.T("Protocolos costumam pedir que o IFC não leve informação além da exigida. No Revit 2027 saem só os conjuntos e ")
                + Tr.T("as propriedades padrão pedidos; do 2023 ao 2026 o exportador só liga ou desliga os conjuntos comuns inteiros: ")
                + Tr.T("ficam desligados quando nenhuma ficha pede um Pset_ padrão. Os conjuntos das fichas (ex.: BIMPR) sempre saem.")
                + Tr.T(" O que você preencheu num Pset_ padrão também sai."));

            var look = Page(Tr.T("Aparência"));
            Row(look, Tr.T("Idioma:"), _language);
            Row(look, Tr.T("Tema:"), _theme);
            Row(look, "", _showNotExported);
            Fill(look);
            new ToolTip { AutoPopDelay = 20000 }.SetToolTip(_showNotExported,
                Tr.T("Nas janelas Projeto, Elementos Espaciais e Elementos, mostra também os campos do esquema IFC que o exportador ")
                + Tr.T("desta versão do Revit não escreve (só leitura). Sem esta opção, eles aparecem só quando um .ids os exige."));

            var care = Page(Tr.T("Manutenção"));
            Label Note(string text) => new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = UiKit.Muted };
            var cleanup = UiKit.Button(Tr.T("Limpar parâmetros..."), (s, e) =>
            {
                CleanupRequested = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }, 140);
            Row(care, Tr.T("Parâmetros:"), Note(Tr.T("Apaga do projeto os parâmetros do plugin que o mapeamento atual não usa.")), cleanup);
            var propertySets = UiKit.Button(Tr.T("Salvar..."), (s, e) =>
            {
                PropertySetsFileRequested = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }, 140);
            new ToolTip().SetToolTip(propertySets, Tr.T("Gera o arquivo de PropertySets das fichas em uso, com os avisos e as opções de exportação."));
            Row(care, "PropertySets:", Note(Tr.T("Arquivo avulso, para exportar sem o botão Exportar IFC.")), propertySets);
            Fill(care);

            var import = UiKit.Button(Tr.T("Importar perfil..."), (s, e) => Import(), 130);
            var export = UiKit.Button(Tr.T("Exportar perfil..."), (s, e) => Export(), 130);
            var save = UiKit.PrimaryButton(Tr.T("Salvar no projeto"), (s, e) => Save(), 140);
            var close = UiKit.Button(Tr.T("Fechar"), (s, e) => Close());
            Controls.Add(tabs);
            Controls.Add(UiKit.TabStrip(tabs));
            // tabs → content → footer; the main action at the right end (plan, I.25)
            Controls.Add(UiKit.Footer(new Label { Text = Tr.T("O .rvt não é salvo: o perfil entra no modelo e você salva quando quiser.") },
                import, export, close, save));
            CancelButton = close;

            _source.Leave += (s, e) => Evaluate();
            _schema.SelectedIndexChanged += (s, e) => Evaluate();
            Show(Profile);
        }

        private void Show(ProjectProfile profile)
        {
            _loading = true;
            _legacyFiles = new List<string>();
            _legacyFolder = null;
            if (profile.IdsFiles.Count == 1 && !string.IsNullOrEmpty(profile.IdsFolder))
            {
                _source.Text = Path.IsPathRooted(profile.IdsFiles[0]) ? profile.IdsFiles[0] : Path.Combine(profile.IdsFolder, profile.IdsFiles[0]);
            }
            else
            {
                _source.Text = profile.IdsFolder ?? "";
                if (profile.IdsFiles.Count > 1)
                {
                    _legacyFiles = profile.IdsFiles.ToList();
                    _legacyFolder = profile.IdsFolder;
                }
            }

            _parameters.Text = profile.ParametersFile ?? "";
            _mapAll.Checked = profile.MapAllSpecifications;
            _onlyRequested.Checked = profile.ExportOnlyRequested;
            _schema.SelectedItem = profile.TargetSchema ?? Tr.T("Automático (dos .ids)");
            if (_schema.SelectedIndex < 0) _schema.SelectedIndex = 0;
            _loading = false;
            Evaluate();
        }

        /// <summary>
        /// Copies the screen to the profile. A file: its folder and its name. A folder: the folder and no file list (every
        /// .ids in it and in its subfolders). A profile with files chosen one by one keeps them while the source stays.
        /// </summary>
        private ProjectProfile Collect()
        {
            var profile = ProjectProfile.FromJson(Profile.ToJson());
            var (folder, files) = ProjectProfile.FromSource(_source.Text);
            profile.IdsFolder = folder;
            profile.IdsFiles = files.Count == 0 && _legacyFiles.Count > 0 && string.Equals(folder, _legacyFolder, StringComparison.OrdinalIgnoreCase)
                ? _legacyFiles.ToList()
                : files;

            profile.TargetSchema = _schema.SelectedIndex <= 0 ? null : _schema.SelectedItem as string;
            profile.ParametersFile = _parameters.Text.Trim().Length == 0 ? null : _parameters.Text.Trim();
            profile.MapAllSpecifications = _mapAll.Checked;
            profile.ExportOnlyRequested = _onlyRequested.Checked;
            return profile;
        }

        private void Evaluate()
        {
            if (_loading) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                var status = ProfileStatus.Evaluate(Collect(), _exporter);
                _status.Text = status.Summary + (status.Messages.Count > 0 ? "\n• " + string.Join("\n• ", status.Messages) : "");
                _status.ForeColor = status.Level == StatusLevel.Ok ? UiKit.Done : status.Level == StatusLevel.Warning ? UiKit.Warning : UiKit.Pending;
            }
            catch (Exception ex)
            {
                _status.Text = Tr.T("Falha ao ler os .ids: ") + ex.Message;
                _status.ForeColor = UiKit.Pending;
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        /// <summary>The folder the source is in (or is), to open the dialogs there.</summary>
        private string SourceFolder()
        {
            string source = _source.Text.Trim().Trim('"');
            if (Directory.Exists(source)) return source;
            return File.Exists(source) ? Path.GetDirectoryName(Path.GetFullPath(source)) ?? "" : "";
        }

        private void PickFolder()
        {
            using var picker = new FolderBrowserDialog
            {
                Description = Tr.T("Pasta com os arquivos .ids recebidos (lida com as subpastas)"),
                SelectedPath = SourceFolder(),
                ShowNewFolderButton = false,
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            _source.Text = picker.SelectedPath;
            _legacyFiles = new List<string>();
            Evaluate();
        }

        private void PickFile()
        {
            using var picker = new OpenFileDialog
            {
                Title = Tr.T("Arquivo .ids recebido"),
                Filter = Tr.T("Arquivos IDS (*.ids)|*.ids|Todos os arquivos (*.*)|*.*"),
                InitialDirectory = SourceFolder(),
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            _source.Text = picker.FileName;
            _legacyFiles = new List<string>();
            Evaluate();
        }

        private void PickParameters()
        {
            using var picker = new SaveFileDialog
            {
                Title = Tr.T("Arquivo de parâmetros compartilhados do plugin"),
                Filter = Tr.T("Parâmetros compartilhados (*.txt)|*.txt"),
                FileName = _parameters.Text.Length > 0 ? Path.GetFileName(_parameters.Text) : "BIMinFormation-parametros.txt",
                OverwritePrompt = false,
            };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                _parameters.Text = picker.FileName;
            }
        }

        private void Import()
        {
            using var picker = new OpenFileDialog { Filter = Tr.T("Perfil do BIMinFormation (*.json)|*.json") };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Profile = ProjectProfile.FromJson(File.ReadAllText(picker.FileName));
                Show(Profile);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Tr.T("Perfil inválido: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Export()
        {
            using var picker = new SaveFileDialog { Filter = Tr.T("Perfil do BIMinFormation (*.json)|*.json"), FileName = "BIMinFormation-perfil.json" };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                File.WriteAllText(picker.FileName, Collect().ToJson(), new System.Text.UTF8Encoding(false));
            }
        }

        private void Save()
        {
            // an invalid path (e.g. a character Windows refuses, Revit 2023 / .NET Framework) says so and keeps the window open
            // (report of 10/12/2026: an exception not handled)
            try
            {
                Profile = Collect();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Tr.T("Fonte inválida: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
