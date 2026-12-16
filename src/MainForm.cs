using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyVault
{
    internal sealed class MainForm : Form, IMessageFilter
    {
        private const string VaultFilter = "База Ключницы (*.kvault)|*.kvault";
        private const AnchorStyles Horizontal = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        private const AnchorStyles AllSides = Horizontal | AnchorStyles.Bottom;
        private const AnchorStyles RightTop = AnchorStyles.Top | AnchorStyles.Right;
        private readonly Panel lockedPage, workPage, lockCard, details, entryBody;
        private readonly Label fileName, lockMessage, status, projectPath, projectTitle, recordHint;
        private readonly Button unlock, saveButton, lockButton, settingsButton, newFolder, renameFolder, removeFolder, addRecord, editRecord, removeRecord;
        private readonly ContextMenuStrip settings;
        private readonly ToolTip tooltips = new ToolTip();
        private readonly string themePath;
        private readonly TextBox search;
        private readonly SecretInput master;
        private readonly TreeView projects;
        private readonly ImageList treeImages;
        private readonly Dictionary<Guid, TreeNode> nodes = new Dictionary<Guid, TreeNode>();
        private readonly HashSet<Guid> expandedFolders = new HashSet<Guid>();
        private readonly Timer timer = new Timer { Interval = 500 };
        private readonly Stopwatch idle = Stopwatch.StartNew();
        private readonly Stopwatch copyTime = new Stopwatch();
        private readonly SecretClipboard clipboard = new SecretClipboard();
        private Vault vault;
        private LockedDraft lockedDraft;
        private string path;
        private bool accessPending, buildingTree, filtering;
        private Guid beforeSearch;
        private int accessVersion;

        internal MainForm(string path, string themePath = null)
        {
            this.path = path;
            this.themePath = themePath;
            Ui.ApplyTheme(this, ThemePreferences.Read(themePath));
            Text = "Ключница";
            Name = "KeyVault";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = Ui.Body;
            ForeColor = Ui.Ink;
            BackColor = Ui.Paper;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1000, 674);
            MinimumSize = new Size(940, 675);

            var top = Ui.Place(this, new Panel { BackColor = Ui.Navy, Anchor = Horizontal }, 0, 0, 1000, 70);
            var logo = Ui.Place(top, new Panel { BackColor = Ui.Blue }, 22, 18, 35, 35);
            logo.Paint += PaintLock;
            Ui.Label(top, "Ключница", 69, 12, 210, 45, 18, Ui.White);
            saveButton = Ui.Button(top, "Сохранить", 647, 18, 122, SaveVault, true);
            saveButton.Anchor = RightTop;
            saveButton.Visible = false;
            lockButton = Ui.Button(top, "Заблокировать", 779, 18, 144, LockVault);
            lockButton.Anchor = RightTop;
            lockButton.Visible = false;
            settings = CreateSettingsMenu();
            settingsButton = Ui.Button(top, "⚙", 933, 18, 44, ShowSettings);
            settingsButton.Font = new Font("Segoe UI Symbol", 15);
            settingsButton.AccessibleName = "Настройки";
            settingsButton.ContextMenuStrip = settings;
            settingsButton.Anchor = RightTop;
            tooltips.SetToolTip(settingsButton, "Настройки");

            lockedPage = Ui.Place(this, new Panel { BackColor = Ui.Paper, Anchor = AllSides }, 0, 70, 1000, 604);
            lockCard = Ui.Place(lockedPage, new Panel { BackColor = Ui.Surface }, 250, 110, 500, 324);
            lockedPage.Resize += (sender, args) => CenterLockCard();
            Ui.Place(lockCard, new Panel { BackColor = Ui.Blue }, 0, 0, 500, 4);
            Ui.Label(lockCard, "Хранилище паролей", 30, 25, 440, 42, 18);
            fileName = Ui.Label(lockCard, "", 30, 72, 440, 34, color: Ui.Slate);
            master = Ui.Input(lockCard, "Мастер-пароль", 30, 110, 440, new SecretInput { MaxLength = 1024 });
            lockMessage = Ui.Label(lockCard, "", 30, 170, 440, 49, color: Ui.Slate);
            unlock = Ui.Button(lockCard, "Разблокировать", 30, 221, 440, () => Unlock(), true);
            Ui.Button(lockCard, "Открыть файл", 30, 270, 211, ChooseVault);
            Ui.Button(lockCard, "Создать базу", 255, 270, 215, CreateVault);

            workPage = Ui.Place(this, new Panel { BackColor = Ui.Surface, Anchor = AllSides, Visible = false }, 0, 70, 1000, 604);
            var split = Ui.Place(workPage, new SplitContainer
            {
                Anchor = AllSides, BackColor = Ui.Border, FixedPanel = FixedPanel.Panel1, SplitterWidth = 6,
                AccessibleName = "Ширина дерева проектов и записей"
            }, 0, 0, 1000, 574);
            split.SplitterDistance = 331;
            split.Panel1MinSize = 245;
            split.Panel2MinSize = 542;
            var sidebar = split.Panel1;
            sidebar.BackColor = Ui.Paper;
            int sidebarWidth = sidebar.ClientSize.Width - 38;
            Ui.Label(sidebar, "Проекты и записи", 19, 14, sidebarWidth, 32, 12).Anchor = Horizontal;
            Ui.Button(sidebar, "+ Новый проект", 19, 52, sidebarWidth, () => EditFolder(true, false), true).Anchor = Horizontal;
            search = Ui.Input(sidebar, "Поиск по базе", 19, 95, sidebarWidth, new TextBox(), Horizontal);
            treeImages = CreateTreeImages();
            projects = Ui.Place(sidebar, new TreeView
            {
                AccessibleName = "Дерево проектов и записей", Name = "Projects", Anchor = AllSides, BackColor = Ui.Surface,
                ForeColor = Ui.Ink, HideSelection = false, FullRowSelect = true, ShowLines = false, Indent = 19,
                ItemHeight = 28, BorderStyle = BorderStyle.FixedSingle, ImageList = treeImages, ShowNodeToolTips = true
            }, 19, 157, sidebarWidth, 401);
            search.TextChanged += (sender, args) => SearchTree();
            projects.AfterSelect += (sender, args) =>
            {
                if (buildingTree) return;
                if (((VaultItem)args.Node.Tag).IsFolder) args.Node.Expand();
                ShowSelection();
            };
            projects.AfterExpand += (sender, args) =>
            {
                if (!buildingTree && !filtering) expandedFolders.Add(((VaultItem)args.Node.Tag).Id);
            };
            projects.AfterCollapse += (sender, args) =>
            {
                if (!buildingTree && !filtering) expandedFolders.Remove(((VaultItem)args.Node.Tag).Id);
            };
            projects.NodeMouseDoubleClick += (sender, args) =>
            {
                var item = (VaultItem)args.Node.Tag;
                if (!item.IsFolder) EditRecord(item);
            };

            var content = split.Panel2;
            content.BackColor = Ui.Surface;
            int contentWidth = content.ClientSize.Width - 44;
            projectPath = Ui.Label(content, "", 22, 13, contentWidth, 23, color: Ui.Slate);
            projectPath.Anchor = Horizontal;
            projectTitle = Ui.Label(content, "", 22, 35, contentWidth, 37, 18);
            projectTitle.Anchor = Horizontal;
            addRecord = Ui.Button(content, "+ Запись", 22, 80, 108, () => EditRecord(null), true);
            newFolder = Ui.Button(content, "+ Подпроект", 138, 80, 120, () => EditFolder(false, false));
            renameFolder = Ui.Button(content, "Переименовать", 266, 80, 133, () => EditFolder(false, true));
            removeFolder = Ui.Button(content, "Удалить", 407, 80, 80, DeleteFolder);
            editRecord = Ui.Button(content, "Изменить", 22, 80, 110, () => EditRecord(SelectedRecord));
            removeRecord = Ui.Button(content, "Удалить", 140, 80, 87, DeleteRecord);

            recordHint = Ui.Label(content, "", 22, 126, contentWidth, 55, color: Ui.Slate);
            recordHint.Anchor = Horizontal;
            details = Ui.Place(content, new Panel { Anchor = AllSides, BackColor = Ui.Paper, Visible = false }, 22, 128, contentWidth, 430);
            entryBody = Ui.Place(details, new Panel { Anchor = AllSides, AutoScroll = true }, 0, 10, contentWidth, 413);
            status = Ui.Label(workPage, "", 19, 574, 958, 27, color: Ui.Slate);
            status.AccessibleName = "Состояние базы";
            status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            CenterLockCard();
            UpdateLockPage();
            timer.Tick += (sender, args) => Tick();
            timer.Start();
            Application.AddMessageFilter(this);
            Shown += (s, e) =>
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.PowerModeChanged += OnPower;
                if (master.Enabled) master.Focus();
            };
        }

        private static TextBox ReadOnlyInput(bool multiline = false)
        {
            return new TextBox
            {
                ReadOnly = true, BackColor = Ui.Surface, ForeColor = Ui.Ink, Multiline = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None
            };
        }

        private ContextMenuStrip CreateSettingsMenu()
        {
            var menu = new ContextMenuStrip { Font = Ui.Body, Renderer = new ToolStripProfessionalRenderer(new MenuColors()) };
            var import = new ToolStripMenuItem("Импорт…", null, (sender, args) => Import());
            var export = new ToolStripMenuItem("Экспорт");
            export.DropDownItems.Add(new ToolStripMenuItem("В JSON…", null, (sender, args) => Export(false)));
            export.DropDownItems.Add(new ToolStripMenuItem("В CSV…", null, (sender, args) => Export(true)));
            var discard = new ToolStripMenuItem("Отменить черновик…", null, (sender, args) =>
            {
                if (ConfirmDiscard("Отменить несохранённые изменения и открыть сохранённую версию?"))
                    LockVault(false);
            });
            var separator = new ToolStripSeparator();
            var themes = new ToolStripMenuItem("Тема");
            AddTheme(themes, ThemeKind.Light, "Светлая");
            AddTheme(themes, ThemeKind.Night, "Ночная");
            AddTheme(themes, ThemeKind.Graphite, "Графит");
            AddTheme(themes, ThemeKind.Forest, "Хвоя");
            menu.Items.AddRange(new ToolStripItem[] { import, export, discard, separator, themes });
            menu.Opening += (sender, args) =>
            {
                import.Available = export.Available = vault != null;
                discard.Available = lockedDraft != null || (vault != null && vault.HasUnsavedChanges);
                separator.Available = vault != null || discard.Available;
                export.Enabled = vault != null && vault.Items.Count != 0;
                foreach (ToolStripMenuItem theme in themes.DropDownItems)
                    theme.Checked = (ThemeKind)theme.Tag == Ui.Theme;
                StyleMenu(menu.Items);
            };
            return menu;
        }

        private void AddTheme(ToolStripMenuItem submenu, ThemeKind theme, string label)
        {
            var option = new ToolStripMenuItem(label) { Tag = theme };
            option.Click += (sender, args) =>
            {
                Ui.ApplyTheme(this, theme);
                bool saved = ThemePreferences.Save(themePath, theme);
                if (!saved) SetStatus("Тема применена. Не удалось сохранить настройку рядом с программой.");
            };
            submenu.DropDownItems.Add(option);
        }

        private static void StyleMenu(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                item.ForeColor = Ui.Ink;
                item.BackColor = Ui.Surface;
                var submenu = item as ToolStripMenuItem;
                if (submenu != null && submenu.HasDropDownItems)
                    StyleMenu(submenu.DropDownItems);
            }
        }

        private void ShowSettings()
        {
            settings.Show(settingsButton, new Point(settingsButton.Width, settingsButton.Height + 4),
                ToolStripDropDownDirection.BelowLeft);
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            Ui.ApplyTitleBar(this);
        }

        private void CenterLockCard()
        {
            lockCard.Left = (lockedPage.ClientSize.Width - lockCard.Width) / 2;
            lockCard.Top = (lockedPage.ClientSize.Height - lockCard.Height) / 2 - 12;
        }

        private static void PaintLock(object sender, PaintEventArgs args)
        {
            var panel = (Panel)sender;
            args.Graphics.ScaleTransform(panel.Width / 35f, panel.Height / 35f);
            args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(Ui.White, 1.7f))
            {
                args.Graphics.DrawArc(pen, 12, 7, 11, 12, 180, 180);
                args.Graphics.DrawRectangle(pen, 9, 14, 17, 13);
                args.Graphics.DrawLine(pen, 17.5f, 19, 17.5f, 23);
            }
        }

        private static ImageList CreateTreeImages()
        {
            var images = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            using (var folder = new Bitmap(16, 16))
            using (var record = new Bitmap(16, 16))
            {
                using (var graphics = Graphics.FromImage(folder))
                using (var body = new SolidBrush(Color.FromArgb(224, 172, 80)))
                using (var tab = new SolidBrush(Color.FromArgb(194, 139, 55)))
                {
                    graphics.FillRectangle(tab, 1, 3, 7, 7);
                    graphics.FillRectangle(body, 1, 5, 14, 9);
                }
                using (var graphics = Graphics.FromImage(record))
                using (var pen = new Pen(Color.FromArgb(79, 146, 207), 1.65f))
                {
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    graphics.DrawEllipse(pen, 2, 4, 6, 6);
                    graphics.DrawLine(pen, 8, 7, 14, 7);
                    graphics.DrawLine(pen, 11, 7, 11, 10);
                    graphics.DrawLine(pen, 14, 7, 14, 9);
                }
                images.Images.Add(folder);
                images.Images.Add(record);
                // Materialize the native image list before disposing the source bitmaps.
                GC.KeepAlive(images.Handle);
            }
            return images;
        }

        private void UpdateLockPage(string message = null)
        {
            bool exists = lockedDraft != null || File.Exists(path);
            fileName.Text = exists ? path : "Откройте существующую базу или создайте новую.";
            fileName.AccessibleDescription = exists ? path : "";
            lockMessage.Text = message ?? (lockedDraft != null ? "Разблокируйте базу, чтобы вернуться к несохранённым изменениям."
                : exists ? "" : "Место хранения можно выбрать при создании базы.");
            master.Enabled = unlock.Enabled = exists && !accessPending;
            lockCard.Enabled = !accessPending;
            AcceptButton = master.Enabled ? unlock : null;
        }

        private void ChooseVault()
        {
            using (var dialog = new OpenFileDialog { Filter = VaultFilter, CheckFileExists = true, Title = "Открыть зашифрованную базу" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                if (lockedDraft != null && !String.Equals(path, dialog.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!ConfirmDiscard("Открыть другую базу и отказаться от несохранённых изменений?")) return;
                    lockedDraft = null;
                }
                path = dialog.FileName;
            }
            master.Clear();
            UpdateLockPage();
            master.Focus();
        }

        private async void CreateVault()
        {
            string destination;
            using (var file = new SaveFileDialog { Filter = VaultFilter, DefaultExt = "kvault", AddExtension = true,
                FileName = "Пароли.kvault", OverwritePrompt = false, Title = "Сохранить зашифрованную базу" })
            {
                if (Directory.Exists(Path.GetDirectoryName(path)))
                    file.InitialDirectory = Path.GetDirectoryName(path);
                if (file.ShowDialog(this) != DialogResult.OK)
                    return;
                destination = file.FileName;
                if (File.Exists(destination))
                {
                    Ui.ErrorBox(this, "База с таким именем уже существует. Выберите другое имя или откройте существующий файл.");
                    return;
                }
            }

            if (lockedDraft != null && !ConfirmDiscard("Создать другую базу и отказаться от несохранённых изменений?"))
                return;
            string password = null;
            using (var dialog = new InputDialog("Мастер-пароль новой базы", 335))
            {
                Ui.Label(dialog, "Минимум " + Vault.MinimumMasterPasswordLength + " символов. Для базы на Яндекс Диске лучше длинная уникальная фраза.",
                    26, 54, 434, 40, color: Ui.Slate);
                var first = Ui.Input(dialog, "Мастер-пароль", 26, 97, 434, new SecretInput { MaxLength = 1024 });
                var second = Ui.Input(dialog, "Повторите пароль", 26, 157, 434, new SecretInput { MaxLength = 1024 });
                dialog.Actions("Создать базу", () =>
                {
                    if (!Vault.IsValidMasterPassword(first.Text))
                        return Vault.MasterPasswordRequirement;
                    if (!String.Equals(first.Text, second.Text, StringComparison.Ordinal))
                        return "Пароли различаются.";
                    password = first.Text;
                    return null;
                });
                dialog.Owner = this;
                DialogResult result = dialog.ShowDialog(this);
                first.Clear();
                second.Clear();
                if (result != DialogResult.OK)
                    return;
            }
            await AccessVault(() => Vault.Create(destination, password));
        }

        private async void Unlock()
        {
            string password = master.Text;
            if (password.Length == 0)
            {
                UpdateLockPage("Введите мастер-пароль.");
                return;
            }
            string selectedPath = path;
            LockedDraft draft = lockedDraft;
            master.Clear();
            await AccessVault(() => Vault.Open(selectedPath, password, draft));
        }

        private async Task AccessVault(Func<Vault> open)
        {
            int version = accessVersion;
            accessPending = true;
            UpdateLockPage("Открываю хранилище…");
            string message = null;
            try
            {
                Vault opened = await Task.Run(open);
                if (IsDisposed || version != accessVersion)
                {
                    opened.Dispose();
                    return;
                }
                vault = opened;
                lockedDraft = null;
                path = vault.FilePath;
                AcceptButton = null;
                lockedPage.Hide();
                workPage.Show();
                saveButton.Show();
                lockButton.Show();
                idle.Restart();
                RefreshTree(Guid.Empty);
                SetStatus();
                projects.Focus();
            }
            catch (Exception error)
            {
                if (!WorkspaceError(error)) throw;
                message = UserError(error);
            }
            finally
            {
                accessPending = false;
                if (!IsDisposed && vault == null)
                {
                    UpdateLockPage(message);
                    if (master.Enabled) master.Focus();
                }
            }
        }

        private VaultItem SelectedItem { get { return projects.SelectedNode == null ? null : (VaultItem)projects.SelectedNode.Tag; } }
        private VaultItem SelectedFolder
        {
            get
            {
                var item = SelectedItem;
                return item != null && item.IsFolder ? item : null;
            }
        }
        private VaultItem SelectedRecord
        {
            get
            {
                var item = SelectedItem;
                return item != null && !item.IsFolder ? item : null;
            }
        }

        private void SearchTree()
        {
            if (vault == null) return;
            bool searching = search.Text.Trim().Length != 0;
            Guid selected = SelectedItem == null ? Guid.Empty : SelectedItem.Id;
            if (searching && !filtering)
                beforeSearch = selected;
            if (!searching && selected == Guid.Empty)
                selected = beforeSearch;
            filtering = searching;
            RefreshTree(selected);
        }

        private void RefreshTree(Guid selected)
        {
            var items = vault.Items;
            IEnumerable<VaultItem> shown = items;
            if (filtering)
            {
                string query = search.Text.Trim();
                var byId = items.ToDictionary(item => item.Id);
                var included = new HashSet<Guid>();
                foreach (var record in items.Where(item => !item.IsFolder && Matches(item, query)))
                {
                    var item = record;
                    while (included.Add(item.Id) && item.Parent != Guid.Empty)
                        item = byId[item.Parent];
                }
                shown = items.Where(item => included.Contains(item.Id));
            }
            var children = shown.OrderByDescending(item => item.IsFolder)
                .ThenBy(item => item.IsFolder ? item.Name : DisplayTitle(item), StringComparer.CurrentCultureIgnoreCase)
                .ToLookup(item => item.Parent);
            var pending = new Queue<Guid>();
            pending.Enqueue(Guid.Empty);
            buildingTree = true;
            projects.BeginUpdate();
            try
            {
                projects.Nodes.Clear();
                nodes.Clear();
                while (pending.Count != 0)
                {
                    Guid parent = pending.Dequeue();
                    TreeNodeCollection branch = parent == Guid.Empty ? projects.Nodes : nodes[parent].Nodes;
                    foreach (var item in children[parent])
                    {
                        string title = item.IsFolder ? item.Name : DisplayTitle(item);
                        int icon = item.IsFolder ? 0 : 1;
                        var node = new TreeNode(title, icon, icon) { Tag = item, ToolTipText = title };
                        branch.Add(node);
                        nodes.Add(item.Id, node);
                        if (item.IsFolder)
                            pending.Enqueue(item.Id);
                    }
                }
                foreach (var pair in nodes)
                {
                    if (pair.Value.Nodes.Count != 0 && (filtering || expandedFolders.Contains(pair.Key)))
                        pair.Value.Expand();
                }
                TreeNode selectedNode;
                if (!nodes.TryGetValue(selected, out selectedNode) && !filtering && projects.Nodes.Count != 0)
                    selectedNode = projects.Nodes[0];
                projects.SelectedNode = selectedNode;
                if (selectedNode != null)
                {
                    selectedNode.EnsureVisible();
                    if (selectedNode.Nodes.Count != 0)
                        selectedNode.Expand();
                    if (!filtering)
                        for (var node = selectedNode; node != null; node = node.Parent)
                            if (node.IsExpanded)
                                expandedFolders.Add(((VaultItem)node.Tag).Id);
                }
            }
            finally
            {
                projects.EndUpdate();
                buildingTree = false;
            }
            ShowSelection();
        }

        private void ShowSelection()
        {
            VaultItem item = SelectedItem;
            VaultItem folder = SelectedFolder;
            VaultItem record = SelectedRecord;
            newFolder.Visible = renameFolder.Visible = removeFolder.Visible = addRecord.Visible = folder != null;
            editRecord.Visible = removeRecord.Visible = record != null;
            projectPath.Text = item == null || projects.SelectedNode.Parent == null
                ? "" : ProjectPath(projects.SelectedNode.Parent);
            projectTitle.Text = item == null ? (filtering ? "Результаты поиска" : "Хранилище")
                : item.IsFolder ? item.Name : DisplayTitle(item);
            recordHint.Text = item == null
                ? (filtering ? (nodes.Count == 0 ? "Совпадений нет." : "Выберите запись в дереве слева.")
                    : "Нажмите «Новый проект» или импортируйте JSON/CSV.")
                : projects.SelectedNode.Nodes.Count == 0 ? "Здесь пока нет записей. Добавьте запись или подпроект."
                    : "Выберите запись или подпроект в дереве слева.";
            ShowRecord(record);
        }

        private static string ProjectPath(TreeNode project)
        {
            var names = new Stack<string>();
            for (var node = project; node != null; node = node.Parent)
                names.Push(node.Text);
            return String.Join("  ›  ", names);
        }

        private static bool Matches(VaultItem item, string query)
        {
            return new[] { item.Label, item.Website, item.Notes }.Concat(item.Logins).Any(value =>
                value != null && value.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        private static string DisplayTitle(VaultItem item)
        {
            if (!String.IsNullOrWhiteSpace(item.Label)) return item.Label;
            if (!String.IsNullOrWhiteSpace(item.Website)) return item.Website;
            if (!String.IsNullOrWhiteSpace(item.Login)) return item.Login;
            return "Запись без названия";
        }

        private void ShowRecord(VaultItem item)
        {
            details.Visible = item != null;
            recordHint.Visible = item == null;
            entryBody.SuspendLayout();
            try
            {
                entryBody.AutoScrollPosition = Point.Empty;
                foreach (Control control in entryBody.Controls.Cast<Control>().ToArray())
                    control.Dispose();
                if (item != null)
                {
                    int right = entryBody.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 14;
                    int y = ReadValues(false, item.Logins, right, 2);
                    y = ReadValues(true, item.Passwords, right, y);
                    var notes = Ui.Input(entryBody, "Комментарии", 14, y, right - 14, ReadOnlyInput(true), Horizontal);
                    notes.Text = item.Notes;
                    notes.Height = 44;
                    Uri url = WebUri(item.Website);
                    var website = Ui.Input(entryBody, "Ссылка на сервис", 14, y + 78, right - (url == null ? 14 : 134), ReadOnlyInput(), Horizontal);
                    website.Text = item.Website;
                    if (url != null)
                        Ui.Button(entryBody, "Открыть", right - 114, y + 99, 114, () => OpenWebsite(url)).Anchor = RightTop;
                }
            }
            finally { entryBody.ResumeLayout(true); }
        }

        private int ReadValues(bool secret, IEnumerable<string> values, int right, int y)
        {
            string label = secret ? "Пароль" : "Логин";
            var add = Ui.Button(entryBody, secret ? "+ Добавить пароль" : "+ Добавить логин", right - 170, y, 170,
                () => AddValue(secret));
            add.Anchor = RightTop;
            Ui.Label(entryBody, label, 14, y, right - 200, 30).Anchor = Horizontal;
            y += 37;
            int index = 0;
            foreach (string value in values)
            {
                index++;
                if (secret)
                    Ui.Label(entryBody, "● ● ● ● ● ●", 18, y, right - 142, 32).Anchor = Horizontal;
                else
                {
                    var input = Ui.Place(entryBody, ReadOnlyInput(), 14, y + 4, right - 134, 27);
                    input.Text = value;
                    input.AccessibleName = index == 1 ? label : label + " " + index;
                    input.Anchor = Horizontal;
                }
                var copy = Ui.Button(entryBody, "Копировать", right - 114, y, 114, () => Copy(value, secret), secret);
                copy.AccessibleName = "Копировать " + (secret ? "пароль" : "логин") + " " + index;
                copy.Anchor = RightTop;
                y += 38;
            }
            if (index == 0)
            {
                Ui.Label(entryBody, "Пусто", 14, y, right - 14, 23, color: Ui.Slate);
                y += 27;
            }
            return y + 5;
        }

        private void AddValue(bool secret)
        {
            VaultItem record = SelectedRecord;
            if (record == null || vault == null)
                return;
            using (var dialog = new InputDialog(secret ? "Добавить пароль" : "Добавить логин", 234))
            {
                TextBox input = secret ? new SecretInput() : new TextBox();
                Ui.Input(dialog, secret ? "Пароль" : "Логин", 26, 65, 434, input);
                dialog.Actions("Добавить", () =>
                {
                    if (input.TextLength == 0)
                        return secret ? "Введите пароль." : "Введите логин.";
                    if (vault == null)
                        return "Хранилище заблокировано.";
                    var logins = secret ? record.Logins : record.Logins.Concat(new[] { input.Text });
                    var passwords = secret ? record.Passwords.Concat(new[] { input.Text }) : record.Passwords;
                    var updated = VaultItem.Credential(record.Id, record.Parent, record.Label, logins, passwords, record.Website, record.Notes);
                    return TryChange(() => vault.Put(updated));
                });
                dialog.Owner = this;
                if (dialog.ShowDialog(this) != DialogResult.OK || vault == null)
                    return;
            }
            RefreshTree(record.Id);
            SetStatus(secret ? "Пароль добавлен." : "Логин добавлен.");
        }

        private void EditFolder(bool root, bool rename)
        {
            VaultItem current = SelectedFolder;
            if (vault == null || (!root && current == null))
                return;
            var id = rename ? current.Id : Guid.NewGuid();
            var parent = root ? Guid.Empty : rename ? current.Parent : current.Id;
            using (var dialog = new InputDialog(rename ? "Переименовать проект" : root ? "Новый проект" : "Новый подпроект", 234))
            {
                var name = Ui.Input(dialog, "Название", 26, 65, 434, new TextBox { MaxLength = 240, Text = rename ? current.Name : "" });
                dialog.Actions("Применить", () =>
                {
                    string value = name.Text.Trim();
                    if (value.Length == 0)
                        return "Введите название.";
                    if (vault == null)
                        return "Хранилище заблокировано.";
                    if (vault.Items.Any(item => item.IsFolder && item.Parent == parent && item.Id != id &&
                        String.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase)))
                        return "Проект с таким названием уже есть на этом уровне.";
                    return TryChange(() => vault.Put(VaultItem.Folder(id, parent, value)));
                });
                dialog.Owner = this;
                if (dialog.ShowDialog(this) != DialogResult.OK || vault == null)
                    return;
            }
            if (!rename) search.Clear();
            RefreshTree(id);
            SetStatus("Проект изменён.");
        }

        private void EditRecord(VaultItem record)
        {
            Guid parent = record == null ? (SelectedFolder == null ? Guid.Empty : SelectedFolder.Id) : record.Parent;
            if (vault == null || parent == Guid.Empty)
                return;
            Guid id = record == null ? Guid.NewGuid() : record.Id;
            using (var dialog = new InputDialog(record == null ? "Новая запись" : "Изменить запись", 637))
            {
                var title = Ui.Input(dialog, "Название", 26, 60, 434, new TextBox { Text = record == null ? "" : record.Label });
                var logins = new EditValues(dialog, "Логин", "+ Добавить логин", 118, false, record == null ? new string[0] : record.Logins);
                var passwords = new EditValues(dialog, "Пароль", "+ Добавить пароль", 231, true, record == null ? new string[0] : record.Passwords);
                var notes = Ui.Input(dialog, "Комментарии", 26, 345, 434, new TextBox
                { Text = record == null ? "" : record.Notes, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical });
                notes.Height = 58;
                var website = Ui.Input(dialog, "Ссылка на сервис", 26, 435, 434, new TextBox { Text = record == null ? "" : record.Website });
                dialog.Actions("Применить", () =>
                {
                    var item = VaultItem.Credential(id, parent, title.Text.Trim(), logins.Values, passwords.Values, website.Text.Trim(), notes.Text);
                    if (vault == null)
                        return "Хранилище заблокировано.";
                    return item.HasCredentialData ? TryChange(() => vault.Put(item)) : "Заполните хотя бы одно поле.";
                }, submitOnEnter: false);
                dialog.Owner = this;
                if (dialog.ShowDialog(this) != DialogResult.OK || vault == null)
                    return;
            }
            if (record == null) search.Clear();
            RefreshTree(id);
            SetStatus("Запись изменена.");
        }

        private void DeleteFolder()
        {
            VaultItem folder = SelectedFolder;
            if (folder == null || !ConfirmDelete("Удалить проект «" + folder.Name + "» со всеми подпроектами и записями?", folder.Id))
                return;
            RefreshTree(folder.Parent);
            SetStatus("Проект удалён.");
        }

        private void DeleteRecord()
        {
            VaultItem item = SelectedRecord;
            if (item == null || !ConfirmDelete("Удалить запись «" + DisplayTitle(item) + "»?", item.Id))
                return;
            RefreshTree(item.Parent);
            SetStatus("Запись удалена.");
        }

        private bool ConfirmDelete(string question, Guid id)
        {
            Vault previous = vault;
            if (MessageBox.Show(this, question, "Ключница", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes || vault != previous)
                return false;
            string problem = TryChange(() => vault.Delete(id));
            if (problem == null)
                return true;
            Ui.ErrorBox(this, problem);
            return false;
        }

        private async void Import()
        {
            string source;
            using (var dialog = new OpenFileDialog
            {
                Title = "Импорт паролей из Пассворка или другого приложения",
                Filter = "JSON или CSV (*.json;*.csv)|*.json;*.csv|JSON (*.json)|*.json|CSV (*.csv)|*.csv"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || vault == null)
                    return;
                source = dialog.FileName;
            }
            Vault previous = vault;
            VaultItem destination = SelectedFolder;
            if (destination == null && SelectedRecord != null)
                destination = (VaultItem)projects.SelectedNode.Parent.Tag;
            Guid folder = destination == null ? Guid.Empty : destination.Id;
            SetStatus("Читаю файл импорта…");
            try
            {
                var rows = await Task.Run(() => ImportFile.Read(source));
                if (IsDisposed || previous != vault)
                    return;
                int count = rows.Count(row => !row.FolderOnly);
                string target = folder == Guid.Empty ? "«Импорт»" : "«" + destination.Name + "»";
                string prompt = "Записей в файле: " + count + ".\r\n" +
                    "Папки из файла будут восстановлены, записи без пути попадут в " + target + ".\r\n" +
                    "Точные дубликаты пропускаются.\r\n\r\nИмпортировать?";
                if (MessageBox.Show(this, prompt, "Импорт", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK || previous != vault)
                {
                    if (previous == vault) SetStatus();
                    return;
                }
                if (folder != Guid.Empty && !vault.Items.Any(item => item.IsFolder && item.Id == folder))
                {
                    SetStatus();
                    Ui.ErrorBox(this, "Папка импорта была удалена. Выберите другую папку и повторите импорт.");
                    return;
                }
                ImportResult imported = vault.Import(rows, folder);
                search.Clear();
                RefreshTree(imported.FirstFolder);
                SetStatus(String.Format("Импорт: записей {0}, проектов {1}, дубликатов {2}.",
                    imported.Credentials, imported.Folders, imported.Duplicates));
            }
            catch (Exception error)
            {
                if (!WorkspaceError(error)) throw;
                if (!IsDisposed && previous == vault)
                {
                    SetStatus();
                    Ui.ErrorBox(this, UserError(error));
                }
            }
        }

        private void Export(bool csv)
        {
            Vault previous = vault;
            if (previous == null || previous.Items.Count == 0) return;
            string extension = csv ? "csv" : "json";
            string warningText = "В файле экспорта пароли будут в открытом виде. Сохраните его вне синхронизируемой папки.";
            if (previous.HasUnsavedChanges)
                warningText += "\r\n\r\nЭкспорт включает текущий черновик.";
            var warning = MessageBox.Show(this, warningText,
                "Экспорт паролей", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (warning != DialogResult.OK || previous != vault) return;
            using (var dialog = new SaveFileDialog
            {
                Title = "Сохранить экспорт " + extension.ToUpperInvariant(), DefaultExt = extension,
                Filter = extension.ToUpperInvariant() + " (*." + extension + ")|*." + extension,
                FileName = "Ключница-экспорт." + extension, OverwritePrompt = false,
                InitialDirectory = Environment.CurrentDirectory, RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || previous != vault) return;
                string problem = TryChange(() => ExportFile.Write(dialog.FileName, vault.Items, csv));
                if (problem == null) SetStatus("Экспорт сохранён.");
                else Ui.ErrorBox(this, problem);
            }
        }

        private static string TryChange(Action action)
        {
            try { action(); return null; }
            catch (Exception error)
            {
                if (!WorkspaceError(error)) throw;
                return UserError(error);
            }
        }

        private static bool WorkspaceError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is SerializationException ||
                error is CryptographicException || error is ArgumentException;
        }

        private static string UserError(Exception error)
        {
            if (error is UnauthorizedAccessException)
                return "Нет доступа к файлу или папке. Проверьте разрешения Windows.";
            if (error is SerializationException)
                return "Не удалось прочитать записи хранилища.";
            if (error is CryptographicException)
                return "Windows не смогла выполнить операцию шифрования.";
            return error.Message;
        }

        private void SetStatus(string message = null)
        {
            bool dirty = vault != null && vault.HasUnsavedChanges;
            saveButton.Enabled = dirty;
            status.Text = dirty
                ? (message == null ? "" : message + "  ") + "Несохранённые изменения."
                : message ?? path;
        }

        private string SavePendingChanges()
        {
            if (vault == null || !vault.HasUnsavedChanges) return null;
            string error = TryChange(vault.Save);
            if (error == null) SetStatus("База сохранена.");
            return error;
        }

        private void SaveVault()
        {
            string error = SavePendingChanges();
            if (error != null) Ui.ErrorBox(this, error);
        }

        private bool ConfirmDiscard(string message)
        {
            return MessageBox.Show(this, message, "Несохранённые изменения", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        private void Copy(string value, bool password)
        {
            if (!clipboard.Copy(Handle, value))
            {
                SetStatus("Буфер обмена занят. Повторите копирование.");
                return;
            }
            copyTime.Restart();
            SetStatus((password ? "Пароль скопирован." : "Логин скопирован.") + " Буфер очистится через 30 секунд.");
        }

        private static Uri WebUri(string value)
        {
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length != 0)
                return uri;
            return null;
        }

        private void OpenWebsite(Uri uri)
        {
            if (uri == null) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Win32Exception) { SetStatus("Не удалось открыть ссылку. Проверьте браузер по умолчанию."); }
        }

        public bool PreFilterMessage(ref Message message)
        {
            if ((message.Msg >= 0x100 && message.Msg <= 0x109) ||
                (message.Msg >= 0x200 && message.Msg <= 0x20E))
                idle.Restart();
            return false;
        }

        private void Tick()
        {
            if (vault != null && idle.Elapsed >= TimeSpan.FromMinutes(5))
                LockVault();
            if (copyTime.IsRunning && copyTime.Elapsed >= TimeSpan.FromSeconds(30) && clipboard.Clear(Handle))
                copyTime.Reset();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
        {
            if (args.Reason == SessionSwitchReason.SessionLock || args.Reason == SessionSwitchReason.SessionLogoff ||
                args.Reason == SessionSwitchReason.RemoteDisconnect || args.Reason == SessionSwitchReason.ConsoleDisconnect)
                QueueLock();
        }

        private void OnPower(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Suspend)
                QueueLock();
        }

        private void QueueLock()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((Action)LockVault); }
            catch (InvalidOperationException) { }
        }

        private void LockVault()
        {
            LockVault(true);
        }

        private void LockVault(bool keepDraft)
        {
            accessVersion++;
            if (!keepDraft)
                lockedDraft = null;
            else if (vault != null)
                lockedDraft = vault.KeepDraft();
            master.Clear();
            foreach (Form dialog in OwnedForms.OfType<InputDialog>().ToArray())
                dialog.Close();
            if (clipboard.Clear(Handle))
                copyTime.Reset();
            else if (!copyTime.IsRunning)
                copyTime.Start();
            if (vault != null)
            {
                vault.Dispose();
                vault = null;
                search.Clear();
                projects.Nodes.Clear();
                nodes.Clear();
                expandedFolders.Clear();
                filtering = false;
                beforeSearch = Guid.Empty;
                status.Text = "";
                ShowSelection();
            }
            workPage.Hide();
            lockButton.Hide();
            saveButton.Hide();
            lockedPage.Show();
            UpdateLockPage();
            if (master.Enabled) master.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            base.OnFormClosing(args);
            if (args.Cancel || args.CloseReason != CloseReason.UserClosing) return;
            if (vault != null && vault.HasUnsavedChanges)
            {
                using (var dialog = new InputDialog("Несохранённые изменения", 240))
                {
                    Ui.Label(dialog, "Сохранить изменения перед выходом?", 26, 62, 434, 48, color: Ui.Slate);
                    dialog.Actions("Сохранить", SavePendingChanges, submitOnEnter: false);
                    Ui.Button(dialog, "Без сохранения", 26, 191, 148, () => dialog.DialogResult = DialogResult.No);
                    dialog.Owner = this;
                    var choice = dialog.ShowDialog(this);
                    args.Cancel = choice != DialogResult.OK && choice != DialogResult.No;
                }
            }
            else if (lockedDraft != null)
                args.Cancel = !ConfirmDiscard("В заблокированной базе есть черновик. Выйти без сохранения?");
        }

        protected override void OnFormClosed(FormClosedEventArgs args)
        {
            LockVault(false);
            timer.Dispose();
            projects.ImageList = null;
            treeImages.Dispose();
            settings.Dispose();
            tooltips.Dispose();
            Application.RemoveMessageFilter(this);
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPower;
            base.OnFormClosed(args);
        }
    }
}
