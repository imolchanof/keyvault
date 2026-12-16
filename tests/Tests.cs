using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyVault
{
    internal static class Tests
    {
        private const string Master = "тестовая фраза 19 только для проверки";
        private const string WindowMaster = "тЕ7!юЯ";
        private const string TooShortMaster = "тЕ7!ю";

        [STAThread]
        private static int Main()
        {
            string directory = Path.Combine(Path.GetTempPath(), "KeyVault.Tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var tag = new byte[16];
                var encrypted = WindowsCrypto.Transform(true, new byte[32], new byte[12], new byte[0], new byte[16], tag);
                Assert(Hex(encrypted) == "cea7403d4d606b6e074ec5d3baf39d18" && Hex(tag) == "d0d1c8a799996bf0265b98b5d48ab919",
                    "AES-256-GCM test vector");
                Assert(Hex(WindowsCrypto.DeriveKey("тест", new byte[16])) ==
                    "080b7939e10123d854e43d4728f390b767d5f786278a5fc8138a83998e05c3a0", "PBKDF2 UTF-8 test vector");
                TestStorageAndImport(directory);
                TestWindow(directory);
                Console.WriteLine("PASS: encryption, storage, Passwork JSON, CSV, Windows UI");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally { Directory.Delete(directory, true); }
        }

        private static void TestStorageAndImport(string directory)
        {
            string path = Path.Combine(directory, "тест.kvault");
            string json = Path.Combine(directory, "passwork.json");
            string csv = Path.Combine(directory, "example.csv");
            const string sampleSecret = "  demo-password-раз два  ";
            File.WriteAllText(json, @"{""items"":[
                {""fields"":{""name"":""Демо почта"",""login"":""demo@example.test"",""password"":""  demo-password-раз два  "",""url"":""https://example.test/mail"",""description"":""почта проекта""},
                 ""path"":[{""name"":""Старое название"",""vaultId"":""v1"",""folderId"":null},
                           {""name"":""Клиенты"",""vaultId"":""v1"",""folderId"":""f1""},
                           {""name"":""Север"",""vaultId"":""v1"",""folderId"":""f2""}],
                 ""folderId"":""f2"",""folderName"":""Север"",""vaultId"":""v1"",""vaultName"":""Студия""},
                {""fields"":{""name"":""Запись в сейфе"",""login"":""team@example.test"",""password"":""test-value""},
                 ""path"":[{""name"":""Студия"",""vaultId"":""v1"",""folderId"":null}],
                 ""folderId"":null,""folderName"":""Другое имя"",""vaultId"":""v1"",""vaultName"":""Студия""}
            ]}", Encoding.UTF8);
            File.WriteAllText(csv, "Name;Login;Password;URL;Note;Folder\r\n" +
                "Смета;user@example.test;\" =value; keep  \";https://example.test;\"заметка; \"\"цитата\"\"\r\nещё строка\";Проект/Отдел/Внутренний\r\n", Encoding.UTF8);
            var jsonRows = ImportFile.Read(json);
            var csvRows = ImportFile.Read(csv);
            Assert(jsonRows[0].Path.SequenceEqual(new[] { "Студия", "Клиенты", "Север" }) &&
                jsonRows[1].Path.SequenceEqual(new[] { "Студия" }), "Passwork path and root deduplication");
            Assert(jsonRows[0].Passwords.Single() == sampleSecret && jsonRows[0].Logins.Single() == "demo@example.test" &&
                jsonRows[0].Website == "https://example.test/mail" && jsonRows[0].Notes == "почта проекта", "Passwork fields");
            Assert(csvRows.Count == 1 && csvRows[0].Path.SequenceEqual(new[] { "Проект", "Отдел", "Внутренний" }) &&
                csvRows[0].Passwords.Single() == " =value; keep  " && csvRows[0].Notes.Contains("ещё строка"), "CSV quotes, whitespace and multiline text");
            Throws<ArgumentException>(() => Vault.Create(path, TooShortMaster), "five-character master password rejected");
            using (var vault = Vault.Create(path, Master))
            {
                Assert(vault.Items.Count == 0, "new vault is empty");
                Throws<IOException>(() => Vault.Create(path, Master), "existing vault cannot be overwritten");
                byte[] empty = File.ReadAllBytes(path);
                var jsonResult = vault.Import(jsonRows, Guid.Empty);
                Assert(jsonResult.Credentials == 2 && jsonResult.Folders == 3, "Passwork import counts");
                Assert(vault.Import(csvRows, Guid.Empty).Folders == 3, "CSV nested project creation");
                Assert(vault.Import(jsonRows, Guid.Empty).Duplicates == 2, "repeat import skips exact duplicates");
                Assert(vault.HasUnsavedChanges && empty.SequenceEqual(File.ReadAllBytes(path)), "imports never write before explicit save");
                vault.Save();
                byte[] original = File.ReadAllBytes(path);
                Assert(!vault.HasUnsavedChanges && !original.SequenceEqual(empty) &&
                    !Encoding.UTF8.GetString(original).Contains("demo-password"), "explicit save writes an encrypted database");
                using (var stale = Vault.Open(path, Master))
                {
                    var updated = vault.Items.Single(i => i.Label == "Демо почта");
                    vault.Put(VaultItem.Credential(updated.Id, updated.Parent, updated.Label, updated.Login,
                        updated.Password, updated.Website, "новый комментарий"));
                    Assert(original.SequenceEqual(File.ReadAllBytes(path)), "edits stay in the draft before explicit save");
                    vault.Save();
                    Assert(!original.Skip(24).Take(12).SequenceEqual(File.ReadAllBytes(path).Skip(24).Take(12)), "fresh nonce on save");
                    stale.Delete(updated.Id);
                    LockedDraft draft = stale.KeepDraft();
                    using (var unlockedDraft = Vault.Open(path, Master, draft))
                    {
                        Assert(unlockedDraft.HasUnsavedChanges && !unlockedDraft.Items.Any(i => i.Id == updated.Id), "encrypted draft retains staged deletion");
                        Throws<VaultChangedException>(unlockedDraft.Save, "unlocking a draft preserves the original revision for conflict checks");
                        Assert(unlockedDraft.HasUnsavedChanges, "failed save retains pending changes");
                    }
                }
            }
            Throws<InvalidDataException>(() => Vault.Open(path, "wrong passphrase"), "wrong master password rejected");
            string damaged = Path.Combine(directory, "damaged.kvault");
            byte[] data = File.ReadAllBytes(path);
            data[data.Length - 1] ^= 1;
            File.WriteAllBytes(damaged, data);
            Throws<InvalidDataException>(() => Vault.Open(damaged, Master), "authentication tag tampering rejected");
            using (var reopened = Vault.Open(path, Master))
            {
                Assert(reopened.Items.Any(i => i.Notes == "новый комментарий"), "reopen persisted latest entry");
                Guid studio = reopened.Items.Single(i => i.Name == "Студия").Id;
                byte[] beforeDelete = File.ReadAllBytes(path);
                reopened.Delete(studio);
                Assert(reopened.Items.Count == 4 && reopened.Items.Any(i => i.Label == "Смета") &&
                    beforeDelete.SequenceEqual(File.ReadAllBytes(path)), "subtree deletion remains staged and preserves other projects");
            }

            File.WriteAllText(json, "{\"projects\":[{\"name\":\"Проект\",\"children\":[{\"name\":\"Пустая папка\",\"entries\":[]}]}]}");
            Assert(ImportFile.Read(json).Count == 2, "generic JSON preserves empty folders");
            File.WriteAllText(csv, "Name,Login,Password\nname,login,password\nwrong,width");
            Throws<InvalidDataException>(() => ImportFile.Read(csv), "malformed CSV aborts the import");
            TestExport(directory);
        }

        private static void TestExport(string directory)
        {
            Guid root = Guid.NewGuid(), branch = Guid.NewGuid();
            var logins = new[] { "main@example.test", "другой@example.test" };
            var passwords = new[] { "fake-example", " пробел; и \"кавычки\"  " };
            const string notes = "Первая строка\r\nВторая строка";
            var items = new[]
            {
                VaultItem.Folder(root, Guid.Empty, "Проект"),
                VaultItem.Folder(branch, root, "Логины / Почта"),
                VaultItem.Folder(Guid.NewGuid(), branch, "Пустая папка"),
                VaultItem.Credential(Guid.NewGuid(), branch, "Тестовая запись", logins, passwords, "https://example.test", notes)
            };
            foreach (bool csv in new[] { false, true })
            {
                string path = Path.Combine(directory, csv ? "roundtrip.csv" : "roundtrip.json");
                ExportFile.Write(path, items, csv);
                var rows = ImportFile.Read(path);
                var record = rows.Single(row => !row.FolderOnly);
                Assert(record.Path.SequenceEqual(new[] { "Проект", "Логины / Почта" }) &&
                    record.Logins.SequenceEqual(logins) && record.Passwords.SequenceEqual(passwords) &&
                    record.Notes == notes && record.Website == "https://example.test" &&
                    rows.Any(row => row.FolderOnly && row.Path.Last() == "Пустая папка"), "export retains all fields and folder structure");
                using (var restored = Vault.Create(Path.ChangeExtension(path, csv ? "csv.kvault" : "json.kvault"), Master))
                {
                    Assert(restored.Import(rows, Guid.Empty).Credentials == 1 &&
                        restored.Items.Single(item => item.Label == "Тестовая запись").Passwords.SequenceEqual(passwords),
                        "export restores multiple passwords into an encrypted vault");
                }
                Throws<IOException>(() => ExportFile.Write(path, items, csv), "export does not overwrite existing files");
            }
        }

        private static void TestWindow(string directory)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string path = Path.Combine(directory, "Пароли.kvault");
            string themePath = Path.Combine(directory, "KeyVault.theme");
            string importPath = Path.Combine(directory, "import-window.json");
            File.WriteAllText(importPath, @"{""items"":[{""fields"":{""name"":""Запись из Пассворка"",""login"":""test@example.test"",""password"":""fake-value""},
                 ""path"":[{""name"":""Сейф для проверки"",""vaultId"":""v1"",""folderId"":null},
                           {""name"":""Папка из JSON"",""vaultId"":""v1"",""folderId"":""f1""}],
                 ""folderId"":""f1"",""folderName"":""Папка из JSON"",""vaultName"":""Сейф для проверки""}" +
                String.Concat(Enumerable.Range(1, 16).Select(index =>
                    ",{\"fields\":{\"name\":\"Дополнительная запись " + index.ToString("D2") + "\",\"login\":\"demo\"}," +
                    "\"vaultName\":\"Сейф для проверки\",\"folderId\":\"f1\",\"folderName\":\"Папка из JSON\"}")) + "]}");
            Exception failure = null;
            using (var form = new MainForm(path, themePath))
            {
                form.Shown += async (sender, args) =>
                {
                    try
                    {
                        await Task.Yield();
                        var saveFile = ChooseNativeFile("Сохранить зашифрованную базу", path);
                        var masterDialog = SetMasterPassword();
                        Find<Button>(form, "Создать базу").PerformClick();
                        await saveFile;
                        await masterDialog;
                        await Until(() => Find<Button>(form, "+ Новый проект").Visible, "new vault to open");
                        Assert(File.Exists(path), "creating a vault through the Windows save dialog writes the vault file. Test directory contains: " +
                            String.Join(", ", Directory.GetFiles(directory, "*.kvault").Select(Path.GetFileName)));
                        byte[] emptyVault = File.ReadAllBytes(path);
                        var save = Find<Button>(form, "Сохранить");
                        Assert(!save.Enabled, "the save button is disabled for a clean vault");
                        var tree = Find<TreeView>(form, "Дерево проектов и записей");
                        RunSetting(form, "Тема", "Светлая");
                        Assert(Ui.Theme == ThemeKind.Light && tree.BackColor == Ui.Surface, "light palette applied from the gear menu");
                        RunSetting(form, "Тема", "Графит");
                        RunSetting(form, "Тема", "Хвоя");
                        Assert(ThemePreferences.Read(themePath) == ThemeKind.Forest && tree.BackColor == Ui.Surface,
                            "selected theme persisted and recolored the tree");
                        RunSetting(form, "Тема", "Ночная");
                        string[] names = { "Работа", "Реклама", "Запад", "Аккаунты" };
                        for (int i = 0; i < names.Length; i++)
                        {
                            string name = names[i];
                            RunDialog(form, i == 0 ? "+ Новый проект" : "+ Подпроект", "Применить",
                                dialog => Input(dialog, "Название").Text = name);
                            Assert(tree.SelectedNode.Text == name && tree.SelectedNode.Level == i, "select new folder at expected depth");
                        }
                        RunDialog(form, "+ Запись", "Применить", dialog =>
                        {
                            Input(dialog, "Название").Text = "Почта команды";
                            Input(dialog, "Логин").Text = "demo@example.test";
                            Input(dialog, "Пароль").Text = "ui-example-password";
                            Input(dialog, "Ссылка на сервис").Text = "https://example.test";
                            Input(dialog, "Комментарии").Text = "Проверка";
                        });
                        Assert(tree.SelectedNode.Text == "Почта команды" && tree.SelectedNode.Parent.Text == "Аккаунты",
                            "new record appears in the tree under its project");
                        Assert(Input(form, "Комментарии").Text == "Проверка", "record detail is visible");
                        Assert(Input(form, "Логин").ForeColor == Ui.Ink, "read-only login uses a legible theme text color");
                        RunDialog(form, "Изменить", "Применить", dialog => Input(dialog, "Комментарии").Text = "Обновлено",
                            CheckCommentLineBreak);
                        const string updatedNotes = "Обновлено\r\nВторая строка";
                        Assert(Input(form, "Комментарии").Text == updatedNotes, "applying the edit preserves the line break");
                        RunDialog(form, "+ Добавить логин", "Добавить", dialog => Input(dialog, "Логин").Text = "backup@example.test");
                        RunDialog(form, "+ Добавить пароль", "Добавить", dialog => Input(dialog, "Пароль").Text = "second-test-password");
                        Assert(Input(form, "Логин 2").Text == "backup@example.test" &&
                            Find<Button>(form, "Копировать пароль 2").Top > Find<Button>(form, "Копировать логин 2").Top,
                            "login and password sections are stacked and support multiple values");
                        Assert(save.Enabled && emptyVault.SequenceEqual(File.ReadAllBytes(path)),
                            "new folders, cards and additional values remain off disk before Save");
                        Input(form, "Поиск по базе").Text = "backup@";
                        var match = tree.Nodes[0].Nodes[0].Nodes[0].Nodes[0].Nodes[0];
                        Assert(match.Text == "Почта команды" && match.Parent.Parent.Text == "Запад" && match.IsVisible,
                            "search shows the matching record and expands its project path");
                        tree.SelectedNode = match;
                        Assert(Input(form, "Логин 2").Text == "backup@example.test", "selecting a matching node opens the record");
                        Input(form, "Поиск по базе").Text = "ui-example-password";
                        Assert(tree.Nodes.Count == 0, "search does not match passwords");
                        Input(form, "Поиск по базе").Clear();
                        Assert(tree.SelectedNode.Text == "Почта команды", "clearing an empty search restores the selected record");
                        Find<Button>(form, "Заблокировать").PerformClick();
                        Assert(tree.Nodes.Count == 0 && Input(form, "Комментарии") == null, "lock clears the tree and displayed secrets");
                        Assert(emptyVault.SequenceEqual(File.ReadAllBytes(path)), "locking a dirty vault does not save it");
                        Input(form, "Мастер-пароль").Text = WindowMaster;
                        Find<Button>(form, "Разблокировать").PerformClick();
                        await Until(() => tree.Nodes.Count == 1, "vault to unlock");
                        tree.SelectedNode = tree.Nodes[0].Nodes[0].Nodes[0].Nodes[0].Nodes[0];
                        Assert(Input(form, "Комментарии").Text == updatedNotes, "edited credentials persist through lock and unlock");
                        Assert(Input(form, "Логин 2").Text == "backup@example.test" && Find<Button>(form, "Копировать пароль 2") != null,
                            "additional logins and passwords persist through lock and unlock");
                        Assert(save.Enabled && emptyVault.SequenceEqual(File.ReadAllBytes(path)), "the restored draft is still unsaved");
                        var cancelClose = ChooseCloseAction("Отмена");
                        form.Close();
                        await cancelClose;
                        Assert(form.Visible && save.Enabled && emptyVault.SequenceEqual(File.ReadAllBytes(path)),
                            "cancelling close retains the draft without saving");
                        save.PerformClick();
                        byte[] savedVault = File.ReadAllBytes(path);
                        Assert(!save.Enabled && !emptyVault.SequenceEqual(savedVault), "the Save button writes changes to the database");

                        var pickFile = ChooseNativeFile("Импорт паролей из Пассворка или другого приложения", importPath);
                        var confirmImport = RespondToModal("Импорт", async dialog =>
                        {
                            await Task.Yield();
                            ConfirmNativeDialog(dialog);
                        });
                        RunSetting(form, "Импорт…");
                        await pickFile;
                        await confirmImport;
                        try { await Until(() => tree.Nodes.Count == 2, "imported project to appear"); }
                        catch (TimeoutException error)
                        {
                            throw new Exception("Import did not reach the tree. Status: " + Find<Label>(form, "Состояние базы").Text, error);
                        }
                        var importedFolder = tree.SelectedNode;
                        Assert(importedFolder.Text == "Папка из JSON" && importedFolder.Nodes.Count == 17 && importedFolder.IsExpanded,
                            "file picker imports all 17 Passwork records under an expanded project node");
                        Assert(save.Enabled && savedVault.SequenceEqual(File.ReadAllBytes(path)), "import from settings waits for the Save button");
                        tree.SelectedNode = importedFolder.Nodes.Cast<TreeNode>().Single(node => node.Text == "Запись из Пассворка");
                        tree.SelectedNode.EnsureVisible();
                        Assert(Input(form, "Логин").Text == "test@example.test" && Find<ListView>(form, "Записи проекта") == null,
                            "clicking an imported record opens its card without a separate record list");

                        var split = Find<SplitContainer>(form, "Ширина дерева проектов и записей");
                        int before = tree.Width;
                        split.SplitterDistance += 60;
                        Assert(tree.Width > before, "the splitter widens the tree");
                        string initialDirectory = Environment.CurrentDirectory;
                        try
                        {
                            Environment.CurrentDirectory = directory;
                            string exportPath = Path.Combine(directory, "Ключница-экспорт.json");
                            var confirmExport = RespondToModal("Экспорт паролей", dialog =>
                            {
                                ConfirmNativeDialog(dialog);
                                return Task.FromResult(0);
                            });
                            var saveExport = ChooseNativeFile("Сохранить экспорт JSON", exportPath);
                            RunSetting(form, "Экспорт", "В JSON…");
                            await confirmExport;
                            await saveExport;
                            Assert(ImportFile.Read(exportPath).Count(row => !row.FolderOnly) == 18, "export from the gear menu includes all records");
                        }
                        finally { Environment.CurrentDirectory = initialDirectory; }
                        var preview = Environment.GetEnvironmentVariable("KEYVAULT_TEST_PREVIEW");
                        if (!String.IsNullOrEmpty(preview))
                        {
                            using (var bitmap = new Bitmap(form.Width, form.Height))
                            {
                                form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                                bitmap.Save(preview);
                            }
                        }
                        save.PerformClick();
                        savedVault = File.ReadAllBytes(path);
                        RunDialog(form, "Изменить", "Применить", dialog => Input(dialog, "Комментарии").Text = "Удалить при выходе");
                        var discardOnClose = ChooseCloseAction("Без сохранения");
                        form.Close();
                        await discardOnClose;
                        Assert(savedVault.SequenceEqual(File.ReadAllBytes(path)), "closing without saving leaves the database unchanged");
                    }
                    catch (Exception error) { failure = error; }
                    finally { Application.Exit(); }
                };
                Application.Run(form);
            }
            if (failure != null)
                throw new Exception("Windows UI scenario failed.", failure);
            using (var stored = Vault.Open(path, WindowMaster))
            {
                var credential = stored.Items.Single(item => item.Label == "Почта команды");
                Assert(credential.Passwords.SequenceEqual(new[] { "ui-example-password", "second-test-password" }),
                    "both exact password values are encrypted and retained");
                Assert(stored.Items.Any(item => item.Label == "Запись из Пассворка") &&
                    !stored.Items.Any(item => item.Notes == "Удалить при выходе"), "saved import survives reopening and discarded edits do not");
            }
        }

        private static async Task ChooseCloseAction(string choice)
        {
            InputDialog dialog = null;
            await Until(() =>
            {
                dialog = Application.OpenForms.OfType<InputDialog>().FirstOrDefault(window => window.Text == "Несохранённые изменения");
                return dialog != null && dialog.Visible;
            }, "the unsaved changes prompt");
            Assert(dialog.AcceptButton == null, "Enter does not select Save in the exit prompt");
            Find<Button>(dialog, choice).PerformClick();
        }

        private static void RunSetting(Form form, string name, string choice = null)
        {
            var gear = Find<Button>(form, "Настройки");
            gear.PerformClick();
            Assert(gear.ContextMenuStrip.Visible, "the gear opens settings");
            var item = gear.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(entry => entry.Text == name);
            if (choice != null)
            {
                item.ShowDropDown();
                item = item.DropDownItems.OfType<ToolStripMenuItem>().Single(entry => entry.Text == choice);
            }
            item.PerformClick();
        }

        private static async Task CheckCommentLineBreak(Form dialog)
        {
            var comments = Input(dialog, "Комментарии");
            Assert(dialog.AcceptButton == null && comments.AcceptsReturn, "Enter is reserved for editing comments");
            comments.Focus();
            comments.Select(comments.TextLength, 0);
            Assert(PostMessage(comments.Handle, 0x100, (IntPtr)Keys.Enter, new IntPtr(0x001c0001)), "post Enter to the comments box");
            await Until(() => comments.Text.EndsWith("\r\n", StringComparison.Ordinal), "Enter to insert a comment line");
            Assert(dialog.Visible && dialog.DialogResult == DialogResult.None, "Enter leaves the editor open");
            comments.SelectedText = "Вторая строка";
        }

        private static string Hex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }

        private static async Task SetMasterPassword()
        {
            InputDialog dialog = null;
            await Until(() =>
            {
                dialog = Application.OpenForms.OfType<InputDialog>().FirstOrDefault(window => window.Text == "Мастер-пароль новой базы");
                return dialog != null && dialog.Visible;
            }, "master password dialog to appear");
            var first = Input(dialog, "Мастер-пароль");
            var second = Input(dialog, "Повторите пароль");
            var create = Find<Button>(dialog, "Создать базу");
            first.Text = second.Text = TooShortMaster;
            create.PerformClick();
            if (dialog.DialogResult == DialogResult.OK)
                throw new Exception("The create dialog accepted five characters.");
            first.Text = second.Text = WindowMaster;
            create.PerformClick();
            if (dialog.DialogResult != DialogResult.OK)
            {
                dialog.Close();
                throw new Exception("Could not save the test master password.");
            }
        }

        private static Task ChooseNativeFile(string title, string path)
        {
            return RespondToModal(title, async dialog =>
            {
                IntPtr field = IntPtr.Zero;
                await Until(() => (field = FindFileNameEdit(dialog)) != IntPtr.Zero, "file name field to appear");
                if (!SetWindowText(field, path))
                    throw new Exception("Could not fill file picker.");
                ClickNative(GetDlgItem(dialog, 1));
            });
        }

        private static async Task RespondToModal(string title, Func<IntPtr, Task> respond)
        {
            IntPtr dialog = IntPtr.Zero;
            await Until(() =>
            {
                EnumThreadWindows(GetCurrentThreadId(), (window, data) =>
                {
                    var value = new StringBuilder(240);
                    GetWindowText(window, value, value.Capacity);
                    if (value.ToString() == title) dialog = window;
                    return dialog == IntPtr.Zero;
                }, IntPtr.Zero);
                return dialog != IntPtr.Zero;
            }, "native dialog to appear: " + title);
            try { await respond(dialog); }
            catch
            {
                PostMessage(dialog, 0x10, IntPtr.Zero, IntPtr.Zero);
                throw;
            }
        }

        private static IntPtr FindFileNameEdit(IntPtr dialog)
        {
            IntPtr host = GetDlgItem(dialog, 1148);
            if (IsEdit(host))
                return host;
            IntPtr edit = host == IntPtr.Zero ? IntPtr.Zero : FirstEdit(host);
            return edit != IntPtr.Zero ? edit : FirstEdit(dialog);
        }

        private static IntPtr FirstEdit(IntPtr parent)
        {
            IntPtr edit = IntPtr.Zero;
            EnumChildWindows(parent, (window, data) =>
            {
                if (IsEdit(window))
                {
                    edit = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return edit;
        }

        private static bool IsEdit(IntPtr window)
        {
            var name = new StringBuilder(80);
            GetClassName(window, name, name.Capacity);
            return name.ToString() == "Edit" && IsWindowVisible(window);
        }

        private static void ClickNative(IntPtr button)
        {
            if (button == IntPtr.Zero || !PostMessage(button, 0xf5, IntPtr.Zero, IntPtr.Zero))
                throw new Exception("Native dialog button could not be invoked.");
        }

        private static void ConfirmNativeDialog(IntPtr dialog)
        {
            const int ok = 1, command = 0x111;
            IntPtr button = GetDlgItem(dialog, ok);
            if (button == IntPtr.Zero || !PostMessage(dialog, command, (IntPtr)ok, button))
                throw new Exception("Native confirmation could not be invoked.");
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr window, string text);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        private static void RunDialog(Form form, string button, string submit, Action<Form> fill, Func<Form, Task> beforeSave = null)
        {
            Exception failure = null;
            form.BeginInvoke((Action)(async () =>
            {
                var dialog = Application.OpenForms.OfType<InputDialog>().Single();
                try
                {
                    fill(dialog);
                    if (beforeSave != null) await beforeSave(dialog);
                    Find<Button>(dialog, submit).PerformClick();
                    if (dialog.DialogResult != DialogResult.OK)
                        throw new Exception("Dialog did not accept the submitted test values: " + dialog.Text);
                }
                catch (Exception error)
                {
                    failure = error;
                    dialog.Close();
                }
            }));
            Find<Button>(form, button).PerformClick();
            if (failure != null) throw failure;
        }

        private static async Task Until(Func<bool> condition, string expected)
        {
            for (int attempt = 0; attempt < 240; attempt++)
            {
                if (condition()) return;
                await Task.Delay(50);
            }
            throw new TimeoutException("Timed out waiting for " + expected + ".");
        }

        private static TextBox Input(Control parent, string label) { return Find<TextBox>(parent, label); }

        private static T Find<T>(Control parent, string label) where T : Control
        {
            foreach (Control child in parent.Controls)
            {
                var value = child as T;
                if (value != null && (value.AccessibleName ?? value.Text) == label) return value;
                var nested = Find<T>(child, label);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception(message);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}
