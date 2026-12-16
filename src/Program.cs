using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Ключница")]
[assembly: AssemblyDescription("Локальный менеджер паролей")]
[assembly: AssemblyProduct("Ключница")]
[assembly: AssemblyVersion("1.3.0.0")]

namespace KeyVault
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = AppDomain.CurrentDomain.BaseDirectory;
            string path = args.Length == 1 ? args[0] : Path.Combine(folder, "Пароли.kvault");
            string previousDefault = Path.Combine(folder, "dist", "Пароли.kvault");
            if (args.Length != 1 && !File.Exists(path) && File.Exists(previousDefault))
                path = previousDefault;
            try { path = Path.GetFullPath(path); }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is NotSupportedException || error is IOException))
                    throw;
                Ui.ErrorBox(null, "Не удалось открыть указанный путь к базе.");
                return;
            }
            Application.Run(new MainForm(path, Path.Combine(folder, "KeyVault.theme")));
        }
    }
}
