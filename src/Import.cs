using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.VisualBasic.FileIO;

namespace KeyVault
{
    internal sealed class ImportRow
    {
        internal string[] Path = new string[0];
        internal string Label, Website, Notes;
        internal string[] Logins = new string[0], Passwords = new string[0];
        internal bool FolderOnly;
    }

    internal sealed class ImportResult
    {
        internal int Folders, Credentials, Duplicates;
        internal Guid FirstFolder;
    }

    internal static class ImportFile
    {
        internal const int MaxSize = 32 * 1024 * 1024;
        private static readonly string[] Titles = { "name", "title", "название", "имя" };
        private static readonly string[] Logins = { "login", "username", "user", "логин" };
        private static readonly string[] Passwords = { "password", "pass", "пароль" };
        private static readonly string[] Websites = { "url", "website", "link", "ссылка", "сайт" };
        private static readonly string[] Notes = { "notes", "note", "description", "comment", "comments", "комментарии", "комментарий", "описание", "заметки" };
        private static readonly string[] Paths = { "path", "folderpath", "grouppath", "folder", "group", "путь", "папка" };
        private static readonly string[] Projects = { "project", "vault", "проект", "сейф" };
        private static readonly string[] Subprojects = { "subproject", "подпроект" };
        private static readonly string[] FolderCollections = { "vaults", "safes", "folders", "projects", "subprojects" };
        private static readonly string[] EntryCollections = { "passwords", "entries", "credentials", "records" };
        private static readonly string[] MixedCollections = { "children", "items", "data" };
        private static readonly char[] PathSeparators = { '/', '\\' };

