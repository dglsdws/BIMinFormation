using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Core.Profile;
using BIMinFormation.Revit.Adapter;
using Form = System.Windows.Forms.Form;
using Panel = System.Windows.Forms.Panel;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Links an .ids property to a parameter Revit already has. Shows the element and type parameters that suit the
    /// property, with the value as it comes out in the IFC; the one with the most similar name is suggested, and it only
    /// applies once confirmed. For material properties it offers the element material calculated by the plugin.
    /// </summary>
    internal sealed class LinkForm : Form
    {
        private readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };

        private readonly ComboBox _scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiKit.Px(460) };
        private readonly string? _specification;
        private readonly string _entity;
        private readonly Button _link;

        /// <summary>Chosen parameter (name, or <see cref="ParameterMapping.DerivedMaterial"/>); <c>null</c> = no link.</summary>
        public string? Chosen { get; private set; }

        /// <summary>Applies only to the elements of the specification (the default when there is one).</summary>
        public string? ScopeSpecification => _specification != null && _scope.SelectedIndex == 0 ? _specification : null;

        /// <summary>Applies only to the element's entity; <c>null</c> with the specification scope or for every entity.</summary>
        public string? ScopeEntity => _scope.SelectedIndex == (_specification != null ? 1 : 0) ? _entity : null;


        /// <summary>The chosen parameter, with the identifier that does not change with the language; <c>null</c> for the calculated material.</summary>
        public LinkCandidate? ChosenCandidate => Chosen == null ? null : _candidates.FirstOrDefault(c => c.Name == Chosen);

        private readonly IReadOnlyList<LinkCandidate> _candidates;

        internal int CandidateCount => _list.Items.Count;

        internal string? Suggested => _list.SelectedItems.Count == 0 ? _initial : (string)_list.SelectedItems[0].Tag!;

        private readonly string? _initial;

        /// <summary>Selected row in the list (tests).</summary>
        internal string? SelectedName => _list.SelectedItems.Count == 0 ? null : (string)_list.SelectedItems[0].Tag!;

        private void SelectInitial()
        {
            var selected = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => (string)i.Tag! == _initial);
            if (selected == null) return;
            selected.Selected = true;
            selected.Focused = true;
            selected.EnsureVisible();
            _list.Focus();
            _link.Enabled = true;
        }

        /// <param name="weightPreview">Weight calculated by the plugin for this element (or why not), offered for a mass property.</param>
        /// <param name="specification">Specification of the element (the default scope: the link applies to its elements only).</param>
        public LinkForm(string property, string detail, string entity, IReadOnlyList<LinkCandidate> candidates,
            string? materialPreview, ParameterMapping? current, string? weightPreview = null, string? specification = null)
        {
            _specification = specification;
            _entity = entity;
            _candidates = candidates;
            UiKit.Setup(this, Tr.T("BIMinFormation — Vincular ao Revit"), new Size(820, 520));
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;

            _list.Columns.Add(Tr.T("Parâmetro do Revit"), UiKit.Px(260));
            _list.Columns.Add(Tr.T("Valor (como sai no IFC)"), UiKit.Px(220));
            _list.Columns.Add(Tr.T("Onde"), UiKit.Px(90));
            _list.Columns.Add(Tr.T("Sugestão"), UiKit.Px(90));

            if (materialPreview != null)
            {
                var item = new ListViewItem(new[] { Tr.T("Material do elemento (todos ou um deles, escolhido no Preencher)"), materialPreview, Tr.T("camadas"), "" })
                {
                    Tag = ParameterMapping.DerivedMaterial,
                };
                _list.Items.Add(item);
            }

            if (weightPreview != null)
            {
                _list.Items.Add(new ListViewItem(new[] { Tr.T("Peso calculado (volume de cada material × densidade)"), weightPreview, Tr.T("materiais"), "" })
                {
                    Tag = ParameterMapping.DerivedWeight,
                });
            }

            foreach (var candidate in candidates)
            {
                _list.Items.Add(new ListViewItem(new[]
                {
                    candidate.Name,
                    candidate.Value,
                    candidate.OnType ? Tr.T("tipo") : Tr.T("instância"),
                    candidate.Score >= 1 ? "★★★" : candidate.Score >= 0.5 ? "★★" : candidate.Score > 0 ? "★" : "",
                })
                {
                    Tag = candidate.Name,
                });
            }

            // initial selection: the current link, otherwise the best suggestion (a very similar name)
            string? initial = current?.Parameter
                              ?? (materialPreview != null ? ParameterMapping.DerivedMaterial : null)
                              ?? candidates.FirstOrDefault(c => c.Score >= 0.5)?.Name
                              ?? (weightPreview != null ? ParameterMapping.DerivedWeight : null);
            _initial = _list.Items.Cast<ListViewItem>().Any(i => (string)i.Tag! == initial) ? initial : null;
            // the initial selection goes after the window shows: in the list HandleCreated the items have not reached Windows
            // yet (index -1, exception and an empty list)
            Shown += (s, e) => SelectInitial();

            // scope: the specification of the element (default), its entity, or every entity with the property
            if (specification != null) _scope.Items.Add(Tr.T("Só para os elementos da ficha ") + specification);
            _scope.Items.Add(Tr.T("Só para ") + entity + Tr.T(" (todas as fichas dessa entidade)"));
            _scope.Items.Add(Tr.T("Para todas as entidades com esta propriedade"));
            _scope.SelectedIndex = current == null ? 0
                : current.Specification != null && specification != null ? 0
                : current.Entity != null ? (specification != null ? 1 : 0)
                : _scope.Items.Count - 1;

            var header = new Label
            {
                Text = property + "\n" + detail,
                Dock = DockStyle.Top,
                Height = UiKit.Px(48),
                Padding = UiKit.Px(8, 6, 8, 0),
            };
            var note = new Label
            {
                Text = Tr.T("O valor vem do vinculado: o exportador o lê na hora de exportar ou, quando precisa (quantidades, Revit 2027, ")
                       + Tr.T("valores calculados), o plugin o copia a cada Aplicar e Exportar."),
                Dock = DockStyle.Bottom,
                Height = UiKit.Px(40),
                Padding = UiKit.Px(8, 4, 8, 0),
                ForeColor = UiKit.Muted,
            };
            var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = UiKit.Px(34), Padding = UiKit.Px(8, 4, 8, 0) };
            options.Controls.Add(new Label { Text = Tr.T("Vale para:"), AutoSize = true, Padding = UiKit.Px(0, 4, 4, 0) });
            options.Controls.Add(_scope);

            var body = new Panel { Dock = DockStyle.Fill, Padding = UiKit.Px(8, 0, 8, 0) };
            body.Controls.Add(_list);

            _link = UiKit.Button(Tr.T("Vincular"), (s, e) => Confirm());
            var remove = UiKit.Button(Tr.T("Sem vínculo"), (s, e) => { Chosen = null; DialogResult = DialogResult.OK; Close(); }, 120);
            remove.Enabled = current != null;
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => Close());
            var footer = UiKit.Footer(new Label { Text = candidates.Count + Tr.T(" parâmetro(s) compatível(is)") }, remove, _link, cancel);
            AcceptButton = _link;
            CancelButton = cancel;

            Controls.Add(body);
            Controls.Add(options);
            Controls.Add(note);
            Controls.Add(footer);
            Controls.Add(header);

            _list.SelectedIndexChanged += (s, e) => _link.Enabled = _list.SelectedItems.Count > 0;
            _list.DoubleClick += (s, e) => Confirm();
            _link.Enabled = _initial != null;
        }

        private void Confirm()
        {
            if (_list.SelectedItems.Count == 0) return;
            Chosen = (string)_list.SelectedItems[0].Tag!;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
