using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;
using RadioButton = System.Windows.Forms.RadioButton;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// "Vincular a um parâmetro do Revit" (plan, I.10 F3): the parameters of the element and of its type that suit the field
    /// (compatible and with the most similar names first), the sources the plugin calculates, and where the link holds: the
    /// specification, the entity or every element. The link is a rule of the profile, saved on Apply.
    /// </summary>
    internal sealed class LinkForm : Form
    {
        private readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };

        private readonly RadioButton _bySpecification = new RadioButton { AutoSize = true };
        private readonly RadioButton _byEntity = new RadioButton { AutoSize = true };
        private readonly RadioButton _all = new RadioButton { AutoSize = true };

        /// <summary>The source chosen (a parameter name, or a calculated source such as <c>@Material</c>).</summary>
        public LinkCandidate? Chosen { get; private set; }

        /// <summary>The scope: the specification (or <c>null</c>), the entity (or <c>null</c>); both null = every element.</summary>
        public string? Specification => _bySpecification.Checked ? _specification : null;

        public string? Entity => _byEntity.Checked ? _entity : null;

        private readonly string? _specification;
        private readonly string? _entity;

        /// <param name="entity">The entity of the scope "by entity"; <c>null</c> = the elements chosen have different entities
        /// (<paramref name="entities"/> says which), and that scope is off (I.14 R3-07).</param>
        public LinkForm(string field, IReadOnlyList<LinkCandidate> candidates, string? specification, string? entity, string entities, string? current)
        {
            _specification = specification;
            _entity = entity;
            UiKit.Setup(this, Tr.T("Vincular a um parâmetro do Revit"), new Size(760, 560));
            MinimizeBox = false;
            _list.Columns.Add(Tr.T("Parâmetro"), UiKit.Px(260));
            _list.Columns.Add(Tr.T("Valor neste elemento"), UiKit.Px(220));
            _list.Columns.Add(Tr.T("Onde"), UiKit.Px(90));
            _list.Columns.Add(Tr.T("Tipo de dado"), UiKit.Px(120));
            foreach (var candidate in candidates)
            {
                string where = candidate.Name.StartsWith("@") ? Tr.T("calculado") : candidate.OnType ? Tr.T("tipo") : Tr.T("instância");
                var line = new ListViewItem(new[]
                {
                    candidate.Name.StartsWith("@") ? Services.FieldService.LinkText(candidate.Name) : candidate.Name,
                    candidate.Value, where, candidate.Compatible ? Tr.T("compatível") : Tr.T("incompatível"),
                }) { Tag = candidate };
                if (!candidate.Compatible) line.ForeColor = UiKit.Muted;
                _list.Items.Add(line);
                if (candidate.Name == current) line.Selected = true;
            }

            if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0 && candidates[0].Compatible) _list.Items[0].Selected = true;

            string intro = Tr.T("O valor de ") + field + Tr.T(" passa a vir do parâmetro escolhido (o mais parecido primeiro). ")
                           + Tr.T("O vínculo é uma regra do perfil do projeto: vale para os elementos do alcance escolhido e é gravado ao Aplicar.");
            var label = new Label { Text = intro, Dock = DockStyle.Top, AutoSize = false, Padding = UiKit.Px(12, 8, 12, 8) };
            label.Height = TextRenderer.MeasureText(intro, UiKit.Font, new Size(UiKit.Px(720), 0), TextFormatFlags.WordBreak).Height + UiKit.Px(20);

            _bySpecification.Text = Tr.T("Só nos elementos da ficha ") + (specification ?? "-");
            _bySpecification.Enabled = specification != null;
            _byEntity.Text = entity != null ? Tr.T("Em todo ") + entity
                : Tr.T("Em toda a entidade (os escolhidos têm entidades diferentes: ") + entities + ")";
            _byEntity.Enabled = entity != null;
            _all.Text = Tr.T("Em todos os elementos");
            (specification != null ? _bySpecification : entity != null ? _byEntity : _all).Checked = true;
            var scope = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = UiKit.Px(12, 6, 12, 6) };
            scope.Controls.Add(new Label { Text = Tr.T("Alcance:"), AutoSize = true, Padding = UiKit.Px(0, 4, 8, 0) });
            scope.Controls.AddRange(new Control[] { _bySpecification, _byEntity, _all });

            var ok = UiKit.PrimaryButton(Tr.T("Vincular"), (s, e) =>
            {
                Chosen = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as LinkCandidate : null;
                if (Chosen == null) return;
                if (!Chosen.Compatible && MessageBox.Show(this, Tr.T("O tipo de dado do parâmetro não combina com o do campo. Vincular mesmo assim?"), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    return;
                }

                DialogResult = DialogResult.OK;
            });
            var cancel = UiKit.Button(Tr.T("Cancelar"), (s, e) => DialogResult = DialogResult.Cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            _list.DoubleClick += (s, e) => ok.PerformClick();
            Controls.Add(_list);
            Controls.Add(label);
            Controls.Add(scope);
            Controls.Add(UiKit.Footer(new Label(), cancel, ok)); // the main action at the right end (plan, I.25)
        }
    }
}
