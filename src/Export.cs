using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace KeyVault
{
    internal static class ExportFile
    {
        internal static void Write(string path, IEnumerable<VaultItem> items, bool csv)
        {
            string extension = csv ? ".csv" : ".json";
            if (!String.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите имя файла с расширением " + extension + ".");
            var all = items.ToList();
            var folders = all.Where(item => item.IsFolder).ToDictionary(item => item.Id);
            var json = new JavaScriptSerializer { MaxJsonLength = ImportFile.MaxSize };

            var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file)
                using (var writer = new StreamWriter(file, new UTF8Encoding(csv)))
                {
                    if (csv)
                    {
                        writer.WriteLine("Type,Name,Login,Password,URL,Note,Path,AdditionalLogins,AdditionalPasswords");
                        foreach (var item in all)
                        {
                            var values = new[]
                            {
                                item.IsFolder ? "folder" : "record", item.Name ?? item.Label,
                                item.Login, item.Password, item.Website, item.Notes,
                                json.Serialize(Ancestors(item, folders)), json.Serialize(item.Logins.Skip(1).ToArray()),
                                json.Serialize(item.Passwords.Skip(1).ToArray())
                            };
                            writer.WriteLine(String.Join(",", values.Select(CsvCell)));
                        }
                    }
                    else
                    {
                        writer.Write("{\"folders\":[");
                        WriteJsonGroup(writer, json, all.Where(item => item.IsFolder), folders);
                        writer.Write("],\"entries\":[");
                        WriteJsonGroup(writer, json, all.Where(item => !item.IsFolder), folders);
                        writer.Write("]}");
                    }
                    writer.Flush();
                    if (file.Length > ImportFile.MaxSize)
                        throw new IOException("Файл экспорта превышает 32 МБ. Выберите другой формат.");
                }
            }
            catch
            {
                file.Dispose();
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static void WriteJsonGroup(TextWriter writer, JavaScriptSerializer json, IEnumerable<VaultItem> items,
            Dictionary<Guid, VaultItem> folders)
        {
            bool separate = false;
            foreach (var item in items)
            {
                var row = new Dictionary<string, object> { { "name", item.Name ?? item.Label }, { "path", Ancestors(item, folders) } };
                if (!item.IsFolder)
                {
                    row.Add("login", item.Logins.ToArray());
                    row.Add("password", item.Passwords.ToArray());
                    row.Add("url", item.Website);
                    row.Add("notes", item.Notes);
                }
                if (separate) writer.Write(',');
                writer.Write(json.Serialize(row));
                separate = true;
            }
        }

        private static string[] Ancestors(VaultItem item, Dictionary<Guid, VaultItem> folders)
        {
            var path = new Stack<string>();
            for (Guid parent = item.Parent; parent != Guid.Empty; parent = folders[parent].Parent)
                path.Push(folders[parent].Name);
            return path.ToArray();
        }

        private static string CsvCell(string value) { return "\"" + (value ?? "").Replace("\"", "\"\"") + "\""; }
    }
}
