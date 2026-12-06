using System;
using System.IO;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Runtime
{
    public sealed class CastleSaveStore
    {
        private const string Suffix = ".castle.json";
        public string DirectoryPath { get; }

        public CastleSaveStore(string directory = null) =>
            DirectoryPath = directory ?? Path.Combine(Application.persistentDataPath, "Castles");

        public string[] Names() => Directory.Exists(DirectoryPath)
            ? Directory.EnumerateFiles(DirectoryPath, "*" + Suffix)
                .Select(path => Path.GetFileName(path)).Where(file => file.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
                .Select(file => file.Substring(0, file.Length - Suffix.Length)).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();

        public bool Exists(string name) => File.Exists(PathFor(name));

        public void Write(string name, CastleDocument document, bool overwrite)
        {
            var path = PathFor(name);
            Directory.CreateDirectory(DirectoryPath);
            var temp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, CastleDocumentJson.Save(document));
                if (overwrite && File.Exists(path))
                {
#if UNITY_WEBGL && !UNITY_EDITOR
                    throw new PlatformNotSupportedException("Sobrescritura sin validar para WebGL.");
#else
                    File.Replace(temp, path, null);
#endif
                }
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        public CastleDocument Read(string name, CWCatalog catalog) =>
            CastleDocumentJson.Load(File.ReadAllText(PathFor(name)), catalog);

        private string PathFor(string name)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 48 ||
                name.Any(c => !char.IsLetterOrDigit(c) && c != ' ' && c != '-' && c != '_'))
                throw new ArgumentException("Usa un nombre de 1 a 48 letras, números, espacios, guiones o guiones bajos.");
            return Path.Combine(DirectoryPath, name + Suffix);
        }
    }
}
