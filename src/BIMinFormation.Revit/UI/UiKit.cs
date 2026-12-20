using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace BIMinFormation.Revit.UI
{
    /// <summary>Revit window as owner of the plugin windows (they stay on top of it, not of the whole desktop).</summary>
    public sealed class RevitWindow : IWin32Window
    {
        public RevitWindow(IntPtr handle)
        {
            Handle = handle;
        }

        public IntPtr Handle { get; }
    }

    /// <summary>Common look of the windows.</summary>
    internal static class UiKit
    {
        /// <summary>Window font (the tests change it to simulate screens with a larger scale).</summary>
        public static Font Font { get; internal set; } = new Font("Segoe UI", 9f);

        private static readonly float SystemDpi = ReadDpi();

        private static float ReadDpi()
        {
            try
            {
                using var graphics = Graphics.FromHwnd(IntPtr.Zero);
                return graphics.DpiX;
            }
            catch (Exception)
            {
                return 96f;
            }
        }

        /// <summary>
        /// Text scale relative to 100% and 9 pt (125% → 1.25). Revit draws text at the screen scale; fixed sizes (widths,
        /// heights, windows) go through <see cref="Px(int)"/> to follow it.
        /// </summary>
        public static float Scale => SystemDpi / 96f * Font.SizeInPoints / 9f;

        public static int Px(int pixels) => (int)Math.Round(pixels * Scale);

        public static Padding Px(int left, int top, int right, int bottom) => new Padding(Px(left), Px(top), Px(right), Px(bottom));

        /// <summary>The palette of the windows now (plan, I.15 U6); <see cref="ThemeChanged"/> changes it.</summary>
        public static Theme Theme { get; private set; } = Theme.Light;

        public static Color Muted => Theme.Muted;
        public static Color Pending => Theme.Pending;
        public static Color Done => Theme.Done;
        public static Color Warning => Theme.Warning;

        /// <summary>
        /// The theme the settings ask for: "auto" follows Revit, and "light"/"dark" force it.
        /// </summary>
        public static Theme Resolve(string setting) =>
            setting == "dark" ? Theme.Dark
            : setting == "light" ? Theme.Light
            : RevitDark() ? Theme.Dark : Theme.Light;

        private static bool RevitDark()
        {
            try
            {
                return Autodesk.Revit.UI.UIThemeManager.CurrentTheme == Autodesk.Revit.UI.UITheme.Dark;
            }
            catch (Exception)
            {
                return false; // outside Revit (tests)
            }
        }

        /// <summary>Reads the theme from the settings (at load, after Settings, when Revit changes its theme).</summary>
        public static void LoadTheme() => Theme = Resolve(PluginSettings.Load().Theme);

        /// <summary>
        /// Revit changed its theme, or the user chose another one in Settings: the palette is read again and every window of
        /// the plugin open is painted again, without closing (plan, I.15 U6).
        /// </summary>
        public static void ThemeChanged()
        {
            var before = Theme;
            LoadTheme();
            if (before == Theme) return;
            foreach (var form in Application.OpenForms.Cast<Form>().Where(f => Themed.TryGetValue(f, out _)).ToList())
            {
                try
                {
                    ApplyTheme(form);
                    form.Invalidate(true);
                }
                catch (Exception ex)
                {
                    Log.Error("Theme: " + form.Text, ex);
                }
            }

            RepaintSelfPainted();
            ConformityPane.ApplyTheme();
        }

        /// <summary>The forms painted by <see cref="ApplyTheme"/> (the ones painted again when the theme changes).</summary>
        private static readonly ConditionalWeakTable<Form, object> Themed = new ConditionalWeakTable<Form, object>();

        /// <summary>Containers that paint the controls added to them later (pages built when the tab opens, rows of a list).</summary>
        private static readonly ConditionalWeakTable<Control, object> Watched = new ConditionalWeakTable<Control, object>();

        /// <summary>Controls that paint themselves (the tab strip): <see cref="ApplyTheme"/> leaves them.</summary>
        private static readonly ConditionalWeakTable<Control, object> OwnColors = new ConditionalWeakTable<Control, object>();

        internal static void KeepColors(Control control)
        {
            OwnColors.Remove(control);
            OwnColors.Add(control, new object());
        }

        /// <summary>
        /// Paints a window and everything in it with the palette (plan, I.15 U6). A color with a meaning (pending red, ok green,
        /// muted gray, the notice yellow) keeps its meaning in the new palette; any other color is left as it is. The light
        /// theme gives the look of before. Controls added later are painted when added.
        /// </summary>
        public static void ApplyTheme(Control root)
        {
            if (root is Form form)
            {
                if (!Themed.TryGetValue(form, out _)) Themed.Add(form, new object());
                form.BackColor = Theme.Surface;
                form.ForeColor = Theme.Text;
                NativeTheme.TitleBar(form, Theme.IsDark);
            }

            Paint(root);
        }

        private static void Paint(Control control)
        {
            if (!(control is Form)) PaintOne(control);
            if (!Watched.TryGetValue(control, out _))
            {
                Watched.Add(control, new object());
                control.ControlAdded += (s, e) =>
                {
                    if (e.Control != null) Paint(e.Control);
                };
                control.HandleCreated += (s, e) => NativeTheme.Scrollbars((Control)s!, Theme.IsDark);
            }

            if (control.IsHandleCreated) NativeTheme.Scrollbars(control, Theme.IsDark);
            foreach (Control child in control.Controls) Paint(child);
        }

        private static void PaintOne(Control control)
        {
            if (OwnColors.TryGetValue(control, out _)) return;
            var theme = Theme;
            if (control is Label and not LinkLabel || control is ButtonBase) HookDisabled(control);
            if (control is CheckBox { Appearance: Appearance.Normal } check) HookCheckGlyph(check);
            if (control is ComboBox hooked) NativeTheme.HookCombo(hooked);
            switch (control)
            {
                case DataGridView grid:
                    PaintGrid(grid);
                    return;
                case TreeView tree:
                    tree.BackColor = theme.Window;
                    tree.ForeColor = theme.Text;
                    tree.LineColor = theme.Muted;
                    PaintNodes(tree.Nodes);
                    return;
                case ListView list:
                    list.BackColor = theme.Window;
                    list.ForeColor = theme.Text;
                    return;
                case TextBoxBase box:
                    // a read-only box has the window color of a panel, an editable one the color of a field
                    box.BackColor = Map(box.BackColor, theme.Window);
                    box.ForeColor = Map(box.ForeColor, theme.Text);
                    return;
                case ComboBox combo:
                    combo.BackColor = theme.Window;
                    combo.ForeColor = theme.Text;
                    // a closed list (DropDownList) is drawn by the visual style, light, unless flat
                    combo.FlatStyle = theme.IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                    return;
                case ListBox listBox:
                    listBox.BackColor = theme.Window;
                    listBox.ForeColor = theme.Text;
                    return;
                case ButtonBase button when !(button is RadioButton { Appearance: Appearance.Normal } || button is CheckBox { Appearance: Appearance.Normal }):
                    if (theme.IsDark)
                    {
                        button.FlatStyle = FlatStyle.Flat;
                        button.FlatAppearance.BorderColor = theme.Border;
                        button.FlatAppearance.MouseOverBackColor = theme.Hover;
                        button.BackColor = theme.Button;
                        button.ForeColor = theme.Text;
                    }
                    else
                    {
                        button.FlatStyle = FlatStyle.Standard;
                        button.BackColor = SystemColors.Control;
                        button.UseVisualStyleBackColor = true;
                        button.ForeColor = SystemColors.ControlText;
                    }

                    return;
                case LinkLabel link:
                    link.LinkColor = theme.Link;
                    link.ActiveLinkColor = theme.Link;
                    link.VisitedLinkColor = theme.Link;
                    link.BackColor = Map(link.BackColor, theme.Surface);
                    return;
                default:
                    control.BackColor = Map(control.BackColor, control.BackColor);
                    control.ForeColor = Map(control.ForeColor, control.ForeColor);
                    return;
            }
        }

        /// <summary>Controls whose text the plugin draws again when turned off in the dark theme.</summary>
        private static readonly ConditionalWeakTable<Control, object> DisabledHooks = new ConditionalWeakTable<Control, object>();

        /// <summary>
        /// A label, check box or button turned off: Windows draws its text engraved, dark on the dark background (user report
        /// of 11/12/2026, "alguns textos ficaram escuros"). In the dark theme the text is drawn again over it, in
        /// <see cref="Theme.DisabledText"/>; the light theme keeps the drawing of Windows.
        /// </summary>
        private static void HookDisabled(Control control)
        {
            if (DisabledHooks.TryGetValue(control, out _)) return;
            DisabledHooks.Add(control, new object());
            control.Paint += (s, e) =>
            {
                if (control.Enabled || !Theme.IsDark || control.Text.Length == 0) return;
                try
                {
                    RedrawDisabled(control, e.Graphics);
                }
                catch (Exception ex)
                {
                    Log.Info("Theme: disabled text of " + control.GetType().Name + ": " + ex.Message);
                }
            };
            control.EnabledChanged += (s, e) => control.Invalidate();
        }

        private static readonly ConditionalWeakTable<Control, object> CheckHooks = new ConditionalWeakTable<Control, object>();

        /// <summary>
        /// The box of a check box: Windows draws it white on the dark background (user request of 15/12/2026, "uma cor
        /// condizente, um cinza"). In the dark theme it is drawn again over the glyph (<see cref="DrawCheckGlyph"/>); the light
        /// theme keeps the one of Windows.
        /// </summary>
        private static void HookCheckGlyph(CheckBox check)
        {
            if (CheckHooks.TryGetValue(check, out _)) return;
            CheckHooks.Add(check, new object());
            check.Paint += (s, e) =>
            {
                if (!Theme.IsDark) return;
                // the box Windows draws grows with the DPI of the control (16 px at 125%); GetGlyphSize can give the 96 dpi
                // size (13 px), which left the right edge of the Windows box white beside the grey one (Dados window, user
                // report of 15/12/2026)
                var measured = System.Windows.Forms.CheckBoxRenderer.GetGlyphSize(e.Graphics, System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal);
                int scaled = (int)Math.Round(13 * check.DeviceDpi / 96.0);
                var size = new Size(Math.Max(measured.Width, scaled), Math.Max(measured.Height, scaled));
                int top = check.CheckAlign switch
                {
                    ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => 0,
                    ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => check.ClientSize.Height - size.Height,
                    // Windows puts the box one pixel above the middle (seen in Revit 2026 at 125%: the white edge of its box
                    // showed above the grey one, user report of 15/12/2026)
                    _ => Math.Max(0, (check.ClientSize.Height - size.Height) / 2 - 1),
                };
                int left = check.RightToLeft == RightToLeft.Yes ? check.ClientSize.Width - size.Width : 0;
                var back = check.BackColor.A < 255 ? check.Parent?.BackColor ?? Theme.Surface : check.BackColor;
                bool ltr = check.RightToLeft != RightToLeft.Yes;
                // left to right: the whole control is drawn again (box and text), so nothing of the Windows box is left
                // wherever and however large Windows drew it (the white edge stayed in the Dados window even sized by the DPI,
                // user report of 15/12/2026); right to left, only the column of the box
                using (var brush = new SolidBrush(back))
                    e.Graphics.FillRectangle(brush, ltr ? check.ClientRectangle
                        : new Rectangle(Math.Max(0, left - 1), 0, size.Width + 2, check.ClientSize.Height));
                // one pixel in from the left edge, so its border shows also when the control touches the edge of its panel
                int inset = ltr ? 1 : 0;
                DrawCheckGlyph(e.Graphics, new Rectangle(left + inset, top, size.Width - 1, size.Height), check.CheckState, check.Enabled);
                if (ltr && check.Text.Length > 0)
                {
                    int textLeft = inset + size.Width + (int)Math.Round(4 * check.DeviceDpi / 96.0);
                    var area = new Rectangle(textLeft + check.Padding.Left, check.Padding.Top,
                        Math.Max(0, check.ClientSize.Width - textLeft - check.Padding.Horizontal), Math.Max(0, check.ClientSize.Height - check.Padding.Vertical));
                    var flags = TextFormatFlags.NoPadding | TextFormatFlags.Left
                                | (check.TextAlign is ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight ? TextFormatFlags.Top
                                    : check.TextAlign is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight ? TextFormatFlags.Bottom
                                    : TextFormatFlags.VerticalCenter);
                    if (!check.AutoSize) flags |= TextFormatFlags.WordBreak;
                    if (!check.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
                    TextRenderer.DrawText(e.Graphics, check.Text, check.Font, area, check.Enabled ? check.ForeColor : Theme.DisabledText, flags);
                }
            };
        }

        /// <summary>
        /// A check box of the dark theme: a grey box with a lighter border; checked, the accent with a white tick; mixed, a
        /// grey bar; turned off, dimmer.
        /// </summary>
        internal static void DrawCheckGlyph(Graphics graphics, Rectangle glyph, CheckState state, bool enabled)
        {
            var theme = Theme;
            var box = new Rectangle(glyph.X, glyph.Y, Math.Max(4, glyph.Width - 1), Math.Max(4, glyph.Height - 1));
            var smoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            try
            {
                bool on = state == CheckState.Checked;
                var fill = on ? (enabled ? theme.Accent : Color.FromArgb(70, 90, 105)) : enabled ? theme.Button : theme.Surface;
                var border = on ? fill : enabled ? Color.FromArgb(125, 125, 130) : theme.Border;
                using (var brush = new SolidBrush(fill)) graphics.FillRectangle(brush, box);
                using (var pen = new Pen(border)) graphics.DrawRectangle(pen, box);
                if (on)
                {
                    using var tick = new Pen(enabled ? Color.White : theme.DisabledText, Math.Max(1.5f, box.Width / 7f));
                    graphics.DrawLines(tick, new[]
                    {
                        new PointF(box.Left + box.Width * 0.22f, box.Top + box.Height * 0.52f),
                        new PointF(box.Left + box.Width * 0.42f, box.Top + box.Height * 0.72f),
                        new PointF(box.Left + box.Width * 0.78f, box.Top + box.Height * 0.30f),
                    });
                }
                else if (state == CheckState.Indeterminate)
                {
                    using var bar = new SolidBrush(enabled ? theme.Muted : theme.DisabledText);
                    graphics.FillRectangle(bar, box.Left + box.Width / 4, box.Top + box.Height * 2 / 5, box.Width / 2 + 1, Math.Max(2, box.Height / 5));
                }
            }
            finally
            {
                graphics.SmoothingMode = smoothing;
            }
        }

        private static void RedrawDisabled(Control control, Graphics graphics)
        {
            // a check box of the dark theme is drawn whole, text included, by HookCheckGlyph
            if (control is CheckBox { Appearance: Appearance.Normal, RightToLeft: not RightToLeft.Yes } box && CheckHooks.TryGetValue(box, out _)) return;
            var back = control.BackColor.A < 255 ? control.Parent?.BackColor ?? Theme.Surface : control.BackColor;
            Rectangle area;
            ContentAlignment align;
            var flags = TextFormatFlags.NoPadding;
            switch (control)
            {
                case Label label:
                    area = new Rectangle(label.Padding.Left, label.Padding.Top,
                        Math.Max(0, label.ClientSize.Width - label.Padding.Horizontal), Math.Max(0, label.ClientSize.Height - label.Padding.Vertical));
                    align = label.TextAlign;
                    if (!label.AutoSize) flags |= TextFormatFlags.WordBreak;
                    if (label.AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
                    if (!label.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
                    using (var brush = new SolidBrush(back)) graphics.FillRectangle(brush, label.ClientRectangle);
                    break;
                case CheckBox { Appearance: Appearance.Normal } or RadioButton { Appearance: Appearance.Normal }:
                    // the text is to the right of the glyph (the glyph of Windows stays)
                    var button = (ButtonBase)control;
                    int glyph = (control is CheckBox
                        ? System.Windows.Forms.CheckBoxRenderer.GetGlyphSize(graphics, System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedDisabled)
                        : System.Windows.Forms.RadioButtonRenderer.GetGlyphSize(graphics, System.Windows.Forms.VisualStyles.RadioButtonState.UncheckedDisabled)).Width + Px(3);
                    area = new Rectangle(glyph, 0, Math.Max(0, control.ClientSize.Width - glyph), control.ClientSize.Height);
                    align = button.TextAlign;
                    using (var brush = new SolidBrush(back)) graphics.FillRectangle(brush, area);
                    area = new Rectangle(area.X + button.Padding.Left, area.Y + button.Padding.Top,
                        Math.Max(0, area.Width - button.Padding.Horizontal), Math.Max(0, area.Height - button.Padding.Vertical));
                    break;
                case ButtonBase other:
                    // a button: inside its border
                    var inside = Rectangle.Inflate(other.ClientRectangle, -Px(2), -Px(2));
                    using (var brush = new SolidBrush(other.BackColor.A < 255 ? back : other.BackColor)) graphics.FillRectangle(brush, inside);
                    area = inside;
                    align = other.TextAlign;
                    flags |= TextFormatFlags.EndEllipsis;
                    break;
                default:
                    return;
            }

            flags |= align switch
            {
                ContentAlignment.TopLeft => TextFormatFlags.Top | TextFormatFlags.Left,
                ContentAlignment.TopCenter => TextFormatFlags.Top | TextFormatFlags.HorizontalCenter,
                ContentAlignment.TopRight => TextFormatFlags.Top | TextFormatFlags.Right,
                ContentAlignment.MiddleLeft => TextFormatFlags.VerticalCenter | TextFormatFlags.Left,
                ContentAlignment.MiddleCenter => TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter,
                ContentAlignment.MiddleRight => TextFormatFlags.VerticalCenter | TextFormatFlags.Right,
                ContentAlignment.BottomLeft => TextFormatFlags.Bottom | TextFormatFlags.Left,
                ContentAlignment.BottomCenter => TextFormatFlags.Bottom | TextFormatFlags.HorizontalCenter,
                _ => TextFormatFlags.Bottom | TextFormatFlags.Right,
            };
            TextRenderer.DrawText(graphics, control.Text, control.Font, area, Theme.DisabledText, flags);
        }

        /// <summary>The same meaning in the palette now (a color of either palette); <paramref name="other"/> for any other color.</summary>
        /// <summary>
        /// <see cref="Map"/> where the color is known to play <paramref name="role"/>: the white text of a selected row is also
        /// the window color of the light palette, and was mapped to the dark window (dark text on the blue selection, test
        /// report of 15/12/2026).
        /// </summary>
        internal static Color MapAs(Color color, ThemeRole role, Color other)
        {
            int argb = color.ToArgb();
            return Theme.Light.Role(role).ToArgb() == argb || Theme.Dark.Role(role).ToArgb() == argb ? Theme.Role(role) : Map(color, other);
        }

        internal static Color Map(Color color, Color other)
        {
            int argb = color.ToArgb();
            foreach (var palette in new[] { Theme.Light, Theme.Dark })
            {
                var role = palette.RoleOf(argb);
                if (role != null) return Theme.Role(role.Value);
            }

            return other;
        }

        private static void PaintNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (!node.ForeColor.IsEmpty) node.ForeColor = Map(node.ForeColor, node.ForeColor);
                if (!node.BackColor.IsEmpty) node.BackColor = Map(node.BackColor, node.BackColor);
                PaintNodes(node.Nodes);
            }
        }

        /// <summary>A grid in the palette: background, cells, header, selection, and the rows already there.</summary>
        internal static void PaintGrid(DataGridView grid)
        {
            var theme = Theme;
            grid.BackgroundColor = theme.Window;
            grid.GridColor = theme.Border;
            grid.DefaultCellStyle.BackColor = theme.Window;
            grid.DefaultCellStyle.ForeColor = theme.Text;
            grid.DefaultCellStyle.SelectionBackColor = MapAs(grid.DefaultCellStyle.SelectionBackColor, ThemeRole.Highlight, theme.Highlight);
            grid.DefaultCellStyle.SelectionForeColor = MapAs(grid.DefaultCellStyle.SelectionForeColor, ThemeRole.HighlightText, theme.HighlightText);
            grid.ColumnHeadersDefaultCellStyle.BackColor = theme.Surface;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = theme.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = theme.Surface;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = theme.Text;
            // the header of the light theme as the window made it; the dark one is painted (the visual style draws it light)
            if (!GridVisualHeaders.TryGetValue(grid, out _)) GridVisualHeaders.Add(grid, grid.EnableHeadersVisualStyles);
            GridVisualHeaders.TryGetValue(grid, out object? visual);
            grid.EnableHeadersVisualStyles = !theme.IsDark && (bool)visual!;
            if (!GridChecks.TryGetValue(grid, out _))
            {
                GridChecks.Add(grid, new object());
                grid.CellPainting += PaintGridCheck;
            }

            foreach (DataGridViewRow row in grid.Rows)
            {
                PaintStyle(row.DefaultCellStyle);
                foreach (DataGridViewCell cell in row.Cells)
                {
                    if (cell.HasStyle) PaintStyle(cell.Style);
                }
            }
        }

        private static readonly ConditionalWeakTable<DataGridView, object> GridChecks = new ConditionalWeakTable<DataGridView, object>();

        /// <summary>The check box of a grid cell in the dark theme: the same grey box as <see cref="DrawCheckGlyph"/>.</summary>
        private static void PaintGridCheck(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (!Theme.IsDark || e.RowIndex < 0 || e.ColumnIndex < 0 || !(sender is DataGridView grid)
                || !(grid.Rows[e.RowIndex].Cells[e.ColumnIndex] is DataGridViewCheckBoxCell cell) || e.Graphics == null)
                return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
            var value = e.FormattedValue;
            var state = value is CheckState c ? c : value is bool b ? (b ? CheckState.Checked : CheckState.Unchecked)
                : Equals(value, cell.TrueValue) ? CheckState.Checked : CheckState.Unchecked;
            var size = System.Windows.Forms.CheckBoxRenderer.GetGlyphSize(e.Graphics, System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal);
            var glyph = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - size.Width) / 2, e.CellBounds.Y + (e.CellBounds.Height - size.Height) / 2,
                size.Width, size.Height);
            DrawCheckGlyph(e.Graphics, glyph, state, !cell.ReadOnly && !grid.ReadOnly);
            e.Handled = true;
        }

        /// <summary>Whether the header of each grid used the visual style when first painted (for the way back to the light theme).</summary>
        private static readonly ConditionalWeakTable<DataGridView, object> GridVisualHeaders = new ConditionalWeakTable<DataGridView, object>();

        private static void PaintStyle(DataGridViewCellStyle style)
        {
            if (!style.BackColor.IsEmpty) style.BackColor = Map(style.BackColor, style.BackColor);
            if (!style.ForeColor.IsEmpty) style.ForeColor = Map(style.ForeColor, style.ForeColor);
            if (!style.SelectionBackColor.IsEmpty) style.SelectionBackColor = MapAs(style.SelectionBackColor, ThemeRole.Highlight, style.SelectionBackColor);
            if (!style.SelectionForeColor.IsEmpty) style.SelectionForeColor = MapAs(style.SelectionForeColor, ThemeRole.HighlightText, style.SelectionForeColor);
        }

        /// <summary>
        /// Contrast ratio of two colors (WCAG 2.1, 1 to 21): text needs 4.5 against its background (plan, I.15 U5 and U6).
        /// </summary>
        public static double Contrast(Color a, Color b)
        {
            static double Channel(int value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>
        /// A strip of tab buttons above a <see cref="TabControl"/> whose own headers are hidden (plan, I.15 U5): the tab
        /// chosen in the accent color, white and bold, with a bar under it; the others in the window color. The strip keeps no
        /// state: it follows <see cref="TabControl.SelectedIndex"/> (a change undone by the window shows at once).
        /// </summary>
        public static Control TabStrip(TabControl tabs)
        {
            var strip = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = Px(8, 6, 8, 0), Margin = Padding.Empty,
            };
            var buttons = new List<RadioButton>();
            var tips = new ToolTip();
            strip.Disposed += (s, e) => tips.Dispose();
            for (int i = 0; i < tabs.TabPages.Count; i++)
            {
                int index = i;
                var button = new RadioButton
                {
                    Text = tabs.TabPages[i].Text,
                    Appearance = Appearance.Button,
                    FlatStyle = FlatStyle.Flat,
                    AutoSize = true,
                    TabStop = false,
                    Padding = Px(14, 6, 14, 6),
                    Margin = Px(0, 0, 2, 0),
                    TextAlign = ContentAlignment.MiddleCenter,
                    AutoCheck = false,
                };
                button.FlatAppearance.BorderSize = 0;
                button.Click += (s, e) =>
                {
                    if (tabs.SelectedIndex != index) tabs.SelectedIndex = index;
                };
                button.Paint += (s, e) =>
                {
                    if (!button.Checked) return;
                    using var bar = new SolidBrush(Theme.AccentBar);
                    e.Graphics.FillRectangle(bar, 0, button.Height - Px(3), button.Width, Px(3));
                };
                KeepColors(button);
                // the title follows the page (the language changed with the window open, plan I.17 R4-02)
                tabs.TabPages[i].TextChanged += (s, e) =>
                {
                    button.Text = tabs.TabPages[index].Text;
                    tips.SetToolTip(button, tabs.TabPages[index].ToolTipText);
                };
                // the IFC name of the tab in its tooltip (plan, I.25 A2 item 8)
                tips.SetToolTip(button, tabs.TabPages[i].ToolTipText);
                buttons.Add(button);
                strip.Controls.Add(button);
            }

            void Update()
            {
                var theme = Theme;
                for (int i = 0; i < buttons.Count; i++)
                {
                    var button = buttons[i];
                    // -1 until the control exists: the first page is the one shown
                    bool chosen = i == Math.Max(0, tabs.SelectedIndex);
                    button.Checked = chosen;
                    button.BackColor = chosen ? theme.Accent : theme.Surface;
                    button.ForeColor = chosen ? theme.AccentText : theme.Muted;
                    button.FlatAppearance.MouseOverBackColor = chosen ? theme.Accent : theme.Hover;
                    button.FlatAppearance.MouseDownBackColor = chosen ? theme.Accent : theme.Hover;
                    button.FlatAppearance.CheckedBackColor = theme.Accent;
                    button.Font = chosen ? Bold : Font;
                    button.Invalidate();
                }
            }

            tabs.SelectedIndexChanged += (s, e) => Update();
            // a page chosen before the window exists raises no event
            tabs.HandleCreated += (s, e) => Update();
            strip.HandleCreated += (s, e) => Update();
            strip.BackColorChanged += (s, e) => Update(); // the theme changed (ApplyTheme paints the strip)
            Update();
            return strip;
        }

        private static Font? _bold;

        private static Font Bold => _bold != null && _bold.Size == Font.Size ? _bold : _bold = new Font(Font, FontStyle.Bold);

        public static void Setup(Form form, string title, Size size)
        {
            form.Text = title;
            form.Font = Font;
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 4096, 4096);
            form.Size = new Size(Math.Min(Px(size.Width), area.Width * 95 / 100), Math.Min(Px(size.Height), area.Height * 95 / 100));
            form.MinimumSize = new Size(Math.Min(form.Width, Px(640)), Math.Min(form.Height, Px(400)));
            form.StartPosition = FormStartPosition.CenterParent;
            form.ShowInTaskbar = false;
            form.KeyPreview = true;
            // the palette of the plugin (plan, I.15 U6): painted when the window is created, with every control already in it
            form.HandleCreated += (s, e) => ApplyTheme(form);
        }

        /// <summary>
        /// Shrinks and moves a form back inside the working area of the screen it ended on (plan, I.18 lot X3, R5-06): a size
        /// remembered from a bigger screen, or <c>CenterParent</c> landing off screen (Revit minimized or on another
        /// monitor), can leave part of the window, including its buttons, outside every screen. Call on <c>Shown</c>, after
        /// the final size is set.
        /// </summary>
        public static void FitToScreen(Form form)
        {
            var area = Screen.FromControl(form).WorkingArea;
            var size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            if (size != form.Size) form.Size = size;
            int x = Math.Max(area.X, Math.Min(form.Location.X, area.Right - form.Width));
            int y = Math.Max(area.Y, Math.Min(form.Location.Y, area.Bottom - form.Height));
            if (x != form.Location.X || y != form.Location.Y) form.Location = new Point(x, y);
        }

        public static DataGridView Grid()
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AutoGenerateColumns = false,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.None,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                ReadOnly = true,
                ShowCellToolTips = true,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                EnableHeadersVisualStyles = true,
            };
            grid.RowTemplate.Height = Px(24);
            return grid;
        }

        public static DataGridViewTextBoxColumn TextColumn(string header, int fill, bool sortable = true) =>
            new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = fill,
                SortMode = sortable ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable,
            };

        public static Button Button(string text, EventHandler click, int width = 110)
        {
            var size = TextRenderer.MeasureText(text, Font);
            var button = new Button
            {
                Text = text,
                AutoSize = false,
                Width = Math.Max(Px(width), size.Width + Px(24)),
                Height = Math.Max(Px(28), size.Height + Px(10)),
                Margin = Px(6, 0, 0, 0),
            };
            button.Click += click;
            return button;
        }

        /// <summary>Controls that paint themselves again when the theme changes (primary buttons, segmented filters).</summary>
        private static readonly List<(WeakReference<Control> Control, Action Repaint)> SelfPainted = new List<(WeakReference<Control>, Action)>();

        private static void AddSelfPainted(Control control, Action repaint)
        {
            SelfPainted.RemoveAll(p => !p.Control.TryGetTarget(out _));
            SelfPainted.Add((new WeakReference<Control>(control), repaint));
            KeepColors(control);
            repaint();
        }

        /// <summary>Paints again the controls of <see cref="AddSelfPainted"/> (after <see cref="ThemeChanged"/>).</summary>
        private static void RepaintSelfPainted()
        {
            foreach (var (reference, repaint) in SelfPainted.ToList())
            {
                if (reference.TryGetTarget(out var control) && !control.IsDisposed) repaint();
            }
        }

        /// <summary>
        /// The one button of the main action of a window (plan, I.25): the accent blue (<c>#0B6FA4</c>), white text, at the
        /// right end of the footer. Turned off, it takes the color of a common button.
        /// </summary>
        public static Button PrimaryButton(string text, EventHandler click, int width = 110)
        {
            var button = Button(text, click, width);
            MakePrimary(button);
            return button;
        }

        /// <summary>Turns a button into the main one of its window (<see cref="PrimaryButton"/>).</summary>
        public static void MakePrimary(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.UseVisualStyleBackColor = false;
            void Repaint()
            {
                var theme = Theme;
                if (button.Enabled && Quiet.TryGetValue(button, out _))
                {
                    // nothing to do yet (Apply with nothing typed): drawn as an ordinary button
                    button.FlatAppearance.BorderSize = 1;
                    button.FlatAppearance.BorderColor = theme.IsDark ? theme.Border : SystemColors.ControlDark;
                    button.BackColor = theme.IsDark ? theme.Button : SystemColors.Control;
                    button.ForeColor = theme.IsDark ? theme.Text : SystemColors.ControlText;
                    button.FlatAppearance.MouseOverBackColor = theme.IsDark ? theme.Hover : SystemColors.ControlLight;
                    button.FlatAppearance.MouseDownBackColor = theme.IsDark ? theme.Hover : SystemColors.ControlLight;
                    return;
                }

                button.FlatAppearance.BorderSize = 0;
                button.BackColor = button.Enabled ? theme.Accent : theme.IsDark ? theme.Button : SystemColors.ControlLight;
                button.ForeColor = button.Enabled ? theme.AccentText : theme.DisabledText;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(9, 92, 136);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(4, 62, 94);
            }

            button.EnabledChanged += (s, e) => Repaint();
            HookDisabled(button);
            PrimaryRepaints.AddOrUpdate(button, Repaint);
            AddSelfPainted(button, Repaint);
        }

        private static readonly ConditionalWeakTable<Button, Action> PrimaryRepaints = new ConditionalWeakTable<Button, Action>();

        /// <summary>Primary buttons drawn as ordinary ones for now (<see cref="Emphasize"/>).</summary>
        private static readonly ConditionalWeakTable<Button, object> Quiet = new ConditionalWeakTable<Button, object>();

        /// <summary>
        /// A primary button in the accent color only when there is something to do (Apply with a change typed; plan, item 2
        /// of the usability adjustments); otherwise an ordinary button, still enabled.
        /// </summary>
        public static void Emphasize(Button button, bool emphasize)
        {
            bool quiet = Quiet.TryGetValue(button, out _);
            if (quiet == !emphasize) return;
            if (emphasize) Quiet.Remove(button);
            else Quiet.AddOrUpdate(button, button);
            if (PrimaryRepaints.TryGetValue(button, out var repaint)) repaint();
        }

        /// <summary>
        /// Radio buttons drawn as one bar of buttons (Exigidos | Pendentes | Todos; plan, I.25 A2 item 5): the one chosen in
        /// the accent color.
        /// </summary>
        public static FlowLayoutPanel Segmented(params RadioButton[] buttons)
        {
            var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Px(0, 0, 12, 0), Padding = Padding.Empty };
            foreach (var button in buttons)
            {
                button.Appearance = Appearance.Button;
                button.FlatStyle = FlatStyle.Flat;
                button.AutoSize = true;
                button.TextAlign = ContentAlignment.MiddleCenter;
                button.Margin = Padding.Empty;
                button.Padding = Px(8, 2, 8, 2);
                button.MinimumSize = new Size(0, Px(26));
                void Repaint()
                {
                    var theme = Theme;
                    button.FlatAppearance.BorderColor = button.Checked ? theme.Accent : theme.IsDark ? theme.Border : SystemColors.ControlDark;
                    button.FlatAppearance.CheckedBackColor = theme.Accent;
                    button.FlatAppearance.MouseOverBackColor = button.Checked ? theme.Accent : theme.Hover;
                    button.BackColor = button.Checked ? theme.Accent : theme.IsDark ? theme.Button : theme.Window;
                    button.ForeColor = button.Checked ? theme.AccentText : theme.Text;
                }

                button.CheckedChanged += (s, e) => Repaint();
                AddSelfPainted(button, Repaint);
                bar.Controls.Add(button);
            }

            return bar;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);

        /// <summary>
        /// A long text broken into lines of about <paramref name="width"/> characters: a WinForms tooltip does not wrap and
        /// went across the whole screen (Settings, usage test in 2026 of 14/12/2026).
        /// </summary>
        public static string? Wrap(string? text, int width = 90)
        {
            if (text == null) return null;
            var lines = new System.Text.StringBuilder();
            int length = 0;
            foreach (var word in text.Split(' '))
            {
                if (length > 0 && length + 1 + word.Length > width)
                {
                    lines.Append('\n');
                    length = 0;
                }
                else if (length > 0)
                {
                    lines.Append(' ');
                    length++;
                }

                lines.Append(word);
                length += word.Length;
            }

            return lines.ToString();
        }

        /// <summary>A search box with "Procurar" written inside while empty (one name in every window, plan I.25).</summary>
        public static TextBox SearchBox(int width = 0)
        {
            var box = new TextBox();
            if (width > 0) box.Width = Px(width);
            box.HandleCreated += (s, e) =>
            {
                try
                {
                    SendMessage(box.Handle, 0x1501, (IntPtr)1, Ids.Tr.T("Procurar")); // EM_SETCUEBANNER
                }
                catch (Exception ex)
                {
                    Log.Info("Search box: no cue banner (" + ex.Message + ")");
                }
            };
            return box;
        }

        /// <summary>A button that opens a menu under it ("Colar ▾", "⋯").</summary>
        public static Button MenuButton(string text, ContextMenuStrip menu, int width = 40)
        {
            Button? button = null;
            button = Button(text, (s, e) => menu.Show(button!, new Point(0, button!.Height)), width);
            return button;
        }

        /// <summary>The bar of filters and search under the tabs (plan, I.25: tabs → filters and search → content → footer).</summary>
        public static FlowLayoutPanel FilterBar() =>
            new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = Px(12, 6, 12, 6) };

        /// <summary>
        /// Bottom bar with the notice on the left and the buttons on the right (plan, I.25): the buttons in the order given,
        /// the main one (<see cref="PrimaryButton"/>) last, at the right end.
        /// </summary>
        public static Panel Footer(Label summary, params Button[] buttons)
        {
            int height = buttons.Length == 0 ? Px(28) : buttons.Max(b => b.Height);
            var panel = new Panel { Dock = DockStyle.Bottom, Height = height + Px(16), Padding = new Padding(Px(8)) };
            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                WrapContents = false,
            };
            flow.Controls.AddRange(buttons);
            summary.Dock = DockStyle.Fill;
            summary.TextAlign = ContentAlignment.MiddleLeft;
            // a text longer than the room wraps and the bar grows, nothing cut (plan, I.25 A1; I.14 R3-09; live test of
            // 13/12/2026: "O modelo não…" was cut in the Data and the Settings)
            summary.AutoSize = false;
            summary.AutoEllipsis = false;
            summary.ForeColor = Muted;
            panel.Controls.Add(summary);
            panel.Controls.Add(flow);

            void Fit()
            {
                // the room the text really has (live test of 14/12/2026: cut again when the "mostrar só as pendentes" link
                // took part of the bar, or when the tab was shown after its text was set): the text fills what the other
                // controls of the bar leave, so its own width; before the first layout, the bar minus the visible others
                int others = panel.Controls.Cast<Control>().Where(c => c != summary && c.Visible).Sum(c => c.Width);
                int width = Math.Max(Px(40), summary.Width > 0 && summary.IsHandleCreated
                    ? summary.ClientSize.Width - summary.Padding.Horizontal
                    : panel.ClientSize.Width - panel.Padding.Horizontal - others - summary.Padding.Horizontal);
                // measured by the label itself, in the way it draws (GDI+ inside Revit, where the add-in does not choose the
                // text rendering): TextRenderer counted one line less than was drawn and the last one was cut (Pre-validation
                // maximized, 20/12/2026)
                int text = string.IsNullOrEmpty(summary.Text) ? 0
                    : summary.GetPreferredSize(new Size(width + summary.Padding.Horizontal, 0)).Height;
                int needed = Math.Max(height, text) + Px(16);
                if (panel.Height == needed) return;
                panel.Height = needed;
                // a height set inside the window's own layout (maximize, restore) moves neither the panel filling the rest,
                // which kept its bounds and covered the top of the bar, nor the bar's own text, left with the old height and
                // centered past the bottom (Pre-validation maximized, README images of 20/12/2026: buttons hidden, last line
                // cut); both lay out again once this layout is over
                if (panel.IsHandleCreated && panel.Parent is { } parent)
                    panel.BeginInvoke((Action)(() =>
                    {
                        if (parent.IsDisposed) return;
                        Fit();
                        panel.PerformLayout();
                        parent.PerformLayout();
                    }));
            }

            panel.Resize += (s, e) => Fit();
            flow.SizeChanged += (s, e) => Fit();
            summary.TextChanged += (s, e) => Fit();
            summary.FontChanged += (s, e) => Fit();
            summary.SizeChanged += (s, e) => Fit(); // a link shown beside it, the tab shown: the text has another width
            // the window shown: the last layout ran while it was hidden, when every control reads as invisible and the buttons
            // did not count, so one line was measured where two were needed (Settings footer, Revit test of 14/12/2026)
            panel.VisibleChanged += (s, e) => Fit();
            return panel;
        }
    }
    /// <summary>
    /// A <see cref="TabControl"/> without its own tab headers (plan, I.15 U5): <see cref="UiKit.TabStrip"/> draws them, with
    /// contrast and in the theme (the system tabs cannot be painted, nor the band behind them). Only the pages change here;
    /// SelectedIndex, its event and Ctrl+Tab stay as they were.
    /// </summary>
    internal sealed class HiddenTabs : TabControl
    {
        private const int AdjustRect = 0x1328; // TCM_ADJUSTRECT

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == AdjustRect && !DesignMode)
            {
                m.Result = (IntPtr)1; // the pages take the whole control: no header, no border
                return;
            }

            base.WndProc(ref m);
        }
    }

    /// <summary>A meaning a color has in the windows, so that a color keeps it when the theme changes (<see cref="UiKit.Map"/>).</summary>
    internal enum ThemeRole
    {
        Window,
        Surface,
        Text,
        Muted,
        Border,
        Highlight,
        Info,
        Pending,
        Done,
        Warning,
        Changed,

        /// <summary>Text of a selected row. Last: white is also the light Window, which comes first in the lookup.</summary>
        HighlightText,
    }

    /// <summary>
    /// The palette of the plugin windows (plan, I.15 U6), light or dark. The light one is the look of before (system colors);
    /// the dark one follows the Revit dark theme. Text colors pass 4.5:1 against Window and Surface in both (<see cref="UiKit.Contrast"/>).
    /// The colors painted in the model view (<c>ViewColors</c>) are not here: they belong to the model, not to the window.
    /// </summary>
    internal sealed class Theme
    {
        public bool IsDark { get; private set; }

        /// <summary>Background of lists, grids and fields.</summary>
        public Color Window { get; private set; }

        /// <summary>Background of the window and its panels, of the grid header and of a locked cell.</summary>
        public Color Surface { get; private set; }

        public Color Text { get; private set; }
        public Color Muted { get; private set; }

        /// <summary>Text of a control turned off, drawn by the plugin in the dark theme (Windows draws it dark on dark).</summary>
        public Color DisabledText { get; private set; }

        /// <summary>Lines of the grid, button borders, and the chosen line of the fields grid.</summary>
        public Color Border { get; private set; }

        /// <summary>
        /// The chosen line of the fields grid (the light theme: the gray of before). In the dark theme it is darker than the border,
        /// so the red "pendente" stays at 4.5:1 or more on it (plan, I.17 W3 item 1).
        /// </summary>
        public Color Selection { get; private set; }

        /// <summary>The chosen node of a list.</summary>
        public Color Highlight { get; private set; }

        public Color HighlightText { get; private set; }

        /// <summary>The tab chosen (and its text, and the bar under it).</summary>
        public Color Accent { get; private set; }

        public Color AccentText { get; private set; }
        public Color AccentBar { get; private set; }
        public Color Hover { get; private set; }

        /// <summary>Background of a button in the dark theme (the light one keeps the visual style).</summary>
        public Color Button { get; private set; }

        public Color Link { get; private set; }

        /// <summary>The notice line above the footer.</summary>
        public Color Info { get; private set; }

        public Color Pending { get; private set; }
        public Color Done { get; private set; }
        public Color Warning { get; private set; }

        /// <summary>"Changed, not applied yet" (the blue of the situation column).</summary>
        public Color Changed { get; private set; }

        /// <summary>Background of a value the window does not let edit.</summary>
        public Color Locked => Surface;

        public static readonly Theme Light = new Theme
        {
            IsDark = false,
            Window = SystemColors.Window,
            Surface = SystemColors.Control,
            Text = SystemColors.ControlText,
            Muted = Color.FromArgb(105, 105, 105),
            DisabledText = SystemColors.GrayText,
            Border = SystemColors.ControlLight,
            Selection = SystemColors.ControlLight,
            Highlight = SystemColors.Highlight,
            HighlightText = SystemColors.HighlightText,
            // white on it passes 4.5:1 (the Revit blue #0696D7 gives about 3.4)
            Accent = Color.FromArgb(11, 111, 164),
            AccentText = Color.White,
            AccentBar = Color.FromArgb(4, 62, 94),
            Hover = Color.FromArgb(225, 236, 245),
            Button = SystemColors.Control,
            Link = Color.FromArgb(0, 90, 170),
            Info = SystemColors.Info,
            Pending = Color.FromArgb(178, 34, 34),
            Done = Color.FromArgb(34, 120, 60),
            Warning = Color.FromArgb(150, 95, 0),
            Changed = Color.FromArgb(0, 102, 204),
        };

        public static readonly Theme Dark = new Theme
        {
            IsDark = true,
            Window = Color.FromArgb(30, 30, 30),
            Surface = Color.FromArgb(45, 45, 48),
            Text = Color.FromArgb(230, 230, 230),
            Muted = Color.FromArgb(165, 165, 165),
            DisabledText = Color.FromArgb(140, 140, 140),
            Border = Color.FromArgb(70, 70, 74),
            Selection = Color.FromArgb(46, 46, 50),
            Highlight = Color.FromArgb(11, 111, 164),
            HighlightText = Color.White,
            Accent = Color.FromArgb(11, 111, 164),
            AccentText = Color.White,
            AccentBar = Color.FromArgb(110, 190, 240),
            Hover = Color.FromArgb(62, 62, 66),
            Button = Color.FromArgb(58, 58, 62),
            Link = Color.FromArgb(110, 180, 255),
            Info = Color.FromArgb(72, 64, 32),
            Pending = Color.FromArgb(240, 112, 112),
            Done = Color.FromArgb(92, 201, 138),
            Warning = Color.FromArgb(224, 160, 64),
            Changed = Color.FromArgb(110, 175, 255),
        };

        /// <summary>The color of a meaning in this palette.</summary>
        public Color Role(ThemeRole role) => role switch
        {
            ThemeRole.Window => Window,
            ThemeRole.Surface => Surface,
            ThemeRole.Text => Text,
            ThemeRole.Muted => Muted,
            ThemeRole.Border => Border,
            ThemeRole.Highlight => Highlight,
            ThemeRole.Info => Info,
            ThemeRole.Pending => Pending,
            ThemeRole.Done => Done,
            ThemeRole.Warning => Warning,
            ThemeRole.Changed => Changed,
            ThemeRole.HighlightText => HighlightText,
            _ => Text,
        };

        /// <summary>The meaning of a color of this palette (the first one, in the order of <see cref="ThemeRole"/>); <c>null</c> = none.</summary>
        public ThemeRole? RoleOf(int argb)
        {
            foreach (ThemeRole role in Enum.GetValues(typeof(ThemeRole)))
            {
                if (Role(role).ToArgb() == argb) return role;
            }

            // the colors of before the palette (UiKit.Muted and Warning of the 0.9.x windows)
            if (!IsDark && argb == Color.FromArgb(120, 120, 120).ToArgb()) return ThemeRole.Muted;
            if (!IsDark && argb == Color.FromArgb(176, 112, 0).ToArgb()) return ThemeRole.Warning;
            return null;
        }
    }
}
