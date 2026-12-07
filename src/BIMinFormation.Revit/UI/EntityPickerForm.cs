using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Core.Classification;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// What the element is in the IFC: the entity and the predefined type. First the entities the specifications use (with
    /// the specifications that then apply to the element), then every other physical entity of the schema. Search ignoring
    /// accents and case; OK / Cancel / Clear.
    /// </summary>
    internal sealed class EntityPickerForm : Form
    {
        private sealed class Option
        {
            public string Entity = "";
            public string? Predefined;
            public string Specifications = "";
        }

        private readonly List<Option> _all = new List<Option>();
        private readonly IfcSchemaCatalog _catalog;
        private readonly IfcSchemaVersion _schema;
        private readonly TextBox _search = new TextBox { Dock = DockStyle.Fill };
        private readonly Label _count = new Label { Dock = DockStyle.Right, Width = UiKit.TextWidth(Tr.T("0000 de 0000 entidades")), TextAlign = ContentAlignment.MiddleRight };
        private readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            ShowItemToolTips = true,
        };
        private readonly ComboBox _predefined = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(240), Enabled = false };

        /// <summary>The chosen entity and predefined type; <c>null</c> with Clear.</summary>
        public ClassificationAction? Result { get; private set; }

        public bool Cleared { get; private set; }

        /// <summary>For the tests inside Revit.</summary>
        internal int ListCount => _list.Items.Count;

        internal void Search(string text) => _search.Text = text;

        public EntityPickerForm(ClassificationScheme scheme, IfcSchemaVersion schema, int rows, string? current)
        {
            _schema = schema;
            _catalog = IfcSchemaCatalog.For(schema);
            UiKit.Setup(this, Tr.T("BIMinFormation — Escolher entidade IFC"), new Size(900, 600));

            // the entities of the specifications first, then the other physical entities of the schema
            foreach (var option in scheme.Entities)
            {
                _all.Add(new Option
                {
                    Entity = option.Entity,
                    Predefined = option.PredefinedType,
                    Specifications = string.Join("; ", option.Specifications.Select(s => s.Name)),
                });
            }

            var listed = new HashSet<string>(_all.Select(o => o.Entity), StringComparer.OrdinalIgnoreCase);
            foreach (var entity in _catalog.Entities.Where(e => !e.IsAbstract && _catalog.IsSubtypeOf(e.Name, "IfcElement") && !listed.Contains(e.Name))
                         .OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                _all.Add(new Option { Entity = entity.Name });
            }

            _list.Columns.Add(Tr.T("Entidade"), UiKit.Px(240));
            _list.Columns.Add(Tr.T("Tipo predefinido"), UiKit.Px(150));
            _list.Columns.Add(Tr.T("Fichas que passam a valer"), UiKit.Px(460));

            var top = new Panel { Dock = DockStyle.Top, Height = UiKit.Px(34), Padding = UiKit.Px(8, 6, 8, 2) };
            top.Controls.Add(_search);
            top.Controls.Add(_count);
            top.Controls.Add(new Label { Text = Tr.T("Pesquisar:"), Dock = DockStyle.Left, Width = UiKit.TextWidth(Tr.T("Pesquisar:")), TextAlign = ContentAlignment.MiddleLeft });

            var predefinedPanel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = UiKit.Px(34), Padding = UiKit.Px(8, 4, 8, 0) };
            predefinedPanel.Controls.Add(new Label { Text = Tr.T("Tipo predefinido:"), AutoSize = true, Padding = UiKit.Px(0, 6, 0, 0) });
            predefinedPanel.Controls.Add(_predefined);
            var note = new Label
            {
                Text = Tr.T("As fichas que dependem de valores (propriedades, material) passam a valer conforme o Preencher Parâmetros."),
                Dock = DockStyle.Bottom,
                Height = UiKit.Px(24),
                Padding = UiKit.Px(8, 4, 8, 0),
                ForeColor = UiKit.Muted,
            };

            var ok = UiKit.Button(Tr.T("OK"), (s, e) => Confirm());
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => Close());
            var clear = UiKit.Button(Tr.T("Limpar"), (s, e) => { Cleared = true; DialogResult = DialogResult.OK; Close(); });
            var footer = UiKit.Footer(new Label { Text = rows > 1 ? Tr.T("Aplicar a ") + rows + Tr.T(" linhas selecionadas") : "" }, clear, ok, cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            var body = new Panel { Dock = DockStyle.Fill, Padding = UiKit.Px(8, 0, 8, 0) };
            body.Controls.Add(_list);
            Controls.Add(body);
            Controls.Add(note);
            Controls.Add(predefinedPanel);
            Controls.Add(footer);
            Controls.Add(top);

            _search.TextChanged += (s, e) => Fill();
            _search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Down && _list.Items.Count > 0)
                {
                    _list.Focus();
                    _list.Items[0].Selected = true;
                    e.Handled = true;
                }
            };
            _list.SelectedIndexChanged += (s, e) => Selected();
            _list.DoubleClick += (s, e) => Confirm();
            Fill();
            if (current != null)
            {
                var item = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => string.Equals(((Option)i.Tag!).Entity, current, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    item.Selected = true;
                    item.EnsureVisible();
                }
            }

            Shown += (s, e) => _search.Focus();
        }

        private static string Normalize(string text) => PortugueseComparer.RemoveAccents(text).ToLowerInvariant();

        private void Fill()
        {
            string[] terms = Normalize(_search.Text).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var option in _all)
            {
                // the official Portuguese name of the entity (bSDD): "parede" finds IfcWall
                string entity = BsddNames.WithName(option.Entity, BsddNames.Class(option.Entity));
                string haystack = Normalize(entity + " " + option.Predefined + " " + option.Specifications);
                if (terms.Any(t => !haystack.Contains(t))) continue;
                _list.Items.Add(new ListViewItem(new[] { entity, option.Predefined ?? "", option.Specifications })
                {
                    Tag = option,
                    ToolTipText = option.Specifications.Length > 0 ? option.Specifications.Replace("; ", "\n") : Tr.T("nenhuma ficha vale só por esta entidade"),
                });
            }

            _list.EndUpdate();
            _count.Text = _list.Items.Count + Tr.T(" de ") + _all.Count + Tr.T(" entidades");
        }

        private void Selected()
        {
            _predefined.Items.Clear();
            _predefined.Enabled = false;
            if (_list.SelectedItems.Count == 0) return;
            var option = (Option)_list.SelectedItems[0].Tag!;
            var values = _catalog.PredefinedTypes(option.Entity);
            if (values == null || values.Count == 0) return;
            _predefined.Items.Add(Tr.T("(nenhum)"));
            _predefined.Items.AddRange(values.Where(v => v != "NOTDEFINED" && v != "USERDEFINED").Cast<object>().ToArray());
            _predefined.Enabled = true;
            _predefined.SelectedItem = option.Predefined != null && values.Contains(option.Predefined) ? option.Predefined : Tr.T("(nenhum)");
        }

        private void Confirm()
        {
            if (_list.SelectedItems.Count == 0) return;
            var option = (Option)_list.SelectedItems[0].Tag!;
            string? predefined = _predefined.Enabled && _predefined.SelectedItem is string value && value != Tr.T("(nenhum)") ? value : null;
            Result = ClassificationAction.ForEntity(option.Entity, predefined, _schema);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