        internal static List<ImportRow> Read(string path)
        {
            string content;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > MaxSize)
                    throw new InvalidDataException("Файл импорта больше 32 МБ.");
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true), true))
                {
                    try { content = reader.ReadToEnd(); }
                    catch (DecoderFallbackException)
                    {
                        throw new InvalidDataException("Не удалось прочитать текст. Сохраните файл в UTF-8.");
                    }
                }
            }
            List<ImportRow> rows;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".json": rows = ReadJson(content); break;
                case ".csv": rows = ReadCsv(content); break;
                default: throw new InvalidDataException("Выберите файл JSON или CSV.");
            }
            if (rows.Count == 0)
                throw new InvalidDataException("В файле нет записей или проектов для импорта.");
            return rows;
        }

        private static List<ImportRow> ReadCsv(string content)
        {
            foreach (string separator in new[] { ",", ";", "\t" })
            {
                using (var parser = new TextFieldParser(new StringReader(content)))
                {
                    parser.SetDelimiters(separator);
                    parser.HasFieldsEnclosedInQuotes = true;
                    parser.TrimWhiteSpace = false;
                    string[] header;
                    try { header = parser.ReadFields(); }
                    catch (MalformedLineException) { continue; }
                    if (header == null || header.Length < 2)
                        continue;
                    header = header.Select(value => value.Trim()).ToArray();
                    var names = new HashSet<string>(header, StringComparer.OrdinalIgnoreCase);
                    if (!names.Overlaps(Passwords) && !(names.Overlaps(Logins) && names.Overlaps(Websites)))
                        continue;
                    if (names.Count != header.Length)
                        throw new InvalidDataException("В CSV повторяются названия колонок.");

                    var rows = new List<ImportRow>();
                    while (!parser.EndOfData)
                    {
                        long line = parser.LineNumber;
                        string[] values;
                        try { values = parser.ReadFields(); }
                        catch (MalformedLineException)
                        {
                            throw new InvalidDataException("Неверные кавычки в CSV. Строка " + parser.ErrorLineNumber + ".");
                        }
                        if (values == null)
                            break;
                        if (values.Length != header.Length)
                            throw new InvalidDataException("Неверное количество колонок в CSV. Строка " + line + ".");
                        if (values.All(String.IsNullOrEmpty))
                            continue;
                        var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < header.Length; i++)
                            fields.Add(header[i], values[i]);
                        if (fields.ContainsKey("type") && fields.ContainsKey("additionallogins") && fields.ContainsKey("additionalpasswords"))
                        {
                            fields["path"] = ReadStringArray(Field(fields, Paths));
                            if (String.Equals(Field(fields, new[] { "type" }), "folder", StringComparison.OrdinalIgnoreCase))
                            {
                                rows.Add(FolderRow(fields, new string[0]));
                                continue;
                            }
                            fields["login"] = FieldValues(fields, Logins).Concat(ReadStringArray(Field(fields, new[] { "additionallogins" }))).ToArray();
                            fields["password"] = FieldValues(fields, Passwords).Concat(ReadStringArray(Field(fields, new[] { "additionalpasswords" }))).ToArray();
                        }
                        rows.Add(Credential(fields, new string[0]));
                    }
                    return rows;
                }
            }
            throw new InvalidDataException("Не найдены колонки CSV. Нужна строка заголовков, например Name,Login,Password,URL,Note,Folder.");
        }

        private enum NodeKind { Mixed, Folder, Credential }

        private static List<ImportRow> ReadJson(string content)
        {
            object root;
            try
            {
                root = new JavaScriptSerializer { MaxJsonLength = MaxSize, RecursionLimit = 1024 }.DeserializeObject(content);
            }
            catch (ArgumentException) { throw new InvalidDataException("Не удалось прочитать JSON. Проверьте формат файла."); }
            catch (InvalidOperationException) { throw new InvalidDataException("Не удалось прочитать JSON. Проверьте формат файла."); }

            var result = new List<ImportRow>();
            var pending = new Stack<Tuple<object, string[], NodeKind>>();
            pending.Push(Tuple.Create(root, new string[0], NodeKind.Mixed));
            while (pending.Count != 0)
            {
                var work = pending.Pop();
                var array = work.Item1 as object[];
                if (array != null)
                {
                    for (int i = array.Length - 1; i >= 0; i--)
                        pending.Push(Tuple.Create(array[i], work.Item2, work.Item3));
                    continue;
                }
                var source = work.Item1 as Dictionary<string, object>;
                if (source == null)
                    throw new InvalidDataException("Структура JSON не распознана. Выберите текстовый экспорт паролей.");

                var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in source)
                {
                    if (fields.ContainsKey(pair.Key))
                        throw new InvalidDataException("В объекте JSON повторяются имена полей.");
                    fields.Add(pair.Key, pair.Value);
                }
                object card;
                if (fields.TryGetValue("fields", out card))
                {
                    var cardFields = card as Dictionary<string, object>;
                    if (cardFields == null)
                        throw new InvalidDataException("Поля записи Пассворка не распознаны.");
                    result.Add(Credential(new Dictionary<string, object>(cardFields, StringComparer.OrdinalIgnoreCase),
                        PassworkPath(fields, work.Item2)));
                    continue;
                }
                bool hasCredential = Logins.Concat(Passwords).Concat(Websites).Concat(Notes).Any(fields.ContainsKey);
                bool hasChildren = FolderCollections.Concat(EntryCollections).Concat(MixedCollections).Any(fields.ContainsKey);
                if (work.Item3 == NodeKind.Credential || (work.Item3 == NodeKind.Mixed && hasCredential && !hasChildren))
                {
                    result.Add(Credential(fields, work.Item2));
                    continue;
                }

                string name = Field(fields, Titles).Trim();
                string[] path = work.Item2;
                if (name.Length != 0)
                {
                    var folder = FolderRow(fields, path);
                    path = folder.Path;
                    result.Add(folder);
                }
                else if (work.Item3 == NodeKind.Folder || !hasChildren)
                    throw new InvalidDataException("В JSON не найдено имя папки или список записей.");
                PushCollections(pending, fields, MixedCollections, path, NodeKind.Mixed);
                PushCollections(pending, fields, EntryCollections, path, NodeKind.Credential);
                PushCollections(pending, fields, FolderCollections, path, NodeKind.Folder);
            }
            return result;
        }

        private static string[] PassworkPath(Dictionary<string, object> fields, string[] inherited)
        {
            string vault = Field(fields, new[] { "vaultName" }).Trim();
            string leafId = Field(fields, new[] { "folderId" });
            string leaf = Field(fields, new[] { "folderName" }).Trim();
            object value;
            fields.TryGetValue("path", out value);
            var segments = value as object[];
            if (value != null && segments == null)
                throw new InvalidDataException("Не удалось прочитать путь к папке Пассворка.");

            var path = new List<string>();
            bool endsAtLeaf = false;
            if (segments != null)
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    var source = segments[i] as Dictionary<string, object>;
                    if (source == null)
                        throw new InvalidDataException("Элемент пути Пассворка не распознан.");
                    var segment = new Dictionary<string, object>(source, StringComparer.OrdinalIgnoreCase);
                    string name = Field(segment, new[] { "name" }).Trim();
                    string folderId = Field(segment, new[] { "folderId" });
                    if (i == 0 && vault.Length != 0 &&
                        ((segment.ContainsKey("folderId") && folderId.Length == 0) || String.Equals(name, vault, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (name.Length == 0)
                        throw new InvalidDataException("В пути Пассворка не найдено название папки.");
                    path.Add(name);
                    endsAtLeaf = leafId.Length != 0 && folderId == leafId;
                }
            }
            if (vault.Length != 0)
                path.Insert(0, vault);
            if (leafId.Length != 0 && leaf.Length != 0 && !endsAtLeaf &&
                (path.Count == 0 || !String.Equals(path[path.Count - 1], leaf, StringComparison.OrdinalIgnoreCase)))
                path.Add(leaf);
            return path.Count == 0 ? inherited : path.ToArray();
        }

        private static void PushCollections(Stack<Tuple<object, string[], NodeKind>> pending, Dictionary<string, object> fields,
            string[] names, string[] path, NodeKind kind)
        {
            for (int i = names.Length - 1; i >= 0; i--)
            {
                object value;
                if (fields.TryGetValue(names[i], out value) && value != null)
                    pending.Push(Tuple.Create(value, path, kind));
            }
        }

        private static ImportRow Credential(Dictionary<string, object> fields, string[] inherited)
        {
            var row = new ImportRow
            {
                Label = Field(fields, Titles),
                Logins = FieldValues(fields, Logins),
                Passwords = FieldValues(fields, Passwords),
                Website = Field(fields, Websites),
                Notes = Field(fields, Notes),
                Path = inherited
            };
            if (!VaultItem.Credential(Guid.Empty, Guid.Empty, row.Label, row.Logins, row.Passwords, row.Website, row.Notes).HasCredentialData)
                throw new InvalidDataException("В файле найдена пустая запись.");
            if (inherited.Length != 0)
                return row;

            row.Path = FieldPath(fields);
            return row;
        }

        private static ImportRow FolderRow(Dictionary<string, object> fields, string[] inherited)
        {
            string name = Field(fields, Titles).Trim();
            if (name.Length == 0) throw new InvalidDataException("В файле не найдено название папки.");
            string[] parents = inherited.Length == 0 ? FieldPath(fields) : inherited;
            return new ImportRow { FolderOnly = true, Path = parents.Concat(new[] { name }).ToArray() };
        }

        private static string[] FieldPath(Dictionary<string, object> fields)
        {
            object path = Find(fields, Paths);
            var array = path as object[];
            var segments = array != null
                ? array.Select(TextValue)
                : TextValue(path).Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (!segments.Any(value => !String.IsNullOrWhiteSpace(value)))
                segments = new[] { Field(fields, Subprojects) };
            return new[] { Field(fields, Projects) }.Concat(segments).Select(part => part.Trim())
                .Where(part => part.Length != 0).ToArray();
        }

        private static string[] FieldValues(Dictionary<string, object> fields, string[] aliases)
        {
            object value = Find(fields, aliases);
            var list = value as object[];
            return list == null ? new[] { TextValue(value) } : list.Select(TextValue).ToArray();
        }

        private static string[] ReadStringArray(string value)
        {
            if (String.IsNullOrEmpty(value)) return new string[0];
            try
            {
                var list = new JavaScriptSerializer().DeserializeObject(value) as object[];
                if (list != null) return list.Select(TextValue).ToArray();
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw new InvalidDataException("Не удалось прочитать список значений из CSV.");
        }

        private static object Find(Dictionary<string, object> fields, string[] aliases)
        {
            foreach (string key in aliases)
            {
                object value;
                if (fields.TryGetValue(key, out value) && value != null && !Object.Equals(value, ""))
                    return value;
            }
            return null;
        }

        private static string Field(Dictionary<string, object> fields, string[] aliases)
        {
            return TextValue(Find(fields, aliases));
        }

        private static string TextValue(object value)
        {
            if (value == null)
                return "";
            var text = value as string;
            if (text == null)
                throw new InvalidDataException("Файл содержит неподдерживаемый тип текстового поля.");
            return text;
        }
    }
}
