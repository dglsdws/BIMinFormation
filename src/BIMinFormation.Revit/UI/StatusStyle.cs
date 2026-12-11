using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using BIMinFormation.Core.Fill;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Adapter;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// How the windows show what is met and what is pending, in one place (plan, I.10 F2: the same way as the Pre-validation).
    /// Lists (Elements, Spatial Elements): the name in the normal color and the situation to its right, colored, as the
    /// situation column of the Pre-validation grid; two states, pending and ok, no color = nothing required (decision of
    /// 10/12/2026). Fields panel: the situation column, with "to check" in orange and "changed" in blue. The legend squares use
    /// the colors of the view (<see cref="ViewColors"/>), as the Pre-validation legend.
    /// </summary>
    internal static class StatusStyle
    {
        /// <summary>"Changed, not applied yet": a color of its own, apart from "to check" (decision of 10/12/2026).</summary>
        public static Color Changed => UiKit.Theme.Changed;

        private sealed class Mark
        {
            public int Pending;

            /// <summary>A group: how many of its elements have requirements not met (0 = one element).</summary>
            public int Elements;
        }

        private static readonly ConditionalWeakTable<TreeNode, Mark> Marks = new ConditionalWeakTable<TreeNode, Mark>();

        /// <summary>
        /// Marks a node of a list. <paramref name="pending"/>: requirements not met; <c>null</c> = nothing required (no
        /// situation). <paramref name="elements"/>: a group, how many of its elements have requirements not met.
        /// </summary>
        public static void Paint(TreeNode node, int? pending, int elements = 0)
        {
            Marks.Remove(node);
            if (pending != null) Marks.Add(node, new Mark { Pending = pending.Value, Elements = elements });
        }

        /// <summary>The situation shown to the right of a node ("ok", "3 pendente(s)", "12 pendente(s) em 4", "" = nothing required).</summary>
        public static string StatusOf(TreeNode node)
        {
            if (!Marks.TryGetValue(node, out var mark)) return "";
            if (mark.Pending == 0) return "ok";
            return mark.Pending + Tr.T(" pendente(s)") + (mark.Elements > 0 ? Tr.T(" em ") + mark.Elements : "");
        }

        /// <summary>Color of the situation of a node.</summary>
        public static Color ColorOf(TreeNode node) =>
            !Marks.TryGetValue(node, out var mark) ? UiKit.Muted : mark.Pending > 0 ? UiKit.Pending : UiKit.Done;

        /// <summary>Color of the situation column of the fields panel.</summary>
        public static Color ColorOf(CellStatus? status) => status switch
        {
            CellStatus.Ok or CellStatus.Automatic => UiKit.Done,
            CellStatus.Changed => Changed,
            CellStatus.Manual => UiKit.Warning, // "a conferir", as in the Pre-validation
            CellStatus.Pending or CellStatus.Invalid or CellStatus.Prohibited => UiKit.Pending,
            _ => UiKit.Muted,
        };

        /// <summary>The legend of the lists: "■ pendente ■ ok · sem cor: nada exigido", docked at the top.</summary>
        public static Control Legend()
        {
            var legend = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = UiKit.Px(0, 2, 4, 4) };
            legend.Controls.Add(LegendMark(Tr.T("pendente"), ViewColor.Fail));
            legend.Controls.Add(LegendMark("ok", ViewColor.Ok));
            legend.Controls.Add(new Label { Text = Tr.T("sem cor: nada exigido"), AutoSize = true, ForeColor = UiKit.Muted, Padding = UiKit.Px(8, 3, 0, 0) });
            return legend;
        }

        /// <summary>One square of a legend, in the color the view gets (the Pre-validation legend uses it too).</summary>
        public static Label LegendMark(string text, ViewColor color)
        {
            var c = ViewColors.ColorOf(color);
            return new Label { Text = "■ " + text, AutoSize = true, Padding = UiKit.Px(8, 3, 0, 0), ForeColor = Color.FromArgb(c.Red, c.Green, c.Blue) };
        }

        /// <summary>
        /// Draws a node of a list (<see cref="TreeViewDrawMode.OwnerDrawText"/>): the name, highlighted when
        /// <paramref name="chosen"/>, and the situation to its right in its color.
        /// </summary>
        public static void DrawNode(TreeView tree, DrawTreeNodeEventArgs e, bool chosen)
        {
            if (e.Node == null || e.Bounds.IsEmpty) return;
            var font = e.Node.NodeFont ?? tree.Font;
            var size = TextRenderer.MeasureText(e.Node.Text, font);
            var bounds = new Rectangle(e.Bounds.X, e.Bounds.Y, size.Width + 2, e.Bounds.Height);
            // the line to the right of the name: the situation drawn before is cleared
            using (var clear = new SolidBrush(tree.BackColor))
            {
                e.Graphics.FillRectangle(clear, bounds.Right, e.Bounds.Y, Math.Max(0, tree.ClientSize.Width - bounds.Right), e.Bounds.Height);
            }

            using (var back = new SolidBrush(chosen ? UiKit.Theme.Highlight : tree.BackColor)) e.Graphics.FillRectangle(back, bounds);
            var color = chosen ? UiKit.Theme.HighlightText : e.Node.ForeColor.IsEmpty ? tree.ForeColor : e.Node.ForeColor;
            TextRenderer.DrawText(e.Graphics, e.Node.Text, font, bounds, color, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            string status = StatusOf(e.Node);
            if (status.Length == 0) return;
            int x = bounds.Right + UiKit.Px(8);
            var area = new Rectangle(x, e.Bounds.Y, Math.Max(0, tree.ClientSize.Width - x), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, status, font, area, ColorOf(e.Node),
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
