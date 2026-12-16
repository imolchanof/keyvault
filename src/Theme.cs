using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace KeyVault
{
    internal enum ThemeKind { Light, Night, Graphite, Forest }

    internal sealed class ThemePalette
    {
        internal readonly Color Ink, Slate, Border, Paper, Navy, Blue, Surface, Error, Hover;

        private ThemePalette(int ink, int slate, int border, int paper, int navy, int blue, int surface, int error, int hover)
        {
            Ink = Rgb(ink); Slate = Rgb(slate); Border = Rgb(border); Paper = Rgb(paper);
            Navy = Rgb(navy); Blue = Rgb(blue); Surface = Rgb(surface); Error = Rgb(error); Hover = Rgb(hover);
        }

        private static Color Rgb(int rgb) { return Color.FromArgb(unchecked((int)0xff000000) | rgb); }

        internal static ThemePalette For(ThemeKind kind)
        {
            switch (kind)
            {
                case ThemeKind.Light: return new ThemePalette(0x172136, 0x51627b, 0xd0daea, 0xedf1f7, 0x232d42, 0x2b52c0, 0xffffff, 0xa42f2a, 0x1e41a5);
                case ThemeKind.Graphite: return new ThemePalette(0xf2eeea, 0xc3b9b1, 0x51474a, 0x262227, 0x1c191d, 0x764068, 0x302a31, 0xffaaa4, 0x8c4d7d);
                case ThemeKind.Forest: return new ThemePalette(0xebf4ef, 0xaac6b6, 0x35594a, 0x192c25, 0x10231c, 0x2c6953, 0x20392f, 0xffada6, 0x387e63);
                default: return new ThemePalette(0xecf1fa, 0xa9b8ce, 0x3d4c65, 0x1c2636, 0x131c2b, 0x345bbe, 0x253247, 0xffada9, 0x426ace);
            }
        }
    }

    internal static class ThemePreferences
    {
        internal static ThemeKind Read(string path)
        {
            if (path == null) return ThemeKind.Night;
            try
            {
                ThemeKind theme;
                if (File.Exists(path) && Enum.TryParse(File.ReadAllText(path).Trim(), true, out theme) && Enum.IsDefined(typeof(ThemeKind), theme))
                    return theme;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return ThemeKind.Night;
        }

        internal static bool Save(string path, ThemeKind theme)
        {
            if (path == null) return true;
            try { File.WriteAllText(path, theme.ToString()); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    internal sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Ui.Surface; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Surface; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Surface; } }
        public override Color MenuBorder { get { return Ui.Border; } }
        public override Color MenuItemSelected { get { return Ui.Paper; } }
        public override Color MenuItemSelectedGradientBegin { get { return Ui.Paper; } }
        public override Color MenuItemSelectedGradientEnd { get { return Ui.Paper; } }
        public override Color MenuItemBorder { get { return Ui.Border; } }
        public override Color MenuItemPressedGradientBegin { get { return Ui.Paper; } }
        public override Color MenuItemPressedGradientMiddle { get { return Ui.Paper; } }
        public override Color MenuItemPressedGradientEnd { get { return Ui.Paper; } }
        public override Color SeparatorDark { get { return Ui.Border; } }
        public override Color SeparatorLight { get { return Ui.Surface; } }
        public override Color CheckBackground { get { return Ui.Paper; } }
        public override Color CheckSelectedBackground { get { return Ui.Border; } }
    }
}
