using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyVault
{
    internal static class Ui
    {
        private static ThemePalette palette = ThemePalette.For(ThemeKind.Night);
        internal static ThemeKind Theme { get; private set; }
        internal static Color Ink { get { return palette.Ink; } }
        internal static Color Slate { get { return palette.Slate; } }
        internal static Color Border { get { return palette.Border; } }
        internal static Color Paper { get { return palette.Paper; } }
        internal static Color Navy { get { return palette.Navy; } }
        internal static Color Blue { get { return palette.Blue; } }
        internal static Color Surface { get { return palette.Surface; } }
        internal static readonly Color White = Color.White;
        internal static Color Error { get { return palette.Error; } }
        internal static readonly Font Body = new Font("Segoe UI", 10);
        private static readonly Font Heading = new Font("Segoe UI Semibold", 18);
        private static readonly Font SmallHeading = new Font("Segoe UI Semibold", 12);

        internal static void ApplyTheme(Form form, ThemeKind theme)
        {
            ThemePalette previous = palette;
            Theme = theme;
            palette = ThemePalette.For(theme);
            Recolor(form, previous);
            ApplyTitleBar(form);
        }

        private static void Recolor(Control control, ThemePalette previous)
        {
            var button = control as Button;
            if (button != null && button.FlatStyle == FlatStyle.Flat)
            {
                bool primary = button.BackColor.ToArgb() == previous.Blue.ToArgb();
                StyleButton(button, primary);
            }
            else
            {
                Color background = control.BackColor;
                if (background == previous.Surface) control.BackColor = Surface;
                else if (background == previous.Paper) control.BackColor = Paper;
                else if (background == previous.Navy) control.BackColor = Navy;
                else if (background == previous.Blue) control.BackColor = Blue;
                else if (background == previous.Border) control.BackColor = Border;
                Color foreground = control.ForeColor;
                if (foreground == previous.Ink) control.ForeColor = Ink;
                else if (foreground == previous.Slate) control.ForeColor = Slate;
                else if (foreground == previous.Error) control.ForeColor = Error;
            }
            foreach (Control child in control.Controls) Recolor(child, previous);
        }

        internal static void ApplyTitleBar(Form form)
        {
            if (!form.IsHandleCreated) return;
            const int immersiveDarkMode = 20;
            const int frameBorder = 34, captionColor = 35, captionText = 36;
            bool dark = Theme != ThemeKind.Light;
            int enabled = dark ? 1 : 0;
            if (DwmSetWindowAttribute(form.Handle, immersiveDarkMode, ref enabled, sizeof(int)) != 0) return;
            int caption = dark ? ColorTranslator.ToWin32(Navy) : -1;
            int text = dark ? ColorTranslator.ToWin32(Ink) : -1;
            int border = dark ? ColorTranslator.ToWin32(Border) : -1;
            DwmSetWindowAttribute(form.Handle, captionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(form.Handle, captionText, ref text, sizeof(int));
            DwmSetWindowAttribute(form.Handle, frameBorder, ref border, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static T Place<T>(Control parent, T control, int x, int y, int width, int height) where T : Control
        {
            control.SetBounds(x, y, width, height);
            parent.Controls.Add(control);
            return control;
        }

        internal static Label Label(Control parent, string text, int x, int y, int width, int height, int size = 10, Color? color = null)
        {
            return Place(parent, new Label
            {
                Text = text, AutoEllipsis = true, ForeColor = color ?? Ink,
                Font = size == 18 ? Heading : size == 12 ? SmallHeading : Body,
                TextAlign = ContentAlignment.MiddleLeft
            }, x, y, width, height);
        }

        internal static Button Button(Control parent, string text, int x, int y, int width, Action onClick, bool primary = false)
        {
            var button = Place(parent, new Button
            {
                Text = text, UseVisualStyleBackColor = false, FlatStyle = FlatStyle.Flat,
                AccessibleName = text
            }, x, y, width, 34);
            StyleButton(button, primary);
            button.Click += (sender, args) => onClick();
            return button;
        }

        private static void StyleButton(Button button, bool primary)
        {
            button.BackColor = primary ? Blue : Surface;
            button.ForeColor = primary ? White : Ink;
            button.FlatAppearance.BorderColor = primary ? Blue : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? palette.Hover : Paper;
        }

        internal static T Input<T>(Control parent, string label, int x, int y, int width, T input,
            AnchorStyles anchor = AnchorStyles.Top | AnchorStyles.Left) where T : TextBox
        {
            Label(parent, label, x, y, width, 24).Anchor = anchor;
            input.AccessibleName = label;
            input.BorderStyle = BorderStyle.FixedSingle;
            input.BackColor = Surface;
            input.ForeColor = Ink;
            Place(parent, input, x, y + 26, width, input.Multiline ? 82 : 28);
            input.Anchor = anchor;
            return input;
        }

        internal static void ErrorBox(IWin32Window owner, string message)
        {
            MessageBox.Show(owner, message, "Ключница", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal sealed class InputDialog : Form
    {
        private readonly Label error;

        internal InputDialog(string title, int height)
        {
            Text = title;
            Font = Ui.Body;
            ForeColor = Ui.Ink;
            BackColor = Ui.Surface;
            ShowIcon = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(486, height);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            Ui.Label(this, title, 26, 19, 434, 34, 18);
            error = Ui.Label(this, "", 26, height - 108, 434, 46, color: Ui.Error);
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            Ui.ApplyTitleBar(this);
        }

        internal void Actions(string primary, Func<string> submit, bool submitOnEnter = true)
        {
            Button action = Ui.Button(this, primary, 298, ClientSize.Height - 49, 162, () =>
            {
                string problem = submit();
                if (problem == null)
                    DialogResult = DialogResult.OK;
                else
                    error.Text = problem;
            }, true);
            AcceptButton = submitOnEnter ? action : null;
            CancelButton = Ui.Button(this, "Отмена", 182, ClientSize.Height - 49, 106, () => DialogResult = DialogResult.Cancel);
        }
    }
}
