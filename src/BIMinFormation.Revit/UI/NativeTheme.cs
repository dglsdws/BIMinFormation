using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// What WinForms does not paint by itself in the dark theme (plan, I.15 U6): scroll bars and headers of lists and grids
    /// (<c>SetWindowTheme</c> "DarkMode_Explorer"), and the title bar of the windows (<c>DwmSetWindowAttribute</c>, Windows 10
    /// 20H1+ and 11). A failure is only logged: it is the look of a bar, never an error on screen.
    /// </summary>
    internal static class NativeTheme
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string? subApp, string? idList);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private const int ImmersiveDarkMode = 20;

        /// <summary>Before Windows 10 20H1 the attribute had another number.</summary>
        private const int ImmersiveDarkModeOld = 19;

        private static bool _logged;

        /// <summary>The scroll bars (and the header of a list) of a control that has them, dark or light.</summary>
        public static void Scrollbars(Control control, bool dark)
        {
            if (!control.IsHandleCreated) return;
            if (!(control is TreeView || control is ListView || control is DataGridView || control is ScrollBar || control is ListBox
                  || control is TextBoxBase { Multiline: true } || control is ScrollableControl { AutoScroll: true }))
            {
                return;
            }

            try
            {
                // light: the theme of the class, as before the palette (a TreeView keeps its +/- glyphs)
                if (dark) SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
                else SetWindowTheme(control.Handle, null, null);
            }
            catch (Exception ex)
            {
                Once("SetWindowTheme", ex);
            }
        }

        /// <summary>The title bar of a window, dark or light.</summary>
        public static void TitleBar(Form form, bool dark)
        {
            if (!form.IsHandleCreated) return;
            try
            {
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, ImmersiveDarkMode, ref on, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(form.Handle, ImmersiveDarkModeOld, ref on, sizeof(int));
                }
            }
            catch (Exception ex)
            {
                Once("DwmSetWindowAttribute", ex);
            }
        }

        [DllImport("gdi32.dll")]
        private static extern int SetTextColor(IntPtr dc, int color);

        [DllImport("gdi32.dll")]
        private static extern int SetBkColor(IntPtr dc, int color);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int color);

        private const int CtlColorStatic = 0x0138; // WM_CTLCOLORSTATIC

        private static readonly System.Collections.Generic.Dictionary<int, IntPtr> Brushes = new System.Collections.Generic.Dictionary<int, IntPtr>();

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, ComboColors> Combos =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, ComboColors>();

        /// <summary>
        /// A list with an edit part (DropDown) turned off: the edit asks its colors with WM_CTLCOLORSTATIC, which WinForms
        /// leaves to Windows, and it came white in the dark theme (user report of 11/12/2026, the Entity box). The list
        /// answers with the palette while the theme is dark.
        /// </summary>
        public static void HookCombo(ComboBox combo)
        {
            if (Combos.TryGetValue(combo, out _)) return;
            Combos.Add(combo, new ComboColors(combo));
        }

        private static IntPtr Brush(System.Drawing.Color color)
        {
            int key = System.Drawing.ColorTranslator.ToWin32(color);
            if (!Brushes.TryGetValue(key, out IntPtr brush)) Brushes[key] = brush = CreateSolidBrush(key); // a few colors, kept for the session
            return brush;
        }

        private sealed class ComboColors : NativeWindow
        {
            private readonly ComboBox _combo;

            public ComboColors(ComboBox combo)
            {
                _combo = combo;
                combo.HandleCreated += (s, e) => Attach();
                combo.HandleDestroyed += (s, e) => ReleaseHandle();
                Attach();
            }

            private void Attach()
            {
                if (_combo.IsHandleCreated && Handle == IntPtr.Zero) AssignHandle(_combo.Handle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == CtlColorStatic && UiKit.Theme.IsDark)
                {
                    try
                    {
                        var theme = UiKit.Theme;
                        SetTextColor(m.WParam, System.Drawing.ColorTranslator.ToWin32(_combo.Enabled ? theme.Text : theme.DisabledText));
                        SetBkColor(m.WParam, System.Drawing.ColorTranslator.ToWin32(theme.Surface));
                        m.Result = Brush(theme.Surface);
                        return;
                    }
                    catch (Exception ex)
                    {
                        Once("combo colors", ex);
                    }
                }

                base.WndProc(ref m);
            }
        }

        private static void Once(string what, Exception ex)
        {
            if (_logged) return;
            _logged = true;
            Log.Info("Theme: " + what + " failed: " + ex.Message);
        }
    }
}
