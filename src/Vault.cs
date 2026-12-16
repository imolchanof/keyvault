using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KeyVault
{
    [DataContract]
    internal sealed class VaultItem
    {
        [DataMember(IsRequired = true)] internal Guid Id { get; private set; }
        [DataMember(IsRequired = true)] internal Guid Parent { get; private set; }
        [DataMember(EmitDefaultValue = false)] internal string Name { get; private set; }
        [DataMember(EmitDefaultValue = false)] internal string Label { get; private set; }
        [DataMember(EmitDefaultValue = false)] internal string Login { get; private set; }
        [DataMember(EmitDefaultValue = false)] internal string Password { get; private set; }
        [DataMember(EmitDefaultValue = false)] private string[] AdditionalLogins { get; set; }
        [DataMember(EmitDefaultValue = false)] private string[] AdditionalPasswords { get; set; }
        [DataMember(EmitDefaultValue = false)] internal string Website { get; private set; }
        [DataMember(EmitDefaultValue = false)] internal string Notes { get; private set; }

        internal bool IsFolder { get { return Name != null; } }

        internal static VaultItem Folder(Guid id, Guid parent, string name)
        {
            return new VaultItem { Id = id, Parent = parent, Name = name };
        }

        internal static VaultItem Credential(Guid id, Guid parent, string label, string login, string password, string website, string notes)
        {
            return Credential(id, parent, label, new[] { login }, new[] { password }, website, notes);
        }

        internal static VaultItem Credential(Guid id, Guid parent, string label, IEnumerable<string> logins,
            IEnumerable<string> passwords, string website, string notes)
        {
            string[] loginValues = logins.Where(value => !String.IsNullOrEmpty(value)).ToArray();
            string[] passwordValues = passwords.Where(value => !String.IsNullOrEmpty(value)).ToArray();
            return new VaultItem
            {
                Id = id, Parent = parent, Label = label, Website = website, Notes = notes,
                Login = loginValues.FirstOrDefault(), Password = passwordValues.FirstOrDefault(),
                AdditionalLogins = loginValues.Length > 1 ? loginValues.Skip(1).ToArray() : null,
                AdditionalPasswords = passwordValues.Length > 1 ? passwordValues.Skip(1).ToArray() : null
            };
        }

        internal IEnumerable<string> Logins { get { return Values(Login, AdditionalLogins); } }
        internal IEnumerable<string> Passwords { get { return Values(Password, AdditionalPasswords); } }

        private static IEnumerable<string> Values(string first, string[] additional)
        {
            if (!String.IsNullOrEmpty(first))
                yield return first;
            if (additional != null)
                foreach (string value in additional)
                    if (!String.IsNullOrEmpty(value))
                        yield return value;
        }

        internal bool HasCredentialData
        {
            get
            {
                return !String.IsNullOrWhiteSpace(Label) || !String.IsNullOrWhiteSpace(Login) ||
                    !String.IsNullOrEmpty(Password) || !String.IsNullOrWhiteSpace(Website) || !String.IsNullOrWhiteSpace(Notes);
            }
        }
    }

    internal sealed class Vault : IDisposable
    {
        internal const int MinimumMasterPasswordLength = 6;
        internal static readonly string MasterPasswordRequirement = "Введите мастер-пароль длиной от " + MinimumMasterPasswordLength + " символов.";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("KVLT0001");
        private const int SaltLength = 16;
        private const int HeaderLength = 8 + SaltLength + WindowsCrypto.NonceLength;
        private const int Overhead = HeaderLength + WindowsCrypto.TagLength;
        private const int MaxFileSize = 32 * 1024 * 1024;
        private readonly byte[] salt;
        private readonly byte[] key;
        private byte[] savedHash;
        private byte[] stagedData;
        private List<VaultItem> items;

        private Vault(string path, byte[] salt, byte[] key)
        {
            FilePath = path;
            this.salt = salt;
            this.key = key;
        }

        internal string FilePath { get; private set; }
        internal ReadOnlyCollection<VaultItem> Items { get { return items.AsReadOnly(); } }
        internal bool HasUnsavedChanges { get { return stagedData != null; } }

        internal static bool IsValidMasterPassword(string password)
        {
            return !String.IsNullOrWhiteSpace(password) && new StringInfo(password).LengthInTextElements >= MinimumMasterPasswordLength;
        }

        internal static Vault Create(string path, string password)
        {
            if (!IsValidMasterPassword(password))
                throw new ArgumentException(MasterPasswordRequirement);
            var vault = Start(path, password, WindowsCrypto.RandomBytes(SaltLength));
            try
            {
                vault.Stage(new List<VaultItem>());
                vault.Save();
                return vault;
            }
            catch
            {
                vault.Dispose();
                throw;
            }
        }

        internal static Vault Open(string path, string password, LockedDraft draft = null)
        {
            path = Path.GetFullPath(path);
            if (draft != null && !String.Equals(path, draft.FilePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Черновик относится к другому файлу базы.");
            byte[] data = draft == null ? ReadFile(path) : draft.EncryptedData;
            if (data.Length <= Overhead || !Magic.SequenceEqual(data.Take(Magic.Length)))
                throw new InvalidDataException("Файл не распознан. Выберите базу «Ключницы» (.kvault).");

            var vault = Start(path, password, Slice(data, Magic.Length, SaltLength));
            try
            {
                var nonce = Slice(data, Magic.Length + SaltLength, WindowsCrypto.NonceLength);
                var tag = Slice(data, data.Length - WindowsCrypto.TagLength, WindowsCrypto.TagLength);
                byte[] plaintext;
                try
                {
                    plaintext = WindowsCrypto.Transform(false, vault.key, nonce, Slice(data, 0, HeaderLength),
                        Slice(data, HeaderLength, data.Length - Overhead), tag);
                }
                catch (CryptographicException error)
                {
                    if (error.HResult != unchecked((int)0xC000A002))
                        throw;
                    throw new InvalidDataException("Мастер-пароль не подошёл или файл повреждён.", error);
                }

                try
                {
                    using (var stream = new MemoryStream(plaintext))
                        vault.items = (List<VaultItem>)Serializer().ReadObject(stream);
                    Validate(vault.items);
                }
                finally { Array.Clear(plaintext, 0, plaintext.Length); }

                vault.savedHash = draft == null ? Hash(data) : draft.SavedHash;
                vault.stagedData = draft == null ? null : data;
                return vault;
            }
            catch
            {
                vault.Dispose();
                throw;
            }
        }

        private static Vault Start(string path, string password, byte[] salt)
        {
            return new Vault(Path.GetFullPath(path), salt, WindowsCrypto.DeriveKey(password, salt));
        }

        internal void Put(VaultItem item)
        {
            var next = new List<VaultItem>(items);
            int index = next.FindIndex(existing => existing.Id == item.Id);
            if (index >= 0)
                next[index] = item;
            else
                next.Add(item);
            Stage(next);
        }

        internal void Delete(Guid id)
        {
            var children = items.ToLookup(item => item.Parent);
            var removed = new HashSet<Guid> { id };
            var pending = new Queue<Guid>();
            pending.Enqueue(id);
            while (pending.Count != 0)
            {
                foreach (var child in children[pending.Dequeue()])
                {
                    removed.Add(child.Id);
                    pending.Enqueue(child.Id);
                }
            }
            Stage(items.Where(item => !removed.Contains(item.Id)).ToList());
        }

        internal ImportResult Import(IEnumerable<ImportRow> rows, Guid defaultFolder)
        {
            var next = new List<VaultItem>(items);
            var folders = next.Where(item => item.IsFolder).ToLookup(item => item.Parent)
                .ToDictionary(group => group.Key, group => group.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(sameName => sameName.Key, sameName => sameName.First().Id, StringComparer.OrdinalIgnoreCase));
            var seen = new HashSet<Tuple<Guid, string, string, string, string, string>>(
                next.Where(item => !item.IsFolder).Select(CredentialKey));
            var result = new ImportResult();
            foreach (var row in rows)
            {
                Guid parent = Guid.Empty;
                var path = row.Path;
                if (path.Length == 0)
                {
                    if (defaultFolder == Guid.Empty)
                        path = new[] { "Импорт" };
                    else
                        parent = defaultFolder;
                }
                foreach (string name in path)
                {
                    Dictionary<string, Guid> siblings;
                    if (!folders.TryGetValue(parent, out siblings))
                        folders.Add(parent, siblings = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase));
                    Guid folder;
                    if (!siblings.TryGetValue(name, out folder))
                    {
                        folder = Guid.NewGuid();
                        siblings.Add(name, folder);
                        next.Add(VaultItem.Folder(folder, parent, name));
                        result.Folders++;
                    }
                    parent = folder;
                }
                if (result.FirstFolder == Guid.Empty)
                    result.FirstFolder = parent;
                if (row.FolderOnly)
                    continue;

                var credential = VaultItem.Credential(Guid.NewGuid(), parent, row.Label, row.Logins, row.Passwords, row.Website, row.Notes);
                if (seen.Add(CredentialKey(credential)))
                {
                    next.Add(credential);
                    result.Credentials++;
                }
                else
                    result.Duplicates++;
            }
            if (result.Credentials != 0 || result.Folders != 0)
                Stage(next);
            return result;
        }

        private static Tuple<Guid, string, string, string, string, string> CredentialKey(VaultItem item)
        {
            return Tuple.Create(item.Parent, item.Label ?? "", EncodeValues(item.Logins), EncodeValues(item.Passwords),
                item.Website ?? "", item.Notes ?? "");
        }

        private static string EncodeValues(IEnumerable<string> values)
        {
            return String.Concat(values.Select(value => value.Length + ":" + value));
        }

        private static void Validate(List<VaultItem> candidate)
        {
            if (candidate == null || candidate.Any(item => item == null || item.Id == Guid.Empty ||
                (item.IsFolder && String.IsNullOrWhiteSpace(item.Name)) ||
                (!item.IsFolder && (item.Parent == Guid.Empty || !item.HasCredentialData))))
                throw new InvalidDataException("Неверные данные записи или проекта.");
            var ids = new HashSet<Guid>();
            var children = candidate.ToLookup(item => item.Parent);
            var pending = new Queue<Guid>();
            pending.Enqueue(Guid.Empty);
            while (pending.Count != 0)
            {
                foreach (var item in children[pending.Dequeue()])
                {
                    if (!ids.Add(item.Id))
                        throw new InvalidDataException("В базе повторяются идентификаторы.");
                    if (item.IsFolder)
                        pending.Enqueue(item.Id);
                }
            }
            if (ids.Count != candidate.Count)
                throw new InvalidDataException("Нарушена вложенность проектов в базе.");
        }

        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(List<VaultItem>), new DataContractJsonSerializerSettings
            {
                MaxItemsInObjectGraph = MaxFileSize
            });
        }

        private void Stage(List<VaultItem> next)
        {
            Validate(next);
            var nonce = WindowsCrypto.RandomBytes(WindowsCrypto.NonceLength);
            var header = new byte[HeaderLength];
            Magic.CopyTo(header, 0);
            salt.CopyTo(header, Magic.Length);
            nonce.CopyTo(header, Magic.Length + SaltLength);

            var tag = new byte[WindowsCrypto.TagLength];
            byte[] ciphertext;
            using (var stream = new MemoryStream())
            {
                try
                {
                    Serializer().WriteObject(stream, next);
                    if (stream.Length > MaxFileSize - Overhead)
                        throw new IOException("База достигла предельного размера 32 МБ.");
                    var plaintext = stream.ToArray();
                    try { ciphertext = WindowsCrypto.Transform(true, key, nonce, header, plaintext, tag); }
                    finally { Array.Clear(plaintext, 0, plaintext.Length); }
                }
                finally { Array.Clear(stream.GetBuffer(), 0, stream.Capacity); }
            }

            var data = new byte[Overhead + ciphertext.Length];
            header.CopyTo(data, 0);
            ciphertext.CopyTo(data, HeaderLength);
            tag.CopyTo(data, HeaderLength + ciphertext.Length);
            stagedData = data;
            items = next;
        }

        internal LockedDraft KeepDraft()
        {
            return HasUnsavedChanges ? new LockedDraft(FilePath, stagedData, savedHash) : null;
        }

        internal void Save()
        {
            if (!HasUnsavedChanges) return;
            byte[] data = stagedData;
            var nextHash = Hash(data);
            var mutexName = "Local\\KeyVault-" + BitConverter.ToString(Hash(Encoding.UTF8.GetBytes(FilePath.ToUpperInvariant())));
            using (var mutex = new Mutex(false, mutexName))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                        throw new IOException("Другая копия программы сохраняет базу. Повторите попытку.");
                    WriteFile(data);
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
            savedHash = nextHash;
            stagedData = null;
        }

        private void WriteFile(byte[] data)
        {
            string temp = Path.Combine(Path.GetDirectoryName(FilePath), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (savedHash == null)
                {
                    if (File.Exists(FilePath))
                        throw new IOException("База с таким именем уже существует. Выберите другое имя.");
                    File.Move(temp, FilePath);
                }
                else
                {
                    byte[] current;
                    try { current = ReadFile(FilePath); }
                    catch (FileNotFoundException) { throw new VaultChangedException(); }
                    catch (InvalidDataException) { throw new VaultChangedException(); }
                    if (!savedHash.SequenceEqual(Hash(current)))
                        throw new VaultChangedException();
                    File.Replace(temp, FilePath, null);
                }
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static byte[] ReadFile(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxFileSize)
                    throw new InvalidDataException("Файл превышает допустимый размер 32 МБ.");
                var data = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < data.Length)
                {
                    int read = stream.Read(data, offset, data.Length - offset);
                    if (read == 0)
                        throw new EndOfStreamException();
                    offset += read;
                }
                return data;
            }
        }

        private static byte[] Slice(byte[] source, int offset, int length)
        {
            var result = new byte[length];
            Buffer.BlockCopy(source, offset, result, 0, length);
            return result;
        }

        private static byte[] Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(bytes);
        }

        public void Dispose()
        {
            Array.Clear(key, 0, key.Length);
            if (items != null)
                items.Clear();
            stagedData = null;
        }
    }

    internal sealed class LockedDraft
    {
        internal LockedDraft(string path, byte[] encryptedData, byte[] savedHash)
        {
            FilePath = path;
            EncryptedData = encryptedData;
            SavedHash = savedHash;
        }

        internal readonly string FilePath;
        internal readonly byte[] EncryptedData;
        internal readonly byte[] SavedHash;
    }

    internal sealed class VaultChangedException : IOException
    {
        internal VaultChangedException()
            : base("Файл базы изменился после открытия. Черновик можно экспортировать. Загрузить версию с диска можно через «Отменить черновик» в настройках.") { }
    }
}
