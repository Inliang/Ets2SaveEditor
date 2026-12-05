using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Tool-side ledger of the units that were created as copies.
    /// <para>
    /// 存档格式本身**不记录**「哪辆车是副本」：游戏自己创建的同款车与我们的副本在
    /// 结构上完全一样（同配置、各自独占配件 unit、车牌合法且唯一）。而修好车牌之后，
    /// 连「车牌与某辆原车差一个字符」这最后一条线索也没了，删除功能就再也认不出副本
    /// —— 这就是「先修复车牌、再删除副本会漏删」的根本原因。
    /// </para>
    /// <para>
    /// 因此我们在**工具侧**记一份清单：复制时登记、修复时登记，删除时读取。
    /// 清单按存档所在槽位目录索引，存在工具的本地数据目录（%APPDATA%\Ets2SaveEditor），
    /// <b>不写进存档</b>，绝不改动游戏认识的结构（不新增字段、不碰 my_vehicles /
    /// trailer_defs / 配件 / 司机数组）。
    /// </para>
    /// </summary>
    public sealed class CopyLedger
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        /// <summary>The ledger used by the application.</summary>
        public static CopyLedger Default { get; } = new CopyLedger(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Ets2SaveEditor",
                "copy-ledger.json"));

        /// <summary>Creates a ledger stored at the given file.</summary>
        /// <param name="path">File the ledger is stored in.</param>
        public CopyLedger(string path)
        {
            FilePath = path ?? string.Empty;
        }

        /// <summary>File the ledger is stored in.</summary>
        public string FilePath { get; }

        /// <summary>
        /// Records the given copy ids for the slot the save lives in.
        /// </summary>
        /// <param name="savePath">Path of the save file (the slot folder is used as the key).</param>
        /// <param name="copyIds">Ids of the copies to remember.</param>
        public void Remember(string savePath, IEnumerable<string> copyIds)
        {
            if (copyIds == null) return;

            var ledger = Load();
            string key = KeyFor(savePath);
            if (string.IsNullOrEmpty(key)) return;

            if (!ledger.TryGetValue(key, out var ids) || ids == null)
            {
                ids = new List<string>();
                ledger[key] = ids;
            }

            foreach (string id in copyIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (!ids.Contains(id)) ids.Add(id);
            }

            Save(ledger);
        }

        /// <summary>Returns the copy ids remembered for the slot the save lives in.</summary>
        /// <param name="savePath">Path of the save file.</param>
        public List<string> KnownCopies(string savePath)
        {
            var ledger = Load();
            string key = KeyFor(savePath);
            if (string.IsNullOrEmpty(key)) return new List<string>();
            if (!ledger.TryGetValue(key, out var ids) || ids == null) return new List<string>();
            return ids.ToList();
        }

        /// <summary>Removes the given ids from the ledger (they were deleted).</summary>
        /// <param name="savePath">Path of the save file.</param>
        /// <param name="copyIds">Ids that no longer exist.</param>
        public void Forget(string savePath, IEnumerable<string> copyIds)
        {
            if (copyIds == null) return;

            var ledger = Load();
            string key = KeyFor(savePath);
            if (string.IsNullOrEmpty(key)) return;
            if (!ledger.TryGetValue(key, out var ids) || ids == null) return;

            var remove = new HashSet<string>(copyIds, StringComparer.Ordinal);
            ids.RemoveAll(id => remove.Contains(id));
            if (ids.Count == 0) ledger.Remove(key);

            Save(ledger);
        }

        /// <summary>
        /// The ledger key: the slot folder of the save (all saves inside one slot
        /// share the same key).
        /// </summary>
        private static string KeyFor(string savePath)
        {
            if (string.IsNullOrEmpty(savePath)) return string.Empty;

            string directory;
            try
            {
                directory = Path.GetDirectoryName(savePath) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }

            if (string.IsNullOrEmpty(directory)) return string.Empty;
            return directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        }

        /// <summary>Reads the ledger; a broken file is treated as empty.</summary>
        private Dictionary<string, List<string>> Load()
        {
            try
            {
                if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath)) return new Dictionary<string, List<string>>();

                string json = File.ReadAllText(FilePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json);
                return data ?? new Dictionary<string, List<string>>();
            }
            catch
            {
                return new Dictionary<string, List<string>>();
            }
        }

        /// <summary>Writes the ledger; failures are ignored (the tool must not break).</summary>
        private void Save(Dictionary<string, List<string>> ledger)
        {
            try
            {
                if (string.IsNullOrEmpty(FilePath)) return;

                string folder = System.IO.Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

                File.WriteAllText(FilePath, JsonSerializer.Serialize(ledger, JsonOptions));
            }
            catch
            {
                // 清单写不进去不该影响存档操作。
            }
        }
    }
}
