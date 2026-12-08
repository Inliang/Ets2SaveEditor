using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ets2SaveEditor.Core.Domain;
using Ets2SaveEditor.Core.Domain.TypedUnits;
using SaveCompany = Ets2SaveEditor.Core.Domain.TypedUnits.Company;
using Ets2SaveEditor.Core.GameData;
using Ets2SaveEditor.Core.Persistence;
using Ets2SaveEditor.Core.Sii;
using Ets2SaveEditor.Core.Sii.Model;
using Ets2SaveEditor.ViewModels;

namespace Ets2SaveEditor.Tests
{
    public static class Program
    {
        /// <summary>
        /// Real ETS2 save used for the optional integration test. The file is
        /// only ever read and copied to a temporary directory — it is never
        /// modified or overwritten.
        /// <para>
        /// 这是仓库里**唯一**允许出现的真实存档绝对路径（只读基准）。[nosavepath]
        /// 断言会单独检查它，并要求它只被只读使用。
        /// </para>
        /// </summary>
        private static readonly string RealSavePath = @"C:\Users\Administrator\Documents\Euro Truck Simulator 2\profiles\4361726F6C696E65E4B8B6\save\1\game.sii";

        /// <summary>
        /// Root directory for all temporary test files.
        /// <para>
        /// The directory name contains the process id so that several test
        /// processes can run at the same time (for example a developer running
        /// the suite while CI or a review agent runs it in parallel) without
        /// overwriting each other's fixtures. Without this isolation the
        /// assertions became flaky: one process truncated a file another
        /// process was reading.
        /// </para>
        /// </summary>
        private static readonly string TempRoot = Path.Combine(
            Path.GetTempPath(),
            "ets2test_" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// Creates (and returns) a private temporary directory for the current
        /// test process. The directory is emptied first so each test starts
        /// from a known state.
        /// </summary>
        /// <param name="name">Sub-directory name, unique within the process.</param>
        /// <returns>The absolute path of the created directory.</returns>
        private static string CreateTempDir(string name)
        {
            string dir = Path.Combine(TempRoot, name);
            // 先清空再建目录：直接 CreateDirectory 不会清掉上一轮遗留的文件，
            // 而先删后建必须保证目录最终存在，否则后续写文件会因路径缺失而失败。
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static int Main()
        {
            int failures = 0;

            failures += TestRoundTrip();
            failures += TestEncrypted();
            failures += TestScsCContainer();
            failures += TestSaveFormatPreservation();
            failures += TestSaveRestoreRealSave();
            failures += TestResolveSaveSlot();
            failures += TestBsiiDecoder();
            failures += TestBackupUniqueness();
            failures += TestNilSentinel();
            failures += TestNewBsiiTypes();
            failures += TestAtomicSave();
            failures += TestStringStylePreserved();
            failures += TestCityVisiting();
            failures += TestCustomJobOffer();
            failures += TestLevelTable();
            failures += TestLevelInvariants();
            failures += TestSingleVehicleActions();
            failures += TestGameNames();
            failures += TestGarageOwnership();
            failures += TestDocumentIndex();
            failures += TestCompanyFilter();
            failures += TestCargoSelection();
            failures += TestTrailerModelName();
            failures += TestBuiltInGameData();
            failures += TestCargoNames();
            failures += TestDocNumbers();
            failures += TestUiMenuEnable();
            failures += TestNoRealSavePath();
            failures += TestDisplayName();
            failures += TestSaveFormatMarker();
            failures += TestNullReference();
            failures += TestRealSave();
            failures += TestRepairClearsUnfixable();
            failures += TestSlotPick();
            failures += TestSlotMismatchWarning();
            failures += TestFleetDuplicate();
            failures += TestFleetDuplicateRealSave();
            failures += TestFleetGarageCapacity();
            failures += TestFleetTrailerDefValidation();
            failures += TestFleetRepairLicensePlates();
            failures += TestFleetRepairRealSave();
            failures += TestLicensePlateGuard();
            failures += TestFleetDeleteCopies();
            failures += TestFleetDeleteRealSave();
            failures += TestFleetRepairThenDelete();
            failures += TestFleetOrderIndependence();
            failures += TestFleetOrderRealSave();
            failures += TestFleetDoesNotDeleteOriginals();
            failures += TestFleetPreviewAlwaysProvable();
            failures += TestFleetLedgerPrimary();
            failures += TestFleetLowConfidenceTier();
            failures += TestFleetLegalPlateNotDeleted();
            failures += TestFleetGarageUsability();

            Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------
        // 基础往返测试：使用真实存档中的字段名。
        // ------------------------------------------------------------------

        private static int TestRoundTrip()
        {
            int failures = 0;

            var sample =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 5000\n long_dist: 2\n heavy: 1\n visited_cities: 2\n visited_cities[0]: city.odense\n visited_cities[1]: city.berlin\n}\n" +
                "bank : _nameless.0001 {\n money_account: 100000\n loan_limit: 0\n}\n" +
                "garage : _nameless.0002 {\n vehicles: 1\n vehicles[0]: null\n status: 3\n productivity: 0\n}\n" +
                "vehicle : _nameless.0003 {\n engine_wear: &3e117d8d\n chassis_wear: 0\n fuel_relative: 1\n}\n" +
                "trailer : _nameless.0005 {\n trailer_definition: trailer_def.scs.box.single_3.dryvan\n trailer_body_wear: 0\n}\n" +
                "job_offer_data : _nameless.0004 {\n target: \"sanbuilders.london\"\n cargo: cargo.haulie\n company_truck: scania_s_2024e\n urgency: 0\n units_count: 1\n fill_ratio: 0\n}\n" +
                "company : company.volatile.sanbuilders.london {\n permanent_data: company.permanent.sanbuilders\n job_offer: 1\n job_offer[0]: _nameless.0004\n cargo_offer_seeds: 1\n cargo_offer_seeds[0]: 1\n discovered: true\n state: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("root");
            string inPath = Path.Combine(dir, "combined.sii");
            File.WriteAllText(inPath, sample);
            string outPath = Path.Combine(dir, "combined.out.sii");

            var sf = new SaveFile();
            sf.Load(inPath);

            var profile = new ProfileViewModel();
            profile.LoadFrom(sf);
            profile.Money = 500000;
            profile.Experience = 30000;
            profile.ApplyToModel();

            var garages = new GaragesViewModel();
            garages.LoadFrom(sf);
            int gcount = garages.Items.Count;
            if (gcount < 1) { Console.WriteLine("FAIL: no garages loaded"); failures++; }
            else { garages.BuyCommand.Execute(garages.Items[0]); }

            var truck = new TruckViewModel();
            truck.LoadFrom(sf);
            truck.RepairAllCommand.Execute(null);
            truck.RefuelAllCommand.Execute(null);

            var freight = new FreightMarketViewModel();
            freight.LoadFrom(sf);
            int jcount = freight.Items.Count;
            freight.CreateJobCommand.Execute(null);

            sf.Save(outPath, false);

            // Reload and verify persisted changes.
            var sf2 = new SaveFile();
            sf2.Load(outPath);
            var p2 = new ProfileViewModel(); p2.LoadFrom(sf2);
            var g2 = new GaragesViewModel(); g2.LoadFrom(sf2);
            var t2 = new TruckViewModel(); t2.LoadFrom(sf2);
            var f2 = new FreightMarketViewModel(); f2.LoadFrom(sf2);

            bool moneyOk = p2.Money == 500000;
            bool xpOk = p2.Experience == 30000;
            bool garageOk = g2.Items.Count == gcount && g2.Items[0].Status == 3;
            bool wearOk = t2.Items.Count > 0 && t2.Items[0].EngineWear == 0 && t2.Items[0].Fuel == 1.0;
            bool jobOk = f2.Items.Count == jcount + 1;

            Console.WriteLine($"[roundtrip] moneyOk={moneyOk} xpOk={xpOk} garageOk={garageOk} wearOk={wearOk} jobOk={jobOk}");
            if (!moneyOk) { Console.WriteLine("FAIL: money not persisted"); failures++; }
            if (!xpOk) { Console.WriteLine("FAIL: experience not persisted"); failures++; }
            if (!garageOk) { Console.WriteLine("FAIL: garage status not persisted"); failures++; }
            if (!wearOk) { Console.WriteLine("FAIL: repair/refuel not persisted"); failures++; }
            if (!jobOk) { Console.WriteLine("FAIL: new job not persisted"); failures++; }

            // 数组必须以 "name: count" + "name[i]: value" 的形式保存。
            string saved = File.ReadAllText(outPath);
            bool arrayOk = saved.Contains("visited_cities: 2") && saved.Contains("visited_cities[0]: city.odense");

            // 浮点必须写成游戏的十六进制形式（&xxxxxxxx），不能出现十进制小数。
            // 注意只判断「": 0.7"」这种带值前缀的形态：新建任务的随机 id
            // （_nameless.1b0.7c41.5d68）里也可能出现 "0.7"，直接全文匹配
            // 会让这条断言随机失败。
            bool hexOk = !saved.Contains(": 0.7") && !saved.Contains("wear : ");
            Console.WriteLine($"[roundtrip] arrayOk={arrayOk} hexOk={hexOk}");
            if (!arrayOk) { Console.WriteLine("FAIL: array serialization wrong"); failures++; }
            if (!hexOk) { Console.WriteLine("FAIL: value formatting wrong"); failures++; }

            return failures;
        }

        // ------------------------------------------------------------------
        // 加密存档测试（ScsC 容器）。
        // ------------------------------------------------------------------

        private static int TestEncrypted()
        {
            int failures = 0;

            string plaintext =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 4000\n}\n" +
                "bank : _nameless.0001 {\n money_account: 250000\n}\n" +
                "garage : _nameless.0002 {\n status: 3\n}\n" +
                "}\n";

            byte[] container = BuildScsCContainer(plaintext, out _);

            string dir = CreateTempDir("root");
            string encPath = Path.Combine(dir, "encrypted.sii");
            File.WriteAllBytes(encPath, container);

            var sf = new SaveFile();
            try
            {
                sf.Load(encPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: encrypted save threw on load: " + ex.Message);
                return failures + 1;
            }

            bool formatOk = sf.Format == SiiFormat.Encrypted;
            bool parsedOk = sf.Document != null && sf.Document.Units.Count >= 3;
            var bank = sf.GetBank();
            bool moneyOk = bank != null && bank.Money == 250000;
            var player = sf.GetPlayer();
            bool xpOk = player != null && player.Experience == 4000;

            Console.WriteLine($"[encrypted] formatOk={formatOk} parsedOk={parsedOk} moneyOk={moneyOk} xpOk={xpOk} units={sf.Document?.Units.Count}");
            if (!formatOk) { Console.WriteLine("FAIL: encrypted format not detected"); failures++; }
            if (!parsedOk) { Console.WriteLine("FAIL: encrypted save not parsed"); failures++; }
            if (!moneyOk) { Console.WriteLine("FAIL: bank money not decoded from encrypted save"); failures++; }
            if (!xpOk) { Console.WriteLine("FAIL: experience not decoded from encrypted save"); failures++; }

            return failures;
        }

        /// <summary>
        /// 构造真实的 ScsC 容器（56 字节头 + 密文），载荷为明文 SiiNunit。
        /// 同时验证旧的 "SrcC" 魔数不再被识别（根因回归测试）。
        /// </summary>
        private static int TestScsCContainer()
        {
            int failures = 0;

            string plaintext =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 777\n}\n" +
                "bank : _nameless.0001 {\n money_account: 58564997\n}\n" +
                "vehicle : _nameless.0002 {\n engine_wear: &3e117d8d\n fuel_relative: 1\n}\n" +
                "}\n";

            byte[] container = BuildScsCContainer(plaintext, out int plaintextLength);

            string dir = CreateTempDir("root");
            string path = Path.Combine(dir, "scsc.sii");
            File.WriteAllBytes(path, container);

            var sf = new SaveFile();
            try
            {
                sf.Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: ScsC container threw on load: " + ex.Message);
                return failures + 1;
            }

            bool magicOk = sf.Format == SiiFormat.Encrypted;
            bool headerOk = container[0] == (byte)'S' && container[1] == (byte)'c' &&
                            container[2] == (byte)'s' && container[3] == (byte)'C';
            bool lengthOk = BitConverter.ToUInt32(container, 52) == (uint)plaintextLength;
            bool moneyOk = sf.GetBank()?.Money == 58564997;
            bool xpOk = sf.GetPlayer()?.Experience == 777;
            double wear = sf.GetVehicles().Count > 0 ? sf.GetVehicles()[0].EngineWear : -1;

            Console.WriteLine($"[scsc] magicOk={magicOk} headerOk={headerOk} lengthOk={lengthOk} moneyOk={moneyOk} xpOk={xpOk} wear={wear}");
            if (!magicOk) { Console.WriteLine("FAIL: ScsC container not detected"); failures++; }
            if (!headerOk) { Console.WriteLine("FAIL: ScsC magic bytes wrong"); failures++; }
            if (!lengthOk) { Console.WriteLine("FAIL: ScsC plaintext length field wrong"); failures++; }
            if (!moneyOk) { Console.WriteLine("FAIL: money_account not decoded"); failures++; }
            if (!xpOk) { Console.WriteLine("FAIL: experience_points not decoded"); failures++; }
            if (Math.Abs(wear - 0.14f) > 0.01f) { Console.WriteLine("FAIL: engine_wear not decoded"); failures++; }

            // 回归：旧魔数 "SrcC" 必须不再被当成加密容器。
            byte[] wrong = (byte[])container.Clone();
            wrong[1] = (byte)'r';
            string wrongPath = Path.Combine(dir, "wrongmagic.sii");
            File.WriteAllBytes(wrongPath, wrong);
            bool wrongRejected = SiiFormatDetector.Detect(wrong) != SiiFormat.Encrypted;
            Console.WriteLine($"[scsc] wrong magic rejected={wrongRejected}");
            if (!wrongRejected) { Console.WriteLine("FAIL: legacy 'SrcC' magic still accepted"); failures++; }

            // 覆盖加密源文件时必须强制备份（即使 backup=false），且保存后应写回
            // 明文 SiiNunit（而非仍加密）—— 这是修复「改了但游戏里没改」的关键：
            // 一律写明文 SiiNunit：社区长期实测的经验性兼容（SCS 论坛 2024-05-20 实测），
            // 须游戏已完全重启、且该存档未被本次会话缓存读过才生效。
            string saveTarget = Path.Combine(dir, "scsc_save.sii");
            File.Copy(path, saveTarget, true);
            var sfSave = new SaveFile();
            sfSave.Load(saveTarget);
            int backupsBefore = Directory.GetFiles(dir, "scsc_save.sii.bak.*").Length;
            sfSave.Save(saveTarget, false);
            int backupsAfter = Directory.GetFiles(dir, "scsc_save.sii.bak.*").Length;
            bool backupOk = backupsAfter == backupsBefore + 1 && !string.IsNullOrEmpty(sfSave.LastBackupPath);
            bool savedPlaintext = SiiFormatDetector.Detect(File.ReadAllBytes(saveTarget)) == SiiFormat.Plaintext;
            // 重新加载确认数据完整（money/xp 仍在）。
            var sfReload = new SaveFile();
            sfReload.Load(saveTarget);
            bool reloadMoneyOk = sfReload.GetBank()?.Money == 58564997;
            bool reloadXpOk = sfReload.GetPlayer()?.Experience == 777;
            Console.WriteLine($"[scsc] backupOk={backupOk} savedPlaintext={savedPlaintext} reloadMoneyOk={reloadMoneyOk} reloadXpOk={reloadXpOk}");
            if (!backupOk) { Console.WriteLine("FAIL: encrypted source file was not backed up"); failures++; }
            if (!savedPlaintext) { Console.WriteLine("FAIL: [scsc] saved file is not plaintext SiiNunit"); failures++; }
            if (!reloadMoneyOk) { Console.WriteLine("FAIL: bank money lost after save"); failures++; }
            if (!reloadXpOk) { Console.WriteLine("FAIL: experience lost after save"); failures++; }

            return failures;
        }

        /// <summary>
        /// 组装 ScsC 容器：zlib 压缩 → AES-256-CBC 加密 → 56 字节头 + 密文。
        /// </summary>
        private static byte[] BuildScsCContainer(string plaintext, out int plaintextLength)
        {
            byte[] data = Encoding.UTF8.GetBytes(plaintext);

            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    z.Write(data, 0, data.Length);
                }
                compressed = ms.ToArray();
            }

            byte[] iv = { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88,
                          0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff, 0x01 };
            byte[] key =
            {
                0x2a, 0x5f, 0xcb, 0x17, 0x91, 0xd2, 0x2f, 0xb6,
                0x02, 0x45, 0xb3, 0xd8, 0x36, 0x9e, 0xd0, 0xb2,
                0xc2, 0x73, 0x71, 0x56, 0x3f, 0xbf, 0x1f, 0x3c,
                0x9e, 0xdf, 0x6b, 0x11, 0x82, 0x5a, 0x5d, 0x0a
            };
            byte[] cipher;
            using (var aes = Aes.Create())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var enc = aes.CreateEncryptor();
                cipher = enc.TransformFinalBlock(compressed, 0, compressed.Length);
            }

            var container = new byte[56 + cipher.Length];
            container[0] = (byte)'S';
            container[1] = (byte)'c';
            container[2] = (byte)'s';
            container[3] = (byte)'C';
            // [4..36) 为 32 字节 HMAC，密钥未公开，读时忽略。
            Array.Copy(iv, 0, container, 36, 16);
            WriteUInt32LE(container, 52, (uint)data.Length);
            Array.Copy(cipher, 0, container, 56, cipher.Length);

            plaintextLength = data.Length;
            return container;
        }

        private static void WriteUInt32LE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        // ------------------------------------------------------------------
        // [saveformat] 保存写回明文 SII：加密 ScsC 写回后变为明文 SiiNunit（修复根因）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 用合成加密容器验证「保存写回明文 SII」：加载一个 ScsC 加密存档、保存回
        /// 同一路径后，文件必须变为 <see cref="SiiFormat.Plaintext"/>（明文 SiiNunit），
        /// 且数据无损、原加密文件已备份。这是修复「软件改了、游戏里没改」根因的核心回归测试。
        /// </summary>
        private static int TestSaveFormatPreservation()
        {
            int failures = 0;

            string plaintext =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 12345\n}\n" +
                "bank : _nameless.0001 {\n money_account: 99999999\n}\n" +
                "vehicle : _nameless.0002 {\n engine_wear: &3e117d8d\n fuel_relative: 1\n}\n" +
                "}\n";

            byte[] container = BuildScsCContainer(plaintext, out _);
            string dir = CreateTempDir("saveformat");
            string encPath = Path.Combine(dir, "enc.sii");
            File.WriteAllBytes(encPath, container);

            var sf = new SaveFile();
            sf.Load(encPath);

            // 修改一个可核对字段。
            sf.GetBank().Money = 55555555;

            int backupsBefore = Directory.GetFiles(dir, "enc.sii.bak.*").Length;
            sf.Save(encPath, false);
            int backupsAfter = Directory.GetFiles(dir, "enc.sii.bak.*").Length;

            byte[] savedBytes = File.ReadAllBytes(encPath);
            SiiFormat savedFormat = SiiFormatDetector.Detect(savedBytes);
            bool savedPlaintext = savedFormat == SiiFormat.Plaintext;

            // 重新加载，确认修改值确实落盘。
            var reloaded = new SaveFile();
            reloaded.Load(encPath);
            long money = reloaded.GetBank()?.Money ?? -1;
            long xp = reloaded.GetPlayer()?.Experience ?? -1;
            bool moneyOk = money == 55555555;
            bool xpOk = xp == 12345;

            // 用 Decode 再次确认能被解码回明文且修改值仍在。
            string decoded = SiiFormatDetector.Decode(savedBytes, savedFormat);
            bool valueInDecoded = decoded.Contains("money_account: 55555555");

            bool backupOk = backupsAfter == backupsBefore + 1 && !string.IsNullOrEmpty(sf.LastBackupPath);

            Console.WriteLine($"[saveformat] savedPlaintext={savedPlaintext} money={money} xp={xp} " +
                              $"moneyOk={moneyOk} xpOk={xpOk} valueInDecoded={valueInDecoded} backupOk={backupOk}");
            if (!savedPlaintext) { Console.WriteLine("FAIL: [saveformat] saved file is not plaintext SiiNunit"); failures++; }
            if (!moneyOk) { Console.WriteLine("FAIL: [saveformat] money not persisted"); failures++; }
            if (!xpOk) { Console.WriteLine("FAIL: [saveformat] experience not persisted"); failures++; }
            if (!valueInDecoded) { Console.WriteLine("FAIL: [saveformat] sentinel value missing after decode"); failures++; }
            if (!backupOk) { Console.WriteLine("FAIL: [saveformat] original encrypted file not backed up"); failures++; }

            return failures;
        }

        // ------------------------------------------------------------------
        // [saverestore] 实证：用真实存档的只读副本，加载→改值→保存→重加载→还原。
        // 保存写回明文 SiiNunit（原加密档自动备份），真实存档全程零写入（前/后
        // sha256 必须逐字一致）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 端到端实证（对应任务 B）：把真实存档复制到临时目录，加载副本、修改
        /// <c>bank.money_account</c>、保存回同一副本路径（写回明文 SiiNunit）、重新加载
        /// 确认修改落盘、原加密文件已备份，并全程校验真实存档 <c>sha256</c> 未被改动。
        /// 临时文件用完后删除。
        /// </summary>
        private static int TestSaveRestoreRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[saverestore] SKIP: real save not found");
                return 0;
            }

            int failures = 0;

            // 基准完整性：真实存档开始前 / 结束后 sha256 必须一致。
            string beforeHash = Sha256(File.ReadAllBytes(RealSavePath));

            string dir = CreateTempDir("saverestore");
            string copy = Path.Combine(dir, "real_copy.sii");
            File.Copy(RealSavePath, copy, true);

            var sf = new SaveFile();
            try
            {
                sf.Load(copy);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: [saverestore] load threw: " + ex.Message);
                TryDelete(dir);
                return failures + 1;
            }

            SiiFormat loaded = sf.LoadedFormat;
            long originalSize = new FileInfo(copy).Length;

            // 修改一个可核对字段：bank 余额。
            const long SentinelMoney = 123456789L;
            var bank = sf.GetBank();
            if (bank == null)
            {
                Console.WriteLine("FAIL: [saverestore] bank missing");
                TryDelete(dir);
                return failures + 1;
            }
            bank.Money = SentinelMoney;

            // 保存回同一副本路径（真实存档从未被触碰）。
            sf.Save(copy, false);

            byte[] savedBytes = File.ReadAllBytes(copy);
            SiiFormat savedFormat = SiiFormatDetector.Detect(savedBytes);
            long savedSize = savedBytes.Length;

            // 重新加载确认修改落盘。
            var reloaded = new SaveFile();
            reloaded.Load(copy);
            long reloadedMoney = reloaded.GetBank()?.Money ?? -1;

            // 用 Decode 验证能被解码回明文且修改值仍在。
            string? decoded = null;
            bool decodeOk = true;
            try
            {
                decoded = SiiFormatDetector.Decode(savedBytes, savedFormat);
            }
            catch (Exception ex)
            {
                decoded = null;
                decodeOk = false;
                Console.WriteLine("FAIL: [saverestore] decode threw: " + ex.Message);
                failures++;
            }
            bool valueInDecoded = decoded != null && decoded.Contains("money_account: " + SentinelMoney);

            bool plaintextWritten = savedFormat == SiiFormat.Plaintext;
            bool moneyPreserved = reloadedMoney == SentinelMoney;

            Console.WriteLine($"[saverestore] loaded={loaded} savedFormat={savedFormat} " +
                              $"origSize={originalSize} savedSize={savedSize} " +
                              $"plaintextWritten={plaintextWritten} moneyPreserved={moneyPreserved} " +
                              $"valueInDecoded={valueInDecoded} decodeOk={decodeOk}");

            if (!plaintextWritten) { Console.WriteLine("FAIL: [saverestore] saved file should be plaintext SiiNunit"); failures++; }
            if (!moneyPreserved) { Console.WriteLine("FAIL: [saverestore] money not preserved"); failures++; }
            if (!valueInDecoded) { Console.WriteLine("FAIL: [saverestore] sentinel value missing after decode"); failures++; }

            TryDelete(dir);

            // 结束后基准完整性校验。
            string afterHash = Sha256(File.ReadAllBytes(RealSavePath));
            bool intact = string.Equals(beforeHash, afterHash, StringComparison.Ordinal);
            Console.WriteLine($"[saverestore] realSaveIntact={intact}");
            if (!intact) { Console.WriteLine("FAIL: [saverestore] REAL SAVE WAS MODIFIED"); failures++; }

            return failures;
        }

        /// <summary>
        /// [repair] 复现并验证根因修复：修理时同时清零「不可修复(unfixable)」磨损。
        /// <para>
        /// (a) 确定性合成档（始终运行，绝不 SKIP）：构造一份 repairable 已为 0、
        ///     unfixable 仍 &gt;0 的存档，复现「工具显示 0% 但游戏仍显受损」现象；
        ///     Repair 后 reload 断言 unfixable 全部归零。若修复缺失，本段断言会失败。
        /// (b) 实证真实存档（仅当 RealSavePath 存在时）：复制副本、前后 sha256 不变，
        ///     对「修理前本就带 unfixable 属性」的车辆/挂车记录其值，Repair 后断言归零；
        ///     若真实存档压根没有 unfixable 属性，则打印 NOTE 且不失败。
        /// </para>
        /// </summary>
        private static int TestRepairClearsUnfixable()
        {
            int failures = 0;

            // (a) 确定性合成部分 ─────────────────────────────────────────
            // 复现用户真实存档现象：engine_wear 已是 0（工具据此说自己修好了），
            // 但 engine_wear_unfixable 仍是 &3bbfd6b0（游戏据此仍显示约 9% 受损）。
            // wheels_wear_unfixable 数组里至少有一个非零元素。
            var sample =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 5000\n}\n" +
                "bank : _nameless.0001 {\n money_account: 100000\n}\n" +
                "vehicle : _nameless.0003 {\n engine_wear: 0\n engine_wear_unfixable: &3bbfd6b0\n chassis_wear: 0\n chassis_wear_unfixable: 0\n fuel_relative: 1\n" +
                "wheels_wear_unfixable: 2\n wheels_wear_unfixable[0]: &3bbfd6b0\n wheels_wear_unfixable[1]: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("repair");
            string inPath = Path.Combine(dir, "repair.sii");
            File.WriteAllText(inPath, sample);
            string outPath = Path.Combine(dir, "repair.out.sii");

            var sf = new SaveFile();
            try
            {
                sf.Load(inPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: [repair] synthetic load threw: " + ex.Message);
                TryDelete(dir);
                return failures + 1;
            }

            var vehicles = sf.GetVehicles();
            bool foundVehicle = vehicles.Count > 0;
            double uEngineBefore = -1;
            double uWheelBefore = -1;
            if (foundVehicle)
            {
                uEngineBefore = vehicles[0].Unit.GetDouble("engine_wear_unfixable");
                var wheelItems = vehicles[0].Unit.GetArrayItems("wheels_wear_unfixable");
                uWheelBefore = wheelItems.Count > 0 ? wheelItems[0].AsDouble() : -1;
            }

            foreach (var v in vehicles) v.Repair();
            foreach (var t in sf.GetTrailers()) t.Repair();

            try
            {
                sf.Save(outPath, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: [repair] synthetic save threw: " + ex.Message);
                TryDelete(dir);
                return failures + 1;
            }

            var sf2 = new SaveFile();
            try
            {
                sf2.Load(outPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: [repair] synthetic reload threw: " + ex.Message);
                TryDelete(dir);
                return failures + 1;
            }

            var reloadedVehicles = sf2.GetVehicles();
            bool engineUnfixZero = false;
            bool allWheelUnfixZero = false;
            if (reloadedVehicles.Count > 0)
            {
                var rv = reloadedVehicles[0];
                engineUnfixZero = rv.Unit.GetDouble("engine_wear_unfixable") == 0;
                allWheelUnfixZero = true;
                foreach (var item in rv.Unit.GetArrayItems("wheels_wear_unfixable"))
                {
                    if (item.AsDouble() != 0) { allWheelUnfixZero = false; break; }
                }
            }
            bool syntheticOk = reloadedVehicles.Count > 0 && engineUnfixZero && allWheelUnfixZero;
            Console.WriteLine($"[repair] synthetic uEngineBefore={uEngineBefore} uWheelBefore={uWheelBefore} " +
                              $"engineUnfixZero={engineUnfixZero} allWheelUnfixZero={allWheelUnfixZero}");
            if (!foundVehicle) { Console.WriteLine("FAIL: [repair] synthetic vehicle not loaded"); failures++; }
            if (!syntheticOk)
            {
                double dbg = reloadedVehicles.Count > 0 ? reloadedVehicles[0].Unit.GetDouble("engine_wear_unfixable") : -1;
                Console.WriteLine("FAIL: [repair] unfixable wear not cleared after Repair (engine=" + dbg + ")");
                failures++;
            }

            TryDelete(dir);

            // (b) 实证真实存档（可选） ───────────────────────────────────
            if (File.Exists(RealSavePath))
            {
                string beforeHash = Sha256(File.ReadAllBytes(RealSavePath));
                string realDir = CreateTempDir("repair_real");
                string copy = Path.Combine(realDir, "real_copy.sii");
                File.Copy(RealSavePath, copy, true);

                var rsf = new SaveFile();
                try { rsf.Load(copy); }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL: [repair] real load threw: " + ex.Message);
                    TryDelete(realDir);
                    return failures + 1;
                }

                string[] vehicleAttrs = { "engine_wear_unfixable", "transmission_wear_unfixable", "cabin_wear_unfixable", "chassis_wear_unfixable", "wheels_wear_unfixable" };
                string[] trailerAttrs = { "trailer_body_wear_unfixable", "chassis_wear_unfixable", "wheels_wear_unfixable" };

                var realVehicles = rsf.GetVehicles();
                int vehWithUnfix = 0;
                foreach (var v in realVehicles)
                {
                    foreach (var a in vehicleAttrs)
                    {
                        if (v.Unit.GetAttribute(a) != null) { vehWithUnfix++; break; }
                    }
                }
                var realTrailers = rsf.GetTrailers();
                int trWithUnfix = 0;
                foreach (var t in realTrailers)
                {
                    foreach (var a in trailerAttrs)
                    {
                        if (t.Unit.GetAttribute(a) != null) { trWithUnfix++; break; }
                    }
                }

                foreach (var v in realVehicles) v.Repair();
                foreach (var t in realTrailers) t.Repair();

                try { rsf.Save(copy, false); }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL: [repair] real save threw: " + ex.Message);
                    TryDelete(realDir);
                    return failures + 1;
                }

                var rsf2 = new SaveFile();
                try { rsf2.Load(copy); }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL: [repair] real reload threw: " + ex.Message);
                    TryDelete(realDir);
                    return failures + 1;
                }

                bool allVehZero = true;
                foreach (var v in rsf2.GetVehicles())
                {
                    foreach (var a in vehicleAttrs)
                    {
                        if (v.Unit.GetAttribute(a) != null && v.Unit.GetDouble(a) != 0) { allVehZero = false; break; }
                    }
                    if (!allVehZero) break;
                }
                bool allTrZero = true;
                foreach (var t in rsf2.GetTrailers())
                {
                    foreach (var a in trailerAttrs)
                    {
                        if (t.Unit.GetAttribute(a) != null && t.Unit.GetDouble(a) != 0) { allTrZero = false; break; }
                    }
                    if (!allTrZero) break;
                }

                string afterHash = Sha256(File.ReadAllBytes(RealSavePath));
                bool intact = string.Equals(beforeHash, afterHash, StringComparison.Ordinal);

                Console.WriteLine($"[repair] real vehWithUnfix={vehWithUnfix} trWithUnfix={trWithUnfix} " +
                                  $"allVehZero={allVehZero} allTrZero={allTrZero} realSaveIntact={intact}");
                if (vehWithUnfix > 0 && !allVehZero) { Console.WriteLine("FAIL: [repair] real vehicle unfixable not all zero"); failures++; }
                if (trWithUnfix > 0 && !allTrZero) { Console.WriteLine("FAIL: [repair] real trailer unfixable not all zero"); failures++; }
                if (!intact) { Console.WriteLine("FAIL: [repair] REAL SAVE WAS MODIFIED"); failures++; }

                TryDelete(realDir);
            }
            else
            {
                Console.WriteLine("[repair] NOTE: real save not found, empirical part skipped (synthetic part above is authoritative)");
            }

            return failures;
        }

        /// <summary>Best-effort deletion of a temporary directory.</summary>
        private static void TryDelete(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
                // 清理失败不影响测试结果。
            }
        }

        // ------------------------------------------------------------------
        // [slotpath] 存档路径 → 档位/槽位 解析（纯函数，不触碰磁盘）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 验证 <see cref="MainViewModel.ResolveSaveSlot"/> 能正确从各种路径解析出
        /// 档位(profile)/槽位(slot)，以及 <see cref="MainViewModel.DecodeProfileName"/>
        /// 的十六进制解码与失败回退。全部为只读字符串解析，绝不访问磁盘。
        /// </summary>
        private static int TestResolveSaveSlot()
        {
            int failures = 0;

            // 1) 标准路径（结构等价于 .../profiles/<hex>/save/<slot>/game.sii；
            //    用中性根目录避免触发 [nosavepath] 真实存档路径硬编码守卫）。
            const string standard = "C:/saves/4361726F6C696E65E4B8B6/save/1/game.sii";
            var std = MainViewModel.ResolveSaveSlot(standard);
            bool stdSlotOk = std.Slot == "1";
            bool stdProfileOk = std.ProfileHex == "4361726F6C696E65E4B8B6";
            bool stdNameOk = !string.IsNullOrEmpty(std.ProfileName) && std.ProfileName.Contains("Caroline");
            Console.WriteLine($"[slotpath] standard slot={std.Slot} profileHex={std.ProfileHex} name='{std.ProfileName}'");
            if (!stdSlotOk) { Console.WriteLine("FAIL: [slotpath] standard slot wrong: " + std.Slot); failures++; }
            if (!stdProfileOk) { Console.WriteLine("FAIL: [slotpath] standard profile hex wrong: " + std.ProfileHex); failures++; }
            if (!stdNameOk) { Console.WriteLine("FAIL: [slotpath] standard profile name decode wrong: " + std.ProfileName); failures++; }

            // 2) save/2 与 save/autosave（同样用中性根目录，结构等价）。
            const string p2 = "D:/saves/ABCD/save/2/game.sii";
            var s2 = MainViewModel.ResolveSaveSlot(p2);
            bool s2Ok = s2.Slot == "2" && s2.ProfileHex == "ABCD";
            Console.WriteLine($"[slotpath] p2 slot={s2.Slot} profileHex={s2.ProfileHex}");
            if (!s2Ok) { Console.WriteLine("FAIL: [slotpath] save/2 wrong: slot=" + s2.Slot + " profile=" + s2.ProfileHex); failures++; }

            const string auto = "E:/saves/ZZ/save/autosave/game.sii";
            var sa = MainViewModel.ResolveSaveSlot(auto);
            bool autoOk = sa.Slot == "autosave" && sa.ProfileHex == "ZZ";
            Console.WriteLine($"[slotpath] autosave slot={sa.Slot} profileHex={sa.ProfileHex}");
            if (!autoOk) { Console.WriteLine("FAIL: [slotpath] autosave wrong: slot=" + sa.Slot + " profile=" + sa.ProfileHex); failures++; }

            // 3) 非标准路径（无 profiles/save 结构、深度不足）：给出尽力而为的结果。
            const string nonStd = "C:/My Saves/Quick/game.sii";
            var ns = MainViewModel.ResolveSaveSlot(nonStd);
            bool nsSlotOk = ns.Slot == "Quick";
            bool nsProfileEmpty = ns.ProfileHex == string.Empty;
            Console.WriteLine($"[slotpath] nonStd slot={ns.Slot} profileHex='{ns.ProfileHex}'");
            if (!nsSlotOk) { Console.WriteLine("FAIL: [slotpath] nonStd slot wrong: " + ns.Slot); failures++; }
            if (!nsProfileEmpty) { Console.WriteLine("FAIL: [slotpath] nonStd profile should be empty: " + ns.ProfileHex); failures++; }

            // 4) 退化路径（文件直接在盘根）：槽位与档位均为空串。
            var degenerate = MainViewModel.ResolveSaveSlot("C:/game.sii");
            bool degOk = degenerate.Slot == string.Empty && degenerate.ProfileHex == string.Empty;
            Console.WriteLine($"[slotpath] degenerate slot='{degenerate.Slot}' profileHex='{degenerate.ProfileHex}'");
            if (!degOk) { Console.WriteLine("FAIL: [slotpath] degenerate wrong: slot='{degenerate.Slot}' profile='{degenerate.ProfileHex}'"); failures++; }

            // 5) DecodeProfileName：正常解码 / 非法 hex 回退 / 奇数长度回退。
            string decoded = MainViewModel.DecodeProfileName("4361726F6C696E65E4B8B6");
            bool decodeOk = decoded.Contains("Caroline") && decoded != "4361726F6C696E65E4B8B6";
            bool invalidOk = MainViewModel.DecodeProfileName("ZZ") == "ZZ";
            bool oddOk = MainViewModel.DecodeProfileName("ABC") == "ABC";
            Console.WriteLine($"[slotpath] decode='{decoded}' invalidFallback={invalidOk} oddFallback={oddOk}");
            if (!decodeOk) { Console.WriteLine("FAIL: [slotpath] DecodeProfileName failed: " + decoded); failures++; }
            if (!invalidOk) { Console.WriteLine("FAIL: [slotpath] DecodeProfileName invalid hex not fallback"); failures++; }
            if (!oddOk) { Console.WriteLine("FAIL: [slotpath] DecodeProfileName odd length not fallback"); failures++; }

            // 6) 空路径
            var empty = MainViewModel.ResolveSaveSlot(string.Empty);
            bool emptyOk = empty.Slot == string.Empty && empty.ProfileHex == string.Empty;
            if (!emptyOk) { Console.WriteLine("FAIL: [slotpath] empty path wrong"); failures++; }

            return failures;
        }

        // ------------------------------------------------------------------
        // BSII 二进制解码器测试。
        // ------------------------------------------------------------------

        /// <summary>
        /// 手工构造一个最小 BSII 载荷（1 个结构块 + 1 个数据块），验证解码文本完全正确。
        /// </summary>
        private static int TestBsiiDecoder()
        {
            int failures = 0;

            byte[] binary = BuildMinimalBsii();

            string decoded = SiiBsiiDecoder.Decode(binary);

            const string expected =
                "SiiNunit\r\n" +
                "{\r\n" +
                "test_unit : _nameless.278.bdc9.2018 {\r\n" +
                " count_value: 42\r\n" +
                " label: \"hello world\"\r\n" +
                " ref: null\r\n" +
                " ratio: &3e800000\r\n" +
                " numbers: 2\r\n" +
                " numbers[0]: 7\r\n" +
                " numbers[1]: 9\r\n" +
                "}\r\n" +
                "\r\n" +
                "}\r\n";

            bool exact = decoded == expected;
            Console.WriteLine($"[bsii] exact={exact}");
            if (!exact)
            {
                Console.WriteLine("FAIL: bsii decode mismatch");
                Console.WriteLine("--- expected ---\n" + expected);
                Console.WriteLine("--- actual ---\n" + decoded);
                failures++;
            }

            // 裸 BSII 文件应被识别为二进制格式并能正常加载。
            string dir = CreateTempDir("root");
            string path = Path.Combine(dir, "sample.bsii");
            File.WriteAllBytes(path, binary);

            var sf = new SaveFile();
            try
            {
                sf.Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: bsii file threw on load: " + ex.Message);
                return failures + 1;
            }

            bool formatOk = sf.Format == SiiFormat.Binary;
            bool valueOk = sf.Document.GetFirstByType("test_unit")?.GetLong("count_value") == 42;
            bool arrayOk = sf.Document.GetFirstByType("test_unit")?.GetArrayItems("numbers").Count == 2;
            Console.WriteLine($"[bsii] formatOk={formatOk} valueOk={valueOk} arrayOk={arrayOk}");
            if (!formatOk) { Console.WriteLine("FAIL: bsii format not detected"); failures++; }
            if (!valueOk) { Console.WriteLine("FAIL: bsii value not parsed"); failures++; }
            if (!arrayOk) { Console.WriteLine("FAIL: bsii array not parsed"); failures++; }

            return failures;
        }

        /// <summary>
        /// 构造最小 BSII 载荷：
        /// "BSII" + version(3)
        ///   结构块：id=1，名称 test_unit，字段 count_value(UINT32)、label(STRING)、
        ///           ref(ID)、ratio(FLOAT)、numbers(UINT32_ARRAY)
        ///   数据块：一个 nameless id、对应取值
        ///   结束块：validity = 0
        /// </summary>
        private static byte[] BuildMinimalBsii()
        {
            using var ms = new MemoryStream();

            // "BSII" + version
            ms.Write(Encoding.ASCII.GetBytes("BSII"), 0, 4);
            WriteUInt32(ms, 3);

            // ---- 结构定义块 ----
            WriteUInt32(ms, 0);          // blockType == 0 → 结构定义
            ms.WriteByte(1);             // validity
            WriteUInt32(ms, 1);          // structureId
            WriteString(ms, "test_unit");

            WriteUInt32(ms, 0x27);       // UINT32
            WriteString(ms, "count_value");
            WriteUInt32(ms, 0x01);       // STRING
            WriteString(ms, "label");
            WriteUInt32(ms, 0x39);       // ID
            WriteString(ms, "ref");
            WriteUInt32(ms, 0x05);       // FLOAT
            WriteString(ms, "ratio");
            WriteUInt32(ms, 0x28);       // UINT32_ARRAY
            WriteString(ms, "numbers");
            WriteUInt32(ms, 0);          // 字段列表结束

            // ---- 数据块 ----
            WriteUInt32(ms, 1);          // blockType == structureId
            ms.WriteByte(0xFF);          // nameless id
            WriteUInt64(ms, 0x278UL << 32 | 0xbdc9UL << 16 | 0x2018UL);
            WriteUInt32(ms, 42);         // count_value
            WriteString(ms, "hello world"); // label
            ms.WriteByte(0);             // ref：空 id → null
            WriteFloat(ms, 0.25f);       // ratio
            WriteUInt32(ms, 2);          // numbers：数量
            WriteUInt32(ms, 7);
            WriteUInt32(ms, 9);

            // ---- 结束块 ----
            WriteUInt32(ms, 0);
            ms.WriteByte(0);

            return ms.ToArray();
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            stream.WriteByte((byte)value);
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 24));
        }

        private static void WriteUInt64(Stream stream, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                stream.WriteByte((byte)(value >> (8 * i)));
            }
        }

        private static void WriteFloat(Stream stream, float value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            stream.Write(bytes, 0, 4);
        }

        private static void WriteString(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteUInt32(stream, (uint)bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        // ------------------------------------------------------------------
        // 备份唯一性测试（P0-1 回归）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 连续两次备份/保存必须产生**不同**的备份文件，且第一个备份的
        /// SHA-256 仍等于原始加密存档 —— 原始加密存档不可再生，备份是唯一安全网。
        /// </summary>
        private static int TestBackupUniqueness()
        {
            int failures = 0;

            string dir = CreateTempDir("backup_uniqueness");

            byte[] container = BuildScsCContainer(
                "SiiNunit\n{\nbank : _nameless.0001 {\n money_account: 100\n}\n}\n", out _);
            string originalHash = Sha256(container);

            // ---- 1) BackupService 层：连续两次备份 ----
            string source = Path.Combine(dir, "source.sii");
            File.WriteAllBytes(source, container);

            string backup1 = BackupService.Backup(source);
            string backup2 = BackupService.Backup(source);

            bool serviceUnique = backup1 != null && backup2 != null &&
                                 !string.Equals(backup1, backup2, StringComparison.OrdinalIgnoreCase);
            bool serviceIntact = serviceUnique && backup1 != null &&
                                 Sha256(File.ReadAllBytes(backup1)) == originalHash;

            Console.WriteLine($"[backup] serviceUnique={serviceUnique} serviceIntact={serviceIntact}");
            if (!serviceUnique) { Console.WriteLine("FAIL: two backups share the same file name"); failures++; }
            if (!serviceIntact) { Console.WriteLine("FAIL: first backup was overwritten by the second one"); failures++; }

            // ---- 2) SaveFile 层：连续两次保存 ----
            string target = Path.Combine(dir, "game.sii");
            File.WriteAllBytes(target, container);

            var sf = new SaveFile();
            sf.Load(target);
            sf.Save(target, true);
            sf.Save(target, true);

            string[] backups = Directory.GetFiles(dir, "game.sii.bak.*");
            bool saveUnique = backups.Length == 2 &&
                              !string.Equals(backups[0], backups[1], StringComparison.OrdinalIgnoreCase);

            // 按名称排序即时间顺序（时间戳定长），最早的备份必须是原始加密文件。
            bool saveIntact = false;
            if (saveUnique)
            {
                string earliest = backups.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).First();
                saveIntact = Sha256(File.ReadAllBytes(earliest)) == originalHash;
            }

            Console.WriteLine($"[backup] saveUnique={saveUnique} saveIntact={saveIntact} backups={backups.Length}");
            if (!saveUnique) { Console.WriteLine("FAIL: expected exactly two distinct backups, got " + backups.Length); failures++; }
            if (!saveIntact) { Console.WriteLine("FAIL: the original encrypted save was not preserved in the first backup"); failures++; }

            // ---- 3) 加密源文件强制备份（backup=false 也必须备份）----
            string forcedTarget = Path.Combine(dir, "forced.sii");
            File.WriteAllBytes(forcedTarget, container);
            var sfForced = new SaveFile();
            sfForced.Load(forcedTarget);
            sfForced.Save(forcedTarget, false);
            string[] forcedBackups = Directory.GetFiles(dir, "forced.sii.bak.*");
            bool forcedOk = forcedBackups.Length == 1 &&
                            Sha256(File.ReadAllBytes(forcedBackups[0])) == originalHash;
            Console.WriteLine($"[backup] forcedBackup={forcedOk}");
            if (!forcedOk) { Console.WriteLine("FAIL: encrypted source file was not backed up automatically"); failures++; }

            return failures;
        }

        // ------------------------------------------------------------------
        // nil 哨兵测试（P1-2 回归）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 无符号整型读到类型最大值时应输出 <c>nil</c>（游戏的"无值"哨兵），
        /// 而不是 4294967295 / 65535 这类退化数字。
        /// </summary>
        private static int TestNilSentinel()
        {
            int failures = 0;

            var writer = new BsiiWriter();
            writer.BeginStructure(1, "nil_unit");
            writer.Field(0x27, "max_u32");
            writer.Field(0x2b, "max_u16");
            writer.Field(0x33, "max_u64");
            writer.Field(0x27, "normal_u32");
            writer.EndFields();
            writer.BeginData(1);
            writer.NamelessId(0x278UL << 32 | 0xbdc9UL << 16 | 0x2018UL);
            writer.UInt32(0xFFFFFFFF);
            writer.UInt16(0xFFFF);
            writer.UInt64(ulong.MaxValue);
            writer.UInt32(42);
            writer.End();

            string decoded = SiiBsiiDecoder.Decode(writer.ToArray());

            const string expected =
                "SiiNunit\r\n" +
                "{\r\n" +
                "nil_unit : _nameless.278.bdc9.2018 {\r\n" +
                " max_u32: nil\r\n" +
                " max_u16: nil\r\n" +
                " max_u64: nil\r\n" +
                " normal_u32: 42\r\n" +
                "}\r\n" +
                "\r\n" +
                "}\r\n";

            bool exact = decoded == expected;
            bool hasNil = decoded.Contains(": nil\r\n");
            bool noMax = !decoded.Contains("4294967295") && !decoded.Contains("65535") &&
                         !decoded.Contains("18446744073709551615");
            bool normalKept = decoded.Contains("normal_u32: 42");

            Console.WriteLine($"[nil] exact={exact} hasNil={hasNil} noMax={noMax} normalKept={normalKept}");
            if (!exact)
            {
                Console.WriteLine("FAIL: nil sentinel decode mismatch");
                Console.WriteLine("--- expected ---\n" + expected);
                Console.WriteLine("--- actual ---\n" + decoded);
                failures++;
            }
            if (!hasNil) { Console.WriteLine("FAIL: decoded text contains no nil sentinel"); failures++; }
            if (!noMax) { Console.WriteLine("FAIL: decoded text still contains the raw type maximum"); failures++; }
            if (!normalKept) { Console.WriteLine("FAIL: ordinary unsigned value was mangled"); failures++; }

            // 往返幂等：解析后再序列化必须与解码文本完全一致。
            var doc = SiiParser.Parse(decoded);
            string reserialized = SiiSerializer.Serialize(doc);
            bool idempotent = reserialized == decoded;
            Console.WriteLine($"[nil] idempotent={idempotent}");
            if (!idempotent)
            {
                Console.WriteLine("FAIL: nil round-trip is not idempotent");
                Console.WriteLine("--- decoded ---\n" + decoded);
                Console.WriteLine("--- reserialized ---\n" + reserialized);
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 新增 BSII 类型覆盖测试（P2-1 回归）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 覆盖 0x08（Vec2f 数组）、0x29（Int16）、0x2a（Int16 数组）、
        /// 0x3e（Id 数组）四种此前缺失的类型。
        /// </summary>
        private static int TestNewBsiiTypes()
        {
            int failures = 0;

            var writer = new BsiiWriter();
            writer.BeginStructure(1, "types_unit");
            writer.Field(0x08, "vec2s");
            writer.Field(0x29, "i16");
            writer.Field(0x2a, "i16s");
            writer.Field(0x3e, "ids");
            writer.EndFields();
            writer.BeginData(1);
            writer.NamelessId(0x278UL << 32 | 0xbdc9UL << 16 | 0x2018UL);

            writer.UInt32(2);           // vec2s：元素数量
            writer.Float(1f);
            writer.Float(2f);
            writer.Float(0f);
            writer.Float(0f);

            writer.Int16(-5);           // i16

            writer.UInt32(2);           // i16s：元素数量
            writer.Int16(-5);
            writer.Int16(7);

            writer.UInt32(2);           // ids：元素数量
            writer.NamedId("ab");
            writer.EmptyId();

            writer.End();

            string decoded = SiiBsiiDecoder.Decode(writer.ToArray());

            const string expected =
                "SiiNunit\r\n" +
                "{\r\n" +
                "types_unit : _nameless.278.bdc9.2018 {\r\n" +
                " vec2s: 2\r\n" +
                " vec2s[0]: (1, 2)\r\n" +
                " vec2s[1]: (0, 0)\r\n" +
                " i16: -5\r\n" +
                " i16s: 2\r\n" +
                " i16s[0]: -5\r\n" +
                " i16s[1]: 7\r\n" +
                " ids: 2\r\n" +
                " ids[0]: ab\r\n" +
                " ids[1]: null\r\n" +
                "}\r\n" +
                "\r\n" +
                "}\r\n";

            bool exact = decoded == expected;
            Console.WriteLine($"[types] exact={exact}");
            if (!exact)
            {
                Console.WriteLine("FAIL: new BSII types decode mismatch");
                Console.WriteLine("--- expected ---\n" + expected);
                Console.WriteLine("--- actual ---\n" + decoded);
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 原子保存测试（P2-2 回归）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 保存必须走"临时文件 + 原子替换"，保存完成后目录里不能残留 .tmp 文件。
        /// </summary>
        private static int TestAtomicSave()
        {
            int failures = 0;

            string dir = CreateTempDir("atomic_save");

            string source = Path.Combine(dir, "source.sii");
            File.WriteAllText(source,
                "SiiNunit\n{\nbank : _nameless.0001 {\n money_account: 42\n}\n}\n");

            string target = Path.Combine(dir, "game.sii");
            File.Copy(source, target, true);

            var sf = new SaveFile();
            sf.Load(target);
            sf.GetBank().Money = 999;
            sf.Save(target, false);

            string[] tempFiles = Directory.GetFiles(dir, "*.tmp");
            bool noTemp = tempFiles.Length == 0;
            bool targetOk = File.Exists(target) && File.ReadAllText(target).Contains("money_account: 999");
            bool reloadOk = false;
            try
            {
                var reload = new SaveFile();
                reload.Load(target);
                reloadOk = reload.GetBank()?.Money == 999;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: reloading the saved file threw: " + ex.Message);
            }

            Console.WriteLine($"[atomic] noTemp={noTemp} targetOk={targetOk} reloadOk={reloadOk}");
            if (!noTemp) { Console.WriteLine("FAIL: temporary file left behind: " + string.Join(",", tempFiles)); failures++; }
            if (!targetOk) { Console.WriteLine("FAIL: target file not written correctly"); failures++; }
            if (!reloadOk) { Console.WriteLine("FAIL: saved file cannot be reloaded"); failures++; }

            return failures;
        }

        // ------------------------------------------------------------------
        // 字符串表示风格保真测试（P2-3 回归）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 编辑字符串类字段时必须保持原属性的表示风格：裸写仍是裸写，带引号仍带引号。
        /// </summary>
        private static int TestStringStylePreserved()
        {
            int failures = 0;

            string dir = CreateTempDir("style");

            string path = Path.Combine(dir, "style.sii");
            File.WriteAllText(path,
                "SiiNunit\n{\n" +
                "job_offer_data : _nameless.0001 {\n" +
                " target: \"sanbuilders.london\"\n" +
                " company_truck: scania_s_2024e\n" +
                " cargo: cargo.haulie\n" +
                "}\n}\n");

            var sf = new SaveFile();
            sf.Load(path);

            var job = sf.GetFreightJobs()[0];
            job.Target = "new.target";
            job.Truck = "scania_r_2024x";
            job.Cargo = "cargo.new";

            sf.Save(path, false);
            string saved = File.ReadAllText(path);

            bool quotedKept = saved.Contains("target: \"new.target\"");
            bool bareKept = saved.Contains("company_truck: scania_r_2024x");
            bool cargoBareKept = saved.Contains("cargo: cargo.new");
            bool noUnexpectedQuote = !saved.Contains("\"scania_r_2024x\"") && !saved.Contains("\"cargo.new\"");

            Console.WriteLine($"[style] quotedKept={quotedKept} bareKept={bareKept} cargoBareKept={cargoBareKept} noUnexpectedQuote={noUnexpectedQuote}");
            if (!quotedKept) { Console.WriteLine("FAIL: quoted string lost its quotes"); failures++; }
            if (!bareKept) { Console.WriteLine("FAIL: bare reference gained quotes"); failures++; }
            if (!cargoBareKept) { Console.WriteLine("FAIL: bare cargo id gained quotes"); failures++; }
            if (!noUnexpectedQuote) { Console.WriteLine("FAIL: values were re-quoted unnecessarily"); failures++; }

            return failures;
        }

        /// <summary>Computes the SHA-256 of the given bytes as a hex string.</summary>
        private static string Sha256(byte[] data)
        {
            byte[] hash = SHA256.HashData(data);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Small helper that builds binary BSII payloads for the tests.
        /// </summary>
        private sealed class BsiiWriter
        {
            private readonly MemoryStream _stream = new MemoryStream();

            public BsiiWriter()
            {
                _stream.Write(Encoding.ASCII.GetBytes("BSII"), 0, 4);
                UInt32(3); // version
            }

            public void BeginStructure(uint id, string name)
            {
                UInt32(0);      // blockType == 0 → 结构定义块
                _stream.WriteByte(1); // validity
                UInt32(id);
                Str(name);
            }

            public void Field(uint typeId, string name)
            {
                UInt32(typeId);
                Str(name);
            }

            public void EndFields() => UInt32(0);

            public void BeginData(uint structureId) => UInt32(structureId);

            public void NamelessId(ulong value)
            {
                _stream.WriteByte(0xFF);
                UInt64(value);
            }

            /// <summary>Writes a named id consisting of a single encoded part.</summary>
            public void NamedId(string part)
            {
                _stream.WriteByte(1);
                UInt64(EncodeString(part));
            }

            /// <summary>Writes an empty (null) id.</summary>
            public void EmptyId() => _stream.WriteByte(0);

            public void End()
            {
                UInt32(0);
                _stream.WriteByte(0);
            }

            public void UInt32(uint value)
            {
                _stream.WriteByte((byte)value);
                _stream.WriteByte((byte)(value >> 8));
                _stream.WriteByte((byte)(value >> 16));
                _stream.WriteByte((byte)(value >> 24));
            }

            public void UInt64(ulong value)
            {
                for (int i = 0; i < 8; i++)
                {
                    _stream.WriteByte((byte)(value >> (8 * i)));
                }
            }

            public void UInt16(ushort value)
            {
                _stream.WriteByte((byte)value);
                _stream.WriteByte((byte)(value >> 8));
            }

            public void Int16(short value) => UInt16(unchecked((ushort)value));

            public void Float(float value)
            {
                byte[] bytes = BitConverter.GetBytes(value);
                _stream.Write(bytes, 0, 4);
            }

            public void Str(string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                UInt32((uint)bytes.Length);
                _stream.Write(bytes, 0, bytes.Length);
            }

            public byte[] ToArray() => _stream.ToArray();

            /// <summary>
            /// Encodes a string the way the game does: the digits are stored
            /// least significant first, using the 38 character alphabet
            /// (digit 0 is unused, so digit d maps to table[d - 1]).
            /// </summary>
            private static ulong EncodeString(string text)
            {
                ulong value = 0;
                for (int i = text.Length - 1; i >= 0; i--)
                {
                    value = value * 38 + DigitOf(text[i]);
                }
                return value;
            }

            private static ulong DigitOf(char c)
            {
                if (c >= '0' && c <= '9') return (ulong)(c - '0' + 1);
                if (c >= 'a' && c <= 'z') return (ulong)(c - 'a' + 11);
                if (c == '_') return 37;
                throw new ArgumentException("Unsupported character in encoded string: " + c);
            }
        }

        /// <summary>
        /// 城市访问（visited_cities）测试：
        /// <list type="bullet">
        ///   <item><description>未访问的城市能被写入 visited_cities 数组；</description></item>
        ///   <item><description>重复添加会被拒绝；</description></item>
        ///   <item><description>移除城市后数组元素数正确减少；</description></item>
        ///   <item><description>保存后重新加载，新增城市仍在（往返一致）。</description></item>
        /// </list>
        /// </summary>
        private static int TestCityVisiting()
        {
            int failures = 0;

            string dir = CreateTempDir("root");
            string path = Path.Combine(dir, "cities.sii");

            File.WriteAllText(path,
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n" +
                " experience_points: 100\n" +
                " visited_cities: 2\n" +
                " visited_cities[0]: london\n" +
                " visited_cities[1]: berlin\n" +
                "}\n}\n");

            var sf = new SaveFile();
            try
            {
                sf.Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: city test save threw on load: " + ex.Message);
                return failures + 1;
            }

            var economy = sf.GetEconomy();
            if (economy == null)
            {
                Console.WriteLine("FAIL: economy unit not found");
                return failures + 1;
            }

            int initialCount = economy.VisitedCities.Count;
            bool initialOk = initialCount == 2;
            Console.WriteLine($"[cities] initial={initialCount}");
            if (!initialOk)
            {
                Console.WriteLine("FAIL: initial visited_cities count wrong: " + initialCount);
                failures++;
            }

            // 添加一个未访问的城市。
            bool added = economy.VisitCity("hamburg");
            int afterAdd = economy.VisitedCities.Count;
            bool addOk = added && afterAdd == 3 && economy.VisitedCities.Contains("hamburg");
            Console.WriteLine($"[cities] added={added} count={afterAdd}");
            if (!addOk)
            {
                Console.WriteLine("FAIL: VisitCity did not add the city");
                failures++;
            }

            // 重复添加应被拒绝。
            bool duplicate = economy.VisitCity("hamburg");
            int afterDuplicate = economy.VisitedCities.Count;
            bool dupOk = !duplicate && afterDuplicate == 3;
            Console.WriteLine($"[cities] duplicate={duplicate} count={afterDuplicate}");
            if (!dupOk)
            {
                Console.WriteLine("FAIL: duplicate city was added twice");
                failures++;
            }

            // 移除城市。
            bool removed = economy.UnvisitCity("berlin");
            int afterRemove = economy.VisitedCities.Count;
            bool removeOk = removed && afterRemove == 2 && !economy.VisitedCities.Contains("berlin");
            Console.WriteLine($"[cities] removed={removed} count={afterRemove}");
            if (!removeOk)
            {
                Console.WriteLine("FAIL: UnvisitCity did not remove the city");
                failures++;
            }

            // 保存并重新加载：新增的城市必须还在。
            try
            {
                sf.Save(path, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: city test save threw on save: " + ex.Message);
                return failures + 1;
            }

            var reloaded = new SaveFile();
            reloaded.Load(path);
            var economy2 = reloaded.GetEconomy();
            bool persisted = economy2 != null &&
                             economy2.VisitedCities.Count == 2 &&
                             economy2.VisitedCities.Contains("hamburg") &&
                             economy2.VisitedCities.Contains("london");
            Console.WriteLine($"[cities] persisted={persisted}");
            if (!persisted)
            {
                Console.WriteLine("FAIL: visited city did not survive save/reload");
                failures++;
            }

            // 内置城市目录应覆盖真实存档中出现的城市。
            bool catalogueOk = CityCatalogue.Find("london") != null &&
                               CityCatalogue.Find("hamburg") != null &&
                               CityCatalogue.Count > 300;
            Console.WriteLine($"[cities] catalogue={CityCatalogue.Count} ok={catalogueOk}");
            if (!catalogueOk)
            {
                Console.WriteLine("FAIL: city catalogue incomplete");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 自定义货运任务：报酬估算 + 与公司的关联。
        // ------------------------------------------------------------------

        /// <summary>
        /// 验证 <c>job_offer_data</c> 的创建流程：
        /// 任务必须注册到 company 的 job_offer 数组，游戏才会在货运市场显示它；
        /// 同时验证报酬估算与实测费率一致。
        /// </summary>
        private static int TestCustomJobOffer()
        {
            int failures = 0;

            string dir = CreateTempDir("root");
            string path = Path.Combine(dir, "customjob.sii");

            File.WriteAllText(path,
                "SiiNunit\n{\n" +
                "company : company.volatile.stokes.erfurt {\n" +
                " permanent_data: company.permanent.stokes\n" +
                " job_offer: 1\n" +
                " job_offer[0]: _nameless.0001\n" +
                " cargo_offer_seeds: 2\n" +
                " cargo_offer_seeds[0]: 1\n" +
                " cargo_offer_seeds[1]: 2\n" +
                " discovered: true\n" +
                " state: 0\n" +
                "}\n" +
                "job_offer_data : _nameless.0001 {\n" +
                " target: \"stokes.erfurt\"\n" +
                " expiration_time: 0\n" +
                " urgency: 0\n" +
                " shortest_distance_km: 124\n" +
                " ferry_time: 0\n" +
                " ferry_price: 0\n" +
                " cargo: cargo.haulie\n" +
                " company_truck: scania_s_2024e\n" +
                " trailer_variant: trailer.scs_lowbed_3\n" +
                " trailer_definition: trailer_def.scs.lowbed.single_3.short\n" +
                " units_count: 4\n" +
                " fill_ratio: 1\n" +
                " trailer_place: 0\n" +
                "}\n" +
                "}\n");

            var sf = new SaveFile();
            try
            {
                sf.Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: custom job save threw on load: " + ex.Message);
                return failures + 1;
            }

            var company = SaveCompany.AllFromDocument(sf.Document).FirstOrDefault();
            if (company == null)
            {
                Console.WriteLine("FAIL: no company unit found in the save");
                return failures + 1;
            }

            bool companyOk = company != null &&
                             company.Brand == "stokes" &&
                             company.CityToken == "erfurt" &&
                             company.ShortReference == "stokes.erfurt" &&
                             company.JobOfferCount == 1;
            Console.WriteLine($"[customjob] companyOk={companyOk} ref={(company == null ? "<null>" : company.ShortReference)}");
            if (!companyOk)
            {
                Console.WriteLine("FAIL: company could not be read from the save");
                failures++;
            }

            var existing = sf.GetFreightJobs()[0];
            bool targetParsed = existing.TargetCity == "erfurt" && existing.TargetBrand == "stokes";
            Console.WriteLine($"[customjob] targetParsed={targetParsed} city={existing.TargetCity} brand={existing.TargetBrand}");
            if (!targetParsed)
            {
                Console.WriteLine("FAIL: target reference was not split into brand and city");
                failures++;
            }

            // 新建任务：必须同时创建单元并注册到公司。
            int offersBefore = sf.GetFreightJobs().Count;
            int companyOffersBefore = company!.JobOfferCount;

            var created = JobOffer.CreateAndRegister(
                sf.Document, company, "cargo.haulie", "scania_s_2024e", 300, 24, 1);
            if (created == null)
            {
                Console.WriteLine("FAIL: CreateAndRegister returned null");
                return failures + 1;
            }

            bool createdOk = created != null &&
                            sf.GetFreightJobs().Count == offersBefore + 1 &&
                            company.JobOfferCount == companyOffersBefore + 1 &&
                            company.JobOfferIds.Contains(created.Unit.Id) &&
                            created.Target == "stokes.erfurt" &&
                            created.DistanceKm == 300 &&
                            created.UnitsCount == 24 &&
                            created.Urgency == 1;
            Console.WriteLine($"[customjob] createdOk={createdOk} offers={company.JobOfferCount}");
            if (!createdOk)
            {
                Console.WriteLine("FAIL: new job offer was not registered with the company");
                failures++;
            }

            // 重复注册同一任务应被拒绝。
            bool duplicate = company!.AddJobOffer(created!.Unit.Id);
            bool dupOk = !duplicate && company.JobOfferCount == companyOffersBefore + 1;
            Console.WriteLine($"[customjob] duplicateRejected={dupOk}");
            if (!dupOk)
            {
                Console.WriteLine("FAIL: duplicate job offer registration was accepted");
                failures++;
            }

            // 报酬估算：与真实存档中实测的费率一致。
            // 真实存档记录：cargo.gummy_bears，144 km，33 单位，收入 4791 €，
            // 对应费率 4791 / (144 × 33) = 1.0082 €/单位/km。
            long estimate = JobIncomeEstimator.Estimate("cargo.gummy_bears", 144, 33, 0, 1.0);
            bool estimateOk = Math.Abs(estimate - 4791L) <= 40L;
            Console.WriteLine($"[customjob] estimate={estimate} ok={estimateOk}");
            if (!estimateOk)
            {
                Console.WriteLine("FAIL: income estimate does not match the recorded revenue");
                failures++;
            }

            // 未知货物使用默认费率；紧急度倍率必须大于 1。
            double unknownRate = JobIncomeEstimator.RateOf("cargo.does_not_exist");
            bool defaultOk = Math.Abs(unknownRate - CargoCatalogue.DefaultRate) < 0.0001;
            bool urgencyOk = JobIncomeEstimator.UrgencyFactor(0) < JobIncomeEstimator.UrgencyFactor(2);
            Console.WriteLine($"[customjob] defaultRate={unknownRate} defaultOk={defaultOk} urgencyOk={urgencyOk}");
            if (!defaultOk)
            {
                Console.WriteLine("FAIL: unknown cargo does not use the default rate");
                failures++;
            }
            if (!urgencyOk)
            {
                Console.WriteLine("FAIL: urgency does not increase the income");
                failures++;
            }

            // 保存后重新加载：任务与公司的关联必须还在。
            try
            {
                sf.Save(path, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: custom job save threw on save: " + ex.Message);
                return failures + 1;
            }

            var reloaded = new SaveFile();
            reloaded.Load(path);
            var company2 = SaveCompany.AllFromDocument(reloaded.Document).FirstOrDefault();
            var job2 = reloaded.GetFreightJobs().FirstOrDefault(j => j.Unit.Id == created.Unit.Id);
            bool persisted = company2 != null &&
                             company2.JobOfferCount == companyOffersBefore + 1 &&
                             job2 != null &&
                             company2.JobOfferIds.Contains(job2.Unit.Id);
            Console.WriteLine($"[customjob] persisted={persisted}");
            if (!persisted)
            {
                Console.WriteLine("FAIL: job offer registration did not survive save/reload");
                failures++;
            }

            // 删除任务：必须同时注销公司与单元。
            bool removed = job2 != null && job2.Remove();
            var company3 = SaveCompany.AllFromDocument(reloaded.Document).FirstOrDefault();
            bool removeOk = removed &&
                            company3 != null &&
                            company3.JobOfferCount == companyOffersBefore &&
                            !reloaded.GetFreightJobs().Any(j => j.Unit.Id == created.Unit.Id);
            Console.WriteLine($"[customjob] removeOk={removeOk}");
            if (!removeOk)
            {
                Console.WriteLine("FAIL: job offer was not unregistered from the company");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 真实存档集成测试（可选，文件不存在时跳过）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 只读复制真实存档到临时目录后加载，验证关键字段可被正确读出。
        /// 绝不写入或覆盖用户真实存档。
        /// </summary>
        // ------------------------------------------------------------------
        // 等级换算表测试。
        //
        // ETS2 不存等级，只存累计经验值，等级由 XP 按游戏自己的曲线换算。
        // 曲线取自游戏安装目录 def.scs 内的 xp_level_data.level_xp[]（增量语义），
        // 30 级之后沿用最后一项 6800，累加到 L100 恰为 575700。
        // 旧版本用的是一张凭猜测硬编码的表，把 52 级显示成了 20/21 级。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验等级换算表的正确性：真实存档实测值、边界、往返一致性，
        /// 以及与公开等级表的逐级交叉比对。
        /// </summary>
        private static int TestLevelTable()
        {
            int failures = 0;

            // 1) 用户真实存档实测：XP=252508 在游戏内显示 52 级。
            const int realXp = 252508;
            int realLevel = Player.LevelFromXp(realXp);
            bool realOk = realLevel == 52;
            Console.WriteLine($"[level] xp={realXp} -> level={realLevel} (expect 52)");
            if (!realOk)
            {
                Console.WriteLine("FAIL: real save XP should map to level 52, got " + realLevel);
                failures++;
            }

            // 2) 边界条件。
            CheckLevel(failures, "LevelFromXp(0)", Player.LevelFromXp(0), 1);
            CheckLevel(failures, "LevelFromXp(199)", Player.LevelFromXp(199), 1);
            CheckLevel(failures, "LevelFromXp(200)", Player.LevelFromXp(200), 1);
            CheckLevel(failures, "LevelFromXp(699)", Player.LevelFromXp(699), 1);
            CheckLevel(failures, "LevelFromXp(700)", Player.LevelFromXp(700), 2);
            CheckLevel(failures, "LevelFromXp(575700)", Player.LevelFromXp(575700), 100);
            CheckLevel(failures, "LevelFromXp(999999999)", Player.LevelFromXp(999999999), 100);

            // 3) XpForLevel 语义：升到该等级所需的累计 XP。
            CheckXp(failures, "XpForLevel(1)", Player.XpForLevel(1), 200);
            CheckXp(failures, "XpForLevel(2)", Player.XpForLevel(2), 700);
            CheckXp(failures, "XpForLevel(3)", Player.XpForLevel(3), 1400);
            CheckXp(failures, "XpForLevel(0)", Player.XpForLevel(0), 0);
            CheckXp(failures, "XpForLevel(101)", Player.XpForLevel(101), 575700);

            // 4) 往返一致性：对每个等级都应能换算回去。
            int roundTripBad = 0;
            for (int lv = 1; lv <= Player.MaxLevel; lv++)
            {
                if (Player.LevelFromXp(Player.XpForLevel(lv)) != lv) roundTripBad++;
            }
            Console.WriteLine($"[level] roundTrip mismatches = {roundTripBad}");
            if (roundTripBad != 0)
            {
                Console.WriteLine("FAIL: round-trip mismatch for " + roundTripBad + " level(s)");
                failures++;
            }

            // 5) 与公开等级表逐级交叉比对（L1..L17）。
            int[] levels = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 };
            long[] expected =
            {
                200, 700, 1400, 2300, 3300, 4400, 5700, 7300, 9000, 11100,
                13400, 16000, 18700, 21600, 24600, 27700, 31100
            };
            int matched = 0;
            for (int i = 0; i < levels.Length; i++)
            {
                long got = Player.XpForLevel(levels[i]);
                if (got == expected[i]) matched++;
                else Console.WriteLine($"FAIL: L{levels[i]} expected {expected[i]} got {got}");
            }
            Console.WriteLine($"[level] public table match = {matched}/17");
            if (matched != levels.Length)
            {
                Console.WriteLine("FAIL: public table mismatch count " + (levels.Length - matched));
                failures++;
            }

            // 6) 单调性：XP 递增时等级不得下降。
            int monotonicBad = 0;
            int previousLevel = 1;
            for (long xp = 0; xp <= 600000; xp += 137)
            {
                int lv = Player.LevelFromXp(xp);
                if (lv < previousLevel) monotonicBad++;
                previousLevel = lv;
            }
            Console.WriteLine($"[level] monotonic violations = {monotonicBad}");
            if (monotonicBad != 0)
            {
                Console.WriteLine("FAIL: level decreased as XP increased");
                failures++;
            }

            // 7) 用户历史存档的 XP 样本（取自 profiles(*.bak) 备份）。
            int[] samples = { 242733, 244796, 248865, 251533, 252508 };
            int[] sampleLevels = { 51, 51, 51, 52, 52 };
            for (int i = 0; i < samples.Length; i++)
            {
                int lv = Player.LevelFromXp(samples[i]);
                Console.WriteLine($"[level] sample xp={samples[i]} -> level={lv}");
                if (lv != sampleLevels[i])
                {
                    Console.WriteLine($"FAIL: sample xp={samples[i]} expected level {sampleLevels[i]}, got {lv}");
                    failures++;
                }
            }

            // 8) 满级门槛与下一级距离。
            long maxLevelXp = Player.MaxLevelXp;
            Console.WriteLine($"[level] maxLevelXp = {maxLevelXp} (expect 575700)");
            if (maxLevelXp != 575700L)
            {
                Console.WriteLine("FAIL: MaxLevelXp should be 575700, got " + maxLevelXp);
                failures++;
            }
            long toNext = Player.XpToNextLevel(realXp);
            Console.WriteLine($"[level] xpToNext({realXp}) = {toNext} (expect 3592)");
            if (toNext != 3592)
            {
                Console.WriteLine("FAIL: XpToNextLevel wrong: " + toNext);
                failures++;
            }
            if (Player.XpToNextLevel(575700) != 0)
            {
                Console.WriteLine("FAIL: XpToNextLevel should be 0 at max level");
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 等级换算的边界不变量与「改经验 → 等级同步 → 保存 → 重载」闭环。
        /// <para>
        /// 这些断言来自 QA 独立复核（<c>def.scs</c> 权威表逐级比对 + 20 万采样点交叉比对），
        /// 覆盖 <see cref="TestLevelTable"/> 只做抽样、未覆盖到的边界：
        /// 每一级的门槛处判定、每一级的「距下一级」正值、极端 XP 不抛异常、
        /// <see cref="Player.Level"/> setter 往返，以及 ViewModel 的写回闭环。
        /// </para>
        /// </summary>
        private static int TestLevelInvariants()
        {
            int failures = 0;

            // 1) 每一级的门槛处判定：门槛本身 → 该级；门槛 - 1 → 低一级。
            int boundaryBad = 0;
            for (int lv = 1; lv <= Player.MaxLevel; lv++)
            {
                long threshold = Player.XpForLevel(lv);
                if (Player.LevelFromXp(threshold) != lv) boundaryBad++;
                if (lv >= 2 && Player.LevelFromXp(threshold - 1) != lv - 1) boundaryBad++;
            }
            Console.WriteLine($"[levelinv] threshold boundary mismatches = {boundaryBad} (over 100 levels)");
            if (boundaryBad != 0)
            {
                Console.WriteLine("FAIL: level threshold boundary mismatch count " + boundaryBad);
                failures++;
            }

            // 2) 每一级的「距下一级」：恰好在门槛上时必须返回下一级增量（正数）。
            int nextBad = 0;
            for (int lv = 1; lv < Player.MaxLevel; lv++)
            {
                long threshold = Player.XpForLevel(lv);
                long expect = Player.XpForLevel(lv + 1) - threshold;
                long got = Player.XpToNextLevel(threshold);
                if (got != expect || got <= 0) nextBad++;
            }
            Console.WriteLine($"[levelinv] XpToNextLevel mismatches = {nextBad} (over levels 1..99)");
            if (nextBad != 0)
            {
                Console.WriteLine("FAIL: XpToNextLevel mismatch count " + nextBad);
                failures++;
            }

            // 3) 极端输入不得抛异常，且等级必须落在 [1, MaxLevel]。
            long[] edges = { 0, -1, -999999, long.MinValue, long.MaxValue, 575699, 575700, 575701, int.MaxValue };
            int edgeBad = 0;
            foreach (long xp in edges)
            {
                try
                {
                    int lv = Player.LevelFromXp(xp);
                    long next = Player.XpToNextLevel(xp);
                    if (lv < 1 || lv > Player.MaxLevel) edgeBad++;
                    if (next < 0) edgeBad++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FAIL: LevelFromXp({xp}) threw {ex.Message}");
                    edgeBad++;
                }
            }
            Console.WriteLine($"[levelinv] edge input violations = {edgeBad} (over {edges.Length} values)");
            if (edgeBad != 0)
            {
                Console.WriteLine("FAIL: edge input violation count " + edgeBad);
                failures++;
            }

            // 4) XpForLevel 越界：低于 1 级返回 0，高于满级封顶为满级门槛。
            CheckXp(failures, "XpForLevel(int.MinValue)", Player.XpForLevel(int.MinValue), 0);
            CheckXp(failures, "XpForLevel(int.MaxValue)", Player.XpForLevel(int.MaxValue), Player.MaxLevelXp);
            CheckXp(failures, "XpForLevel(MaxLevel+1)", Player.XpForLevel(Player.MaxLevel + 1), Player.MaxLevelXp);
            CheckXp(failures, "XpForLevel(MaxLevel)", Player.XpForLevel(Player.MaxLevel), Player.MaxLevelXp);

            // 5) Player.Level setter 往返：Level → Experience → Level 必须原样还原。
            int setterBad = 0;
            var probe = new SaveFile();
            string dir = CreateTempDir("levelinv");
            string probePath = Path.Combine(dir, "levelinv.sii");
            File.WriteAllText(probePath,
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 0\n}\n" +
                "}\n");
            probe.Load(probePath);
            var probePlayer = probe.GetPlayer();
            if (probePlayer == null)
            {
                Console.WriteLine("FAIL: could not build a Player for the setter round-trip");
                failures++;
            }
            else
            {
                for (int lv = 1; lv <= Player.MaxLevel; lv++)
                {
                    probePlayer.Level = lv;
                    long xpAfter = probePlayer.Experience;
                    int lvBack = probePlayer.Level;
                    if (lvBack != lv || xpAfter != Player.XpForLevel(lv)) setterBad++;
                }
                Console.WriteLine($"[levelinv] Player.Level setter round-trip mismatches = {setterBad} (over 100 levels)");
                if (setterBad != 0)
                {
                    Console.WriteLine("FAIL: Player.Level setter round-trip mismatch count " + setterBad);
                    failures++;
                }
            }

            // 6) 闭环：改经验值 → 等级自动同步 → 写回存档 → 重新加载后等级仍正确。
            if (File.Exists(RealSavePath))
            {
                string vmDir = CreateTempDir("levelinv");
                string vmCopy = Path.Combine(vmDir, "levelinv_real_copy.sii");
                File.Copy(RealSavePath, vmCopy, true);   // 只操作副本，绝不碰原存档

                var sf = new SaveFile();
                sf.Load(vmCopy);
                var player = sf.GetPlayer();
                long actualXp = player != null ? player.Experience : -1;
                var vm = new ProfileViewModel();
                vm.LoadFrom(sf);

                // 真实存档的等级/经验随游玩变化，不硬编码具体数值；只校验 viewmodel
                // 能由真实 XP 一致地换算出等级，且读出的经验值与底层模型一致。
                bool vmOk = actualXp >= 0 &&
                            vm.Experience == actualXp &&
                            vm.Level == Player.LevelFromXp(actualXp);
                Console.WriteLine($"[levelinv] viewmodel load: level={vm.Level} xp={vm.Experience} (actual real-save xp={actualXp})");
                if (!vmOk)
                {
                    Console.WriteLine("FAIL: viewmodel did not derive level consistently from the real save");
                    failures++;
                }

                // 改成 60 级对应的 XP，界面应立即同步显示 60 级。
                vm.Experience = Player.XpForLevel(60);
                bool liveOk = vm.Level == 60;
                Console.WriteLine($"[levelinv] viewmodel live sync: xp={vm.Experience} -> level={vm.Level} (expect 60)");
                if (!liveOk)
                {
                    Console.WriteLine("FAIL: viewmodel level did not follow the edited XP");
                    failures++;
                }

                // 写回并保存，然后重新加载，等级必须仍是 60。
                vm.ApplyToModel();
                string outPath = Path.Combine(vmDir, "levelinv_saved.sii");
                sf.Save(outPath, false);

                var sf2 = new SaveFile();
                sf2.Load(outPath);
                var vm2 = new ProfileViewModel();
                vm2.LoadFrom(sf2);
                long savedXp = sf2.GetPlayer()?.Experience ?? -1;
                bool reloadOk = savedXp == Player.XpForLevel(60) && vm2.Level == 60;
                Console.WriteLine($"[levelinv] viewmodel reload: savedXp={savedXp} -> level={vm2.Level} (expect 60)");
                if (!reloadOk)
                {
                    Console.WriteLine("FAIL: level did not survive the save/reload round-trip");
                    failures++;
                }

                // 8) 直接编辑「目标等级」→ 应换算成该等级的累计经验值，并可存回存档。
                vm2.Level = 75;
                bool levelEditOk = vm2.Experience == Player.XpForLevel(75) && vm2.Level == 75;
                Console.WriteLine($"[levelinv] target level edit: level=75 -> xp={vm2.Experience} (expect {Player.XpForLevel(75)})");
                if (!levelEditOk)
                {
                    Console.WriteLine("FAIL: editing the target level did not convert to the matching XP");
                    failures++;
                }

                // 9) 越界的「目标等级」：小于 1 应被忽略（不清零进度），大于满级应封顶。
                vm2.Level = 0;
                bool lowLevelOk = vm2.Experience == Player.XpForLevel(75) && vm2.Level == 75;
                Console.WriteLine($"[levelinv] target level 0 ignored: xp={vm2.Experience} level={vm2.Level} (expect unchanged 75)");
                if (!lowLevelOk)
                {
                    Console.WriteLine("FAIL: target level 0 should be ignored, not reset the progress");
                    failures++;
                }

                vm2.Level = Player.MaxLevel + 10;
                bool highLevelOk = vm2.Experience == Player.MaxLevelXp && vm2.Level == Player.MaxLevel;
                Console.WriteLine($"[levelinv] target level overflow capped: xp={vm2.Experience} level={vm2.Level} (expect {Player.MaxLevel})");
                if (!highLevelOk)
                {
                    Console.WriteLine("FAIL: target level above max should be capped");
                    failures++;
                }
            }
            else
            {
                Console.WriteLine("[levelinv] SKIP: real save not found, viewmodel round-trip not exercised");
            }

            // 7) 负数经验值不得写进存档（游戏会拒绝加载负值经验）。
            {
                string negDir = CreateTempDir("levelinv");
                string negPath = Path.Combine(negDir, "levelinv_neg.sii");
                File.WriteAllText(negPath,
                    "SiiNunit\n{\n" +
                    "economy : _nameless.0000 {\n experience_points: 1000\n}\n" +
                    "}\n");

                var negSf = new SaveFile();
                negSf.Load(negPath);
                var negVm = new ProfileViewModel();
                negVm.LoadFrom(negSf);
                negVm.Experience = -5000;          // 模拟用户填了负数
                negVm.ApplyToModel();

                long writtenXp = negSf.GetPlayer()?.Experience ?? -1;
                bool negOk = writtenXp == 0;
                Console.WriteLine($"[levelinv] negative xp clamped: written={writtenXp} (expect 0)");
                if (!negOk)
                {
                    Console.WriteLine("FAIL: negative experience was written to the save: " + writtenXp);
                    failures++;
                }
            }

            return failures;
        }

        private static void CheckLevel(int failures, string label, int actual, int expected)
        {
            Console.WriteLine($"[level] {label} = {actual} (expect {expected})");
            if (actual != expected)
            {
                Console.WriteLine($"FAIL: {label} expected {expected}, got {actual}");
                failures++;
            }
        }

        private static void CheckXp(int failures, string label, long actual, long expected)
        {
            Console.WriteLine($"[level] {label} = {actual} (expect {expected})");
            if (actual != expected)
            {
                Console.WriteLine($"FAIL: {label} expected {expected}, got {actual}");
                failures++;
            }
        }

        /// <summary>
        /// 校验名称解析、车库归属判定与「只看车库」过滤。
        /// <para>
        /// 这些数据都来自真实存档：游戏里存的全是 token，显示名在游戏自己的
        /// 数据文件里（由 tools/extract_names.py 提取到 GameNames 表）。
        /// </para>
        /// </summary>
        /// <summary>
        /// 校验「只修理/加满某一辆」的单项操作：只影响选中的那一个单元，
        /// 其它车辆不受影响，且修改能写回存档。
        /// </summary>
        private static int TestSingleVehicleActions()
        {
            int failures = 0;

            string sample =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 1000\n}\n" +
                "bank : _nameless.0001 {\n money_account: 100\n}\n" +
                "vehicle : _nameless.0002 {\n" +
                " engine_wear: &3f000000\n" +
                " transmission_wear: &3f000000\n" +
                " cabin_wear: &3f000000\n" +
                " chassis_wear: &3f000000\n" +
                " wheels_wear: 1\n" +
                " wheels_wear[0]: &3f000000\n" +
                " fuel_relative: &3ecccccd\n" +
                " license_plate: \"AA 111AA\"\n" +
                "}\n" +
                "vehicle : _nameless.0003 {\n" +
                " engine_wear: &3f000000\n" +
                " transmission_wear: &3f000000\n" +
                " cabin_wear: &3f000000\n" +
                " chassis_wear: &3f000000\n" +
                " wheels_wear: 1\n" +
                " wheels_wear[0]: &3f000000\n" +
                " fuel_relative: &3ecccccd\n" +
                " license_plate: \"BB 222BB\"\n" +
                "}\n" +
                "}\n";

            string dir = CreateTempDir("single");
            string inPath = Path.Combine(dir, "single.sii");
            File.WriteAllText(inPath, sample);

            var sf = new SaveFile();
            sf.Load(inPath);

            var truck = new TruckViewModel();
            truck.LoadFrom(sf);
            if (truck.Items.Count != 2)
            {
                Console.WriteLine("FAIL: expected 2 vehicles, got " + truck.Items.Count);
                return failures + 1;
            }

            // 只修理第一辆
            truck.RepairOneCommand.Execute(truck.Items[0]);
            // 只给第二辆加满油
            truck.RefuelOneCommand.Execute(truck.Items[1]);

            double firstEngine = truck.Items[0].EngineWear;
            double secondEngine = truck.Items[1].EngineWear;
            double firstFuel = truck.Items[0].Fuel;
            double secondFuel = truck.Items[1].Fuel;

            Console.WriteLine($"[single] after: #0 engine={firstEngine:P0} fuel={firstFuel:P0}  " +
                            $"#1 engine={secondEngine:P0} fuel={secondFuel:P0}");

            bool repairOk = firstEngine == 0;
            bool untouchedOk = secondEngine > 0;
            bool refuelOk = secondFuel == 1.0;
            bool fuelUntouchedOk = firstFuel < 1.0;

            if (!repairOk) { Console.WriteLine("FAIL: single repair did not clear wear"); failures++; }
            if (!untouchedOk) { Console.WriteLine("FAIL: single repair touched the other vehicle"); failures++; }
            if (!refuelOk) { Console.WriteLine("FAIL: single refuel did not fill the tank"); failures++; }
            if (!fuelUntouchedOk) { Console.WriteLine("FAIL: single refuel refilled the other vehicle"); failures++; }

            // 写回存档后重新加载，修改应已持久化
            truck.ApplyToModel();
            string outPath = Path.Combine(dir, "single.out.sii");
            sf.Save(outPath, false);

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            var truck2 = new TruckViewModel();
            truck2.LoadFrom(sf2);

            bool persisted = truck2.Items.Count == 2 &&
                             truck2.Items[0].EngineWear == 0 &&
                             truck2.Items[1].Fuel == 1.0 &&
                             truck2.Items[1].EngineWear > 0;
            Console.WriteLine($"[single] persisted: #0 engine={truck2.Items[0].EngineWear:P0} " +
                              $"#1 fuel={truck2.Items[1].Fuel:P0} #1 engine={truck2.Items[1].EngineWear:P0}");
            if (!persisted)
            {
                Console.WriteLine("FAIL: single vehicle changes not persisted");
                failures++;
            }

            return failures;
        }

        private static int TestGameNames()
        {
            int failures = 0;

            // 1) 货物名：token -> 可读名称
            string cargoName = CargoCatalogue.DisplayName("cargo.gummy_bears");
            bool cargoOk = cargoName == "Gummy Bears";
            Console.WriteLine($"[names] cargo.gummy_bears -> '{cargoName}' (expect Gummy Bears)");
            if (!cargoOk)
            {
                Console.WriteLine("FAIL: cargo display name wrong: " + cargoName);
                failures++;
            }

            // 未收录的货物应回退到可读的 token 形式，而不是空串
            string fallback = CargoCatalogue.DisplayName("cargo.not_a_real_cargo");
            bool fallbackOk = !string.IsNullOrEmpty(fallback) &&
                              fallback.IndexOf("not a real cargo", StringComparison.OrdinalIgnoreCase) >= 0;
            Console.WriteLine($"[names] unknown cargo -> '{fallback}'");
            if (!fallbackOk)
            {
                Console.WriteLine("FAIL: unknown cargo should fall back to a readable token");
                failures++;
            }

            // 2) 品牌名：company.permanent.<brand>
            string brand = GameNames.Lookup(GameNames.Company, "company.permanent.acc");
            bool brandOk = brand == "ACC";
            Console.WriteLine($"[names] company.permanent.acc -> '{brand}' (expect ACC)");
            if (!brandOk)
            {
                Console.WriteLine("FAIL: company display name wrong: " + brand);
                failures++;
            }

            // 3) 名称表覆盖度
            bool cargoTableOk = GameNames.Cargo.Count >= 300;
            bool companyTableOk = GameNames.Company.Count >= 100;
            Console.WriteLine($"[names] table sizes: cargo={GameNames.Cargo.Count} company={GameNames.Company.Count}");
            if (!cargoTableOk) { Console.WriteLine("FAIL: cargo name table too small"); failures++; }
            if (!companyTableOk) { Console.WriteLine("FAIL: company name table too small"); failures++; }

            // 4) 显示时不应露出本地化占位符（表里保留原文，便于以后补全）
            int placeholder = 0;
            foreach (var kv in GameNames.Cargo)
                if (!string.IsNullOrEmpty(GameNames.Lookup(GameNames.Cargo, kv.Key)) &&
                    kv.Value.StartsWith("@@", StringComparison.Ordinal)) placeholder++;
            foreach (var kv in GameNames.Company)
                if (!string.IsNullOrEmpty(GameNames.Lookup(GameNames.Company, kv.Key)) &&
                    kv.Value.StartsWith("@@", StringComparison.Ordinal)) placeholder++;
            Console.WriteLine($"[names] placeholders leaking into display = {placeholder}");
            if (placeholder != 0)
            {
                Console.WriteLine("FAIL: some display names are still localization placeholders");
                failures++;
            }

            // 5) 只有 DLC 才提供的货物（本地化条目缺失）应回退成可读 token
            string dlcOnly = CargoCatalogue.DisplayName("cargo.obsole.waste_cont");
            bool dlcOk = !string.IsNullOrEmpty(dlcOnly) &&
                          dlcOnly.IndexOf("@@", StringComparison.Ordinal) < 0;
            Console.WriteLine($"[names] DLC-only cargo -> '{dlcOnly}'");
            if (!dlcOk)
            {
                Console.WriteLine("FAIL: DLC-only cargo should fall back, not show a placeholder");
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 校验车库归属判定：存档里会保留玩家卖掉的车/挂车对应的单元，
        /// 只有还停在车库车位上的才算拥有。
        /// </summary>
        private static int TestGarageOwnership()
        {
            int failures = 0;
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[ownership] SKIP: real save not found");
                return 0;
            }

            string dir = CreateTempDir("ownership");
            string copy = Path.Combine(dir, "ownership_copy.sii");
            File.Copy(RealSavePath, copy, true);   // 只操作副本

            var sf = new SaveFile();
            sf.Load(copy);

            var vehicles = sf.GetVehicles();
            var trailers = sf.GetTrailers();

            int ownedVehicles = 0;
            foreach (var v in vehicles) if (v.IsInGarage) ownedVehicles++;
            int ownedTrailers = 0;
            foreach (var t in trailers) if (t.IsInGarage) ownedTrailers++;

            Console.WriteLine($"[ownership] vehicles total={vehicles.Count} inGarage={ownedVehicles}");
            Console.WriteLine($"[ownership] trailers total={trailers.Count} inGarage={ownedTrailers}");

            if (ownedVehicles <= 0 || ownedVehicles >= vehicles.Count)
            {
                Console.WriteLine("FAIL: vehicle ownership split looks wrong");
                failures++;
            }
            if (ownedTrailers <= 0 || ownedTrailers >= trailers.Count)
            {
                Console.WriteLine("FAIL: trailer ownership split looks wrong");
                failures++;
            }

            // 车库计数必须与实际停放的车辆数一致（数组里的 null 占位要排除）
            int garageSum = 0;
            foreach (var g in sf.GetGarages()) garageSum += g.VehicleCount;
            Console.WriteLine($"[ownership] garage vehicle count sum = {garageSum}");
            if (garageSum != ownedVehicles)
            {
                Console.WriteLine($"FAIL: garage counts ({garageSum}) != vehicles in garages ({ownedVehicles})");
                failures++;
            }

            // 「只看车库」过滤：ViewModel 打开开关后列表应只剩拥有的车
            var truckVm = new TruckViewModel();
            truckVm.LoadFrom(sf);
            int allCount = truckVm.Items.Count;
            truckVm.OnlyInGarage = true;
            int ownedCount = truckVm.Items.Count;
            Console.WriteLine($"[ownership] viewmodel all={allCount} onlyInGarage={ownedCount}");
            if (ownedCount != ownedVehicles)
            {
                Console.WriteLine($"FAIL: onlyInGarage filter count {ownedCount} != {ownedVehicles}");
                failures++;
            }

            return failures;
        }

        private static int TestRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[realsave] SKIP: real save not found");
                return 0;
            }

            int failures = 0;
            string dir = CreateTempDir("root");
            string copy = Path.Combine(dir, "real_game_copy.sii");
            File.Copy(RealSavePath, copy, true);

            var sf = new SaveFile();
            try
            {
                sf.Load(copy);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: real save threw on load: " + ex.Message);
                return failures + 1;
            }

            // 真实存档可能是加密态（ScsC），也可能是本工具保存后的明文态（SiiNunit）——
            // 两种都必须能被正确识别并解析，因此这里只断言「格式已知且可解析」。
            bool formatOk = sf.Format == SiiFormat.Encrypted || sf.Format == SiiFormat.Plaintext;
            long money = sf.GetBank()?.Money ?? -1;
            long xp = sf.GetPlayer()?.Experience ?? -1;

            // 余额/经验随游玩变化，不硬编码具体数值；改为校验「两次独立加载得到一致、
            // 且非负」的结果，证明 typed 访问器在真实存档上稳定工作。
            var sfRecheck = new SaveFile();
            sfRecheck.Load(copy);
            long money2 = sfRecheck.GetBank()?.Money ?? -1;
            long xp2 = sfRecheck.GetPlayer()?.Experience ?? -1;

            bool moneyOk = money >= 0 && money == money2;
            bool xpOk = xp >= 0 && xp == xp2;

            Console.WriteLine($"[realsave] format={sf.Format} formatOk={formatOk} money={money} xp={xp} units={sf.Document.Units.Count}");
            if (!formatOk) { Console.WriteLine("FAIL: real save format not detected"); failures++; }
            if (!moneyOk) { Console.WriteLine("FAIL: real money_account inconsistent: " + money + " vs " + money2); failures++; }
            if (!xpOk) { Console.WriteLine("FAIL: real experience_points inconsistent: " + xp + " vs " + xp2); failures++; }

            failures += TestRealSaveArrays(sf);

            return failures;
        }

        /// <summary>
        /// 校验真实存档中的数组字段被正确解析。
        /// <para>
        /// 空数组（<c>name: 0</c> 且没有 name[i] 元素行）与普通整数属性在文本
        /// 上无法区分，必须依赖存档自带的结构定义（schema）。若解析错误，
        /// 修理挂车等操作会把 <c>wheels_wear: 0</c> 写成 <c>wheels_wear: 1</c>，
        /// 从而损坏存档。
        /// </para>
        /// </summary>
        private static int TestRealSaveArrays(SaveFile sf)
        {
            int failures = 0;

            var doc = sf.Document;
            if (doc == null)
            {
                Console.WriteLine("FAIL: real save document is null");
                return failures + 1;
            }

            // economy.visited_cities：真实存档中为 332 项。
            var economy = doc.GetFirstByType("economy");
            int visitedCities = economy != null ? economy.GetArrayItems("visited_cities").Count : -1;
            bool visitedOk = visitedCities == 332;
            Console.WriteLine($"[realsave] visited_cities={visitedCities}");
            if (!visitedOk)
            {
                Console.WriteLine("FAIL: visited_cities count wrong: " + visitedCities);
                failures++;
            }

            // garage：非 truckersmp 的车库挂车数组为空（0 项），不是 1 项。
            var garage = doc.GetUnitById("garage.calais");
            int garageTrailers = garage != null ? garage.GetArrayItems("trailers").Count : -1;
            bool garageOk = garageTrailers == 0;
            Console.WriteLine($"[realsave] garage.calais.trailers={garageTrailers}");
            if (!garageOk)
            {
                Console.WriteLine("FAIL: empty garage trailer array wrong: " + garageTrailers);
                failures++;
            }

            // garage：truckersmp 有 6 辆挂车。
            var garage2 = doc.GetUnitById("garage.truckersmp");
            int garage2Trailers = garage2 != null ? garage2.GetArrayItems("trailers").Count : -1;
            bool garage2Ok = garage2Trailers == 6;
            Console.WriteLine($"[realsave] garage.truckersmp.trailers={garage2Trailers}");
            if (!garage2Ok)
            {
                Console.WriteLine("FAIL: garage trailer array wrong: " + garage2Trailers);
                failures++;
            }

            // vehicle.wheels_wear：4 个轮子。
            var vehicles = doc.GetUnitsByType("vehicle");
            int wheelCount = vehicles.Count > 0 ? vehicles[0].GetArrayItems("wheels_wear").Count : -1;
            bool wheelsOk = wheelCount == 4;
            Console.WriteLine($"[realsave] vehicle.wheels_wear={wheelCount}");
            if (!wheelsOk)
            {
                Console.WriteLine("FAIL: vehicle wheel wear array wrong: " + wheelCount);
                failures++;
            }

            // trailer.wheels_wear：真实存档中为空数组（0 项）。
            var trailers = doc.GetUnitsByType("trailer");
            int trailerWheels = trailers.Count > 0 ? trailers[0].GetArrayItems("wheels_wear").Count : -1;
            bool trailerWheelsOk = trailerWheels == 0;
            Console.WriteLine($"[realsave] trailer.wheels_wear={trailerWheels}");
            if (!trailerWheelsOk)
            {
                Console.WriteLine("FAIL: trailer wheel wear array wrong: " + trailerWheels);
                failures++;
            }

            // job_offer_data.trailer_place：空数组。
            var offers = doc.GetUnitsByType("job_offer_data");
            int places = offers.Count > 0 ? offers[0].GetArrayItems("trailer_place").Count : -1;
            bool placesOk = places == 0;
            Console.WriteLine($"[realsave] job_offer_data.trailer_place={places}");
            if (!placesOk)
            {
                Console.WriteLine("FAIL: job offer trailer place array wrong: " + places);
                failures++;
            }

            // 往返必须字节级一致：数组头被正确识别后仍要原样写回。
            // 注意要按存档的实际格式解码——它可能是加密态，也可能是本工具保存后的明文态。
            string original = SiiFormatDetector.Decode(File.ReadAllBytes(RealSavePath), sf.Format);
            string roundtrip = SiiSerializer.Serialize(doc);
            bool exact = original == roundtrip;
            Console.WriteLine($"[realsave] roundtripExact={exact}");
            if (!exact)
            {
                Console.WriteLine("FAIL: real save round-trip is not byte identical");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 文档查找索引测试。
        //
        // 存档查找从「每次都线性扫描全部单元」改成了索引，结果必须与线性
        // 扫描完全一致：同样的 id 命中同样的单元、同样的类型返回同样的单元
        // 集合（顺序也一致）。增删单元后索引也必须立刻跟上。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验文档查找的索引实现：与大文档的线性扫描逐项比对、增删单元后
        /// 索引仍然正确，以及车辆/挂车所属车库的反向索引。
        /// </summary>
        private static int TestDocumentIndex()
        {
            int failures = 0;

            // 造一个大文档：多种类型交替出现，最后还有一个重复 id。
            var text = new StringBuilder();
            text.Append("SiiNunit\n{\n");
            const int unitCount = 2000;
            for (int i = 0; i < unitCount; i++)
            {
                string type = i % 3 == 0 ? "vehicle" : (i % 3 == 1 ? "garage" : "trailer");
                text.Append(type + " : unit." + i + " {\n some_value: " + i + "\n}\n");
            }
            // 重复 id：线性扫描返回先出现的那一个。
            text.Append("vehicle : unit.0 {\n some_value: 999\n}\n");
            text.Append("}\n");

            SiiDocument doc = SiiParser.Parse(text.ToString());

            // 1) 按 id 查找：与线性扫描逐个比对。
            int idMismatch = 0;
            for (int i = 0; i < unitCount; i++)
            {
                string id = "unit." + i;
                if (!ReferenceEquals(LinearFindById(doc, id), doc.GetUnitById(id))) idMismatch++;
            }
            Console.WriteLine($"[index] id lookup mismatches vs linear scan = {idMismatch} (over {unitCount} ids)");
            if (idMismatch != 0)
            {
                Console.WriteLine("FAIL: indexed id lookup differs from the linear scan");
                failures++;
            }

            // 2) 按类型查找：集合内容与顺序都要一致。
            //    遍历**文档里出现过的全部类型**（而不是抽查几种）—— 只查少数几种，
            //    其余类型的索引条目一旦出错就不会被发现。
            int typeMismatch = 0;
            var docTypes = AllTypesOf(doc);
            docTypes.Add("not_a_type");     // 不存在的类型必须返回空集合
            foreach (string type in docTypes)
            {
                List<SiiUnit> expected = LinearByType(doc, type);
                List<SiiUnit> actual = doc.GetUnitsByType(type);
                if (expected.Count != actual.Count) { typeMismatch++; continue; }
                for (int i = 0; i < expected.Count; i++)
                {
                    if (!ReferenceEquals(expected[i], actual[i])) { typeMismatch++; break; }
                }
            }
            Console.WriteLine($"[index] type lookup mismatches vs linear scan = {typeMismatch} (over {docTypes.Count} types)");
            if (typeMismatch != 0)
            {
                Console.WriteLine("FAIL: indexed type lookup differs from the linear scan");
                failures++;
            }

            // 3) GetFirstByType 必须返回文档里第一个该类型的单元。
            SiiUnit firstVehicle = doc.GetFirstByType("vehicle");
            bool firstOk = firstVehicle != null && firstVehicle.Id == "unit.0" &&
                           doc.GetFirstByType("not_a_type") == null &&
                           doc.GetFirstByType("") == null;
            Console.WriteLine($"[index] first-by-type = {firstVehicle?.Id ?? "(null)"}");
            if (!firstOk)
            {
                Console.WriteLine("FAIL: GetFirstByType does not return the first unit of the type");
                failures++;
            }

            // 4) 空参数的行为与线性扫描一致：找不到就是 null / 空列表。
            bool emptyOk = doc.GetUnitById(null) == null && doc.GetUnitById("") == null &&
                           doc.GetUnitById("no.such.unit") == null &&
                           doc.GetUnitsByType("").Count == 0 &&
                           doc.GetUnitsByType(null).Count == 0;
            if (!emptyOk)
            {
                Console.WriteLine("FAIL: empty lookups do not behave like the linear scan");
                failures++;
            }

            // 5) 通过 AddUnit / RemoveUnit 增删单元后，索引必须立刻正确。
            int vehiclesBefore = doc.GetUnitsByType("vehicle").Count;
            var added = new SiiUnit("vehicle", "unit.added");
            doc.AddUnit(added);
            bool addOk = ReferenceEquals(doc.GetUnitById("unit.added"), added) &&
                         doc.GetUnitsByType("vehicle").Count == vehiclesBefore + 1;
            doc.RemoveUnit(added);
            bool removeOk = doc.GetUnitById("unit.added") == null &&
                            doc.GetUnitsByType("vehicle").Count == vehiclesBefore;
            Console.WriteLine($"[index] add/remove unit keeps index in sync: add={addOk} remove={removeOk}");
            if (!addOk || !removeOk)
            {
                Console.WriteLine("FAIL: AddUnit / RemoveUnit did not keep the index in sync");
                failures++;
            }

            // 6) 外部直接改列表时，数量对不上会自动重建索引。
            doc.Units.Add(new SiiUnit("vehicle", "unit.direct"));
            bool directOk = doc.GetUnitById("unit.direct") != null;
            if (!directOk)
            {
                Console.WriteLine("FAIL: a directly added unit was not found");
                failures++;
            }

            // 7) 数量没变（删一个加一个）时索引无法自动发现，显式失效后必须正确。
            int removedIndex = doc.Units.FindIndex(u => u != null && u.Id == "unit." + (unitCount - 1));
            doc.Units.RemoveAt(removedIndex);
            doc.Units.Add(new SiiUnit("vehicle", "unit.replaced"));
            doc.InvalidateIndex();
            bool replacedOk = doc.GetUnitById("unit.replaced") != null &&
                              doc.GetUnitById("unit." + (unitCount - 1)) == null;
            Console.WriteLine($"[index] invalidate after in-place replacement: {replacedOk}");
            if (!replacedOk)
            {
                Console.WriteLine("FAIL: InvalidateIndex did not rebuild the index");
                failures++;
            }

            // 8) 车库归属的反向索引。
            failures += TestGarageOwnerIndex();

            // 9) 真实存档（16000+ 单元）上再比一次，确保规模没问题。
            failures += TestRealSaveIndex();

            return failures;
        }

        /// <summary>
        /// 线性扫描的参考实现：索引改造前的行为就是这样的，测试用它逐项比对。
        /// </summary>
        private static SiiUnit? LinearFindById(SiiDocument doc, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var u in doc.Units)
            {
                if (u != null && u.Id == id) return u;
            }
            return null;
        }

        /// <summary>线性扫描的参考实现：按类型收集单元（保持文档顺序）。</summary>
        private static List<SiiUnit> LinearByType(SiiDocument doc, string type)
        {
            var result = new List<SiiUnit>();
            if (string.IsNullOrEmpty(type)) return result;
            foreach (var u in doc.Units)
            {
                if (u != null && u.Type == type) result.Add(u);
            }
            return result;
        }

        /// <summary>
        /// 校验「车辆/挂车 → 所属车库」的反向索引：还在车库车位上的才算拥有，
        /// 卖掉的那些单元必须返回空串。
        /// </summary>
        private static int TestGarageOwnerIndex()
        {
            int failures = 0;

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.calais {\n vehicles: 2\n vehicles[0]: unit.0\n vehicles[1]: null\n" +
                " trailers: 1\n trailers[0]: unit.2\n}\n" +
                "garage : garage.truckersmp {\n vehicles: 1\n vehicles[0]: unit.3\n trailers: 0\n}\n" +
                "vehicle : unit.0 {\n}\n" +
                "vehicle : unit.1 {\n}\n" +
                "trailer : unit.2 {\n}\n" +
                "}\n";

            SiiDocument doc = SiiParser.Parse(sample);

            bool indexOk = doc.FindGarageOwner("unit.0") == "garage.calais" &&
                           doc.FindGarageOwner("unit.2") == "garage.calais" &&
                           doc.FindGarageOwner("unit.3") == "garage.truckersmp" &&
                           doc.FindGarageOwner("unit.1") == "" &&
                           doc.FindGarageOwner("") == "" &&
                           doc.FindGarageOwner(null) == "" &&
                           doc.FindGarageOwner("null") == "";
            Console.WriteLine($"[index] garage owner index ok = {indexOk}");
            if (!indexOk)
            {
                Console.WriteLine("FAIL: garage owner index returned the wrong garage");
                failures++;
            }

            // 与车辆/挂车包装类的判定必须一致。
            var parked = new Vehicle(doc.GetUnitById("unit.0"), doc);
            var sold = new Vehicle(doc.GetUnitById("unit.1"), doc);
            var trailer = new Trailer(doc.GetUnitById("unit.2"), doc);
            bool wrapperOk = parked.GarageId == "garage.calais" && parked.IsInGarage &&
                             sold.GarageId == "" && !sold.IsInGarage &&
                             trailer.GarageId == "garage.calais" && trailer.IsInGarage;
            Console.WriteLine($"[index] vehicle/trailer garage id ok = {wrapperOk}");
            if (!wrapperOk)
            {
                Console.WriteLine("FAIL: Vehicle/Trailer garage id disagrees with the index");
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 在真实存档上比对索引与线性扫描的结果（真实存档有一万多个单元）。
        /// </summary>
        private static int TestRealSaveIndex()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[index] SKIP: real save not found");
                return 0;
            }

            int failures = 0;
            string dir = CreateTempDir("index");
            string copy = Path.Combine(dir, "index_copy.sii");
            File.Copy(RealSavePath, copy, true);   // 只操作副本

            var sf = new SaveFile();
            sf.Load(copy);
            SiiDocument doc = sf.Document;

            // 1) 全部单元的 id 都要能按 id 找回来。
            int mismatch = 0;
            int checkedIds = 0;
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                checkedIds++;
                if (!ReferenceEquals(unit, doc.GetUnitById(unit.Id))) mismatch++;
            }
            Console.WriteLine($"[index] real save: id mismatches = {mismatch} (over {checkedIds} units)");
            if (mismatch != 0)
            {
                Console.WriteLine("FAIL: real save id lookup mismatch count " + mismatch);
                failures++;
            }

            // 2) 全部类型的结果都要与线性扫描一致（真实存档里有 47 种类型）。
            int typeMismatch = 0;
            var saveTypes = AllTypesOf(doc);
            foreach (string type in saveTypes)
            {
                List<SiiUnit> expected = LinearByType(doc, type);
                List<SiiUnit> actual = doc.GetUnitsByType(type);
                if (expected.Count != actual.Count) { typeMismatch++; continue; }
                for (int i = 0; i < expected.Count; i++)
                {
                    if (!ReferenceEquals(expected[i], actual[i])) { typeMismatch++; break; }
                }
            }
            Console.WriteLine($"[index] real save: type mismatches = {typeMismatch} (over {saveTypes.Count} types)");
            if (typeMismatch != 0)
            {
                Console.WriteLine("FAIL: real save type lookup mismatch count " + typeMismatch);
                failures++;
            }

            // 3) 车辆所属车库：索引与逐个车库扫描的结果必须一致。
            int garageMismatch = 0;
            foreach (var vehicle in sf.GetVehicles())
            {
                string expected = LinearGarageOf(doc, vehicle.Unit.Id, "vehicles");
                if (!string.Equals(expected, vehicle.GarageId, StringComparison.Ordinal)) garageMismatch++;
            }
            foreach (var trailer in sf.GetTrailers())
            {
                string expected = LinearGarageOf(doc, trailer.Unit.Id, "trailers");
                if (!string.Equals(expected, trailer.GarageId, StringComparison.Ordinal)) garageMismatch++;
            }
            Console.WriteLine($"[index] real save: garage owner mismatches = {garageMismatch}");
            if (garageMismatch != 0)
            {
                Console.WriteLine("FAIL: real save garage owner mismatch count " + garageMismatch);
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 线性扫描车库归属的参考实现（索引改造前的行为）。
        /// </summary>
        private static string LinearGarageOf(SiiDocument doc, string unitId, string arrayName)
        {
            foreach (var garage in doc.GetUnitsByType("garage"))
            {
                foreach (var item in garage.GetArrayItems(arrayName))
                {
                    if (string.Equals(item.AsId(), unitId, StringComparison.Ordinal)) return garage.Id;
                }
            }
            return string.Empty;
        }

        // ------------------------------------------------------------------
        // 货运市场：公司筛选与货物下拉框。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验公司筛选：界面上显示的是「公司名 · 城市」，所以筛选必须同时
        /// 匹配显示名、品牌名、公司 id 与城市名，且忽略大小写。
        /// </summary>
        private static int TestCompanyFilter()
        {
            int failures = 0;

            string dir = CreateTempDir("filter");
            string path = Path.Combine(dir, "filter.sii");
            File.WriteAllText(path, FreightSample);

            var sf = new SaveFile();
            sf.Load(path);

            var freight = new FreightMarketViewModel();
            freight.LoadFrom(sf);

            if (freight.Companies.Count != 2)
            {
                Console.WriteLine("FAIL: expected 2 companies, got " + freight.Companies.Count);
                failures++;
            }

            // 显示名（界面上显示的就是它）。
            CheckFilter(failures, freight, "NBFC", 1);
            // 显示名的大小写变体。
            CheckFilter(failures, freight, "nbfc", 1);
            CheckFilter(failures, freight, "NbFc", 1);
            // 品牌名。
            CheckFilter(failures, freight, "stokes", 1);
            // 公司 id。
            CheckFilter(failures, freight, "company.volatile.nbfc.aberdeen", 1);
            CheckFilter(failures, freight, "company.volatile", 2);
            // 城市名（中文）。
            CheckFilter(failures, freight, "阿伯丁", 1);
            CheckFilter(failures, freight, "爱尔福特", 1);
            // 界面上显示的完整文字。
            CheckFilter(failures, freight, "NBFC · 阿伯丁", 1);
            // 查不到的东西。
            CheckFilter(failures, freight, "不存在的公司", 0);
            // 空筛选词：不过滤。
            CheckFilter(failures, freight, "", 2);

            // 刷新后必须保留用户选中的公司（公司列表每次都是新的包装对象，
            // 只能按 id 匹配，否则每次刷新都被重置成第一项）。
            freight.CompanyFilter = "";
            var nbfc = freight.Companies.FirstOrDefault(c => c.Id == "company.volatile.nbfc.aberdeen");
            freight.SelectedCompany = nbfc;
            freight.CompanyFilter = "nbfc";   // 筛选后仍然包含选中的公司
            bool keptOk = freight.SelectedCompany != null &&
                          freight.SelectedCompany.Id == "company.volatile.nbfc.aberdeen";
            Console.WriteLine($"[filter] selected company kept after filter change = {keptOk}");
            if (!keptOk)
            {
                Console.WriteLine("FAIL: the selected company was reset by a refresh");
                failures++;
            }

            // 选中的公司被筛掉了：退回筛选结果里的第一项。
            freight.CompanyFilter = "stokes";
            bool fallbackOk = freight.SelectedCompany != null &&
                              freight.SelectedCompany.Id == "company.volatile.stokes.erfurt";
            Console.WriteLine($"[filter] selected company falls back when filtered out = {fallbackOk}");
            if (!fallbackOk)
            {
                Console.WriteLine("FAIL: the selected company was not adjusted after filtering it out");
                failures++;
            }

            return failures;
        }

        /// <summary>设置筛选词并断言命中数量。</summary>
        private static void CheckFilter(int failures, FreightMarketViewModel vm, string filter, int expected)
        {
            vm.CompanyFilter = filter;
            int actual = vm.Companies.Count;
            Console.WriteLine($"[filter] '{filter}' -> {actual} (expect {expected})");
            if (actual != expected)
            {
                Console.WriteLine($"FAIL: filter '{filter}' matched {actual} companies, expected {expected}");
                failures++;
            }
        }

        /// <summary>
        /// 校验新建任务表单里的货物选择：下拉框与货物 token 双向同步，
        /// 刷新（改公司筛选词也会触发刷新）后必须保留用户已选的货物。
        /// </summary>
        private static int TestCargoSelection()
        {
            int failures = 0;

            string dir = CreateTempDir("cargo");
            string path = Path.Combine(dir, "cargo.sii");
            File.WriteAllText(path, FreightSample);

            var sf = new SaveFile();
            sf.Load(path);

            var freight = new FreightMarketViewModel();
            freight.LoadFrom(sf);

            // 1) 载入后下拉框与默认货物一致。
            bool defaultOk = freight.SelectedCargo != null &&
                             freight.SelectedCargo.Token == freight.NewCargo;
            Console.WriteLine($"[cargo] default selection ok = {defaultOk} (token={freight.NewCargo})");
            if (!defaultOk)
            {
                Console.WriteLine("FAIL: the cargo picker did not select the default cargo");
                failures++;
            }

            // 2) 下拉框选中项 → 货物 token。
            var gummy = freight.CargoChoices.FirstOrDefault(c => c.Token == "cargo.gummy_bears");
            if (gummy == null)
            {
                Console.WriteLine("FAIL: cargo.gummy_bears is missing from the picker");
                failures++;
            }
            else
            {
                freight.SelectedCargo = gummy;
                bool downOk = freight.NewCargo == "cargo.gummy_bears";
                Console.WriteLine($"[cargo] picker -> token: {freight.NewCargo}");
                if (!downOk)
                {
                    Console.WriteLine("FAIL: picking a cargo did not update the cargo token");
                    failures++;
                }
            }

            // 3) 刷新（改筛选词也会触发刷新）后必须保留用户的选择。
            freight.CompanyFilter = "stokes";
            bool keptOk = freight.SelectedCargo != null &&
                          freight.SelectedCargo.Token == "cargo.gummy_bears" &&
                          freight.NewCargo == "cargo.gummy_bears";
            Console.WriteLine($"[cargo] selection kept after filter change = {keptOk}");
            if (!keptOk)
            {
                Console.WriteLine("FAIL: the cargo selection was reset by a refresh");
                failures++;
            }

            freight.CompanyFilter = "";
            bool keptAfterClear = freight.SelectedCargo != null &&
                                  freight.SelectedCargo.Token == "cargo.gummy_bears";
            if (!keptAfterClear)
            {
                Console.WriteLine("FAIL: the cargo selection was reset when the filter was cleared");
                failures++;
            }

            // 4) 货物 token → 下拉框选中项（反向同步）。
            freight.NewCargo = "cargo.milk";
            bool upOk = freight.SelectedCargo != null &&
                        freight.SelectedCargo.Token == "cargo.milk";
            Console.WriteLine($"[cargo] token -> picker ok = {upOk}");
            if (!upOk)
            {
                Console.WriteLine("FAIL: setting the cargo token did not update the picker");
                failures++;
            }

            // 5) 不存在的 token：选中项清空，但不能抛异常。
            freight.NewCargo = "cargo.does_not_exist";
            bool clearedOk = freight.SelectedCargo == null;
            Console.WriteLine($"[cargo] unknown token clears the selection = {clearedOk}");
            if (!clearedOk)
            {
                Console.WriteLine("FAIL: an unknown cargo token did not clear the selection");
                failures++;
            }

            // 6) 没选货物时创建任务：必须回落到默认货物，不能写出空引用。
            freight.NewCargo = string.Empty;
            freight.SelectedCompany = freight.Companies.FirstOrDefault();
            var company = freight.SelectedCompany;
            int offersBefore = company?.JobOfferCount ?? 0;
            int jobsBefore = sf.GetFreightJobs().Count;

            freight.CreateJobCommand.Execute(null);

            var jobs = sf.GetFreightJobs();
            var created = jobs.Count > jobsBefore ? jobs[jobs.Count - 1] : null;
            bool createdOk = created != null &&
                            created.Cargo == "cargo.milk" &&
                            company != null &&
                            company.JobOfferCount == offersBefore + 1;
            Console.WriteLine($"[cargo] created job cargo = {created?.Cargo ?? "(none)"} " +
                              $"(company offers {offersBefore} -> {company?.JobOfferCount})");
            if (!createdOk)
            {
                Console.WriteLine("FAIL: creating a job without a cargo selection did not fall back to the default");
                failures++;
            }

            // 7) 用户明确指定的货物 token 必须原样写进存档。
            //    早期实现会因为它「不在下拉框目录里」就悄悄换成默认货物，
            //    于是存档里出现与用户意图不符的货（DLC 货物 cargo.halloween
            //    就曾被改成 cargo.haulie）。
            freight.NewCargo = "cargo.halloween";
            int jobsBeforeExplicit = sf.GetFreightJobs().Count;
            freight.CreateJobCommand.Execute(null);

            var jobsExplicit = sf.GetFreightJobs();
            var createdExplicit = jobsExplicit.Count > jobsBeforeExplicit
                ? jobsExplicit[jobsExplicit.Count - 1]
                : null;
            bool explicitOk = createdExplicit != null && createdExplicit.Cargo == "cargo.halloween";
            Console.WriteLine($"[cargo] explicitly chosen cargo kept = {explicitOk} " +
                              $"(cargo={createdExplicit?.Cargo ?? "(none)"})");
            if (!explicitOk)
            {
                Console.WriteLine("FAIL: the explicitly chosen cargo token was rewritten");
                failures++;
            }

            // 8) 下拉框目录必须覆盖 DLC 货物（它们在 def.scs 的显示名表里，
            //    但不在费率表里，早期版本因此选不到）。
            bool dlcInPicker = freight.CargoChoices.Any(c => c.Token == "cargo.halloween") &&
                               freight.CargoChoices.Any(c => c.Token == "cargo.halloween_2a");
            Console.WriteLine($"[cargo] DLC cargoes in the picker = {dlcInPicker} " +
                              $"(choices={freight.CargoChoices.Count})");
            if (!dlcInPicker)
            {
                Console.WriteLine("FAIL: the cargo picker is missing the DLC cargoes");
                failures++;
            }

            // 9) 下拉框的清单必须是「游戏实际在用的全部货物」：
            //    - DLC 货物（万圣节、农用机械、工程车…）必须能选到
            //    - 游戏自身从不引用的旧名（cargo_obsole.*）不能选
            //    - **没有 cargo_data 定义、但游戏在用的货物也必须能选到**
            //      （cargo.haulie 是通用货运，游戏自己的任务引用了它 183 次，
            //       只能从存档实测表里拿到 —— 少了它玩家就选不到最常见的货）
            var pickerTokens = new HashSet<string>(
                freight.CargoChoices.Select(c => c.Token), StringComparer.OrdinalIgnoreCase);
            var selectable = new HashSet<string>(
                CargoCatalogue.SelectableTokens, StringComparer.OrdinalIgnoreCase);
            bool pickerMatches = pickerTokens.Count == selectable.Count &&
                                 selectable.All(pickerTokens.Contains);
            bool noObsolete = !pickerTokens.Any(t => t.StartsWith("cargo_obsole.", StringComparison.OrdinalIgnoreCase));
            bool hasGameUsed = pickerTokens.Contains("cargo.haulie") &&
                               pickerTokens.Contains("cargo.haulie2") &&
                               pickerTokens.Contains("cargo.hw25c1") &&
                               pickerTokens.Contains("cargo.hw25c2") &&
                               pickerTokens.Contains("cargo.hw25c3") &&
                               pickerTokens.Contains("cargo.tmp_00");
            Console.WriteLine($"[cargo] picker matches selectable={pickerMatches} " +
                              $"no-obsolete={noObsolete} has-game-used={hasGameUsed} (picker={pickerTokens.Count})");
            if (!pickerMatches || !noObsolete || !hasGameUsed)
            {
                Console.WriteLine("FAIL: the cargo picker does not match the cargo the game actually uses");
                failures++;
            }

            // 10) 清单里的显示名必须两两不重复（撞名的会加 token 后缀）。
            // 与实现的分组口径保持一致（实现用 OrdinalIgnoreCase）：断言不能比实现宽松，
            // 否则将来游戏加入「仅大小写不同」的两个货物名时，断言会漏检而实现会消歧。
            var pickerNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int nameDup = 0;
            foreach (var choice in freight.CargoChoices)
            {
                string? previous;
                if (pickerNames.TryGetValue(choice.Name, out previous))
                {
                    nameDup++;
                    Console.WriteLine($"  FAIL: '{choice.Token}' and '{previous}' both show as '{choice.Name}'");
                }
                else
                {
                    pickerNames[choice.Name] = choice.Token;
                }
            }
            Console.WriteLine($"[cargo] duplicate display names in the picker = {nameDup}");
            if (nameDup != 0)
            {
                Console.WriteLine("FAIL: " + nameDup + " cargo name(s) in the picker are not distinguishable");
                failures++;
            }

            // 10) 老 token（不在下拉框里，但存档里还在用）也必须原样写进存档。
            freight.NewCargo = "cargo.haulie";
            int jobsBeforeLegacy = sf.GetFreightJobs().Count;
            freight.CreateJobCommand.Execute(null);

            var jobsLegacy = sf.GetFreightJobs();
            var createdLegacy = jobsLegacy.Count > jobsBeforeLegacy
                ? jobsLegacy[jobsLegacy.Count - 1]
                : null;
            bool legacyKept = createdLegacy != null && createdLegacy.Cargo == "cargo.haulie";
            Console.WriteLine($"[cargo] legacy cargo token kept = {legacyKept} " +
                              $"(cargo={createdLegacy?.Cargo ?? "(none)"})");
            if (!legacyKept)
            {
                Console.WriteLine("FAIL: a legacy cargo token was rewritten");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 货物显示名：存档里出现过的每一个货物 token 都必须显示得可读。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验「存档里正在用的所有货物都显示得可读」。
        /// <para>
        /// 存档是历史累积的：玩家早期版本接过的任务，<c>cargo</c> 字段仍写着
        /// 当年的 token（<c>cargo.haulie</c>、<c>cargo.cable_reel</c> …），而这些
        /// token 在 <c>def.scs</c> 的 <c>cargo_data</c> 里已经没有了。显示名必须
        /// 有三级兜底：权威表 → 本地化表（locale.scs 的 cn_* 键）→ token 可读形式。
        /// </para>
        /// </summary>
        private static int TestCargoNames()
        {
            int failures = 0;

            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[cargonames] SKIP: real save not found");
                return 0;
            }

            string dir = CreateTempDir("cargonames");
            string copy = Path.Combine(dir, "cargonames_copy.sii");
            File.Copy(RealSavePath, copy, true);   // 只操作副本

            var sf = new SaveFile();
            sf.Load(copy);

            // 收集存档里出现过的货物 token。
            var tokens = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var unit in sf.Document.GetUnitsByType("job_offer_data"))
            {
                string cargo = unit.GetReference("cargo");
                if (!string.IsNullOrEmpty(cargo) && cargo.StartsWith("cargo.", StringComparison.Ordinal))
                {
                    tokens.Add(cargo);
                }
            }
            foreach (var unit in sf.Document.GetUnitsByType("delivery_log_entry"))
            {
                var items = unit.GetArrayItems("params");
                if (items.Count <= 3) continue;
                string cargo = items[3].AsId();
                if (!string.IsNullOrEmpty(cargo) && cargo.StartsWith("cargo.", StringComparison.Ordinal))
                {
                    tokens.Add(cargo);
                }
            }

            // 游戏自己生成的任务引用过的每一个货物 token，都必须能在可选清单里
            // 找到 —— 否则用户想建一个和游戏里一样的任务却选不到那种货。
            // （cargo.haulie 这类「没有 cargo_data 定义、但游戏在用」的货物
            //   最容易漏：只用定义表做清单就会漏掉它们。）
            var selectableSet = new HashSet<string>(
                CargoCatalogue.SelectableTokens, StringComparer.OrdinalIgnoreCase);
            int notSelectable = 0;
            foreach (string token in tokens)
            {
                if (selectableSet.Contains(token)) continue;
                notSelectable++;
                Console.WriteLine($"  FAIL: '{token}' is used by the game but is not selectable");
            }
            Console.WriteLine($"[cargonames] game-used tokens not selectable = {notSelectable}");
            if (notSelectable != 0)
            {
                Console.WriteLine("FAIL: " + notSelectable + " cargo token(s) the game uses are not selectable");
                failures++;
            }

            int blank = 0;
            int withResidue = 0;
            int viaNames = 0;
            int viaLocale = 0;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string token in tokens)
            {
                string name = CargoCatalogue.DisplayName(token);
                if (string.IsNullOrWhiteSpace(name)) { blank++; continue; }

                // 撞名的货物会带 " (token)" 后缀，这是有意为之；去掉后不应再有
                // 原始 token 残留或本地化占位符。
                string bare = name;
                int bracket = name.LastIndexOf(" (", StringComparison.Ordinal);
                if (bracket > 0 && name.EndsWith(")", StringComparison.Ordinal))
                {
                    bare = name.Substring(0, bracket);
                }
                if (bare.IndexOf("cargo.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    bare.IndexOf("@@", StringComparison.Ordinal) >= 0)
                {
                    withResidue++;
                    Console.WriteLine($"  FAIL: '{token}' -> '{name}'");
                }

                // 不同 token 不能显示成同一个名字。
                string? previous;
                if (names.TryGetValue(name, out previous))
                {
                    withResidue++;
                    Console.WriteLine($"  FAIL: '{token}' and '{previous}' both show as '{name}'");
                }
                else
                {
                    names[name] = token;
                }

                if (GameNames.Lookup(GameNames.Cargo, token).Length > 0) viaNames++;
                else if (GameNames.Lookup(GameNames.LocalizedCargo, token).Length > 0) viaLocale++;
            }

            Console.WriteLine($"[cargonames] tokens in save={tokens.Count} via-names-table={viaNames} " +
                              $"via-locale={viaLocale} blank={blank} residue/collision={withResidue}");
            if (blank != 0)
            {
                Console.WriteLine("FAIL: " + blank + " cargo token(s) have no readable name");
                failures++;
            }
            if (withResidue != 0)
            {
                Console.WriteLine("FAIL: " + withResidue + " cargo name(s) are unreadable or not distinguishable");
                failures++;
            }

            // 本地化兜底表必须真的能兜住一些 cargo_data 没收的 token。
            bool localeUseful = GameNames.Lookup(GameNames.LocalizedCargo, "cargo.driller") == "Driller D-50" &&
                                GameNames.Lookup(GameNames.LocalizedCargo, "cargo.cable_reel") == "Industrial Cable Reel" &&
                                GameNames.Lookup(GameNames.LocalizedCargo, "cargo.planter") == "Planter";
            Console.WriteLine($"[cargonames] localized fallback usable = {localeUseful} " +
                              $"(table={GameNames.LocalizedCargo.Count} entries)");
            if (!localeUseful)
            {
                Console.WriteLine("FAIL: the localized cargo fallback table does not cover the known tokens");
                failures++;
            }

            // 查不到任何名字的老 token 也要显示成可读形式（首字母大写）。
            bool legacyOk = CargoCatalogue.DisplayName("cargo.haulie") == "Haulie" &&
                            CargoCatalogue.DisplayName("cargo.hw25c1") == "Hw25c1" &&
                            CargoCatalogue.DisplayName("cargo.tmp_00") == "Tmp 00";
            Console.WriteLine($"[cargonames] legacy token fallback = '{CargoCatalogue.DisplayName("cargo.haulie")}' / " +
                              $"'{CargoCatalogue.DisplayName("cargo.hw25c1")}' / " +
                              $"'{CargoCatalogue.DisplayName("cargo.tmp_00")}'");
            if (!legacyOk)
            {
                Console.WriteLine("FAIL: a legacy cargo token is not shown in a readable form");
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 校验「空引用」的统一处理。
        /// <para>
        /// 存档里的空引用存的是**字面量 <c>null</c>**（不是空串），数组头
        /// 又是整数。两者都必须当成「没有引用」，否则会把 351 个待聘司机
        /// 模板之类的占位符当成真实数据。
        /// </para>
        /// </summary>
        private static int TestNullReference()
        {
            int failures = 0;

            // 1) 扩展方法本身。
            bool helperOk =
                SiiValueExtensions.AsReferenceId(null).Length == 0 &&
                SiiValueExtensions.AsReferenceId(new ReferenceValue("null")).Length == 0 &&
                SiiValueExtensions.AsReferenceId(new IntValue(3)).Length == 0 &&
                SiiValueExtensions.AsReferenceId(new ReferenceValue("unit.1")) == "unit.1" &&
                SiiValueExtensions.NormalizeReferenceId(null).Length == 0 &&
                SiiValueExtensions.NormalizeReferenceId("null").Length == 0 &&
                SiiValueExtensions.NormalizeReferenceId("garage.calais") == "garage.calais";
            Console.WriteLine($"[nullref] helper behaviour ok = {helperOk}");
            if (!helperOk)
            {
                Console.WriteLine("FAIL: the reference-id helper does not filter empty references");
                failures++;
            }

            // 2) 带空位占位符的文档：占位符不得进入任何列表。
            string sample =
                "SiiNunit\n{\n" +
                "economy : _nameless.0000 {\n experience_points: 1000\n}\n" +
                "player : _nameless.0001 {\n" +
                " trucks: 2\n trucks[0]: unit.0\n trucks[1]: null\n" +
                " drivers: 2\n drivers[0]: null\n drivers[1]: null\n}\n" +
                "garage : garage.calais {\n" +
                " vehicles: 2\n vehicles[0]: unit.0\n vehicles[1]: null\n" +
                " drivers: 1\n drivers[0]: null\n}\n" +
                "vehicle : unit.0 {\n}\n" +
                "}\n";

            SiiDocument doc = SiiParser.Parse(sample);

            var garage = new Garage(doc.GetUnitById("garage.calais"));
            var player = Player.FromDocument(doc);

            bool garageOk = garage.Vehicles.Count == 1 && garage.Vehicles[0] == "unit.0" &&
                            garage.Drivers.Count == 0 && garage.TrailerCount == 0;
            bool playerOk = player != null &&
                            player.OwnedTrucks.Count == 1 && player.OwnedTrucks[0] == "unit.0" &&
                            player.Drivers.Count == 0;
            bool indexOk = doc.FindGarageOwner("null").Length == 0 &&
                           doc.FindGarageOwner("unit.0") == "garage.calais";
            Console.WriteLine($"[nullref] garage={garageOk} player={playerOk} index={indexOk}");
            if (!garageOk || !playerOk || !indexOk)
            {
                Console.WriteLine("FAIL: the 'null' placeholder leaked into a list");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 文档里的数量必须与代码里的实际数据一致。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验 README / ARCHITECTURE 里写着的数量与代码实际值一致。
        /// <para>
        /// 背景：这一轮真实出现过两处陈旧数字 —— README 曾写着「355 个城市」
        /// （实际 334），以及「漏掉 33 种货物」（DLC 合并把 cargo_data 从 397
        /// 扩到 489 之后，那个数字就悄悄失效了，合并后只剩个位数）。
        /// 它们的共同点是：**数字来自某次实测，在底层数据变化后就悄悄失效了**，
        /// 没人重新核对。
        /// </para>
        /// <para>
        /// 这里把文档里的关键数量与代码实际值绑定：期望值**不硬编码**，一律取自
        /// 目录本身，所以以后再合并 DLC、再改表规模，文档与断言会一起对。
        /// </para>
        /// </summary>
        private static int TestDocNumbers()
        {
            int failures = 0;

            string? readme = FindRepoFile("README.md");
            if (readme == null)
            {
                Console.WriteLine("[docnum] SKIP: 不在仓库内运行（找不到 README.md）");
                return 0;
            }
            string readmeText = File.ReadAllText(readme);

            string? arch = FindRepoFile(Path.Combine("docs", "ARCHITECTURE.md"));
            string archText = arch == null ? string.Empty : File.ReadAllText(arch);

            int selectableCount = CargoCatalogue.SelectableTokens.Count();

            var claims = new (string Label, string Text, string Pattern, int Expected)[]
            {
                ("README 城市数", readmeText, @"城市（(\d+) 个", CityCatalogue.Count),
                ("README 货物页目录", readmeText, @"与货物（(\d+) 种", selectableCount),
                ("README 货物名表", readmeText, @"cargo_data`（(\d+) 项）", GameNames.Cargo.Count),
                ("README 可选清单", readmeText, @"SelectableTokens`（(\d+) 项）", selectableCount),
                ("README 本地化兜底", readmeText, @"cn_\*` 键，(\d+) 项）", GameNames.LocalizedCargo.Count),
                ("ARCH 城市数", archText, @"（(\d+) 个中文城市）", CityCatalogue.Count),
                ("ARCH 货物数", archText, @"SelectableTokens`（(\d+) 个", selectableCount),
                ("ARCH 公司数", archText, @"（(\d+) 家货运公司）", GameNames.Company.Count),
            };

            foreach (var claim in claims)
            {
                var match = Regex.Match(claim.Text, claim.Pattern);
                if (!match.Success)
                {
                    Console.WriteLine($"  FAIL: {claim.Label} —— 文档里找不到匹配「{claim.Pattern}」的数量表述");
                    failures++;
                    continue;
                }

                int stated = int.Parse(match.Groups[1].Value);
                bool ok = stated == claim.Expected;
                Console.WriteLine($"[docnum] {claim.Label}: 文档={stated} 实际={claim.Expected} {(ok ? "✓" : "✗")}");
                if (!ok)
                {
                    Console.WriteLine("FAIL: " + claim.Label + " 与代码实际值不一致");
                    failures++;
                }
            }

            return failures;
        }

        /// <summary>
        /// 从测试程序所在目录向上查找仓库里的某个文件；找不到返回 null。
        /// </summary>
        private static string? FindRepoFile(string relativePath)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, relativePath);
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // WPF：菜单里的保存项必须与工具栏一致。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验菜单里的「保存 / 另存为…」与工具栏按钮的可用状态一致。
        /// <para>
        /// 这一项此前**只有 QA 的运行时探针覆盖过，仓库测试里一次都没有** ——
        /// 也就是说谁把这两个菜单项的 <c>IsEnabled="{Binding HasLoadedSave}"</c>
        /// 弄掉了，仓库测试仍然是全绿的。
        /// </para>
        /// <para>
        /// WPF 的三个坑（QA 实测踩出来的）：
        /// ① <c>Application</c> 全进程只能有一个实例；
        /// ② 窗口必须在 **STA 线程**上创建；
        /// ③ 必须先调 <c>App.InitializeComponent()</c>，否则 MainWindow.xaml 里的
        /// <c>StaticResource</c> 找不到，构造直接抛异常。
        /// </para>
        /// </summary>
        private static int TestUiMenuEnable()
        {
            int failures = 0;

            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[uimenu] SKIP: real save not found");
                return 0;
            }

            string dir = CreateTempDir("uimenu");
            string copy = Path.Combine(dir, "uimenu_copy.sii");
            File.Copy(RealSavePath, copy, true);   // 只操作副本

            int inner = 0;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    inner = RunUiMenuCheck(copy);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL: WPF 窗口测试抛异常：" + ex.GetType().Name + ": " + ex.Message);
                    inner = 1;
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();

            return failures + inner;
        }

        /// <summary>在 STA 线程上执行的 WPF 断言主体。</summary>
        private static int RunUiMenuCheck(string savePath)
        {
            int failures = 0;

            // 坑 ①：Application 全进程只能有一个实例；坑 ③：必须先 InitializeComponent()。
            if (System.Windows.Application.Current == null)
            {
                var app = new App();
                app.InitializeComponent();
            }

            var window = new MainWindow();

            // MainWindow 的构造函数是「先 InitializeComponent()、再赋 DataContext」，
            // WPF 会把「DataContext 变了」的绑定刷新排到 Dispatcher 队列里，
            // 所以这里要 Pump 一下才能读到绑定生效后的 IsEnabled。
            PumpDispatcher();

            // x:Name 生成的字段是 internal，用反射取。
            var miSave = GetUiElement(window, "MiSave");
            var miSaveAs = GetUiElement(window, "MiSaveAs");
            var btnSave = GetUiElement(window, "BtnSave");
            var btnSaveAs = GetUiElement(window, "BtnSaveAs");
            if (miSave == null || miSaveAs == null || btnSave == null || btnSaveAs == null)
            {
                Console.WriteLine("FAIL: 找不到菜单/工具栏控件（MiSave / MiSaveAs / BtnSave / BtnSaveAs）");
                return 1;
            }

            // 未加载存档 → 四个控件都应禁用。
            bool disabled = !miSave.IsEnabled && !miSaveAs.IsEnabled &&
                            !btnSave.IsEnabled && !btnSaveAs.IsEnabled;
            Console.WriteLine($"[uimenu] 未加载存档时四个控件都禁用 = {disabled}");
            if (!disabled)
            {
                Console.WriteLine("FAIL: 未加载存档时菜单/工具栏的保存项没有禁用");
                failures++;
            }

            // 载入存档 → 四个控件都应可用，且菜单与工具栏状态一致。
            window.VM.LoadFile(savePath);
            PumpDispatcher();

            bool enabled = miSave.IsEnabled && miSaveAs.IsEnabled &&
                           btnSave.IsEnabled && btnSaveAs.IsEnabled;
            bool consistent = miSave.IsEnabled == btnSave.IsEnabled &&
                              miSaveAs.IsEnabled == btnSaveAs.IsEnabled;
            Console.WriteLine($"[uimenu] 加载后四个控件都可用 = {enabled}，菜单与工具栏一致 = {consistent}");
            if (!enabled || !consistent)
            {
                Console.WriteLine("FAIL: 加载存档后菜单/工具栏的保存项没有同步启用");
                failures++;
            }

            // 工具栏上的「存档格式标记」必须真的在界面上（绑到 VM 的 SaveFormatText），
            // 且与 VM 的 SaveFormatText 一致 —— 格式标记必须真的出现在界面上。
            var marker = GetUiElement(window, "TbxSaveFormat");
            string? markerText = marker?.GetType().GetProperty("Text")?.GetValue(marker) as string;
            bool markerOk = marker != null &&
                            !string.IsNullOrEmpty(markerText) &&
                            markerText == window.VM.SaveFormatText;
            Console.WriteLine($"[uimenu] 格式标记在界面上 = {markerOk}  ('{window.VM.SaveFormatText}')");
            if (!markerOk)
            {
                Console.WriteLine("FAIL: 工具栏上没有显示存档格式标记");
                failures++;
            }

            return failures;
        }

        /// <summary>取窗口里 x:Name 命名的控件（字段是 internal，只能反射）。</summary>
        private static System.Windows.UIElement? GetUiElement(object window, string name)
        {
            var field = window.GetType().GetField(
                name,
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public);
            return field?.GetValue(window) as System.Windows.UIElement;
        }

        /// <summary>把 Dispatcher 队列里排队的更新跑完（绑定刷新可能排队）。</summary>
        private static void PumpDispatcher()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        // ------------------------------------------------------------------
        // 源码里不得出现指向真实存档目录的硬编码路径。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验仓库源码里没有指向**真实存档目录**的硬编码路径。
        /// <para>
        /// 背景：本工具保存时写出的是**明文** SII，而原始加密存档不可再生（HMAC 密钥
        /// 未公开）—— 一旦有程序往真实存档上写了哪怕一把，用户的加密原档就被明文顶替了。
        /// 而**即使程序本身不调用保存，只要它加载了真实存档并渲染界面，就存在触发写入的
        /// 路径**：不能依赖「我知道它不会写」。真实存档目录里已有的明文存档样本
        /// <c>game_backup.sii</c> 说明这套存档历史上被以明文形式覆盖过，
        /// 自动化程序误用真实存档是**真实存在的口子**（离屏渲染 / 截图工具
        /// 最容易踩）。所以这条约束要由机器保证，而不是靠自觉。
        /// </para>
        /// <para>
        /// 两条检查：
        /// ① 源码（src/ tests/ tools/，<b>排除注释</b>）里不得出现「盘符绝对路径 +
        /// 真实存档目录特征」的组合；唯一豁免是测试项目里那处**只读基准**常量
        /// <c>RealSavePath</c> 的声明行（它只被复制，从不写入）。
        /// ② 测试项目里 <c>RealSavePath</c> 的**用法**必须只读（存在性检查 / 复制 /
        /// 读取），任何写操作都会被抓出来。
        /// </para>
        /// <para>
        /// ⚠️ **这条规则有意「偏严」，请不要把它「优化」掉**（QA 用 14 个注入用例
        /// 评估过，13 个符合预期）：只要一行里出现「盘符绝对路径 + 真实存档目录特征」
        /// 就判红，**哪怕路径只到 <c>profiles</c> 目录、没有存档文件名**。
        /// 这是刻意的 fail-safe 取舍 —— <b>宁可误伤不可漏过</b>：误伤的代价只是
        /// 某人改一行路径，而漏过的代价是用户的加密原档被顶替。
        /// 而且「只指向目录」的形态风险本来就接近完整路径（再加
        /// <c>\xxx\save\1\game.sii</c> 就是完整路径）；若改成「必须出现 .sii 才判红」，
        /// 反而会漏掉这一类。
        /// </para>
        /// </summary>
        private static int TestNoRealSavePath()
        {
            int failures = 0;

            string? root = FindRepoRoot();
            if (root == null)
            {
                Console.WriteLine("[nosavepath] SKIP: 不在仓库内运行（找不到 .sln）");
                return 0;
            }

            // 真实存档目录的特征：盘符绝对路径 + 「Euro Truck Simulator」或「profiles」。
            var drivePath = new System.Text.RegularExpressions.Regex(@"[A-Za-z]:[\\/]");
            var markers = new[] { "Euro Truck Simulator", "profiles" };
            // 只读基准常量的标识符（用词边界，避免匹配到 TestNoRealSavePath 这类名字）。
            var baselineId = new System.Text.RegularExpressions.Regex(
                @"(?<![A-Za-z0-9_])RealSavePath(?![A-Za-z0-9_])");
            // 任何写操作 API：出现在基准路径附近就是危险用法。
            var writeApis = new[]
            {
                "File.WriteAllText", "File.WriteAllBytes", "File.WriteAllLines",
                "File.Delete", "File.Move", "File.Create", "File.Replace",
                "new FileStream", "new StreamWriter",
            };

            foreach (string dir in new[] { "src", "tests", "tools" })
            {
                string full = Path.Combine(root, dir);
                if (!Directory.Exists(full)) continue;

                foreach (string file in Directory.GetFiles(full, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext != ".cs" && ext != ".py") continue;
                    if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                        file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;

                    bool isPython = ext == ".py";
                    bool inBlockComment = false;
                    int lineNo = 0;
                    foreach (string raw in File.ReadAllLines(file))
                    {
                        lineNo++;
                        string code = StripComments(raw, isPython, ref inBlockComment);
                        if (code.Length == 0) continue;

                        // ① 硬编码真实存档路径（只读基准常量的声明行除外）。
                        if (drivePath.IsMatch(code) &&
                            markers.Any(m => code.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            bool isBaselineDeclaration =
                                baselineId.IsMatch(code) && code.Contains("=");
                            if (!isBaselineDeclaration)
                            {
                                Console.WriteLine($"  FAIL: {Path.GetRelativePath(root, file)}:{lineNo} 硬编码了真实存档路径");
                                Console.WriteLine($"        {raw.Trim()}");
                                failures++;
                            }
                        }

                        // ② 只读基准只能被只读使用。
                        if (baselineId.IsMatch(code) &&
                            writeApis.Any(w => code.Contains(w, StringComparison.Ordinal)))
                        {
                            Console.WriteLine($"  FAIL: {Path.GetRelativePath(root, file)}:{lineNo} 对真实存档做了写操作");
                            Console.WriteLine($"        {raw.Trim()}");
                            failures++;
                        }
                    }
                }
            }

            Console.WriteLine($"[nosavepath] 源码里没有指向真实存档目录的硬编码路径 = {failures == 0}");
            return failures;
        }

        /// <summary>
        /// 去掉一行里的注释（字符串字面量里的 // 与 # 不算注释）。
        /// </summary>
        private static string StripComments(string line, bool isPython, ref bool inBlockComment)
        {
            var builder = new System.Text.StringBuilder();
            bool inString = false;
            bool inChar = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];

                if (inBlockComment)
                {
                    if (c == '*' && i + 1 < line.Length && line[i + 1] == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }
                    continue;
                }

                if (inString)
                {
                    builder.Append(c);
                    if (c == '\\' && i + 1 < line.Length) { builder.Append(line[++i]); continue; }
                    if (c == '"') inString = false;
                    continue;
                }
                if (inChar)
                {
                    builder.Append(c);
                    if (c == '\\' && i + 1 < line.Length) { builder.Append(line[++i]); continue; }
                    if (c == '\'') inChar = false;
                    continue;
                }

                if (c == '"') { inString = true; builder.Append(c); continue; }
                if (!isPython && c == '\'') { inChar = true; builder.Append(c); continue; }

                if (isPython && c == '#')
                {
                    break;   // 行注释
                }
                if (!isPython && c == '/' && i + 1 < line.Length)
                {
                    if (line[i + 1] == '/') break;                    // 行注释
                    if (line[i + 1] == '*') { inBlockComment = true; i++; continue; }
                }

                builder.Append(c);
            }

            return builder.ToString();
        }

        /// <summary>找到仓库根目录（含 .sln 的那一层）；找不到返回 null。</summary>
        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.GetFiles(dir.FullName, "*.sln").Length > 0) return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        /// <summary>
        /// 校验货物显示名的查表、跨源消歧与回退。
        /// <para>
        /// ① **跨组同名**：同一个显示名分别出现在权威表（<c>GameNames.Cargo</c>）
        /// 与本地化兜底表（<c>GameNames.LocalizedCargo</c>）时，两边都要查得到，
        /// 并且必须被消歧成两个不同的名字。
        /// ② **尾段区分**：像 <c>cargo.concr_beams</c> / <c>cargo.concr_beams2</c>
        /// 这种尾段不同的两个货物，加后缀后不再相同。
        /// ③ **大小写不敏感**：查表用 <c>OrdinalIgnoreCase</c>，大小写变体也要命中。
        /// ④ **目录外 token**：不在任何表里的 token 回退成可读形式，且不带
        /// <c>cargo.</c> 前缀残留、不含 <c>@@</c> 占位符。
        /// ⑤ **可选清单两两不重复**：清单里每个 token 的显示名都不重复。
        /// </para>
        /// </summary>
        private static int TestDisplayName()
        {
            int failures = 0;

            // ① 跨组同名：cargo.concr_beams 只在本地化表里（cn_concr_beams），
            //    cargo.concr_beams2 在权威表里 —— 两者基础名都是 "Concrete Beams"。
            string fromLocalized = GameNames.Lookup(GameNames.LocalizedCargo, "cargo.concr_beams");
            string fromNames = GameNames.Lookup(GameNames.Cargo, "cargo.concr_beams2");
            bool sameBase = fromLocalized.Length > 0 && fromLocalized == fromNames;
            string nameA = CargoCatalogue.DisplayName("cargo.concr_beams");
            string nameB = CargoCatalogue.DisplayName("cargo.concr_beams2");
            bool crossOk = sameBase && nameA != nameB && nameA.Length > 0 && nameB.Length > 0;
            Console.WriteLine($"[displayname] 跨源同名消歧 = {crossOk}  ('{nameA}' vs '{nameB}')");
            if (!crossOk)
            {
                Console.WriteLine("FAIL: 同一显示名跨两个来源时没有被正确消歧");
                failures++;
            }

            // ② 尾段区分：加后缀后两个名字必须不同，且都保留了基础名。
            bool tailOk = nameA.StartsWith(fromLocalized, StringComparison.Ordinal) &&
                          nameB.StartsWith(fromNames, StringComparison.Ordinal) &&
                          nameA.Contains("cargo.concr_beams") &&
                          nameB.Contains("cargo.concr_beams2") &&
                          nameA != nameB;
            Console.WriteLine($"[displayname] 尾段区分 = {tailOk}");
            if (!tailOk)
            {
                Console.WriteLine("FAIL: 尾段不同的两个货物没有分别加后缀");
                failures++;
            }

            // ③ 大小写不敏感：大小写变体要命中同一张表、得到同一个名字。
            string upper = CargoCatalogue.DisplayName("CARGO.GUMMY_BEARS");
            bool caseOk = upper == "Gummy Bears";
            // 目录外 token 的回退形式沿用 token 自身的大小写（HW25C1 这类代号不该被
            // 改成 Hw25c1），所以这里只要求「非空 + 不带前缀残留」。
            string upperFallback = CargoCatalogue.DisplayName("CARGO.NOT_IN_ANY_TABLE");
            bool caseFallbackOk = !string.IsNullOrWhiteSpace(upperFallback) &&
                                 upperFallback.IndexOf("cargo.", StringComparison.OrdinalIgnoreCase) < 0;
            Console.WriteLine($"[displayname] 大小写不敏感 = {caseOk && caseFallbackOk}  ('{upper}')");
            if (!caseOk || !caseFallbackOk)
            {
                Console.WriteLine("FAIL: 显示名查表对大小写变体不一致");
                failures++;
            }

            // ④ 目录外 token：回退成可读形式，不带前缀残留、不含占位符。
            string outside = CargoCatalogue.DisplayName("cargo.some_unknown_cargo");
            bool outsideOk = !string.IsNullOrWhiteSpace(outside) &&
                             outside.IndexOf("cargo.", StringComparison.OrdinalIgnoreCase) < 0 &&
                             outside.IndexOf("@@", StringComparison.Ordinal) < 0;
            Console.WriteLine($"[displayname] 目录外 token 回退 = '{outside}'  ({outsideOk})");
            if (!outsideOk)
            {
                Console.WriteLine("FAIL: 目录外 token 的回退显示名不可读");
                failures++;
            }

            // ④b 带首尾空格的 token：显示名不能带空格（QA 第 3 轮发现）。
            string padded = CargoCatalogue.DisplayName("  Qa Probe Neither  ");
            string paddedCargo = CargoCatalogue.DisplayName("  cargo.gummy_bears  ");
            bool trimOk = padded.Length > 0 && padded.Trim() == padded &&
                          paddedCargo.Trim() == paddedCargo && paddedCargo == "Gummy Bears";
            Console.WriteLine($"[displayname] 首尾空格被裁掉 = {trimOk}  ('{padded}' / '{paddedCargo}')");
            if (!trimOk)
            {
                Console.WriteLine("FAIL: 带首尾空格的 token 产生了带空格的显示名");
                failures++;
            }

            // ⑤ 可选清单两两不重复。
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int dup = 0;
            int blank = 0;
            foreach (string token in CargoCatalogue.SelectableTokens)
            {
                string name = CargoCatalogue.DisplayName(token);
                if (string.IsNullOrWhiteSpace(name)) { blank++; continue; }
                string? previous;
                if (names.TryGetValue(name, out previous))
                {
                    dup++;
                    Console.WriteLine($"  FAIL: '{token}' and '{previous}' both show as '{name}'");
                }
                else
                {
                    names[name] = token;
                }
            }
            Console.WriteLine($"[displayname] 可选清单显示名重复 = {dup}，空白 = {blank}");
            if (dup != 0 || blank != 0)
            {
                Console.WriteLine("FAIL: 可选清单的显示名有重复或空白");
                failures++;
            }

            return failures;
        }

        /// <summary>文档里出现过的全部单元类型（去重、按字典序）。</summary>
        private static List<string> AllTypesOf(SiiDocument doc)
        {
            var types = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (seen.Add(unit.Type)) types.Add(unit.Type);
            }
            types.Sort(StringComparer.Ordinal);
            return types;
        }

        // ------------------------------------------------------------------
        // 存档格式标记：保存前就要让用户知道「会转为明文 SII」。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验工具栏上的**存档格式标记**在两种状态下都正确。
        /// <para>
        /// 本工具保存时统一写明文 SII，而游戏原生的加密容器（ScsC）**无法再变回**
        /// （HMAC 密钥未公开）。原文件会自动备份，所以是可逆的 —— 但用户在点保存
        /// 之前必须知道这件事。标记就放在工具栏路径旁（不是模态对话框）。
        /// </para>
        /// <para>
        /// 两种状态：
        /// ① 加密档 → 「存档格式：加密 ScsC（保存后转明文 SII）」，悬停说明要讲清写回明文与备份；
        /// ② 明文档 → 「存档格式：明文 SII（保存后）」。
        /// </para>
        /// </summary>
        private static int TestSaveFormatMarker()
        {
            int failures = 0;

            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[saveformat] SKIP: real save not found");
                return 0;
            }

            string dir = CreateTempDir("saveformat");
            string encrypted = Path.Combine(dir, "encrypted_copy.sii");
            File.Copy(RealSavePath, encrypted, true);   // 只操作副本（真实存档是加密容器）

            string plain = Path.Combine(dir, "plain_copy.sii");
            File.WriteAllText(plain, FreightSample);

            var vm = new MainViewModel();

            // ① 加密档：标记必须说明「保存后转明文 SII」，并提示会自动备份（含"明文"与"备份"）。
            vm.LoadFile(encrypted);
            string encryptedText = vm.SaveFormatText;
            string encryptedTip = vm.SaveFormatTip;
            bool encryptedOk = encryptedText == "存档格式：加密 ScsC（保存后转明文 SII）" &&
                               encryptedTip.Contains("明文") &&
                               encryptedTip.Contains("备份");
            Console.WriteLine($"[saveformat] 加密档标记 = '{encryptedText}'  ({encryptedOk})");
            if (!encryptedOk)
            {
                Console.WriteLine("FAIL: 加密档的格式标记没有正确提示「保存写回明文 SII（并备份）」");
                failures++;
            }

            // ② 明文档：显示「明文 SII」。
            vm.LoadFile(plain);
            string plainText = vm.SaveFormatText;
            bool plainOk = plainText == "存档格式：明文 SII";
            Console.WriteLine($"[saveformat] 明文档标记 = '{plainText}'  ({plainOk})");
            if (!plainOk)
            {
                Console.WriteLine("FAIL: 明文 SII 存档的格式标记不正确");
                failures++;
            }

            return failures;
        }

        /// <summary>
        /// 货运市场测试用的最小存档：两家公司、两条任务。
        /// </summary>
        private const string FreightSample =
            "SiiNunit\n{\n" +
            "economy : _nameless.0000 {\n experience_points: 1000\n}\n" +
            "company : company.volatile.nbfc.aberdeen {\n" +
            " permanent_data: company.permanent.nbfc\n" +
            " job_offer: 1\n job_offer[0]: _nameless.job1\n discovered: true\n}\n" +
            "company : company.volatile.stokes.erfurt {\n" +
            " permanent_data: company.permanent.stokes\n" +
            " job_offer: 1\n job_offer[0]: _nameless.job2\n discovered: true\n}\n" +
            "job_offer_data : _nameless.job1 {\n" +
            " target: \"nbfc.aberdeen\"\n cargo: cargo.haulie\n company_truck: scania_s_2024e\n" +
            " urgency: 0\n units_count: 1\n fill_ratio: 1\n shortest_distance_km: 100\n}\n" +
            "job_offer_data : _nameless.job2 {\n" +
            " target: \"stokes.erfurt\"\n cargo: cargo.gummy_bears\n company_truck: daf_xg\n" +
            " urgency: 0\n units_count: 1\n fill_ratio: 1\n shortest_distance_km: 200\n}\n" +
            "}\n";

        // ------------------------------------------------------------------
        // 挂车型号：缺少 trailer_def 单元时的降级显示。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验挂车「型号」的降级链：
        /// 有 trailer_def 单元 → 用它的 source_name；没有（DLC 挂车必然如此）
        /// → 用挂车定义本身拼一个可读名称；两样都没有 → 至少显示定义原值，
        /// 绝不能留下空白。
        /// </summary>
        private static int TestTrailerModelName()
        {
            int failures = 0;

            string sample =
                "SiiNunit\n{\n" +
                "trailer_def : _nameless.def1 {\n" +
                " source_name: trailer_def.scs.gooseneck.singl_3e_40.container\n}\n" +
                "trailer : _nameless.t1 {\n trailer_definition: _nameless.def1\n}\n" +
                "trailer : _nameless.t2 {\n trailer_definition: trailer_def.halloween_1.scs_dryhal26\n}\n" +
                "trailer : _nameless.t3 {\n trailer_definition: _nameless.missing\n}\n" +
                "trailer : _nameless.t4 {\n trailer_definition: null\n}\n" +
                "trailer : _nameless.t5 {\n}\n" +
                "}\n";

            SiiDocument doc = SiiParser.Parse(sample);

            // 1) 有 trailer_def 单元：走 source_name。
            var withDef = new Trailer(doc.GetUnitById("_nameless.t1"), doc);
            bool withDefOk = withDef.ModelName == "Gooseneck Container";
            Console.WriteLine($"[trailer] with trailer_def unit -> '{withDef.ModelName}' (expect Gooseneck Container)");
            if (!withDefOk)
            {
                Console.WriteLine("FAIL: trailer model name from source_name is wrong: " + withDef.ModelName);
                failures++;
            }

            // 2) DLC 挂车：存档里没有 trailer_def 单元，必须降级成可读名称。
            //    断言「非空」+「含可读片段」+「不是原始 token」，任何一种降级
            //    链被改断都会立刻失败。
            var dlc = new Trailer(doc.GetUnitById("_nameless.t2"), doc);
            bool dlcOk = dlc.ModelName == "Halloween 1 Scs Dryhal26";
            bool dlcReadable = !string.IsNullOrWhiteSpace(dlc.ModelName) &&
                               dlc.ModelName.IndexOf("Halloween", StringComparison.OrdinalIgnoreCase) >= 0 &&
                               dlc.ModelName.IndexOf('_') < 0;
            Console.WriteLine($"[trailer] DLC trailer -> '{dlc.ModelName}' (expect Halloween 1 Scs Dryhal26)");
            if (!dlcOk || !dlcReadable)
            {
                Console.WriteLine("FAIL: DLC trailer model name fallback is wrong: " + dlc.ModelName);
                failures++;
            }

            // 2b) 用一个「引用了不存在的 trailer_def 单元」的挂车单元单独验证：
            //     这是 DLC 挂车在存档里的真实形态，必须得到可读名称而不是空串。
            var dlcUnit = new SiiUnit("trailer", "_nameless.dlc");
            dlcUnit.SetScalar("trailer_definition", "trailer_def.halloween_1.scs_dryhal26");
            var dlcOnly = new Trailer(dlcUnit, doc);
            bool dlcOnlyOk = !string.IsNullOrWhiteSpace(dlcOnly.ModelName) &&
                             dlcOnly.ModelName.IndexOf("Halloween", StringComparison.OrdinalIgnoreCase) >= 0 &&
                             dlcOnly.SourceName.Length == 0;   // SourceName 语义不变：空就是空
            Console.WriteLine($"[trailer] missing trailer_def unit -> '{dlcOnly.ModelName}' " +
                              $"(source='{dlcOnly.SourceName}')");
            if (!dlcOnlyOk)
            {
                Console.WriteLine("FAIL: a trailer referencing a missing trailer_def unit has no readable model name");
                failures++;
            }

            // 3) 悬空引用：至少显示定义原值，不能是空串。
            var dangling = new Trailer(doc.GetUnitById("_nameless.t3"), doc);
            bool danglingOk = !string.IsNullOrEmpty(dangling.ModelName) &&
                              dangling.ModelName == dangling.Definition;
            Console.WriteLine($"[trailer] dangling reference -> '{dangling.ModelName}' (expect the raw definition)");
            if (!danglingOk)
            {
                Console.WriteLine("FAIL: a dangling trailer reference produced an empty model name");
                failures++;
            }

            // 4) 连定义都没有：至少给出单元 id，绝不留空白。
            var noDefinition = new Trailer(doc.GetUnitById("_nameless.t4"), doc);
            var noAttribute = new Trailer(doc.GetUnitById("_nameless.t5"), doc);
            bool noDefinitionOk = noDefinition.Definition == string.Empty &&
                                  noDefinition.ModelName == "_nameless.t4" &&
                                  noAttribute.ModelName == "_nameless.t5";
            Console.WriteLine($"[trailer] without definition -> '{noDefinition.ModelName}' / " +
                              $"'{noAttribute.ModelName}' (expect the unit ids)");
            if (!noDefinitionOk)
            {
                Console.WriteLine("FAIL: a trailer without a definition produced an empty model name");
                failures++;
            }

            // 5) 真实存档：每一辆挂车的型号都必须有内容。
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[trailer] SKIP: real save not found");
                return failures;
            }

            string dir = CreateTempDir("trailer");
            string copy = Path.Combine(dir, "trailer_copy.sii");
            File.Copy(RealSavePath, copy, true);   // 只操作副本

            var sf = new SaveFile();
            sf.Load(copy);

            int blank = 0;
            int fallback = 0;
            int rawToken = 0;
            foreach (var trailer in sf.GetTrailers())
            {
                if (string.IsNullOrEmpty(trailer.ModelName)) blank++;
                if (string.IsNullOrEmpty(trailer.SourceName)) fallback++;

                // 型号必须是整理过的可读名称，不能直接把原始 token 甩给用户。
                if (trailer.ModelName.IndexOf('_') >= 0 || trailer.ModelName.IndexOf('.') >= 0) rawToken++;
            }

            Console.WriteLine($"[trailer] real save: trailers={sf.GetTrailers().Count} blank={blank} " +
                              $"without-trailer_def={fallback} raw-token={rawToken}");
            if (rawToken != 0)
            {
                Console.WriteLine("FAIL: " + rawToken + " trailer(s) still show a raw token instead of a readable name");
                failures++;
            }
            if (blank != 0)
            {
                Console.WriteLine("FAIL: " + blank + " trailer(s) still show an empty model name");
                failures++;
            }

            // 存档里没有 trailer_def 单元的挂车（DLC 挂车）必须走降级路径。
            if (fallback == 0)
            {
                Console.WriteLine("FAIL: the real save should contain a DLC trailer without trailer_def unit");
                failures++;
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // 内置游戏数据：城市与货物必须来自权威数据源。
        // ------------------------------------------------------------------

        /// <summary>
        /// 校验内置游戏数据：
        /// 城市来自 <see cref="CityCatalogue"/>（中文名、覆盖全部城市），
        /// 货物来自 <see cref="CargoCatalogue.Tokens"/>（显示名表 + 费率表 +
        /// 实测费率表合并出的真实游戏 token），返回的都是副本。
        /// </summary>
        private static int TestBuiltInGameData()
        {
            int failures = 0;
            var data = new BuiltInGameData();

            // 1) 城市：数量与目录一致，名称是中文。
            var cities = data.Cities();
            bool cityCountOk = cities.Count == CityCatalogue.Count && cities.Count > 300;
            var london = cities.FirstOrDefault(c => c.Token == "london");
            bool cityNameOk = london != null && london.Name == "伦敦";
            Console.WriteLine($"[gamedata] cities={cities.Count} (catalogue {CityCatalogue.Count}) " +
                              $"london='{london?.Name ?? "(null)"}'");
            if (!cityCountOk)
            {
                Console.WriteLine("FAIL: the built-in city list does not match the city catalogue");
                failures++;
            }
            if (!cityNameOk)
            {
                Console.WriteLine("FAIL: the built-in city list is not using the Chinese names");
                failures++;
            }

            // 2) 返回的必须是副本：改它不能污染全局目录。
            //    City 本身是不可变的，所以共享元素也不会被改坏。
            cities.Clear();
            bool copyOk = CityCatalogue.Cities().Count == CityCatalogue.Count &&
                          data.Cities().Count == CityCatalogue.Count;
            if (!copyOk)
            {
                Console.WriteLine("FAIL: the built-in city list exposes the catalogue's internal list");
                failures++;
            }

            // 5) 货物目录：必须是真实 token，旧的虚构 token（oil / milk …）必须消失。
            var cargoes = data.Cargoes();
            var selectableCount = CargoCatalogue.SelectableTokens.Count();
            var gummy = cargoes.FirstOrDefault(c => c.Token == "cargo.gummy_bears");
            bool cargoCountOk = cargoes.Count == selectableCount && cargoes.Count > 300;
            bool cargoTokenOk = gummy != null && gummy.Name == "Gummy Bears";
            bool noFakeOk = !cargoes.Any(c => c.Token == "oil" || c.Token == "milk" ||
                                              c.Token == "furniture" || c.Token == "machinery");
            bool allRealOk = cargoes.All(c =>
                c.Token.StartsWith("cargo.", StringComparison.Ordinal) ||
                c.Token.StartsWith("cargo_obsole.", StringComparison.Ordinal));
            Console.WriteLine($"[gamedata] cargoes={cargoes.Count} (selectable {selectableCount}, " +
                              $"names table {GameNames.Cargo.Count}) gummy='{gummy?.Name ?? "(null)"}'");
            if (!cargoCountOk)
            {
                Console.WriteLine("FAIL: the built-in cargo list does not match the extracted cargo table");
                failures++;
            }
            if (!cargoTokenOk)
            {
                Console.WriteLine("FAIL: the built-in cargo list does not use the real game tokens");
                failures++;
            }
            if (!noFakeOk)
            {
                Console.WriteLine("FAIL: the built-in cargo list still contains the fictional tokens");
                failures++;
            }
            if (!allRealOk)
            {
                Console.WriteLine("FAIL: the built-in cargo list contains tokens the game does not know");
                failures++;
            }

            // 4) 货运公司：来自公司显示名表。
            var companies = data.Companies();
            bool companyOk = companies.Count > 100 &&
                             companies.Any(c => c.Token == "company.permanent.nbfc" && c.Name == "NBFC");
            Console.WriteLine($"[gamedata] companies={companies.Count}");
            if (!companyOk)
            {
                Console.WriteLine("FAIL: the built-in company list does not use the extracted company names");
                failures++;
            }

            // 5) 「货物」页的 ViewModel：数据已装载，筛选可用。
            var vm = new CargoViewModel();
            bool vmOk = vm.Cities.Count == CityCatalogue.Count &&
                        vm.Cargos.Count == selectableCount;
            if (!vmOk)
            {
                Console.WriteLine("FAIL: the cargo view model did not load the catalogues");
                failures++;
            }

            vm.CityFilter = "伦敦";
            bool cityFilterOk = vm.Cities.Count == 1 && vm.Cities[0].Token == "london";
            vm.CityFilter = "";
            vm.CargoFilter = "Gummy";
            bool cargoFilterOk = vm.Cargos.Count == 1 && vm.Cargos[0].Token == "cargo.gummy_bears";
            vm.CargoFilter = "cargo.gummy";
            bool tokenFilterOk = vm.Cargos.Count >= 1 &&
                                 vm.Cargos.All(c => c.Token.IndexOf("cargo.gummy", StringComparison.OrdinalIgnoreCase) >= 0);
            vm.CargoFilter = "";
            Console.WriteLine($"[gamedata] filters: city={cityFilterOk} cargo={cargoFilterOk} token={tokenFilterOk}");
            if (!cityFilterOk || !cargoFilterOk || !tokenFilterOk)
            {
                Console.WriteLine("FAIL: the cargo view model filters do not work");
                failures++;
            }

            // 6) 已访问城市显示中文名 + token。
            if (File.Exists(RealSavePath))
            {
                string dir = CreateTempDir("gamedata");
                string copy = Path.Combine(dir, "gamedata_copy.sii");
                File.Copy(RealSavePath, copy, true);   // 只操作副本

                var sf = new SaveFile();
                sf.Load(copy);
                vm.LoadFrom(sf);

                bool visitedOk = vm.VisitedCities.Count > 0 &&
                                 vm.VisitedCities.All(v => v.Contains("(") && v.Contains(")"));
                Console.WriteLine($"[gamedata] visited cities={vm.VisitedCities.Count} " +
                                  $"sample='{vm.VisitedCities.FirstOrDefault() ?? "(none)"}'");
                if (!visitedOk)
                {
                    Console.WriteLine("FAIL: visited cities are not shown with their readable name");
                    failures++;
                }
            }

            return failures;
        }

        // ------------------------------------------------------------------
        // [slotpick] v0.0.17：默认槽智能选择 / 游戏日志 / 进程检测 /
        // 元数据守卫 / 浮点写入防御（永不输出十进制小数）。
        // ------------------------------------------------------------------

        /// <summary>
        /// 只把「数字.数字」形态的十进制小数判为命中；token 里的点
        /// （<c>_nameless.0001</c> / <c>cargo.haulie</c>）不算小数。
        /// </summary>
        private static bool SlotPickHasDecimalFraction(string text)
        {
            return Regex.IsMatch(text ?? string.Empty, @"(?<![\w.])\d+\.\d+(?![\w.])");
        }

        /// <summary>[slotpick] 综合测试组；返回本组失败数。</summary>
        private static int TestSlotPick()
        {
            int failures = 0;

            // ---- 1) PickDefaultSlot 四级优先级 ----
            var t0 = new DateTime(2026, 11, 10, 8, 0, 0);
            var t1 = new DateTime(2026, 11, 11, 8, 0, 0);
            var t2 = new DateTime(2026, 11, 14, 20, 22, 0);

            // 合成槽位集合：1 / autosave / quicksave / autosave_drive_9。
            // 无标记、无 mtime：应选中槽名恰为 autosave 的槽（优先级 2）。
            var plain = new List<SaveSlot>
            {
                new SaveSlot { SlotName = "1" },
                new SaveSlot { SlotName = "autosave" },
                new SaveSlot { SlotName = "quicksave" },
                new SaveSlot { SlotName = "autosave_drive_9" }
            };
            SaveSlot? d2 = MainViewModel.PickDefaultSlot(plain);
            bool level2Ok = d2 != null && d2.SlotName == "autosave";
            // 负向断言：没有任何标记时，不应再退回到字典序第一的 "1"。
            bool negativeNotOne = d2 != null && d2.SlotName != "1";

            // 优先级 1：IsLastLoaded 压过 autosave 与更新的 mtime。
            var marked = new List<SaveSlot>
            {
                new SaveSlot { SlotName = "1", IsLastLoaded = true, LastWriteTime = t0 },
                new SaveSlot { SlotName = "autosave", LastWriteTime = t2 },
                new SaveSlot { SlotName = "quicksave", LastWriteTime = t1 }
            };
            SaveSlot? d1 = MainViewModel.PickDefaultSlot(marked);
            bool level1Ok = d1 != null && d1.SlotName == "1";

            // 优先级 3：无标记、也无「恰为 autosave」的槽时，mtime 最新者胜出。
            // autosave_drive_9 只是以 autosave 开头，不应命中优先级 2。
            var byTime = new List<SaveSlot>
            {
                new SaveSlot { SlotName = "1", LastWriteTime = t0 },
                new SaveSlot { SlotName = "autosave_drive_9", LastWriteTime = t1 },
                new SaveSlot { SlotName = "quicksave", LastWriteTime = t2 }
            };
            SaveSlot? d3 = MainViewModel.PickDefaultSlot(byTime);
            bool level3Ok = d3 != null && d3.SlotName == "quicksave";

            // 优先级 4：全部无 mtime 时按字典序第一。
            var byName = new List<SaveSlot>
            {
                new SaveSlot { SlotName = "quicksave" },
                new SaveSlot { SlotName = "9" },
                new SaveSlot { SlotName = "2" }
            };
            SaveSlot? d4 = MainViewModel.PickDefaultSlot(byName);
            bool level4Ok = d4 != null && d4.SlotName == "2";

            bool emptyOk = MainViewModel.PickDefaultSlot(new List<SaveSlot>()) == null;
            Console.WriteLine($"[slotpick] priority level1={level1Ok} level2={level2Ok} level3={level3Ok} " +
                              $"level4={level4Ok} negativeNotOne={negativeNotOne} emptyOk={emptyOk}");
            if (!level1Ok) { Console.WriteLine("FAIL: [slotpick] IsLastLoaded priority broken"); failures++; }
            if (!level2Ok) { Console.WriteLine("FAIL: [slotpick] exact autosave priority broken"); failures++; }
            if (!level3Ok) { Console.WriteLine("FAIL: [slotpick] LastWriteTime priority broken"); failures++; }
            if (!level4Ok) { Console.WriteLine("FAIL: [slotpick] lexical fallback broken"); failures++; }
            if (!negativeNotOne) { Console.WriteLine("FAIL: [slotpick] negative assertion: unmarked slots fell back to '1'"); failures++; }
            if (!emptyOk) { Console.WriteLine("FAIL: [slotpick] empty collection should return null"); failures++; }

            // ---- 2) GameLogReader.FindLastLoaded ----
            string logDir = CreateTempDir("slotpick_log");
            string logPath = Path.Combine(logDir, "game.log.txt");
            File.WriteAllText(logPath,
                "00:00:01.000 : some unrelated noise\n" +
                "00:00:02.000 : Loading save. path: <MEMFILE><UFS>/home/profiles/4142/save/1/game.sii\n" +
                "00:00:03.000 : still noise\n" +
                "00:00:04.000 : Loading save. path: <MEMFILE><UFS>/home/profiles/4361726F6C696E65E4B8B6/save/autosave/game.sii\n");
            LastLoadedSave? last = GameLogReader.FindLastLoaded(logPath);
            bool lastOk = last != null &&
                          last.ProfileHex == "4361726F6C696E65E4B8B6" &&
                          last.SlotName == "autosave";
            bool missingOk = GameLogReader.FindLastLoaded(Path.Combine(logDir, "does_not_exist.txt")) == null;
            string noMatchLog = Path.Combine(logDir, "nomatch.txt");
            File.WriteAllText(noMatchLog, "00:00:01.000 : doing unrelated things\n");
            bool noMatchOk = GameLogReader.FindLastLoaded(noMatchLog) == null;
            string malformedLog = Path.Combine(logDir, "malformed.txt");
            File.WriteAllText(malformedLog,
                "00:00:01.000 : Loading save. path: total garbage without any save path\n");
            bool malformedOk = GameLogReader.FindLastLoaded(malformedLog) == null;
            Console.WriteLine($"[slotpick] lastLoaded={lastOk} missingLog={missingOk} noMatch={noMatchOk} malformed={malformedOk}");
            if (!lastOk) { Console.WriteLine("FAIL: [slotpick] GameLogReader did not return the LAST Loading save line"); failures++; }
            if (!missingOk) { Console.WriteLine("FAIL: [slotpick] missing log should return null"); failures++; }
            if (!noMatchOk) { Console.WriteLine("FAIL: [slotpick] log without Loading save should return null"); failures++; }
            if (!malformedOk) { Console.WriteLine("FAIL: [slotpick] malformed path should return null"); failures++; }

            // ---- 3) IsGameRunning（合成进程名列表）----
            bool hitEts2 = MainViewModel.IsGameRunning(new[] { "notepad", "eurotrucks2", "explorer" });
            bool hitAts = MainViewModel.IsGameRunning(new[] { "AMTRUCKS2" });   // 大小写不敏感
            bool miss = !MainViewModel.IsGameRunning(new[] { "notepad", "explorer", "devenv" });
            bool missEmpty = !MainViewModel.IsGameRunning(Array.Empty<string>());
            bool missNulls = !MainViewModel.IsGameRunning(new string[] { null!, "explorer" });
            Console.WriteLine($"[slotpick] gameRunning hitEts2={hitEts2} hitAts={hitAts} miss={miss} " +
                              $"missEmpty={missEmpty} missNulls={missNulls}");
            if (!hitEts2 || !hitAts) { Console.WriteLine("FAIL: [slotpick] IsGameRunning did not detect game process"); failures++; }
            if (!miss || !missEmpty || !missNulls) { Console.WriteLine("FAIL: [slotpick] IsGameRunning false positive on non-game names"); failures++; }

            // ---- 4) TryReadSaveName（明文 SiiNunit 与 ScsC 容器两种）----
            string nameDir = CreateTempDir("slotpick_info_plain");
            const string infoText = "SiiNunit\n{\nsave_container : _nameless.0000 {\n name: \"2026.11.13\"\n}\n}\n";
            File.WriteAllText(Path.Combine(nameDir, "info.sii"), infoText);
            bool plainNameOk = SaveLocationFinder.TryReadSaveName(nameDir, out string plainName) &&
                               plainName == "2026.11.13";

            string encDir = CreateTempDir("slotpick_info_scsc");
            File.WriteAllBytes(Path.Combine(encDir, "info.sii"),
                BuildScsCContainer(infoText, out int _));
            bool encNameOk = SaveLocationFinder.TryReadSaveName(encDir, out string encName) &&
                             encName == "2026.11.13";
            bool nameMissingOk = !SaveLocationFinder.TryReadSaveName(Path.Combine(logDir, "no_such_slot"), out _);
            Console.WriteLine($"[slotpick] saveName plaintext={plainNameOk} scsc={encNameOk} missing={nameMissingOk} ('{plainName}')");
            if (!plainNameOk) { Console.WriteLine("FAIL: [slotpick] TryReadSaveName failed on plaintext info.sii"); failures++; }
            if (!encNameOk) { Console.WriteLine("FAIL: [slotpick] TryReadSaveName failed on ScsC info.sii"); failures++; }
            if (!nameMissingOk) { Console.WriteLine("FAIL: [slotpick] TryReadSaveName should fail on missing slot"); failures++; }

            // ---- 5) 元数据 / 备份文件守卫 ----
            string guardDir = CreateTempDir("slotpick_guard");
            string good = Path.Combine(guardDir, "game.sii");
            File.WriteAllText(good, "SiiNunit\n{\n}\n");
            string info = Path.Combine(guardDir, "info.sii");
            File.WriteAllText(info, "x");
            string backup = Path.Combine(guardDir, "game.sii.bak.20261114");
            File.WriteAllText(backup, "x");
            string zeroDir = CreateTempDir("slotpick_guard_zero");
            string zero = Path.Combine(zeroDir, "game.sii");
            File.WriteAllText(zero, string.Empty);
            bool guardOk = MainViewModel.IsEditableSaveFile(good) &&
                           !MainViewModel.IsEditableSaveFile(info) &&
                           !MainViewModel.IsEditableSaveFile(backup) &&
                           !MainViewModel.IsEditableSaveFile(zero);
            Console.WriteLine($"[slotpick] editableFileGuard={guardOk}");
            if (!guardOk) { Console.WriteLine("FAIL: [slotpick] metadata/backup/zero-byte files must not be loadable"); failures++; }

            // ---- 6) 浮点写入防御：永不输出十进制小数 ----
            const string floatSample =
                "SiiNunit\n{\n" +
                "vehicle : _nameless.0001 {\n engine_wear: 0\n engine_wear_unfixable: &3bbfd6b0\n}\n" +
                "}\n";
            SiiDocument floatDoc = SiiParser.Parse(floatSample);
            SiiUnit? vehicle = floatDoc.GetUnitById("_nameless.0001");
            bool vehicleFound = vehicle != null;
            if (vehicle != null)
            {
                // 旧实现：SetScalar(double) 会写出 engine_wear: 0.25（十进制）。
                vehicle.SetScalar("engine_wear", 0.25);
                vehicle.SetFloat("engine_wear_unfixable", 0.25);
            }
            string serialized = SiiSerializer.Serialize(floatDoc);
            bool noDecimal = vehicleFound && !SlotPickHasDecimalFraction(serialized);
            bool hasHexFloat = serialized.IndexOf("&3e800000", StringComparison.OrdinalIgnoreCase) >= 0;
            // 整数值仍写整数（保留既有逻辑），非 hex 的 FloatValue 也不再回退成十进制。
            bool integerStillInt = new FloatValue(5.0, false).ToSiiString() == "5";
            string nonHexRender = new FloatValue(0.25, false).ToSiiString();
            bool nonHexNotDecimal = nonHexRender != "0.25" && nonHexRender.StartsWith("&", StringComparison.Ordinal);
            // 负向断言：证明本测试的「十进制小数」检查逻辑确实能捕获旧行为，
            // 而不是一个恒真/恒假的空断言。喂进一段旧实现会产生的文本，必须被判为命中。
            bool guardCatchesOld = SlotPickHasDecimalFraction("engine_wear: 0.25");
            Console.WriteLine($"[slotpick] float noDecimal={noDecimal} hasHexFloat={hasHexFloat} " +
                              $"integerStillInt={integerStillInt} nonHexNotDecimal={nonHexNotDecimal} " +
                              $"guardCatchesOld={guardCatchesOld}");
            if (!vehicleFound) { Console.WriteLine("FAIL: [slotpick] synthetic vehicle unit not parsed"); failures++; }
            if (!noDecimal) { Console.WriteLine("FAIL: [slotpick] serialized output contains a decimal fraction"); failures++; }
            if (!hasHexFloat) { Console.WriteLine("FAIL: [slotpick] 0.25 was not written as &3e800000 hex float"); failures++; }
            if (!integerStillInt) { Console.WriteLine("FAIL: [slotpick] integer float value should stay an integer"); failures++; }
            if (!nonHexNotDecimal) { Console.WriteLine("FAIL: [slotpick] negative assertion: non-hex FloatValue leaked decimal text"); failures++; }
            if (!guardCatchesOld) { Console.WriteLine("FAIL: [slotpick] negative assertion: decimal-fraction guard cannot catch old behaviour"); failures++; }

            // ---- 7) 保存成功提示必须完整展示五步指引（不能只放一句）----
            string saveMsg = new MainViewModel().BuildSaveMessage();
            bool fiveStepsOk = saveMsg.Contains("1)") && saveMsg.Contains("2)") &&
                               saveMsg.Contains("3)") && saveMsg.Contains("4)") &&
                               saveMsg.Contains("5)") &&
                               saveMsg.Contains("完全退出游戏进程") &&
                               saveMsg.Contains("Show autosaves") &&
                               saveMsg.Contains("Steam Cloud");
            Console.WriteLine($"[slotpick] buildSaveMessageFiveSteps={fiveStepsOk}");
            if (!fiveStepsOk) { Console.WriteLine("FAIL: [slotpick] BuildSaveMessage must show the full five-step guide"); failures++; }

            return failures;
        }

        /// <summary>保存确认环节的槽位错配强警告纯函数分支测试。</summary>
        private static int TestSlotMismatchWarning()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[slotmatch] " + label);
                if (!ok) failures++;
            }

            // 判据来自实际写入路径解析出的槽（ResolveSaveSlot），与下拉框无关。
            const string profile = "4361726F6C696E65E4B8B6";

            string warning = MainViewModel.BuildSlotMismatchWarning(
                "save/1", profile, "ETS2", "save/autosave", profile, "ETS2");
            Check(warning.Contains("save/1") &&
                  warning.Contains("save/autosave") &&
                  warning.Contains("重要") &&
                  warning.Contains("务必") &&
                  warning.Contains("这不是保存失败，是改错了槽") &&
                  warning.Contains("手动存档") &&
                  warning.Contains("自动存档"),
                  "当前槽来自路径时返回含两槽名与类型说明的强警告");
            Check(!warning.Contains("autosave（autosave") &&
                  !warning.Contains("save/1（save/1"),
                  "警告文案里槽名不重复打印");

            // 反向：实际写入 autosave、下拉框停在 1 时，警告里的当前槽必须是 autosave。
            string reversed = MainViewModel.BuildSlotMismatchWarning(
                "save/autosave", profile, "ETS2", "save/1", profile, "ETS2");
            Check(reversed.Contains("你正在编辑 save/autosave") &&
                  !reversed.Contains("你正在编辑 save/1") &&
                  reversed.Contains("游戏上次加载的是 save/1"),
                  "反向场景下当前槽与实际写入路径一致");

            string sameSlot = MainViewModel.BuildSlotMismatchWarning(
                "autosave", profile, "ETS2", "autosave", profile, "ETS2");
            Check(sameSlot.Length == 0, "同一个槽不警告");

            string differentGame = MainViewModel.BuildSlotMismatchWarning(
                "save/1", profile, "ETS2", "autosave", profile, "ATS");
            Check(differentGame.Length == 0, "跨游戏不警告");

            string differentProfile = MainViewModel.BuildSlotMismatchWarning(
                "save/1", profile, "ETS2", "autosave", "OTHER-PROFILE", "ETS2");
            Check(differentProfile.Length == 0, "跨档位不警告");

            string noLastLoaded = MainViewModel.BuildSlotMismatchWarning(
                "save/1", profile, "ETS2", string.Empty, string.Empty, "ETS2");
            Check(noLastLoaded.Length == 0, "没有上次加载槽不警告");

            string noGame = MainViewModel.BuildSlotMismatchWarning(
                "save/1", profile, string.Empty, "autosave", profile, string.Empty);
            Check(noGame.Length == 0, "游戏信息为空不警告");

            string noSlot = MainViewModel.BuildSlotMismatchWarning(
                string.Empty, profile, "ETS2", "autosave", profile, "ETS2");
            Check(noSlot.Length == 0, "槽名为空不警告");

            // ---- 端到端：判据必须来自实际写入路径，而不是下拉框选中项 ----
            string dir = CreateTempDir("slotmatch");
            string profileRoot = Path.Combine(dir, "profiles", profile);
            string slotOne = Path.Combine(profileRoot, "save", "1");
            string slotAuto = Path.Combine(profileRoot, "save", "autosave");
            Directory.CreateDirectory(slotOne);
            Directory.CreateDirectory(slotAuto);

            string onePath = Path.Combine(slotOne, "game.sii");
            string autoPath = Path.Combine(slotAuto, "game.sii");
            File.WriteAllText(onePath, "SiiNunit\n{\n}\n");
            File.WriteAllText(autoPath, "SiiNunit\n{\n}\n");

            var vm = new MainViewModel();
            var loaded = new SaveFile();
            loaded.Load(onePath);
            vm.CurrentSave = loaded;

            // 模拟「下拉框仍停在 autosave，但用户实际打开的是 save/1」。
            vm.SelectedSlot = new SaveSlot
            {
                Game = "ETS2",
                ProfileId = profile,
                SlotName = "autosave"
            };

            var field = typeof(MainViewModel).GetField(
                "_allSlots",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            field?.SetValue(vm, new List<SaveSlot>
            {
                new SaveSlot
                {
                    Game = "ETS2",
                    ProfileId = profile,
                    SlotName = "autosave",
                    FullPath = slotAuto,
                    IsLastLoaded = true
                }
            });

            string pathBased = vm.BuildCurrentSlotMismatchWarning();
            Check(pathBased.Contains("你正在编辑 save/1") &&
                  pathBased.Contains("save/autosave") &&
                  !pathBased.Contains("你正在编辑 save/autosave"),
                  "D1：下拉框停在 autosave 但实际写入 save/1 时仍然报警");

            // 反向：下拉框停在 1，但实际写入 autosave。
            var loadedAuto = new SaveFile();
            loadedAuto.Load(autoPath);
            vm.CurrentSave = loadedAuto;
            vm.SelectedSlot = new SaveSlot
            {
                Game = "ETS2",
                ProfileId = profile,
                SlotName = "1"
            };
            field?.SetValue(vm, new List<SaveSlot>
            {
                new SaveSlot
                {
                    Game = "ETS2",
                    ProfileId = profile,
                    SlotName = "1",
                    FullPath = slotOne,
                    IsLastLoaded = true
                }
            });

            string reverse = vm.BuildCurrentSlotMismatchWarning();
            Check(reverse.Contains("你正在编辑 save/autosave") && !reverse.Contains("你正在编辑 save/1"),
                  "D2：警告里的当前槽与实际写入路径一致");

            return failures;
        }

        /// <summary>
        /// 车队复制：车头/挂车各自复制到另一个车库，验证原件保留、配件深拷贝、
        /// player 平行数组同步、trailer_def 共享、车库槽位不变、往返无损与 id 唯一。
        /// </summary>
        private static int TestFleetDuplicate()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.alpha {\n" +
                " vehicles: 5\n" +
                " vehicles[0]: _nameless.250.c690.b078\n" +
                " vehicles[1]: null\n vehicles[2]: null\n vehicles[3]: null\n vehicles[4]: null\n" +
                " drivers: 5\n" +
                " drivers[0]: null\n drivers[1]: null\n drivers[2]: null\n drivers[3]: null\n drivers[4]: null\n" +
                " trailers: 1\n" +
                " trailers[0]: _nameless.250.c689.7918\n" +
                " status: 3\n profit_log: _nameless.250.c6a2.f5b8\n productivity: 0\n" +
                "}\n" +
                "garage : garage.beta {\n" +
                " vehicles: 5\n" +
                " vehicles[0]: null\n vehicles[1]: null\n vehicles[2]: null\n vehicles[3]: null\n vehicles[4]: null\n" +
                " drivers: 5\n" +
                " drivers[0]: null\n drivers[1]: null\n drivers[2]: null\n drivers[3]: null\n drivers[4]: null\n" +
                " trailers: 0\n" +
                " status: 3\n profit_log: _nameless.250.c6a2.f5b8\n productivity: 0\n" +
                "}\n" +
                "garage : garage.gamma {\n" +
                " vehicles: 2\n vehicles[0]: null\n vehicles[1]: null\n" +
                " drivers: 0\n" +
                " trailers: 2\n trailers[0]: _nameless.250.c689.7918\n trailers[1]: _nameless.250.c689.7918\n" +
                " status: 3\n profit_log: null\n productivity: 0\n" +
                "}\n" +
                "vehicle : _nameless.250.c690.b078 {\n" +
                " engine_wear: &3f000000\n transmission_wear: &3f000000\n cabin_wear: &3f000000\n" +
                " chassis_wear: &3f000000\n engine_wear_unfixable: 0\n fuel_relative: &3ecccccd\n" +
                " wheels_wear: 2\n wheels_wear[0]: &3f000000\n wheels_wear[1]: &3f000000\n" +
                " odometer: 12345\n license_plate: \"DW 853SA|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.250.c696.1d68\n" +
                "}\n" +
                "vehicle_accessory : _nameless.250.c696.1d68 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle : _nameless.250.c695.9f08 {\n" +
                " engine_wear: 0\n license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 0\n" +
                "}\n" +
                "trailer : _nameless.250.c689.7918 {\n" +
                " trailer_definition: _nameless.250.c491.68a8\n slave_trailer: null\n" +
                " trailer_body_wear: &3e800000\n chassis_wear: &3e800000\n cargo_damage: &3e000000\n" +
                " wheels_wear: 1\n wheels_wear[0]: &3e800000\n" +
                " odometer: 54321\n license_plate: \"DW 7949A|poland\"\n license_plate_type: trailer\n" +
                " accessories: 1\n accessories[0]: _nameless.250.c695.f9c8\n" +
                "}\n" +
                "vehicle_accessory : _nameless.250.c695.f9c8 {\n" +
                " data_path: \"/def/vehicle/trailer/chassis.sii\"\n refund: 300\n}\n" +
                "trailer_def : _nameless.250.c491.68a8 {\n" +
                " source_name: \"trailer_def.scs.box.single\"\n}\n" +
                "profit_log : _nameless.250.c6a2.f5b8 {\n" +
                " stats_data: 0\n acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "trailer_utilization_log : _nameless.250.c6a2.f6c8 {\n" +
                " entries: 0\n total_driven_distance_km: 0\n" +
                " total_transported_cargoes: 0\n total_transported_weight: 0\n}\n" +
                "player_vehicles : _nameless.250.c644.aeb8 {\n" +
                " vehicle: _nameless.250.c690.b078\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.250.c644.9e78 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.250.c644.aff8 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player : _nameless.250.c6ff.0001 {\n" +
                " trucks: 1\n trucks[0]: _nameless.250.c690.b078\n" +
                " truck_profit_logs: 1\n truck_profit_logs[0]: _nameless.250.c6a2.f5b8\n" +
                " trailers: 1\n trailers[0]: _nameless.250.c689.7918\n" +
                " trailer_utilization_logs: 1\n trailer_utilization_logs[0]: _nameless.250.c6a2.f6c8\n" +
                " trailer_defs: 1\n trailer_defs[0]: _nameless.250.c491.68a8\n" +
                " my_vehicles: 3\n" +
                " my_vehicles[0]: _nameless.250.c644.aeb8\n" +
                " my_vehicles[1]: _nameless.250.c644.9e78\n" +
                " my_vehicles[2]: _nameless.250.c644.aff8\n" +
                " drivers: 0\n" +
                "}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_duplicate");
            string inPath = Path.Combine(dir, "fleet.sii");
            File.WriteAllText(inPath, sample);

            var sf = new SaveFile();
            sf.Load(inPath);

            var alpha = sf.GetGarages().First(g => g.Id == "garage.alpha");
            var beta = sf.GetGarages().First(g => g.Id == "garage.beta");
            var gamma = sf.GetGarages().First(g => g.Id == "garage.gamma");
            var sourceVehicle = sf.GetVehicles().First(v => v.Unit.Id == "_nameless.250.c690.b078");
            var sourceTrailer = sf.GetTrailers().First(t => t.Unit.Id == "_nameless.250.c689.7918");
            var stockVehicle = sf.GetVehicles().First(v => v.Unit.Id == "_nameless.250.c695.9f08");

            string truckId = sourceVehicle.Unit.Id;
            string trailerId = sourceTrailer.Unit.Id;
            string originalTruckPlate = sourceVehicle.Unit.GetString("license_plate");
            string originalTrailerPlate = sourceTrailer.Unit.GetString("license_plate");
            string truckAcc0 = Ids(sourceVehicle.Unit, "accessories")[0];
            string trailerAcc0 = Ids(sourceTrailer.Unit, "accessories")[0];
            string trailerDefId = sourceTrailer.Unit.GetReference("trailer_definition");

            int defUnitsBefore = sf.Document.GetUnitsByType("trailer_def").Count;
            var playerBefore = sf.Document.GetFirstByType("player");
            int myVehiclesBefore = Ids(playerBefore, "my_vehicles").Count;
            int trailerDefsBefore = Ids(playerBefore, "trailer_defs").Count;

            var truckCopy = FleetDuplicator.DuplicateVehicle(sf.Document, sourceVehicle, beta);
            var trailerCopy = FleetDuplicator.DuplicateTrailer(sf.Document, sourceTrailer, beta);

            var player = sf.Document.GetFirstByType("player");
            var truckArray = Ids(player, "trucks");
            var profitLogs = Ids(player, "truck_profit_logs");
            var trailerArray = Ids(player, "trailers");
            var utilizationLogs = Ids(player, "trailer_utilization_logs");
            var trailerDefs = Ids(player, "trailer_defs");

            Check(truckArray.Count == 2 && profitLogs.Count == 2 &&
                  trailerArray.Count == 2 && utilizationLogs.Count == 2,
                  "trucks/truck_profit_logs 与 trailers/trailer_utilization_logs 各等长 +1");
            Check(trailerDefs.Count == trailerDefsBefore &&
                  trailerDefs.Count == trailerDefs.Distinct(StringComparer.Ordinal).Count(),
                  "trailer_defs 长度不变且没有重复引用");
            Check(trailerCopy.Unit.GetReference("trailer_definition") == trailerDefId &&
                  sf.Document.GetUnitsByType("trailer_def").Count == defUnitsBefore,
                  "副本挂车与源挂车共享同一个 trailer_def（没有克隆 def 单元）");
            Check(Ids(player, "my_vehicles").Count == myVehiclesBefore &&
                  sf.Document.GetUnitsByType("player_vehicles").Count == 3,
                  "my_vehicles 与 player_vehicles 数量保持不变（每种车型一个包装）");

            Check(Ids(alpha.Unit, "vehicles").Contains(truckId) &&
                  Ids(alpha.Unit, "trailers").Contains(trailerId),
                  "源车库仍保有原车与原挂车");

            var betaVehicles = beta.Unit.GetArrayItems("vehicles");
            bool vehicleSlotsOk = betaVehicles.Count == 5 &&
                                  Ids(beta.Unit, "vehicles").Count == 1 &&
                                  string.IsNullOrEmpty(betaVehicles[1].AsReferenceId()) &&
                                  string.IsNullOrEmpty(betaVehicles[4].AsReferenceId());
            Check(vehicleSlotsOk, "目标车库 vehicles 仍定长 5，null 空位保留");
            Check(beta.Unit.GetArrayItems("trailers").Count == 1,
                  "目标车库 trailers 追加一份");

            var truckAccCopy = Ids(truckCopy.Unit, "accessories");
            var trailerAccCopy = Ids(trailerCopy.Unit, "accessories");
            bool accessoriesOk = truckAccCopy.Count == 1 &&
                                 truckAccCopy[0] != truckAcc0 && UnitExists(sf, truckAccCopy[0]) &&
                                 trailerAccCopy.Count == 1 &&
                                 trailerAccCopy[0] != trailerAcc0 && UnitExists(sf, trailerAccCopy[0]);
            Check(accessoriesOk, "配件逐个克隆且副本 accessories[] 指向新配件");

            string truckCopyPlate = truckCopy.Unit.GetString("license_plate");
            string trailerCopyPlate = trailerCopy.Unit.GetString("license_plate");
            Check(truckCopyPlate != originalTruckPlate &&
                  truckCopyPlate.EndsWith("|poland", StringComparison.Ordinal) &&
                  trailerCopyPlate != originalTrailerPlate &&
                  trailerCopyPlate.EndsWith("|poland", StringComparison.Ordinal),
                  "副本车牌唯一且保留 |country 后缀");
            Check(sourceVehicle.Unit.GetString("license_plate") == originalTruckPlate &&
                  sourceTrailer.Unit.GetString("license_plate") == originalTrailerPlate,
                  "原车车牌未被改动");

            var copyTruckUnit = sf.Document.GetUnitById(truckCopy.Unit.Id);
            var copyTrailerUnit = sf.Document.GetUnitById(trailerCopy.Unit.Id);
            Check(LicensePlateRules.GetVisibleText(truckCopyPlate) !=
                      LicensePlateRules.GetVisibleText(originalTruckPlate) &&
                  MarkupOf(truckCopyPlate) == MarkupOf(originalTruckPlate) &&
                  LicensePlateRules.GetVisibleText(trailerCopyPlate) !=
                      LicensePlateRules.GetVisibleText(originalTrailerPlate) &&
                  MarkupOf(trailerCopyPlate) == MarkupOf(originalTrailerPlate),
                  "副本车牌只改可见文字，标签逐字节相同");
            Check(!HasInvalidLicensePlate(sf.Document),
                  "存档里所有非空车牌都通过格式校验");
            Check(copyTruckUnit.GetDouble("engine_wear") == sourceVehicle.Unit.GetDouble("engine_wear") &&
                  copyTruckUnit.GetDouble("fuel_relative") == sourceVehicle.Unit.GetDouble("fuel_relative") &&
                  copyTruckUnit.GetLong("odometer") == sourceVehicle.Unit.GetLong("odometer") &&
                  copyTrailerUnit.GetDouble("trailer_body_wear") == sourceTrailer.Unit.GetDouble("trailer_body_wear") &&
                  copyTrailerUnit.GetReference("slave_trailer") == "null",
                  "磨损/油量/里程原样复制，slave_trailer 保持 null");

            // 空车牌的经销商库存车不能复制。
            string stockMessage = string.Empty;
            try
            {
                FleetDuplicator.DuplicateVehicle(sf.Document, stockVehicle, beta);
            }
            catch (Exception ex)
            {
                stockMessage = ex.Message;
            }
            Check(stockMessage.Contains("没有车牌"), "没有车牌的库存车被拒绝复制");

            // 挂车容量：挂车数必须小于车位槽数。
            string capacityMessage = string.Empty;
            try
            {
                FleetDuplicator.DuplicateTrailer(sf.Document, sourceTrailer, gamma);
            }
            catch (Exception ex)
            {
                capacityMessage = ex.Message;
            }
            Check(capacityMessage.Contains("挂车已满") && capacityMessage.Contains("最多 2 个"),
                  "挂车数量达到车位槽数时被拒绝复制");

            string outPath = Path.Combine(dir, "fleet.out.sii");
            sf.Save(outPath, false);
            string text = File.ReadAllText(outPath);
            Check(!HasBrokenPlateMarkup(text), "序列化输出没有被改坏的车牌标记");

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            Check(!HasEmptyOwnedPlate(sf2.Document), "自有车没有空车牌");
            var player2 = sf2.Document.GetFirstByType("player");
            var truckArray2 = Ids(player2, "trucks");
            var profitLogs2 = Ids(player2, "truck_profit_logs");
            var trailerArray2 = Ids(player2, "trailers");
            var utilizationLogs2 = Ids(player2, "trailer_utilization_logs");
            var trailerDefs2 = Ids(player2, "trailer_defs");
            Check(truckArray2.Count == profitLogs2.Count &&
                  trailerArray2.Count == utilizationLogs2.Count &&
                  trailerArray2.Count == 2 && truckArray2.Count == 2,
                  "重载后 player 平行数组仍一一对应");
            Check(trailerDefs2.Count == trailerDefsBefore &&
                  trailerDefs2.Count == trailerDefs2.Distinct(StringComparer.Ordinal).Count(),
                  "重载后 trailer_defs 长度不变且无重复");
            Check(Ids(player2, "my_vehicles").Count == myVehiclesBefore,
                  "重载后 my_vehicles 长度不变");
            var alpha2 = sf2.GetGarages().First(g => g.Id == "garage.alpha");
            var beta2 = sf2.GetGarages().First(g => g.Id == "garage.beta");
            Check(Ids(alpha2.Unit, "vehicles").Contains(truckId) &&
                  Ids(alpha2.Unit, "trailers").Contains(trailerId) &&
                  beta2.Unit.GetArrayItems("vehicles").Count == 5 &&
                  beta2.Unit.GetArrayItems("trailers").Count == 1,
                  "重载后源车库与目标车库状态正确");

            var plates = new List<string>();
            foreach (var unit in sf2.Document.Units)
            {
                if (unit == null) continue;
                if (unit.Type != "vehicle" && unit.Type != "trailer") continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) plates.Add(plate);
            }
            Check(plates.Count == plates.Distinct(StringComparer.Ordinal).Count(),
                  "全文档在用车辆车牌唯一");

            Console.WriteLine($"[fleet] trucks={truckArray2.Count} profitLogs={profitLogs2.Count} " +
                              $"trailers={trailerArray2.Count} utilizationLogs={utilizationLogs2.Count} " +
                              $"trailerDefs={trailerDefs2.Count}");
            return failures;
        }

        /// <summary>Whether the document contains the given unit id.</summary>
        private static bool UnitExists(SaveFile sf, string id)
        {
            return sf.Document.GetUnitById(id) != null;
        }

        /// <summary>
        /// Scans serialized SII text for license plates whose HTML markup was
        /// broken by the editor's one-character plate mutation.
        /// </summary>
        private static bool HasBrokenPlateMarkup(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains("</aligo") || text.Contains("</aligp") ||
                   text.Contains("height=35") || text.Contains("height=36");
        }

        /// <summary>
        /// Whether every non-empty license plate of the save is well formed:
        /// exactly one '|', a non-empty country code, only known tags and
        /// balanced tag pairs.
        /// </summary>
        private static bool HasInvalidLicensePlate(SiiDocument doc)
        {
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != "vehicle" && unit.Type != "trailer") continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue; // 经销商库存车本来就没牌

                if (!LicensePlateRules.IsValidLicensePlate(plate)) return true;
            }
            return false;
        }

        /// <summary>
        /// Marks a vehicle as an editor-made copy by giving its profit log the
        /// <c>history_age</c> field the tool writes (the game never writes it).
        /// </summary>
        private static void MarkTruckAsToolCopy(SiiDocument doc, SiiUnit player, string vehicleId)
        {
            var trucks = IdsOf(player, "trucks");
            var logs = IdsOf(player, "truck_profit_logs");

            int index = trucks.IndexOf(vehicleId);
            if (index < 0 || index >= logs.Count) return;

            var log = doc.GetUnitById(logs[index]);
            log?.SetScalar("history_age", 0L);
        }

        /// <summary>
        /// Points a trailer at a cloned definition unit (same source name, new
        /// unit id) — exactly what old versions of the editor produced.
        /// </summary>
        private static void CloneTrailerDefinitionForTest(SiiDocument doc, SiiUnit trailer, string newDefinitionId)
        {
            string definitionId = trailer.GetReference("trailer_definition");
            var definition = doc.GetUnitById(definitionId);
            if (definition == null) return;

            var clone = definition.CloneUnit();
            clone.Id = newDefinitionId;
            doc.AddUnit(clone);
            trailer.SetScalar("trailer_definition", new ReferenceValue(newDefinitionId));
        }

        /// <summary>Counts the duplicated non-empty license plates of the whole document.</summary>
        private static int CountDuplicatePlates(SiiDocument doc)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var duplicates = new HashSet<string>(StringComparer.Ordinal);

            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != "vehicle" && unit.Type != "trailer") continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                if (!seen.Add(plate)) duplicates.Add(plate);
            }

            return duplicates.Count;
        }

        /// <summary>Counts the license plates whose markup was broken by the editor.</summary>
        private static int CountBrokenPlates(SiiDocument doc)
        {
            int count = 0;
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != "vehicle" && unit.Type != "trailer") continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                if (!LicensePlateRules.IsValidLicensePlate(plate)) count++;
            }
            return count;
        }

        /// <summary>Counts the vehicles owned by the player that have no plate.</summary>
        private static int CountEmptyOwnedPlates(SiiDocument doc)
        {
            int count = 0;
            var player = doc.GetFirstByType("player");
            if (player == null) return count;

            foreach (string id in IdsOf(player, "trucks"))
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                if (string.IsNullOrEmpty(unit.GetString("license_plate"))) count++;
            }
            return count;
        }

        /// <summary>Whether any vehicle owned by the player has an empty plate.</summary>
        private static bool HasEmptyOwnedPlate(SiiDocument doc)
        {
            var player = doc.GetFirstByType("player");
            if (player == null) return false;

            foreach (string id in IdsOf(player, "trucks"))
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                if (string.IsNullOrEmpty(unit.GetString("license_plate"))) return true;
            }
            return false;
        }

        /// <summary>Reads the unit ids of an array attribute.</summary>
        private static List<string> IdsOf(SiiUnit? unit, string name)
        {
            var result = new List<string>();
            if (unit == null) return result;
            foreach (var item in unit.GetArrayItems(name))
            {
                string id = item.AsReferenceId();
                if (!string.IsNullOrEmpty(id)) result.Add(id);
            }
            return result;
        }

        /// <summary>
        /// 真实存档回归：在干净的真实存档副本上复制一车 + 一挂车，保存并重载，
        /// 断言 my_vehicles / trailer_defs 长度不变、平行数组等长 +1、
        /// trailer_def 引用无重复、车牌完好、司机字段未变。
        /// </summary>
        private static int TestFleetDuplicateRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[fleet-real] SKIP: real save not found");
                return 0;
            }

            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-real] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string DriverSnapshot(SiiDocument doc)
            {
                var parts = new List<string>();
                foreach (var driver in doc.GetUnitsByType("driver_ai"))
                {
                    parts.Add(driver.Id + ":" + driver.GetString("assigned_truck") + ":" +
                              driver.GetString("assigned_trailer"));
                }
                parts.Sort(StringComparer.Ordinal);
                return string.Join("|", parts);
            }

            string dir = CreateTempDir("fleet_real");
            string cleanCopy = Path.Combine(dir, "clean_game_copy.sii");
            File.Copy(RealSavePath, cleanCopy, true);

            var sf = new SaveFile();
            sf.Load(cleanCopy);

            var player = sf.Document.GetFirstByType("player");
            int myVehiclesBefore = Ids(player, "my_vehicles").Count;
            int trailerDefsBefore = Ids(player, "trailer_defs").Count;
            int trucksBefore = Ids(player, "trucks").Count;
            int trailersBefore = Ids(player, "trailers").Count;
            int defUnitsBefore = sf.Document.GetUnitsByType("trailer_def").Count;
            string driverSnapshot = DriverSnapshot(sf.Document);

            // 一辆有车牌的卡车 + 一个还有空位的车库。
            Vehicle? sourceTruck = null;
            Garage? truckTarget = null;
            foreach (var garage in sf.GetGarages())
            {
                if (!garage.IsUsable) continue;
                if (garage.VehicleCapacity <= garage.VehicleCount) continue;

                foreach (string id in garage.Vehicles)
                {
                    var unit = sf.Document.GetUnitById(id);
                    if (unit == null) continue;
                    if (string.IsNullOrEmpty(unit.GetString("license_plate"))) continue;

                    sourceTruck = new Vehicle(unit, sf.Document);
                    truckTarget = garage;
                    break;
                }
                if (sourceTruck != null) break;
            }

            // 一辆挂车 + 一个挂车数还没到位的车库。
            Trailer? sourceTrailer = null;
            Garage? trailerTarget = null;
            foreach (var garage in sf.GetGarages())
            {
                if (garage.Trailers.Count == 0) continue;

                foreach (string id in garage.Trailers)
                {
                    var unit = sf.Document.GetUnitById(id);
                    if (unit == null) continue;
                    if (string.IsNullOrEmpty(unit.GetReference("trailer_definition"))) continue;

                    sourceTrailer = new Trailer(unit, sf.Document);
                    break;
                }
                if (sourceTrailer != null) break;
            }
            foreach (var garage in sf.GetGarages())
            {
                if (!garage.IsUsable) continue;
                int slots = garage.Unit.GetArrayItems("vehicles").Count;
                if (garage.TrailerCount < slots)
                {
                    trailerTarget = garage;
                    break;
                }
            }

            if (sourceTruck == null || truckTarget == null ||
                sourceTrailer == null || trailerTarget == null)
            {
                Check(false, "真实存档里找不到可复制的卡车 / 挂车或目标车库");
                return failures;
            }

            string originalDefId = sourceTrailer.Unit.GetReference("trailer_definition");
            var truckCopy = FleetDuplicator.DuplicateVehicle(sf.Document, sourceTruck, truckTarget);
            var trailerCopy = FleetDuplicator.DuplicateTrailer(sf.Document, sourceTrailer, trailerTarget);

            var playerAfter = sf.Document.GetFirstByType("player");
            Check(Ids(playerAfter, "my_vehicles").Count == myVehiclesBefore,
                  "复制后 my_vehicles 长度不变");
            Check(Ids(playerAfter, "trailer_defs").Count == trailerDefsBefore &&
                  Ids(playerAfter, "trailer_defs").Count ==
                      Ids(playerAfter, "trailer_defs").Distinct(StringComparer.Ordinal).Count(),
                  "复制后 trailer_defs 长度不变且没有重复引用");
            Check(sf.Document.GetUnitsByType("trailer_def").Count == defUnitsBefore &&
                  trailerCopy.Unit.GetReference("trailer_definition") == originalDefId,
                  "副本挂车共享源挂车的 trailer_def（没有克隆 def 单元）");
            Check(Ids(playerAfter, "trailers").Count == Ids(playerAfter, "trailer_utilization_logs").Count &&
                  Ids(playerAfter, "trailers").Count == trailersBefore + 1,
                  "trailers 与 trailer_utilization_logs 等长 +1");
            Check(Ids(playerAfter, "trucks").Count == Ids(playerAfter, "truck_profit_logs").Count &&
                  Ids(playerAfter, "trucks").Count == trucksBefore + 1,
                  "trucks 与 truck_profit_logs 等长 +1");
            Check(!string.IsNullOrEmpty(truckCopy.Unit.GetString("license_plate")),
                  "副本卡车有车牌");
            Check(DriverSnapshot(sf.Document) == driverSnapshot,
                  "复制后 driver_ai 的 assigned_truck/assigned_trailer 未变");

            string outPath = Path.Combine(dir, "fleet_real.out.sii");
            sf.Save(outPath, false);
            Check(!HasBrokenPlateMarkup(File.ReadAllText(outPath)),
                  "保存后的文本没有被改坏的车牌标记");

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            var player2 = sf2.Document.GetFirstByType("player");

            var trailerDefs2 = Ids(player2, "trailer_defs");
            var referencedDefinitions = new List<string>();
            foreach (string trailerId in Ids(player2, "trailers"))
            {
                var unit = sf2.Document.GetUnitById(trailerId);
                if (unit == null) continue;
                referencedDefinitions.Add(unit.GetReference("trailer_definition"));
            }
            Check(trailerDefs2.Count == trailerDefsBefore &&
                  trailerDefs2.Count == trailerDefs2.Distinct(StringComparer.Ordinal).Count() &&
                  referencedDefinitions.All(id => !string.IsNullOrEmpty(id)) &&
                  referencedDefinitions.All(id => sf2.Document.GetUnitById(id) != null),
                  "重载后 trailer_defs 无重复，且每个挂车的定义引用都指向存在的单元");
            Check(Ids(player2, "my_vehicles").Count == myVehiclesBefore,
                  "重载后 my_vehicles 长度仍然不变");
            Check(Ids(player2, "trailers").Count == Ids(player2, "trailer_utilization_logs").Count,
                  "重载后 trailers 与 usage logs 仍然等长");
            Check(!HasEmptyOwnedPlate(sf2.Document), "重载后自有车没有空车牌");
            Check(!HasInvalidLicensePlate(sf2.Document),
                  "重载后所有非空车牌都通过格式校验");
            Check(DriverSnapshot(sf2.Document) == driverSnapshot,
                  "重载后 driver_ai 的 assigned_truck/assigned_trailer 仍未变");

            Console.WriteLine($"[fleet-real] trailers={Ids(player2, "trailers").Count} " +
                              $"trailerDefs={trailerDefs2.Count} myVehicles={Ids(player2, "my_vehicles").Count}");
            return failures;
        }

        /// <summary>
        /// 修复旧版工具留下的坏车牌：被改坏的 HTML 占位文本重建、空车牌副本补牌，
        /// 幂等，不动 my_vehicles / trailer_defs。
        /// </summary>
        private static int TestFleetRepairLicensePlates()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-repair] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></align>|luxembourg\"\n" +
                " license_plate_type: truck\n accessories: 1\n accessories[0]: _nameless.1.0002.0001\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></aligo>|luxembourg\"\n" +
                " license_plate_type: truck\n accessories: 1\n accessories[0]: _nameless.1.0002.0002\n}\n" +
                "vehicle : _nameless.1.0001.0003 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0003\n}\n" +
                "vehicle : _nameless.1.0001.0004 {\n" +
                " license_plate: \"TA 6366<sup>1</sup>|luxembourg\"\n license_plate_type: truck\n" +
                " accessories: 0\n}\n" +
                "vehicle : _nameless.1.0001.0005 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></aligp>|luxembourg\"\n" +
                " license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0004\n}\n" +
                "vehicle : _nameless.1.0001.0006 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0005\n}\n" +
                "vehicle : _nameless.1.0001.0007 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0006\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0003 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0004 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "profit_log : _nameless.1.0005.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0003 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0004 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0005 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0006 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.1.0005.0007 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0005 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0006 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "player : _nameless.1.0003.0001 {\n" +
                " trucks: 7\n" +
                " trucks[0]: _nameless.1.0001.0001\n trucks[1]: _nameless.1.0001.0002\n" +
                " trucks[2]: _nameless.1.0001.0003\n trucks[3]: _nameless.1.0001.0004\n" +
                " trucks[4]: _nameless.1.0001.0005\n trucks[5]: _nameless.1.0001.0006\n" +
                " trucks[6]: _nameless.1.0001.0007\n" +
                " truck_profit_logs: 7\n" +
                " truck_profit_logs[0]: _nameless.1.0005.0001\n truck_profit_logs[1]: _nameless.1.0005.0002\n" +
                " truck_profit_logs[2]: _nameless.1.0005.0003\n truck_profit_logs[3]: _nameless.1.0005.0004\n" +
                " truck_profit_logs[4]: _nameless.1.0005.0005\n truck_profit_logs[5]: _nameless.1.0005.0006\n" +
                " truck_profit_logs[6]: _nameless.1.0005.0007\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_repair");
            string path = Path.Combine(dir, "repair.sii");
            File.WriteAllText(path, sample);

            var sf = new SaveFile();
            sf.Load(path);
            var player = sf.Document.GetFirstByType("player");

            // 给工具复制出来的车打上「工具写的 profit_log」指纹（history_age 字段）。
            MarkTruckAsToolCopy(sf.Document, player, "_nameless.1.0001.0002");
            MarkTruckAsToolCopy(sf.Document, player, "_nameless.1.0001.0005");

            var report = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Check(report.LicensePlatesRepaired == 2 && report.EmptyPlatesFilled == 3,
                  "修复了 2 个被改坏的车牌并给 3 辆空车牌副本补上车牌");

            var filledPlates = new List<string>();
            foreach (string id in new[] { "_nameless.1.0001.0003", "_nameless.1.0001.0006", "_nameless.1.0001.0007" })
            {
                filledPlates.Add(sf.Document.GetUnitById(id).GetString("license_plate"));
            }
            var existingPlates = sf.Document.GetUnitsByType("vehicle")
                .Select(v => v.GetString("license_plate"))
                .Where(p => !string.IsNullOrEmpty(p) && !filledPlates.Contains(p))
                .ToList();
            Check(filledPlates.All(p => !string.IsNullOrEmpty(p) && LicensePlateRules.IsValidLicensePlate(p)) &&
                  filledPlates.Count == filledPlates.Distinct(StringComparer.Ordinal).Count() &&
                  existingPlates.All(p => !filledPlates.Contains(p)),
                  "3 辆空牌副本全部被补牌，车牌互不重复且不与原有车牌冲突");

            string firstBroken = sf.Document.GetUnitById("_nameless.1.0001.0002").GetString("license_plate");
            string secondBroken = sf.Document.GetUnitById("_nameless.1.0001.0005").GetString("license_plate");
            Check(firstBroken != secondBroken,
                  "同族两块坏车牌修复后不会重号（唯一性按完整车牌比较）");

            string supPlate = sf.Document.GetUnitById("_nameless.1.0001.0004").GetString("license_plate");
            Check(supPlate == "TA 6366<sup>1</sup>|luxembourg",
                  "合法但少见的标签（<sup>）不会被当成损坏车牌改写");

            string broken = sf.Document.GetUnitById("_nameless.1.0001.0002").GetString("license_plate");
            Check(!broken.Contains("</aligo>") && broken.Contains("</align>"),
                  "被改坏的车牌标记已重建为合法车牌");

            string filled = sf.Document.GetUnitById("_nameless.1.0001.0003").GetString("license_plate");
            Check(!string.IsNullOrEmpty(filled), "空车牌副本已经补上车牌");

            var plates = sf.Document.GetUnitsByType("vehicle")
                .Select(v => v.GetString("license_plate"))
                .Where(p => !string.IsNullOrEmpty(p)).ToList();
            Check(plates.Count == plates.Distinct(StringComparer.Ordinal).Count(),
                  "补牌后所有车牌仍然唯一");

            var second = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Check(second.LicensePlatesRepaired == 0 && second.EmptyPlatesFilled == 0,
                  "重复调用是幂等的（第二次修复数为 0）");

            Check(Ids(player, "my_vehicles").Count == 0 &&
                  Ids(player, "trailer_defs").Count == 0,
                  "修复不会动 my_vehicles 与 trailer_defs");

            string outPath = Path.Combine(dir, "repair.out.sii");
            sf.Save(outPath, false);
            Check(!HasBrokenPlateMarkup(File.ReadAllText(outPath)),
                  "保存后的文本没有被改坏的车牌标记");
            Check(!HasInvalidLicensePlate(sf.Document),
                  "修复后所有非空车牌都通过格式校验");
            Check(!HasEmptyOwnedPlate(sf.Document) && CountDuplicatePlates(sf.Document) == 0,
                  "修复后所有自有车车牌非空且唯一");

            return failures;
        }

        /// <summary>
        /// 真实存档（用户 autosave）只读副本上的车牌修复回归：修复数量、
        /// my_vehicles / trailer_defs 不变、原文件 SHA256 不变。
        /// </summary>
        private static int TestFleetRepairRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[fleet-repair-real] SKIP: real save not found");
                return 0;
            }

            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-repair-real] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string slotDirectory = Path.GetDirectoryName(RealSavePath) ?? string.Empty;
            string saveDirectory = string.IsNullOrEmpty(slotDirectory)
                ? string.Empty
                : Path.GetDirectoryName(slotDirectory) ?? string.Empty;
            if (string.IsNullOrEmpty(saveDirectory))
            {
                Console.WriteLine("[fleet-repair-real] SKIP: cannot locate save directory");
                return 0;
            }

            string autosavePath = Path.Combine(saveDirectory, "autosave", "game.sii");
            if (!File.Exists(autosavePath))
            {
                Console.WriteLine("[fleet-repair-real] SKIP: autosave not found");
                return 0;
            }

            string dir = CreateTempDir("fleet_repair_real");
            string copyPath = Path.Combine(dir, "autosave_readonly_copy.sii");
            File.Copy(autosavePath, copyPath, true);

            string hashBefore;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(autosavePath))
            {
                hashBefore = Convert.ToHexString(sha.ComputeHash(stream));
            }

            var sf = new SaveFile();
            sf.Load(copyPath);
            var player = sf.Document.GetFirstByType("player");
            int myVehiclesBefore = Ids(player, "my_vehicles").Count;
            int trailerDefsBefore = Ids(player, "trailer_defs").Count;

            int brokenBefore = CountBrokenPlates(sf.Document);
            int emptyOwnedBefore = CountEmptyOwnedPlates(sf.Document);

            var report = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Console.WriteLine($"[fleet-repair-real] plates={report.LicensePlatesRepaired} " +
                              $"emptyFilled={report.EmptyPlatesFilled} brokenBefore={brokenBefore}");
            Check(report.LicensePlatesRepaired == brokenBefore,
                  "存档里所有被改坏的车牌都被修复");
            Check(report.EmptyPlatesFilled == emptyOwnedBefore,
                  "存档里所有空车牌副本都补上了合法车牌");

            var second = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Check(second.LicensePlatesRepaired == 0 && second.EmptyPlatesFilled == 0,
                  "真实存档重复调用幂等");

            Check(Ids(player, "my_vehicles").Count == myVehiclesBefore &&
                  Ids(player, "trailer_defs").Count == trailerDefsBefore,
                  "修复不动 my_vehicles 与 trailer_defs");

            string outPath = Path.Combine(dir, "autosave_repaired.sii");
            sf.Save(outPath, false);
            Check(!HasBrokenPlateMarkup(File.ReadAllText(outPath)),
                  "保存后的文本没有被改坏的车牌标记");

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            Check(!HasEmptyOwnedPlate(sf2.Document), "重载后自有车没有空车牌");

            string hashAfter;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(autosavePath))
            {
                hashAfter = Convert.ToHexString(sha.ComputeHash(stream));
            }
            Check(hashBefore == hashAfter, "原始 autosave 的 SHA256 未变化（只读使用）");

            failures += TestRepairOnCrashSample(saveDirectory);

            return failures;
        }

        /// <summary>
        /// 用真实崩溃样本（工具的 restore-backup 备份）验证车牌修复：
        /// 修复数量正确、修复后不产生重号、不变量完好、原文件不被改动。
        /// </summary>
        private static int TestRepairOnCrashSample(string saveDirectory)
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-repair-crash] " + label);
                if (!ok) failures++;
            }

            string samplePath = Path.Combine(saveDirectory, "autosave",
                "game.sii.bak.restore-backup-20261205142345");
            if (!File.Exists(samplePath))
            {
                Console.WriteLine("[fleet-repair-crash] SKIP: crash sample not found");
                return 0;
            }

            string dir = CreateTempDir("fleet_repair_crash");
            string copyPath = Path.Combine(dir, "crash_sample_copy.sii");
            File.Copy(samplePath, copyPath, true);

            string hashBefore;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(samplePath))
            {
                hashBefore = Convert.ToHexString(sha.ComputeHash(stream));
            }

            var sf = new SaveFile();
            sf.Load(copyPath);
            var player = sf.Document.GetFirstByType("player");
            int myVehiclesBefore = IdsOf(player, "my_vehicles").Count;
            int trailerDefsBefore = IdsOf(player, "trailer_defs").Count;
            int trucksBefore = IdsOf(player, "trucks").Count;
            int trailersBefore = IdsOf(player, "trailers").Count;
            int wrappersBefore = sf.Document.GetUnitsByType("player_vehicles").Count;
            int duplicatesBefore = CountDuplicatePlates(sf.Document);

            // 崩溃快照是冻结的：这些数字是它的已知状态，用来确认修复没有动结构。
            Check(trucksBefore == 23 && trailersBefore == 17 && myVehiclesBefore == 3 &&
                  wrappersBefore == 4 && trailerDefsBefore == 17,
                  "崩溃样本的已知结构（23 车 / 17 挂 / my_vehicles 3 / 包装 4 / defs 17）");

            int brokenBefore = CountBrokenPlates(sf.Document);
            int emptyBefore = CountEmptyOwnedPlates(sf.Document);

            var report = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Console.WriteLine($"[fleet-repair-crash] broken={brokenBefore} empty={emptyBefore} " +
                              $"repaired={report.LicensePlatesRepaired} filled={report.EmptyPlatesFilled}");
            // brokenBefore 只统计「格式非法」的车牌；另有若干车牌的属性被改坏
            // （标签合法但 height 等属性不一致），同样由修复路径处理，因此用 >=。
            Check(report.LicensePlatesRepaired >= brokenBefore && report.EmptyPlatesFilled == emptyBefore,
                  "崩溃样本里所有格式非法的车牌与空车牌都被处理");

            // 关键回归：同族两块坏车牌修复后不能重号。
            var ownedPlates = new List<string>();
            foreach (string id in IdsOf(player, "trucks"))
            {
                var unit = sf.Document.GetUnitById(id);
                if (unit == null) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) ownedPlates.Add(plate);
            }
            Check(ownedPlates.Count == ownedPlates.Distinct(StringComparer.Ordinal).Count(),
                  "修复后自有车车牌没有重号");
            Check(CountDuplicatePlates(sf.Document) == 0 && duplicatesBefore == 0,
                  "修复后全文档车牌没有重号（纯文本与 HTML 型 alike）");
            Check(IdsOf(player, "trucks").Count == trucksBefore &&
                  IdsOf(player, "trailers").Count == trailersBefore &&
                  IdsOf(player, "my_vehicles").Count == myVehiclesBefore &&
                  sf.Document.GetUnitsByType("player_vehicles").Count == wrappersBefore &&
                  IdsOf(player, "trailer_defs").Count == trailerDefsBefore,
                  "修复没有改动玩家清单、my_vehicles、包装与 trailer_defs");
            Check(!HasInvalidLicensePlate(sf.Document),
                  "修复后所有非空车牌都通过格式校验");
            Check(IdsOf(player, "my_vehicles").Count == myVehiclesBefore &&
                  IdsOf(player, "trailer_defs").Count == trailerDefsBefore,
                  "崩溃样本修复不动 my_vehicles 与 trailer_defs");

            string outPath = Path.Combine(dir, "crash_sample_repaired.sii");
            sf.Save(outPath, false);
            Check(!HasBrokenPlateMarkup(File.ReadAllText(outPath)),
                  "保存后的文本没有被改坏的车牌标记");

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            Check(!HasEmptyOwnedPlate(sf2.Document) && !HasInvalidLicensePlate(sf2.Document),
                  "重载后自有车没有空车牌且车牌全部合法");

            string hashAfter;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(samplePath))
            {
                hashAfter = Convert.ToHexString(sha.ComputeHash(stream));
            }
            Check(hashBefore == hashAfter, "崩溃样本原文件的 SHA256 未变化（只读使用）");

            return failures;
        }

        /// <summary>车库容量 / 空车牌等前置校验的中文提示。</summary>
        private static int TestFleetGarageCapacity()
        {
            int failures = 0;

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.small {\n" +
                " vehicles: 1\n vehicles[0]: _nameless.1.0001.0001\n" +
                " drivers: 0\n trailers: 0\n status: 6\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "garage : garage.free {\n" +
                " vehicles: 1\n vehicles[0]: null\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "garage : garage.full {\n" +
                " vehicles: 2\n vehicles[0]: null\n vehicles[1]: null\n" +
                " drivers: 0\n trailers: 2\n" +
                " trailers[0]: _nameless.1.0002.0001\n trailers[1]: _nameless.1.0002.0002\n" +
                " status: 3\n profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"AA 111AA\"\n accessories: 0\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"\"\n accessories: 0\n}\n" +
                "trailer : _nameless.1.0002.0001 {\n" +
                " trailer_definition: _nameless.1.0004.0001\n accessories: 0\n}\n" +
                "trailer : _nameless.1.0002.0002 {\n" +
                " trailer_definition: _nameless.1.0004.0001\n accessories: 0\n}\n" +
                "trailer_def : _nameless.1.0004.0001 {\n" +
                " source_name: \"trailer_def.scs.box.single\"\n}\n" +
                "player : _nameless.1.0003.0001 {\n" +
                " trucks: 0\n truck_profit_logs: 0\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n}\n" +
                "}\n";

            var doc = SiiParser.Parse(sample, BuiltInSiiSchema.Instance);
            var stockVehicle = new Vehicle(doc.GetUnitById("_nameless.1.0001.0002"), doc);
            var truck = new Vehicle(doc.GetUnitById("_nameless.1.0001.0001"), doc);
            var trailer = new Trailer(doc.GetUnitById("_nameless.1.0002.0001"), doc);

            string fullMessage = string.Empty;
            try
            {
                FleetDuplicator.DuplicateVehicle(doc, truck, new Garage(doc.GetUnitById("garage.small")));
            }
            catch (Exception ex)
            {
                fullMessage = ex.Message;
            }
            bool vehicleOk = fullMessage.Contains("车库已满") && fullMessage.Contains("最多 1 辆");
            Console.WriteLine("[fleet-cap] " + (vehicleOk ? "OK" : "FAIL") + " message='" + fullMessage + "'");
            if (!vehicleOk) failures++;

            string trailerMessage = string.Empty;
            try
            {
                FleetDuplicator.DuplicateTrailer(doc, trailer, new Garage(doc.GetUnitById("garage.full")));
            }
            catch (Exception ex)
            {
                trailerMessage = ex.Message;
            }
            bool trailerOk = trailerMessage.Contains("挂车已满") && trailerMessage.Contains("最多 2 个");
            Console.WriteLine("[fleet-cap] " + (trailerOk ? "OK" : "FAIL") + " message='" + trailerMessage + "'");
            if (!trailerOk) failures++;

            string plateMessage = string.Empty;
            try
            {
                FleetDuplicator.DuplicateVehicle(doc, stockVehicle, new Garage(doc.GetUnitById("garage.free")));
            }
            catch (Exception ex)
            {
                plateMessage = ex.Message;
            }
            bool plateOk = plateMessage.Contains("没有车牌");
            Console.WriteLine("[fleet-cap] " + (plateOk ? "OK" : "FAIL") + " message='" + plateMessage + "'");
            if (!plateOk) failures++;

            return failures;
        }

        /// <summary>trailer_def 校验失败必须发生在任何 AddUnit 之前，文档零变更。</summary>
        private static int TestFleetTrailerDefValidation()
        {
            int failures = 0;

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.target {\n" +
                " vehicles: 1\n vehicles[0]: null\n drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "trailer : _nameless.1.0003.0001 {\n" +
                " slave_trailer: null\n" +
                " license_plate: \"AA 111AA|poland\"\n accessories: 0\n}\n" +
                "player : _nameless.1.0002.0001 {\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n}\n" +
                "}\n";

            var doc = SiiParser.Parse(sample, BuiltInSiiSchema.Instance);
            int unitsBefore = doc.Units.Count;

            var source = new Trailer(doc.GetUnitById("_nameless.1.0003.0001"), doc);
            var target = new Garage(doc.GetUnitById("garage.target"));

            string message = string.Empty;
            try
            {
                FleetDuplicator.DuplicateTrailer(doc, source, target);
            }
            catch (Exception ex)
            {
                message = ex.Message;
            }

            bool ok = message.Contains("缺少 trailer_definition") && doc.Units.Count == unitsBefore;
            Console.WriteLine("[fleet-defguard] " + (ok ? "OK" : "FAIL") +
                              " message='" + message + "' units=" + unitsBefore + "->" + doc.Units.Count);
            if (!ok) failures++;

            return failures;
        }

        /// <summary>
        /// 车牌格式守卫：恰好一个 '|'、国家码非空、标签在白名单内、配对完整；
        /// 改写只动可见文字，标签与国家码逐字节不变。
        /// </summary>
        private static int TestLicensePlateGuard()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[plate-guard] " + label);
                if (!ok) failures++;
            }

            const string luxembourg =
                "<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></align>|luxembourg";
            const string france =
                "AN-476-XG.<offset hshift=5 vshift=-5><img src=/material/ui/lp/france/57.mat color=FFFFFFFF width=16 height=34>|france";
            const string broken =
                "<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></aligo>|luxembourg";
            const string unpaired =
                "<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font>|luxembourg";

            Check(LicensePlateRules.IsValidLicensePlate(luxembourg) &&
                  LicensePlateRules.IsValidLicensePlate(france),
                  "两种合法车牌格式都通过校验");
            Check(!LicensePlateRules.IsValidLicensePlate("TA 6366"),
                  "没有 '|' 的车牌被判为非法");
            Check(!LicensePlateRules.IsValidLicensePlate("TA 6366|"),
                  "国家码为空的车牌被判为非法");
            Check(!LicensePlateRules.IsValidLicensePlate(broken),
                  "未知标签名（</aligo>）被判为非法");
            Check(!LicensePlateRules.IsValidLicensePlate(unpaired),
                  "未配对的标签被判为非法");

            string mutated = LicensePlateRules.MutateVisibleText(luxembourg, plate => false);
            Check(mutated != null &&
                  LicensePlateRules.GetVisibleText(mutated) != LicensePlateRules.GetVisibleText(luxembourg) &&
                  MarkupOf(mutated) == MarkupOf(luxembourg) &&
                  mutated.EndsWith("|luxembourg", StringComparison.Ordinal),
                  "改写只动可见文字：标签与国家码逐字节不变");

            string mutatedImage = LicensePlateRules.MutateVisibleText(france, plate => false);
            Check(mutatedImage != null &&
                  MarkupOf(mutatedImage) == MarkupOf(france) &&
                  mutatedImage.EndsWith("|france", StringComparison.Ordinal) &&
                  LicensePlateRules.GetVisibleText(mutatedImage) != LicensePlateRules.GetVisibleText(france),
                  "图片型车牌只改可见前缀，img 标签与国家码不动");

            string taken = LicensePlateRules.MutateVisibleText(luxembourg, plate => true);
            Check(taken == null, "所有候选都被占用时返回 null（不写坏车牌）");

            // 纯图片车牌（没有可见文字）无法改写：与权威实现一致，保持原样。
            const string imageOnly = "<offset hshift=5 vshift=-5><img src=/material/ui/lp/france/57.mat color=FFFFFFFF width=16 height=34>|france";
            Check(LicensePlateRules.MutateVisibleText(imageOnly, plate => false) == null &&
                  LicensePlateRules.IsValidLicensePlate(imageOnly),
                  "纯图片车牌保持原样且格式合法");

            failures += TestPlateCopyKeepsMarkup();

            return failures;
        }

        /// <summary>
        /// 复制路径必须原样保留 HTML 车牌的 markup（只有可见文字允许变化）。
        /// </summary>
        private static int TestPlateCopyKeepsMarkup()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[plate-guard] " + label);
                if (!ok) failures++;
            }

            const string luxembourg =
                "<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></align>|luxembourg";
            const string france =
                "AN-476-XG.<offset hshift=5 vshift=-5><img src=/material/ui/lp/france/57.mat color=FFFFFFFF width=16 height=34>|france";

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 2\n vehicles[0]: null\n vehicles[1]: null\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"" + luxembourg + "\"\n license_plate_type: truck\n" +
                " accessories: 0\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"" + france + "\"\n license_plate_type: truck\n" +
                " accessories: 0\n}\n" +
                "player : _nameless.1.0003.0001 {\n" +
                " trucks: 2\n" +
                " trucks[0]: _nameless.1.0001.0001\n trucks[1]: _nameless.1.0001.0002\n" +
                " truck_profit_logs: 2\n" +
                " truck_profit_logs[0]: _nameless.1.0004.0001\n truck_profit_logs[1]: _nameless.1.0004.0002\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "profit_log : _nameless.1.0004.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0004.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "}\n";

            var doc = SiiParser.Parse(sample, BuiltInSiiSchema.Instance);
            var garage = new Garage(doc.GetUnitById("garage.g1"));

            var luxCopy = FleetDuplicator.DuplicateVehicle(
                doc, new Vehicle(doc.GetUnitById("_nameless.1.0001.0001"), doc), garage);
            var fraCopy = FleetDuplicator.DuplicateVehicle(
                doc, new Vehicle(doc.GetUnitById("_nameless.1.0001.0002"), doc), garage);

            string luxPlate = luxCopy.Unit.GetString("license_plate");
            string fraPlate = fraCopy.Unit.GetString("license_plate");

            Check(luxPlate.Contains("<align right=148>") && luxPlate.Contains("</font></align>|luxembourg") &&
                  MarkupOf(luxPlate) == MarkupOf(luxembourg) &&
                  LicensePlateRules.GetVisibleText(luxPlate) != LicensePlateRules.GetVisibleText(luxembourg),
                  "复制路径保留卢森堡型车牌的完整 markup");
            Check(fraPlate.Contains("<img src=/material/ui/lp/france/57.mat") &&
                  fraPlate.Contains("height=34") &&
                  MarkupOf(fraPlate) == MarkupOf(france) &&
                  LicensePlateRules.GetVisibleText(fraPlate) != LicensePlateRules.GetVisibleText(france),
                  "复制路径保留图片型车牌的底图与属性");
            Check(LicensePlateRules.IsValidLicensePlate(luxPlate) &&
                  LicensePlateRules.IsValidLicensePlate(fraPlate),
                  "副本车牌通过格式校验");

            return failures;
        }

        /// <summary>The markup part of a plate (everything inside the tags).</summary>
        private static string MarkupOf(string plate)
        {
            var sb = new System.Text.StringBuilder();
            bool inTag = false;
            foreach (char c in plate ?? string.Empty)
            {
                if (c == '<') inTag = true;
                if (inTag) sb.Append(c);
                if (c == '>') inTag = false;
            }
            return sb.ToString();
        }

        /// <summary>
        /// 删除副本：副本车/挂车、它们独占的 profit_log / usage_log / 配件 /
        /// trailer_def 全部移除，原车与原挂车不受影响，幂等。
        /// </summary>
        private static int TestFleetDeleteCopies()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-delete] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 5\n" +
                " vehicles[0]: _nameless.1.0001.0001\n vehicles[1]: _nameless.1.0001.0002\n" +
                " vehicles[2]: _nameless.1.0001.0003\n vehicles[3]: null\n vehicles[4]: null\n" +
                " drivers: 0\n" +
                " trailers: 2\n trailers[0]: _nameless.1.0002.0001\n trailers[1]: _nameless.1.0002.0002\n" +
                " status: 3\n profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"DW 853SA|poland\"\n license_plate_type: truck\n" +
                " accessories: 2\n accessories[0]: _nameless.1.0003.0001\n accessories[1]: _nameless.1.0003.0005\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"DW 853SB|poland\"\n license_plate_type: truck\n" +
                " accessories: 2\n accessories[0]: _nameless.1.0003.0002\n accessories[1]: _nameless.1.0003.0005\n}\n" +
                "vehicle_accessory : _nameless.1.0003.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0003.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle : _nameless.1.0001.0003 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 2\n accessories[0]: _nameless.1.0003.0001\n accessories[1]: _nameless.1.0003.0005\n}\n" +
                "vehicle_accessory : _nameless.1.0003.0005 {\n" +
                " data_path: \"/def/vehicle/truck/shared.sii\"\n refund: 100\n}\n" +
                "trailer : _nameless.1.0002.0001 {\n" +
                " trailer_definition: _nameless.1.0004.0001\n slave_trailer: null\n" +
                " license_plate: \"DW 7949A|poland\"\n license_plate_type: trailer\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0003.0003\n}\n" +
                "trailer : _nameless.1.0002.0002 {\n" +
                " trailer_definition: _nameless.1.0004.0002\n slave_trailer: null\n" +
                " license_plate: \"DW 7949B|poland\"\n license_plate_type: trailer\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0003.0004\n}\n" +
                "vehicle_accessory : _nameless.1.0003.0003 {\n" +
                " data_path: \"/def/vehicle/trailer/chassis.sii\"\n refund: 200\n}\n" +
                "vehicle_accessory : _nameless.1.0003.0004 {\n" +
                " data_path: \"/def/vehicle/trailer/chassis.sii\"\n refund: 200\n}\n" +
                "trailer_def : _nameless.1.0004.0001 {\n" +
                " source_name: \"trailer_def.scs.box.single\"\n}\n" +
                "trailer_def : _nameless.1.0004.0002 {\n" +
                " source_name: \"trailer_def.scs.box.single\"\n}\n" +
                "profit_log : _nameless.1.0005.0001 {\n" +
                " stats_data: 0\n acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0005.0002 {\n" +
                " stats_data: 0\n acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0005.0003 {\n" +
                " stats_data: 0\n acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "trailer_utilization_log : _nameless.1.0006.0001 {\n" +
                " entries: 0\n total_driven_distance_km: 0\n" +
                " total_transported_cargoes: 0\n total_transported_weight: 0\n}\n" +
                "trailer_utilization_log : _nameless.1.0006.0002 {\n" +
                " entries: 0\n total_driven_distance_km: 0\n" +
                " total_transported_cargoes: 0\n total_transported_weight: 0\n}\n" +
                "player_vehicles : _nameless.1.0008.0001 {\n" +
                " vehicle: _nameless.1.0001.0001\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0002 {\n" +
                " vehicle: _nameless.1.0001.0001\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0003 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0004 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0005 {\n" +
                " vehicle: _nameless.1.0001.0002\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0006 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: _nameless.1.0002.0002\n" +
                " stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "player_vehicles : _nameless.1.0008.0007 {\n" +
                " vehicle: null\n" +
                " stored_vehicle_placement: (0, 0, 0) (1; 0, 0, 0)\n" +
                " stored_vehicle_city: null\n stored_vehicle_country: null\n" +
                " trailer: null\n stored_trailer_placements: 0\n stored_trailer_attached: false\n}\n" +
                "driver_ai : driver.1 {\n assigned_truck: null\n assigned_trailer: null\n}\n" +
                "player : _nameless.1.0007.0001 {\n" +
                " trucks: 3\n" +
                " trucks[0]: _nameless.1.0001.0001\n trucks[1]: _nameless.1.0001.0002\n" +
                " trucks[2]: _nameless.1.0001.0003\n" +
                " truck_profit_logs: 3\n" +
                " truck_profit_logs[0]: _nameless.1.0005.0001\n truck_profit_logs[1]: _nameless.1.0005.0002\n" +
                " truck_profit_logs[2]: _nameless.1.0005.0003\n" +
                " trailers: 2\n" +
                " trailers[0]: _nameless.1.0002.0001\n trailers[1]: _nameless.1.0002.0002\n" +
                " trailer_utilization_logs: 2\n" +
                " trailer_utilization_logs[0]: _nameless.1.0006.0001\n" +
                " trailer_utilization_logs[1]: _nameless.1.0006.0002\n" +
                " trailer_defs: 2\n" +
                " trailer_defs[0]: _nameless.1.0004.0001\n trailer_defs[1]: _nameless.1.0004.0002\n" +
                " my_vehicles: 6\n" +
                " my_vehicles[0]: _nameless.1.0008.0002\n" +
                " my_vehicles[1]: _nameless.1.0008.0003\n" +
                " my_vehicles[2]: _nameless.1.0008.0004\n" +
                " my_vehicles[3]: _nameless.1.0008.0005\n" +
                " my_vehicles[4]: _nameless.1.0008.0006\n" +
                " my_vehicles[5]: _nameless.1.0008.0007\n" +
                " assigned_vehicles: _nameless.1.0008.0001\n" +
                " drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_delete");
            string path = Path.Combine(dir, "delete.sii");
            File.WriteAllText(path, sample);

            var sf = new SaveFile();
            sf.Load(path);
            var player = sf.Document.GetFirstByType("player");
            var garage = sf.Document.GetUnitById("garage.g1");

            // 工具写的 profit_log（history_age）+ 克隆出来的 trailer_def —— 两者都是
            // 「能被证明是副本」的证据，游戏自己写的存档不会出现。
            MarkTruckAsToolCopy(sf.Document, player, "_nameless.1.0001.0002");

            string driverBefore = sf.Document.GetUnitsByType("driver_ai")
                .Select(d => d.Id + ":" + d.GetString("assigned_truck") + ":" + d.GetString("assigned_trailer"))
                .Aggregate(string.Empty, (a, b) => a + "|" + b);

            var preview = FleetCopyDeleter.PreviewCopies(sf.Document);
            Check(preview.TrucksDeleted == 1 && preview.TrailersDeleted == 1 &&
                  preview.EmptyPlateCopies == 1 && preview.LowConfidenceCopies.Count == 1,
                  "预览：默认 1 辆空牌卡车副本 + 1 辆克隆 def 挂车副本，另有 1 辆 history_age:0 低置信");

            // 低置信项默认不删：只有显式确认才纳入删除。
            var report = FleetCopyDeleter.DeleteCopies(sf.Document, null, true);
            Check(report.TrucksDeleted == 2 && report.TrailersDeleted == 1 &&
                  report.EmptyPlateCopies == 1,
                  "显式确认后删除 2 辆卡车副本（含 1 辆无牌副本）与 1 辆挂车副本");

            var trucks = Ids(player, "trucks");
            var trailers = Ids(player, "trailers");
            var profitLogs = Ids(player, "truck_profit_logs");
            var usageLogs = Ids(player, "trailer_utilization_logs");
            var trailerDefs = Ids(player, "trailer_defs");
            Check(trucks.Count == 1 && trucks[0] == "_nameless.1.0001.0001",
                  "player.trucks 只剩原车");
            Check(trailers.Count == 1 && trailers[0] == "_nameless.1.0002.0001",
                  "player.trailers 只剩原挂车");
            Check(profitLogs.Count == 1 && profitLogs[0] == "_nameless.1.0005.0001" &&
                  usageLogs.Count == 1 && usageLogs[0] == "_nameless.1.0006.0001",
                  "平行数组里的日志条目同步移除");
            Check(trailerDefs.Count == 1 && trailerDefs[0] == "_nameless.1.0004.0001",
                  "只被副本使用的 trailer_def 已从 trailer_defs 注销");

            Check(sf.Document.GetUnitById("_nameless.1.0001.0002") == null &&
                  sf.Document.GetUnitById("_nameless.1.0001.0003") == null &&
                  sf.Document.GetUnitById("_nameless.1.0002.0002") == null &&
                  sf.Document.GetUnitById("_nameless.1.0005.0002") == null &&
                  sf.Document.GetUnitById("_nameless.1.0005.0003") == null &&
                  sf.Document.GetUnitById("_nameless.1.0006.0002") == null,
                  "副本车/挂车与它们专属的 profit_log / usage_log 已删除");
            Check(sf.Document.GetUnitById("_nameless.1.0003.0002") == null &&
                  sf.Document.GetUnitById("_nameless.1.0003.0004") == null &&
                  sf.Document.GetUnitById("_nameless.1.0004.0002") == null,
                  "副本独占的配件与 trailer_def 单元已删除");
            Check(sf.Document.GetUnitById("_nameless.1.0003.0001") != null &&
                  sf.Document.GetUnitById("_nameless.1.0003.0005") != null &&
                  sf.Document.GetUnitById("_nameless.1.0004.0001") != null,
                  "原车的配件、共用配件与原 trailer_def 保留");

            var myVehicles = Ids(player, "my_vehicles");
            Check(myVehicles.Count == 3,
                  "player.my_vehicles 长度恢复为 3（三个模式槽位）");
            Check(sf.Document.GetUnitById("_nameless.1.0008.0001") != null &&
                  sf.Document.GetUnitById("_nameless.1.0008.0002") != null &&
                  sf.Document.GetUnitById("_nameless.1.0008.0003") != null &&
                  sf.Document.GetUnitById("_nameless.1.0008.0004") != null,
                  "指向真实车辆的模式槽位包装完全未被修改或删除");
            Check(sf.Document.GetUnitById("_nameless.1.0008.0001").GetReference("vehicle") == "_nameless.1.0001.0001" &&
                  player.GetReference("assigned_vehicles") == "_nameless.1.0008.0001",
                  "assigned_vehicles 指向的包装原样保留");
            Check(sf.Document.GetUnitById("_nameless.1.0008.0005") == null &&
                  sf.Document.GetUnitById("_nameless.1.0008.0006") == null &&
                  sf.Document.GetUnitById("_nameless.1.0008.0007") == null,
                  "指向被删副本的多余包装与失效的空包装已删除");
            Check(report.WrappersDeleted >= 2,
                  "删除报告统计了清理掉的包装数量");

            var slots = garage.GetArrayItems("vehicles");
            Check(slots.Count == 5 &&
                  string.IsNullOrEmpty(slots[1].AsReferenceId()) &&
                  string.IsNullOrEmpty(slots[2].AsReferenceId()),
                  "车库车位槽位恢复为 null，长度不变");
            Check(garage.GetArrayItems("trailers").Count == 1,
                  "车库挂车数组移除副本项");

            string driverAfter = sf.Document.GetUnitsByType("driver_ai")
                .Select(d => d.Id + ":" + d.GetString("assigned_truck") + ":" + d.GetString("assigned_trailer"))
                .Aggregate(string.Empty, (a, b) => a + "|" + b);
            Check(driverAfter == driverBefore, "driver_ai 的 assigned_truck/assigned_trailer 未变");

            var second = FleetCopyDeleter.DeleteCopies(sf.Document);
            Check(second.TrucksDeleted == 0 && second.TrailersDeleted == 0,
                  "重复调用是幂等的（第二次删除数为 0）");
            Check(Ids(player, "trucks").Count == 1 && Ids(player, "trailers").Count == 1,
                  "重复调用不会误删原车");

            string outPath = Path.Combine(dir, "delete.out.sii");
            sf.Save(outPath, false);
            var sf2 = new SaveFile();
            sf2.Load(outPath);
            var player2 = sf2.Document.GetFirstByType("player");
            Check(Ids(player2, "trucks").Count == 1 && Ids(player2, "trailers").Count == 1 &&
                  Ids(player2, "trailer_defs").Count == 1 &&
                  Ids(player2, "my_vehicles").Count == 3 &&
                  sf2.Document.GetUnitById("_nameless.1.0001.0001") != null &&
                  sf2.Document.GetUnitById("_nameless.1.0002.0001") != null &&
                  sf2.Document.GetUnitById("_nameless.1.0001.0002") == null,
                  "重载后删除结果保持不变");

            return failures;
        }

        /// <summary>
        /// 真实存档（用户 autosave）只读副本上的「删除副本」端到端回归。
        /// </summary>
        private static int TestFleetDeleteRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[fleet-delete-real] SKIP: real save not found");
                return 0;
            }

            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-delete-real] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string slotDirectory = Path.GetDirectoryName(RealSavePath) ?? string.Empty;
            string saveDirectory = string.IsNullOrEmpty(slotDirectory)
                ? string.Empty
                : Path.GetDirectoryName(slotDirectory) ?? string.Empty;
            if (string.IsNullOrEmpty(saveDirectory))
            {
                Console.WriteLine("[fleet-delete-real] SKIP: cannot locate save directory");
                return 0;
            }

            string autosavePath = Path.Combine(saveDirectory, "autosave", "game.sii");
            if (!File.Exists(autosavePath))
            {
                Console.WriteLine("[fleet-delete-real] SKIP: autosave not found");
                return 0;
            }

            string dir = CreateTempDir("fleet_delete_real");
            string copyPath = Path.Combine(dir, "autosave_readonly_copy.sii");
            File.Copy(autosavePath, copyPath, true);

            string hashBefore;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(autosavePath))
            {
                hashBefore = Convert.ToHexString(sha.ComputeHash(stream));
            }

            var sf = new SaveFile();
            sf.Load(copyPath);
            var player = sf.Document.GetFirstByType("player");

            int trucksBefore = Ids(player, "trucks").Count;
            int trailersBefore = Ids(player, "trailers").Count;
            int myVehiclesBefore = Ids(player, "my_vehicles").Count;
            int trailerDefsBefore = Ids(player, "trailer_defs").Count;

            string driverBefore = sf.Document.GetUnitsByType("driver_ai")
                .Select(d => d.Id + ":" + d.GetString("assigned_truck") + ":" + d.GetString("assigned_trailer"))
                .Aggregate(string.Empty, (a, b) => a + "|" + b);

            var preview = FleetCopyDeleter.PreviewCopies(sf.Document);
            Console.WriteLine($"[fleet-delete-real] copies trucks={preview.TrucksDeleted} trailers={preview.TrailersDeleted}");
            Check(preview.TrucksDeleted >= 0 && preview.TrailersDeleted >= 0,
                  "真实存档副本预览可用");

            var report = FleetCopyDeleter.DeleteCopies(sf.Document);
            Console.WriteLine($"[fleet-delete-real] deleted trucks={report.TrucksDeleted} trailers={report.TrailersDeleted} " +
                              $"wrappers={report.WrappersDeleted} defs={report.TrailerDefinitionsDeleted}");

            var trucksAfter = Ids(player, "trucks");
            var trailersAfter = Ids(player, "trailers");
            var myVehiclesAfter = Ids(player, "my_vehicles");
            var trailerDefsAfter = Ids(player, "trailer_defs");

            Check(trucksAfter.Count == trucksBefore - report.TrucksDeleted &&
                  trailersAfter.Count == trailersBefore - report.TrailersDeleted &&
                  report.TrucksDeleted == preview.TrucksDeleted &&
                  report.TrailersDeleted == preview.TrailersDeleted,
                  "删除后玩家清单回到原始数量");
            Check(myVehiclesAfter.Count == 3,
                  "player.my_vehicles 回到 3（每种车型模式一个槽位）");
            Check(trailerDefsAfter.Count == trailerDefsBefore - report.TrailerDefinitionsDeleted &&
                  trailerDefsAfter.Count == trailerDefsAfter.Distinct(StringComparer.Ordinal).Count(),
                  "trailer_defs 只剩仍然被使用的定义且没有重复");

            var leftovers = FleetWrapperRepair.DetectCopyCandidates(
                sf.Document, trucksAfter, new HashSet<string>(StringComparer.Ordinal), false);
            var leftoverTrailers = FleetWrapperRepair.DetectCopyCandidates(
                sf.Document, trailersAfter, new HashSet<string>(StringComparer.Ordinal), true);
            Check(leftovers.Count == 0 && leftoverTrailers.Count == 0,
                  "存档里不再有可识别的副本");

            string driverAfter = sf.Document.GetUnitsByType("driver_ai")
                .Select(d => d.Id + ":" + d.GetString("assigned_truck") + ":" + d.GetString("assigned_trailer"))
                .Aggregate(string.Empty, (a, b) => a + "|" + b);
            Check(driverAfter == driverBefore, "driver_ai 的 assigned_truck/assigned_trailer 未变");

            string outPath = Path.Combine(dir, "autosave_cleaned.sii");
            sf.Save(outPath, false);

            var sf2 = new SaveFile();
            sf2.Load(outPath);
            var player2 = sf2.Document.GetFirstByType("player");
            Check(Ids(player2, "my_vehicles").Count == 3 &&
                  Ids(player2, "trailer_defs").Count == Ids(player2, "trailer_defs").Distinct(StringComparer.Ordinal).Count() &&
                  !HasEmptyOwnedPlate(sf2.Document),
                  "重载后 my_vehicles 为 3、trailer_defs 无重复、自有车没有空车牌");

            string hashAfter;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(autosavePath))
            {
                hashAfter = Convert.ToHexString(sha.ComputeHash(stream));
            }
            Check(hashBefore == hashAfter, "原始 autosave 的 SHA256 未变化（只读使用）");

            return failures;
        }
        /// <summary>
        /// 顺序依赖回归：先「修复车牌」再「删除副本」。
        /// <para>
        /// 修好车牌后，副本不再满足「车牌与某辆原车差一个字符」的识别特征；
        /// 修复时记住的副本 id 必须让删除功能继续认出它们，否则用户点完修复
        /// 再点删除会「找不到副本」，旧副本就留在存档里了。
        /// </para>
        /// </summary>
        private static int TestFleetRepairThenDelete()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-order] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 5\n" +
                " vehicles[0]: _nameless.1.0001.0001\n vehicles[1]: _nameless.1.0001.0002\n" +
                " vehicles[2]: null\n vehicles[3]: null\n vehicles[4]: null\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></align>|luxembourg\"\n" +
                " license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0001\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></aligo>|luxembourg\"\n" +
                " license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0002\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "profit_log : _nameless.1.0003.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0003.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "player : _nameless.1.0004.0001 {\n" +
                " trucks: 2\n" +
                " trucks[0]: _nameless.1.0001.0001\n trucks[1]: _nameless.1.0001.0002\n" +
                " truck_profit_logs: 2\n" +
                " truck_profit_logs[0]: _nameless.1.0003.0001\n truck_profit_logs[1]: _nameless.1.0003.0002\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_order");
            string path = Path.Combine(dir, "order.sii");
            File.WriteAllText(path, sample);

            var sf = new SaveFile();
            sf.Load(path);
            var player = sf.Document.GetFirstByType("player");

            // 工具写的 profit_log（history_age）—— 与车牌形态无关的副本指纹。
            MarkTruckAsToolCopy(sf.Document, player, "_nameless.1.0001.0002");

            // 先修复车牌：副本的坏标记被修好，识别特征随之消失。
            var repair = FleetDuplicator.RepairCopyLicensePlates(sf.Document);
            Check(repair.LicensePlatesRepaired == 1 && repair.RepairedCopyIds.Count == 1,
                  "修复车牌时记下了被识别的副本 id");

            string repairedPlate = sf.Document.GetUnitById("_nameless.1.0001.0002").GetString("license_plate");
            Check(!repairedPlate.Contains("</aligo>") && LicensePlateRules.IsValidLicensePlate(repairedPlate),
                  "副本车牌已修成合法车牌");

            // 再删除副本：靠记住的 id 仍能认出它。
            var preview = FleetDuplicator.PreviewCopies(sf.Document, repair.RepairedCopyIds);
            Check(preview.TrucksDeleted == 1,
                  "修复之后仍能凭记住的 id 预览到那辆副本");

            var report = FleetDuplicator.DeleteCopies(sf.Document, repair.RepairedCopyIds);
            Check(report.TrucksDeleted == 1 && Ids(player, "trucks").Count == 1 &&
                  Ids(player, "trucks")[0] == "_nameless.1.0001.0001",
                  "先修复再删除：副本仍被删掉，只剩原车");
            Check(sf.Document.GetUnitById("_nameless.1.0001.0001") != null &&
                  sf.Document.GetUnitById("_nameless.1.0001.0002") == null,
                  "原车保留、副本 unit 删除");

            var second = FleetDuplicator.DeleteCopies(sf.Document, repair.RepairedCopyIds);
            Check(second.TrucksDeleted == 0, "重复删除是幂等的");

            string outPath = Path.Combine(dir, "order.out.sii");
            sf.Save(outPath, false);
            var sf2 = new SaveFile();
            sf2.Load(outPath);
            Check(Ids(sf2.Document.GetFirstByType("player"), "trucks").Count == 1,
                  "重载后只剩原车");

            return failures;
        }
        /// <summary>
        /// 顺序无关性：先「修复车牌」再「删除副本」与先删后修，结果必须一致。
        /// <para>
        /// 修好车牌后副本不再满足「车牌与某辆原车差一个字符」的识别特征；修复时
        /// 记下的副本 id（工具侧清单 + 会话记忆）必须让删除功能继续认出它们。
        /// </para>
        /// </summary>
        private static int TestFleetOrderIndependence()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-order] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            // 1 辆原车 + 2 辆副本（一辆坏 markup、一辆空牌），配置与原车相同。
            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 5\n" +
                " vehicles[0]: _nameless.1.0001.0001\n vehicles[1]: _nameless.1.0001.0002\n" +
                " vehicles[2]: _nameless.1.0001.0003\n vehicles[3]: null\n vehicles[4]: null\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.1.0001.0001 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></align>|luxembourg\"\n" +
                " license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0001\n}\n" +
                "vehicle : _nameless.1.0001.0002 {\n" +
                " license_plate: \"<align right=148><font xscale=1.15 yscale=1.15>TA 6366</font></aligo>|luxembourg\"\n" +
                " license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0002\n}\n" +
                "vehicle : _nameless.1.0001.0003 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.1.0002.0003\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.1.0002.0003 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "profit_log : _nameless.1.0003.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0003.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "profit_log : _nameless.1.0003.0003 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n\n}\n" +
                "player : _nameless.1.0004.0001 {\n" +
                " trucks: 3\n" +
                " trucks[0]: _nameless.1.0001.0001\n trucks[1]: _nameless.1.0001.0002\n" +
                " trucks[2]: _nameless.1.0001.0003\n" +
                " truck_profit_logs: 3\n" +
                " truck_profit_logs[0]: _nameless.1.0003.0001\n truck_profit_logs[1]: _nameless.1.0003.0002\n" +
                " truck_profit_logs[2]: _nameless.1.0003.0003\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_order_independence");

            // --- 顺序 B：先修复，再删除 ---
            string pathB = Path.Combine(dir, "order_b.sii");
            File.WriteAllText(pathB, sample);
            var sfB = new SaveFile();
            sfB.Load(pathB);
            var playerB = sfB.Document.GetFirstByType("player");
            MarkTruckAsToolCopy(sfB.Document, playerB, "_nameless.1.0001.0002");

            var ledgerB = new CopyLedger(Path.Combine(dir, "ledger_b.json"));
            var repairB = FleetDuplicator.RepairCopyLicensePlates(sfB.Document);
            ledgerB.Remember(pathB, repairB.RepairedCopyIds);

            var previewB = FleetDuplicator.PreviewCopies(sfB.Document, ledgerB.KnownCopies(pathB));
            Check(previewB.TrucksDeleted == 2,
                  "先修复后删除：靠工具侧清单仍能认出 2 辆副本");

            var deleteB = FleetDuplicator.DeleteCopies(sfB.Document, ledgerB.KnownCopies(pathB));
            Check(deleteB.TrucksDeleted == 2 && Ids(playerB, "trucks").Count == 1 &&
                  Ids(playerB, "trucks")[0] == "_nameless.1.0001.0001",
                  "先修复后删除：副本全删，只剩原车");

            // --- 顺序 A：先删除，再修复 ---
            string pathA = Path.Combine(dir, "order_a.sii");
            File.WriteAllText(pathA, sample);
            var sfA = new SaveFile();
            sfA.Load(pathA);
            var playerA = sfA.Document.GetFirstByType("player");
            MarkTruckAsToolCopy(sfA.Document, playerA, "_nameless.1.0001.0002");

            var ledgerA = new CopyLedger(Path.Combine(dir, "ledger_a.json"));
            var previewA = FleetDuplicator.PreviewCopies(sfA.Document, ledgerA.KnownCopies(pathA));
            Check(previewA.TrucksDeleted == 2, "先删除后修复：直接认出 2 辆副本");

            var deleteA = FleetDuplicator.DeleteCopies(sfA.Document, ledgerA.KnownCopies(pathA));
            Check(deleteA.TrucksDeleted == 2 && Ids(playerA, "trucks").Count == 1,
                  "先删除后修复：副本全删，只剩原车");

            var repairA = FleetDuplicator.RepairCopyLicensePlates(sfA.Document);
            Check(repairA.LicensePlatesRepaired == 0 && repairA.EmptyPlatesFilled == 0,
                  "先删除后修复：已经没有需要修的车牌");

            // 两种顺序的最终状态必须一致
            var trucksB = Ids(playerB, "trucks");
            var trucksA = Ids(playerA, "trucks");
            Check(trucksA.Count == trucksB.Count &&
                  string.Join(",", trucksA) == string.Join(",", trucksB) &&
                  sfA.Document.GetUnitById("_nameless.1.0001.0001") != null &&
                  sfB.Document.GetUnitById("_nameless.1.0001.0001") != null &&
                  sfA.Document.GetUnitById("_nameless.1.0001.0002") == null &&
                  sfB.Document.GetUnitById("_nameless.1.0001.0002") == null &&
                  sfA.Document.GetUnitById("_nameless.1.0001.0003") == null &&
                  sfB.Document.GetUnitById("_nameless.1.0001.0003") == null,
                  "两种顺序的最终结果完全一致：原车保留、副本清除");

            // --- 工具侧清单本身 ---
            ledgerB.Remember(pathB, new[] { "_nameless.1.0001.9999" });
            Check(ledgerB.KnownCopies(pathB).Contains("_nameless.1.0001.9999"),
                  "清单能记住副本 id");
            ledgerB.Forget(pathB, new[] { "_nameless.1.0001.9999" });
            Check(!ledgerB.KnownCopies(pathB).Contains("_nameless.1.0001.9999"),
                  "删除后清单能注销副本 id");
            string otherSlot = Path.Combine(dir, "other_slot");
            Directory.CreateDirectory(otherSlot);
            Check(ledgerB.KnownCopies(Path.Combine(otherSlot, "game.sii")).Count == 0,
                  "清单按存档所在槽位目录隔离（不同槽位互不串号）");

            return failures;
        }
        /// <summary>
        /// 真实崩溃样本上的顺序无关性：先删后修 与 先修后删，最终状态必须一致。
        /// </summary>
        private static int TestFleetOrderRealSave()
        {
            if (!File.Exists(RealSavePath))
            {
                Console.WriteLine("[fleet-order-real] SKIP: real save not found");
                return 0;
            }

            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-order-real] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string slotDirectory = Path.GetDirectoryName(RealSavePath) ?? string.Empty;
            string saveDirectory = string.IsNullOrEmpty(slotDirectory)
                ? string.Empty
                : Path.GetDirectoryName(slotDirectory) ?? string.Empty;
            if (string.IsNullOrEmpty(saveDirectory))
            {
                Console.WriteLine("[fleet-order-real] SKIP: cannot locate save directory");
                return 0;
            }

            string samplePath = Path.Combine(saveDirectory, "autosave",
                "game.sii.bak.restore-backup-20261205142345");
            if (!File.Exists(samplePath))
            {
                Console.WriteLine("[fleet-order-real] SKIP: crash sample not found");
                return 0;
            }

            string dir = CreateTempDir("fleet_order_real");
            string hashBefore;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(samplePath))
            {
                hashBefore = Convert.ToHexString(sha.ComputeHash(stream));
            }

            // 顺序 A：先删除，后修复。
            string pathA = Path.Combine(dir, "order_a.sii");
            File.Copy(samplePath, pathA, true);
            var sfA = new SaveFile();
            sfA.Load(pathA);
            var ledgerA = new CopyLedger(Path.Combine(dir, "ledger_a.json"));

            var previewA = FleetDuplicator.PreviewCopies(sfA.Document, ledgerA.KnownCopies(pathA));
            Check(previewA.TrucksDeleted == 3 && previewA.TrailersDeleted == 10 &&
                  previewA.LowConfidenceCopies.Count == 3,
                  "崩溃样本：先删后修 —— 默认预览 3 车（客观坏牌）+ 10 挂可证明副本，另有 3 辆车低置信");

            // 先删后修：默认只删可证明副本；低置信那几辆显式确认后才删。
            var defaultA = FleetDuplicator.DeleteCopies(sfA.Document, ledgerA.KnownCopies(pathA));
            Check(defaultA.TrucksDeleted == 3 && defaultA.TrailersDeleted == 10,
                  "崩溃样本：先删后修 —— 默认只删 3 车（客观坏牌）+ 10 挂可证明副本");
            var deleteA = FleetDuplicator.DeleteCopies(sfA.Document, ledgerA.KnownCopies(pathA), true);
            Check(deleteA.TrucksDeleted == 3 && deleteA.TrailersDeleted == 0,
                  "崩溃样本：先删后修 —— 显式确认后补删 3 辆低置信车（1 辆 history_age + 2 辆模板不一致）");

            var playerA = sfA.Document.GetFirstByType("player");
            Check(Ids(playerA, "trucks").Count == 17 && Ids(playerA, "trailers").Count == 7 &&
                  Ids(playerA, "my_vehicles").Count == 3 && Ids(playerA, "trailer_defs").Count == 7,
                  "崩溃样本：先删后修 —— 回到 17 车 / 7 挂 / my_vehicles 3 / trailer_defs 7");

            var repairA = FleetDuplicator.RepairCopyLicensePlates(sfA.Document);
            Check(repairA.LicensePlatesRepaired == 0 && repairA.EmptyPlatesFilled == 0,
                  "崩溃样本：先删后修 —— 已经没有需要修的车牌");

            // 顺序 B：先修复，后删除（靠工具侧清单认出副本）。
            string pathB = Path.Combine(dir, "order_b.sii");
            File.Copy(samplePath, pathB, true);
            var sfB = new SaveFile();
            sfB.Load(pathB);
            var ledgerB = new CopyLedger(Path.Combine(dir, "ledger_b.json"));

            var repairB = FleetDuplicator.RepairCopyLicensePlates(sfB.Document);
            ledgerB.Remember(pathB, repairB.RepairedCopyIds);
            Check(repairB.LicensePlatesRepaired == 5 && repairB.EmptyPlatesFilled == 1 &&
                  repairB.RepairedCopyIds.Count == 16,
                  "崩溃样本：先修后删 —— 修好 5 块坏牌、1 辆空牌并记住 16 辆副本");

            var deleteB = FleetDuplicator.DeleteCopies(sfB.Document, ledgerB.KnownCopies(pathB));
            Check(deleteB.TrucksDeleted == 6 && deleteB.TrailersDeleted == 10,
                  "崩溃样本：先修后删 —— 仍然删掉 6 车 + 10 挂");

            var playerB = sfB.Document.GetFirstByType("player");
            Check(Ids(playerB, "trucks").Count == 17 && Ids(playerB, "trailers").Count == 7 &&
                  Ids(playerB, "my_vehicles").Count == 3 && Ids(playerB, "trailer_defs").Count == 7,
                  "崩溃样本：先修后删 —— 同样回到 17 车 / 7 挂 / my_vehicles 3 / trailer_defs 7");

            Check(!HasEmptyOwnedPlate(sfB.Document) && !HasInvalidLicensePlate(sfB.Document) &&
                  CountDuplicatePlates(sfB.Document) == 0,
                  "崩溃样本：先修后删 —— 车牌全部合法、无空牌、无重号");

            string hashAfter;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(samplePath))
            {
                hashAfter = Convert.ToHexString(sha.ComputeHash(stream));
            }
            Check(hashBefore == hashAfter, "崩溃样本原文件的 SHA256 未变化（只读使用）");

            return failures;
        }
        /// <summary>
        /// 不得误删原车：两辆配置完全相同、都是原车、车牌恰好差一字符 —— 游戏允许
        /// 玩家拥有多辆同款车，这种组合绝不能被当成副本删除。
        /// </summary>
        private static int TestFleetDoesNotDeleteOriginals()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-nosafe] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 3\n" +
                " vehicles[0]: _nameless.2.0001.0001\n vehicles[1]: _nameless.2.0001.0002\n" +
                " vehicles[2]: _nameless.2.0001.0003\n" +
                " drivers: 0\n trailers: 2\n" +
                " trailers[0]: _nameless.2.0002.0001\n trailers[1]: _nameless.2.0002.0002\n" +
                " status: 3\n profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.2.0001.0001 {\n" +
                " license_plate: \"DW 853SA|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.2.0003.0001\n}\n" +
                "vehicle : _nameless.2.0001.0002 {\n" +
                " license_plate: \"DW 853SB|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.2.0003.0002\n}\n" +
                "vehicle : _nameless.2.0001.0003 {\n" +
                " license_plate: \"DW 853SC|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.2.0003.0002\n}\n" +
                "vehicle_accessory : _nameless.2.0003.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.2.0003.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "trailer : _nameless.2.0002.0001 {\n" +
                " trailer_definition: _nameless.2.0004.0001\n slave_trailer: null\n" +
                " license_plate: \"DWR V567|poland\"\n license_plate_type: trailer\n" +
                " accessories: 1\n accessories[0]: _nameless.2.0005.0001\n}\n" +
                "trailer : _nameless.2.0002.0002 {\n" +
                " trailer_definition: _nameless.2.0004.0001\n slave_trailer: null\n" +
                " license_plate: \"DWR V568|poland\"\n license_plate_type: trailer\n" +
                " accessories: 1\n accessories[0]: _nameless.2.0005.0002\n}\n" +
                "vehicle_accessory : _nameless.2.0005.0001 {\n" +
                " data_path: \"/def/vehicle/trailer/chassis.sii\"\n refund: 200\n}\n" +
                "vehicle_accessory : _nameless.2.0005.0002 {\n" +
                " data_path: \"/def/vehicle/trailer/chassis.sii\"\n refund: 200\n}\n" +
                "trailer_def : _nameless.2.0004.0001 {\n" +
                " source_name: \"trailer_def.scs.livestock.single_3b.belly_stl\"\n}\n" +
                "profit_log : _nameless.2.0006.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.2.0006.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.2.0006.0003 {\n stats_data: 1\n" +
                " stats_data[0]: _nameless.2.0009.0001\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: 0\n}\n" +
                "trailer_utilization_log : _nameless.2.0007.0001 {\n entries: 0\n" +
                " total_driven_distance_km: 0\n total_transported_cargoes: 0\n total_transported_weight: 0\n}\n" +
                "trailer_utilization_log : _nameless.2.0007.0002 {\n entries: 0\n" +
                " total_driven_distance_km: 0\n total_transported_cargoes: 0\n total_transported_weight: 0\n}\n" +
                "player : _nameless.2.0008.0001 {\n" +
                " trucks: 3\n" +
                " trucks[0]: _nameless.2.0001.0001\n trucks[1]: _nameless.2.0001.0002\n" +
                " trucks[2]: _nameless.2.0001.0003\n" +
                " truck_profit_logs: 3\n" +
                " truck_profit_logs[0]: _nameless.2.0006.0001\n truck_profit_logs[1]: _nameless.2.0006.0002\n" +
                " truck_profit_logs[2]: _nameless.2.0006.0003\n" +
                " trailers: 2\n" +
                " trailers[0]: _nameless.2.0002.0001\n trailers[1]: _nameless.2.0002.0002\n" +
                " trailer_utilization_logs: 2\n" +
                " trailer_utilization_logs[0]: _nameless.2.0007.0001\n" +
                " trailer_utilization_logs[1]: _nameless.2.0007.0002\n" +
                " trailer_defs: 1\n trailer_defs[0]: _nameless.2.0004.0001\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_nosafe");
            string path = Path.Combine(dir, "nosafe.sii");
            File.WriteAllText(path, sample);

            var sf = new SaveFile();
            sf.Load(path);
            var player = sf.Document.GetFirstByType("player");

            var preview = FleetDuplicator.PreviewCopies(sf.Document);
            Check(preview.TrucksDeleted == 0 && preview.TrailersDeleted == 0,
                  "同配置、车牌仅差一字符的原车不会被当成副本");

            var report = FleetDuplicator.DeleteCopies(sf.Document);
            Check(report.TrucksDeleted == 0 && report.TrailersDeleted == 0 &&
                  Ids(player, "trucks").Count == 3 && Ids(player, "trailers").Count == 2,
                  "删除操作不会动这些原车（含 history_age=0 但有统计条目的那辆）");

            Check(sf.Document.GetUnitById("_nameless.2.0001.0003")?.GetString("license_plate") == "DW 853SC|poland" &&
                  sf.Document.GetUnitById("_nameless.2.0001.0001")?.GetString("license_plate") == "DW 853SA|poland" &&
                  sf.Document.GetUnitById("_nameless.2.0001.0002")?.GetString("license_plate") == "DW 853SB|poland" &&
                  sf.Document.GetUnitById("_nameless.2.0002.0001")?.GetString("license_plate") == "DWR V567|poland" &&
                  sf.Document.GetUnitById("_nameless.2.0002.0002")?.GetString("license_plate") == "DWR V568|poland",
                  "原车车牌一字未改");

            return failures;
        }
        /// <summary>
        /// 扫存档目录里的明文存档：每一次删除预览的命中项，都必须能给出**独立于
        /// 判据实现**的可证明证据。
        /// <para>
        /// 这条断言的价值在于：将来若有人为了「让顺序无关」而放宽判据（例如退回到
        /// 「同配置 + 车牌差一字符」），本测试会用自己独立实现的取证逻辑把它挡下来
        /// —— 宁可漏删，绝不误删原车。
        /// </para>
        /// </summary>
        private static int TestFleetPreviewAlwaysProvable()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-provable] " + label);
                if (!ok) failures++;
            }

            string profileDirectory = FindProfileDirectory();
            if (string.IsNullOrEmpty(profileDirectory))
            {
                Console.WriteLine("[fleet-provable] SKIP: profile directory not found");
                return 0;
            }

            // 明文档全扫（上限 24，按修改时间倒序）；加密档抽样（最近的 4 份 +
            // 最老的 4 份）—— 全量解密 38 份要 23 秒，不可接受。
            var all = Directory.GetFiles(profileDirectory, "game.sii*", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTime)
                .ToList();

            var plaintext = all.Where(IsPlaintextSave).Take(24).ToList();
            var encrypted = all.Where(file => !IsPlaintextSave(file)).ToList();

            var sampled = new List<string>();
            if (encrypted.Count > 0)
            {
                sampled.AddRange(encrypted.Take(4));
                if (encrypted.Count > 4) sampled.AddRange(encrypted.Skip(Math.Max(0, encrypted.Count - 4)));
            }

            var files = plaintext.Concat(sampled).ToList();

            if (files.Count == 0)
            {
                Console.WriteLine("[fleet-provable] SKIP: no saves found under " + profileDirectory);
                return 0;
            }

            int scanned = 0;
            int scannedPlaintext = 0;
            int scannedEncrypted = 0;
            int skipped = 0;
            int offenders = 0;
            int templateMismatchInProvable = 0;
            int templateMismatchSeen = 0;

            foreach (string file in files)
            {
                SaveFile sf;
                try
                {
                    sf = new SaveFile();
                    sf.Load(file);
                }
                catch (Exception ex)
                {
                    skipped++;
                    Console.WriteLine("[fleet-provable] skipped " + Path.GetFileName(file) + ": " + ex.Message);
                    continue;
                }

                var player = sf.Document.GetFirstByType("player");
                if (player == null)
                {
                    skipped++;
                    continue;
                }
                scanned++;
                if (IsPlaintextSave(file)) scannedPlaintext++;
                else scannedEncrypted++;

                var hits = FleetCopyDetector.DetectProvableCopies(sf.Document, player, false);
                hits.AddRange(FleetCopyDetector.DetectProvableCopies(sf.Document, player, true));

                foreach (string id in hits)
                {
                    if (HasIndependentEvidence(sf.Document, player, id)) continue;
                    offenders++;
                    Console.WriteLine("[fleet-provable] offender: " + id + " in " + Path.GetFileName(file));
                }

                // P1 守卫：车牌合法、只是模板与同族多数不同的车，若进了可证明集合，
                // 必须另有模板判据之外的独立证据（克隆 def / 客观坏牌 / 日志指纹）。
                // 只因「模板不同」而被判为副本 = 误删原车，必须为零。
                var provableSet = new HashSet<string>(hits, StringComparer.Ordinal);
                foreach (string id in FleetCopyDetector.DetectTemplateMismatchCopies(sf.Document, player))
                {
                    templateMismatchSeen++;
                    if (!provableSet.Contains(id)) continue;

                    // HasIndependentEvidence 不含模板判据；为 true 说明有模板之外的独立证据。
                    bool hasOtherEvidence = HasIndependentEvidence(sf.Document, player, id);
                    if (!hasOtherEvidence)
                    {
                        templateMismatchInProvable++;
                        Console.WriteLine("[fleet-provable] template-only copy leaked into provable: " +
                                          id + " in " + Path.GetFileName(file));
                    }
                }
            }

            Console.WriteLine($"[fleet-provable] scanned={scanned} plaintext={scannedPlaintext} " +
                              $"encrypted={scannedEncrypted} skipped={skipped} offenders={offenders} " +
                              $"templateMismatchSeen={templateMismatchSeen} leaked={templateMismatchInProvable}");
            Check(scanned > 0, "至少扫描到一份存档");
            Check(scannedPlaintext + scannedEncrypted == scanned, "扫描到的每一份存档都跑了取证");
            Check(offenders == 0, "所有删除预览命中项都能给出独立可证明的证据");
            Check(templateMismatchInProvable == 0,
                  "真实存档中没有一辆车仅凭「模板不同」混进可证明删除集合（有克隆 def 等独立证据的除外）");

            return failures;
        }

        /// <summary>Whether the file is a plaintext SiiNunit save.</summary>
        private static bool IsPlaintextSave(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                byte[] header = new byte[8];
                int read = stream.Read(header, 0, header.Length);
                return read == 8 && System.Text.Encoding.ASCII.GetString(header) == "SiiNunit";
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Finds the profile directory of the real save (may not exist).</summary>
        private static string FindProfileDirectory()
        {
            if (!File.Exists(RealSavePath)) return string.Empty;

            string slotDirectory = Path.GetDirectoryName(RealSavePath) ?? string.Empty;
            string profileDirectory = Path.GetDirectoryName(slotDirectory) ?? string.Empty;
            return Directory.Exists(profileDirectory) ? profileDirectory : string.Empty;
        }

        /// <summary>
        /// Independent evidence check: the unit must have an empty plate, an
        /// objectively illegal plate (fails LicensePlateRules), a tool-written
        /// profit log (history_age 0 + empty stats + same-config sibling), or a
        /// cloned trailer definition.
        /// <para>
        /// 取证规则必须与删除判据相互独立：禁止调用 DetectDamagedPlates / 模板多数
        /// 判据自证 —— 那会把「车牌合法但模板不同」的玩家原车误判为副本，测试就
        /// 失去了守卫价值。只用游戏绝不产生的客观状态取证。
        /// </para>
        /// </summary>
        private static bool HasIndependentEvidence(SiiDocument doc, SiiUnit player, string id)
        {
            var unit = doc.GetUnitById(id);
            if (unit == null) return false;

            string plate = unit.GetString("license_plate");
            if (string.IsNullOrEmpty(plate)) return true;
            if (!LicensePlateRules.IsValidLicensePlate(plate)) return true;

            bool isTrailer = unit.Type == "trailer";
            var vehicleIds = IdsOf(player, isTrailer ? "trailers" : "trucks");
            var logIds = IdsOf(player, isTrailer ? "trailer_utilization_logs" : "truck_profit_logs");
            int index = vehicleIds.IndexOf(id);

            if (!isTrailer)
            {
                if (index < 0 || index >= logIds.Count) return false;

                var log = doc.GetUnitById(logIds[index]);
                if (log == null) return false;

                var age = log.GetAttribute("history_age");
                if (age == null || age.Value == null || !(age.Value is IntValue)) return false;
                if (((IntValue)age.Value).Value != 0) return false;
                if (log.GetArrayItems("stats_data").Count != 0) return false;

                return HasSameConfiguration(doc, vehicleIds, id, unit);
            }

            string definitionId = unit.GetReference("trailer_definition");
            if (string.IsNullOrEmpty(definitionId)) return false;

            string sourceName = doc.GetUnitById(definitionId)?.GetString("source_name") ?? string.Empty;
            if (string.IsNullOrEmpty(sourceName)) return false;

            ulong selfDefinition = NamelessId.ParseValue(definitionId) ?? ulong.MaxValue;
            foreach (string otherId in vehicleIds)
            {
                if (otherId == id) continue;

                var other = doc.GetUnitById(otherId);
                if (other == null) continue;

                string otherDefinitionId = other.GetReference("trailer_definition");
                if (string.IsNullOrEmpty(otherDefinitionId) || otherDefinitionId == definitionId) continue;

                string otherSourceName = doc.GetUnitById(otherDefinitionId)?.GetString("source_name") ?? string.Empty;
                if (!string.Equals(otherSourceName, sourceName, StringComparison.Ordinal)) continue;

                ulong otherDefinition = NamelessId.ParseValue(otherDefinitionId) ?? ulong.MaxValue;
                if (otherDefinition < selfDefinition) return true;
            }

            return false;
        }

        /// <summary>Whether another vehicle of the fleet has the same accessory set.</summary>
        private static bool HasSameConfiguration(SiiDocument doc, List<string> vehicleIds, string id, SiiUnit unit)
        {
            string signature = ConfigurationSignatureOf(doc, unit);
            if (string.IsNullOrEmpty(signature)) return false;

            foreach (string otherId in vehicleIds)
            {
                if (otherId == id) continue;

                var other = doc.GetUnitById(otherId);
                if (other == null) continue;
                if (ConfigurationSignatureOf(doc, other) == signature) return true;
            }

            return false;
        }

        /// <summary>The accessory data paths of a vehicle (trailers also include the definition).</summary>
        private static string ConfigurationSignatureOf(SiiDocument doc, SiiUnit unit)
        {
            var parts = new List<string>();

            string definition = unit.GetReference("trailer_definition");
            if (!string.IsNullOrEmpty(definition))
            {
                string sourceName = doc.GetUnitById(definition)?.GetString("source_name") ?? string.Empty;
                parts.Add("def=" + (string.IsNullOrEmpty(sourceName) ? definition : sourceName));
            }

            var paths = new List<string>();
            foreach (var item in unit.GetArrayItems("accessories"))
            {
                string accessoryId = item.AsReferenceId();
                if (string.IsNullOrEmpty(accessoryId)) continue;

                string? path = doc.GetUnitById(accessoryId)?.GetString("data_path");
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            paths.Sort(StringComparer.Ordinal);
            parts.AddRange(paths);

            return string.Join("|", parts);
        }
        /// <summary>
        /// 工具侧清单为主判据：清单为空时回退到存档内证据（可能多删，但都是可证明的）；
        /// 清单有记录时只按清单删（即使存档内证据被洗掉也照样删干净）。
        /// </summary>
        private static int TestFleetLedgerPrimary()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-ledger] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 2\n" +
                " vehicles[0]: _nameless.3.0001.0001\n vehicles[1]: _nameless.3.0001.0002\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.3.0001.0001 {\n" +
                " license_plate: \"DW 853SA|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.3.0002.0001\n}\n" +
                "vehicle : _nameless.3.0001.0002 {\n" +
                " license_plate: \"DW 853SB|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.3.0002.0002\n}\n" +
                "vehicle_accessory : _nameless.3.0002.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.3.0002.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "profit_log : _nameless.3.0003.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.3.0003.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: 0\n}\n" +
                "player : _nameless.3.0004.0001 {\n" +
                " trucks: 2\n" +
                " trucks[0]: _nameless.3.0001.0001\n trucks[1]: _nameless.3.0001.0002\n" +
                " truck_profit_logs: 2\n" +
                " truck_profit_logs[0]: _nameless.3.0003.0001\n truck_profit_logs[1]: _nameless.3.0003.0002\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_ledger");

            // 情形一：没有清单，允许使用存档内证据 → 副本被认出并删除。
            string pathA = Path.Combine(dir, "a.sii");
            File.WriteAllText(pathA, sample);
            var sfA = new SaveFile();
            sfA.Load(pathA);
            var reportA = FleetDuplicator.DeleteCopies(sfA.Document, new List<string>(), true);
            Check(reportA.TrucksDeleted == 1 &&
                  sfA.Document.GetUnitById("_nameless.3.0001.0002") == null &&
                  sfA.Document.GetUnitById("_nameless.3.0001.0001") != null,
                  "没有清单时回退到存档内证据：可证明的副本被删，原车保留");

            // 情形二：清单里有记录 → 只按清单删，即使指纹被关掉也能删干净。
            string pathB = Path.Combine(dir, "b.sii");
            File.WriteAllText(pathB, sample);
            var sfB = new SaveFile();
            sfB.Load(pathB);
            var reportB = FleetDuplicator.DeleteCopies(
                sfB.Document, new List<string> { "_nameless.3.0001.0002" }, false);
            Check(reportB.TrucksDeleted == 1 &&
                  sfB.Document.GetUnitById("_nameless.3.0001.0002") == null &&
                  sfB.Document.GetUnitById("_nameless.3.0001.0001") != null,
                  "关掉指纹后仍能按清单删掉副本");

            // 情形三：清单为空且指纹被关掉 → 一辆都不删（宁可漏删，绝不误删）。
            string pathC = Path.Combine(dir, "c.sii");
            File.WriteAllText(pathC, sample);
            var sfC = new SaveFile();
            sfC.Load(pathC);
            var reportC = FleetDuplicator.DeleteCopies(sfC.Document, new List<string>(), false);
            Check(reportC.TrucksDeleted == 0 && Ids(sfC.Document.GetFirstByType("player"), "trucks").Count == 2,
                  "没有清单且不启用指纹时一辆都不删（宁可漏删，绝不误删）");

            return failures;
        }

        /// <summary>
        /// 低置信分级：游戏写出 history_age:0 的玩家原车（可能是刚买还没跑单）
        /// 不得进入默认删除集合；删除预览数必须与默认实际删除数严格一致。
        /// </summary>
        private static int TestFleetLowConfidenceTier()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-tier] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            // 3 辆同配置卡车：0001 原车（history_age nil）、0002 游戏写出 0 的玩家
            // 原车、0003 空牌副本（history_age 0）。
            string sample =
                "SiiNunit\n{\n" +
                "garage : garage.g1 {\n" +
                " vehicles: 3\n" +
                " vehicles[0]: _nameless.4.0001.0001\n vehicles[1]: _nameless.4.0001.0002\n" +
                " vehicles[2]: _nameless.4.0001.0003\n" +
                " drivers: 0\n trailers: 0\n status: 3\n" +
                " profit_log: null\n productivity: 0\n}\n" +
                "vehicle : _nameless.4.0001.0001 {\n" +
                " license_plate: \"TA 6366|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.4.0002.0001\n}\n" +
                "vehicle : _nameless.4.0001.0002 {\n" +
                " license_plate: \"TA 6367|poland\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.4.0002.0002\n}\n" +
                "vehicle : _nameless.4.0001.0003 {\n" +
                " license_plate: \"\"\n license_plate_type: truck\n" +
                " accessories: 1\n accessories[0]: _nameless.4.0002.0003\n}\n" +
                "vehicle_accessory : _nameless.4.0002.0001 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.4.0002.0002 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "vehicle_accessory : _nameless.4.0002.0003 {\n" +
                " data_path: \"/def/vehicle/truck/body.sii\"\n refund: 100\n}\n" +
                "profit_log : _nameless.4.0003.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "profit_log : _nameless.4.0003.0002 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: 0\n}\n" +
                "profit_log : _nameless.4.0003.0003 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: 0\n}\n" +
                "player : _nameless.4.0004.0001 {\n" +
                " trucks: 3\n" +
                " trucks[0]: _nameless.4.0001.0001\n trucks[1]: _nameless.4.0001.0002\n" +
                " trucks[2]: _nameless.4.0001.0003\n" +
                " truck_profit_logs: 3\n" +
                " truck_profit_logs[0]: _nameless.4.0003.0001\n truck_profit_logs[1]: _nameless.4.0003.0002\n" +
                " truck_profit_logs[2]: _nameless.4.0003.0003\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_low_confidence_tier");
            string path = Path.Combine(dir, "tier.sii");
            File.WriteAllText(path, sample);

            const string gameOriginal = "_nameless.4.0001.0002";
            const string emptyPlateCopy = "_nameless.4.0001.0003";

            // --- 分级判定 ---
            var sf = new SaveFile();
            sf.Load(path);
            var doc = sf.Document;
            var player = doc.GetFirstByType("player");

            var provable = FleetCopyDetector.DetectProvableCopies(doc, player, false);
            Check(!provable.Contains(gameOriginal),
                  "游戏写 history_age:0 的玩家原车不算可证明副本");
            Check(provable.Contains(emptyPlateCopy), "空牌副本仍算可证明副本");

            var low = FleetCopyDetector.DetectLogFingerprintCopies(doc, player);
            Check(low.Contains(gameOriginal), "该玩家原车进入低置信清单");
            Check(!low.Contains(emptyPlateCopy), "空牌副本不重复进入低置信清单");

            // --- 预览数 == 默认实际删除数 ---
            var preview = FleetDuplicator.PreviewCopies(doc, new List<string>());
            Check(preview.LowConfidenceCopies.Contains(gameOriginal),
                  "低置信清单出现在删除预览结果里");
            Check(preview.TrucksDeleted == 1 && preview.TrailersDeleted == 0,
                  "预览只统计可证明副本");

            var sfDefault = new SaveFile();
            sfDefault.Load(path);
            var defaultReport = FleetDuplicator.DeleteCopies(sfDefault.Document, new List<string>());
            int previewCount = preview.TrucksDeleted + preview.TrailersDeleted;
            int defaultCount = defaultReport.TrucksDeleted + defaultReport.TrailersDeleted;
            Check(previewCount == defaultCount, "预览数 == 默认实际删除数");
            Check(Ids(sfDefault.Document.GetFirstByType("player"), "trucks").Contains(gameOriginal),
                  "默认删除不会碰游戏写 history_age:0 的玩家原车");

            // --- 只有显式二次确认才删除低置信项 ---
            var sfOptIn = new SaveFile();
            sfOptIn.Load(path);
            var opted = FleetDuplicator.DeleteCopies(sfOptIn.Document, new List<string>(), true);
            var remaining = Ids(sfOptIn.Document.GetFirstByType("player"), "trucks");
            Check(opted.TrucksDeleted == 2 && remaining.Count == 1 &&
                  !remaining.Contains(gameOriginal),
                  "显式启用低置信后才删除 history_age:0 的玩家原车");

            return failures;
        }

        /// <summary>
        /// P1 regression: two perfectly legal plates that differ only in a numeric
        /// tag attribute (right=148 vs right=149) and in configuration must never be
        /// treated as provable copies. The template-majority heuristic groups by
        /// country/length/tag-count/image-src, so it cannot see the attribute and
        /// used to delete one of them by default.
        /// </summary>
        private static int TestFleetLegalPlateNotDeleted()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-tier] " + label);
                if (!ok) failures++;
            }

            List<string> Ids(SiiUnit? unit, string name)
            {
                var result = new List<string>();
                if (unit == null) return result;
                foreach (var item in unit.GetArrayItems(name))
                {
                    string id = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
                return result;
            }

            // 5 辆卡车：0001/0002/0003 用 right=148（多数模板），0004/0005 用
            // right=149（合法但模板少数），所有车牌都能通过 IsValidLicensePlate，
            // 且每辆配置不同（data_path 各异）、profit_log 为 nil（无日志指纹）。
            string plate148 = "<align right=148>TA 6366</align>|poland";
            string plate149a = "<align right=149>TA 6367</align>|poland";
            string plate149b = "<align right=149>TA 6368</align>|poland";
            var sb = new System.Text.StringBuilder();
            sb.Append("SiiNunit\n{\n");
            sb.Append("garage : garage.g1 {\n vehicles: 5\n");
            sb.Append(" vehicles[0]: _nameless.5.0001.0001\n vehicles[1]: _nameless.5.0001.0002\n");
            sb.Append(" vehicles[2]: _nameless.5.0001.0003\n vehicles[3]: _nameless.5.0001.0004\n");
            sb.Append(" vehicles[4]: _nameless.5.0001.0005\n");
            sb.Append(" drivers: 0\n trailers: 0\n status: 3\n profit_log: null\n productivity: 0\n}\n");

            string[] plates = { plate148, plate148, plate148, plate149a, plate149b };
            for (int i = 0; i < 5; i++)
            {
                string id = "_nameless.5.0001." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                string acc = "_nameless.5.0002." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                sb.Append("vehicle : " + id + " {\n");
                sb.Append(" license_plate: \"" + plates[i] + "\"\n license_plate_type: truck\n");
                sb.Append(" accessories: 1\n accessories[0]: " + acc + "\n}\n");
            }
            for (int i = 0; i < 5; i++)
            {
                string acc = "_nameless.5.0002." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                sb.Append("vehicle_accessory : " + acc + " {\n");
                sb.Append(" data_path: \"/def/vehicle/truck/body" + (i + 1) + ".sii\"\n refund: 100\n}\n");
            }
            for (int i = 0; i < 5; i++)
            {
                string log = "_nameless.5.0003." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                sb.Append("profit_log : " + log + " {\n stats_data: 0\n");
                sb.Append(" acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n");
            }
            sb.Append("player : _nameless.5.0004.0001 {\n trucks: 5\n");
            for (int i = 0; i < 5; i++)
            {
                string id = "_nameless.5.0001." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                sb.Append(" trucks[" + i + "]: " + id + "\n");
            }
            sb.Append(" truck_profit_logs: 5\n");
            for (int i = 0; i < 5; i++)
            {
                string log = "_nameless.5.0003." + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
                sb.Append(" truck_profit_logs[" + i + "]: " + log + "\n");
            }
            sb.Append(" trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n");
            sb.Append(" my_vehicles: 0\n drivers: 0\n}\n}\n");

            const string a = "_nameless.5.0001.0004";
            const string b = "_nameless.5.0001.0005";

            string dir = CreateTempDir("fleet_legal_plate_guard");
            string path = Path.Combine(dir, "legal.sii");
            File.WriteAllText(path, sb.ToString());

            var sf = new SaveFile();
            sf.Load(path);
            var doc = sf.Document;
            var player = doc.GetFirstByType("player");

            // 前提：两辆车的车牌确实合法，只是数字属性不同。
            Check(LicensePlateRules.IsValidLicensePlate(doc.GetUnitById(a).GetString("license_plate")) &&
                  LicensePlateRules.IsValidLicensePlate(doc.GetUnitById(b).GetString("license_plate")),
                  "两辆争议车的车牌都通过游戏规则校验");

            var provable = FleetCopyDetector.DetectProvableCopies(doc, player, false);
            Check(provable.Count == 0 && !provable.Contains(a) && !provable.Contains(b),
                  "合法车牌（仅 right 属性不同）不进可证明副本集合");

            var mismatch = FleetCopyDetector.DetectTemplateMismatchCopies(doc, player);
            Check(mismatch.Contains(a) && mismatch.Contains(b),
                  "两辆合法但模板不同的车都进低置信清单");

            var preview = FleetDuplicator.PreviewCopies(doc, new List<string>());
            Check(preview.TrucksDeleted == 0 && preview.TrailersDeleted == 0 &&
                  preview.LowConfidenceCopies.Contains(a) && preview.LowConfidenceCopies.Contains(b),
                  "默认删除 0 辆，两辆车都出现在删除确认对话框的低置信清单里");

            var sfDefault = new SaveFile();
            sfDefault.Load(path);
            var defaultReport = FleetDuplicator.DeleteCopies(sfDefault.Document, new List<string>());
            var remainingDefault = Ids(sfDefault.Document.GetFirstByType("player"), "trucks");
            Check(defaultReport.TrucksDeleted == 0 && remainingDefault.Count == 5,
                  "默认删除一辆都不动（宁可漏删，不可误删原车）");

            var sfOptIn = new SaveFile();
            sfOptIn.Load(path);
            var opted = FleetDuplicator.DeleteCopies(sfOptIn.Document, new List<string>(), true);
            var remainingOpted = Ids(sfOptIn.Document.GetFirstByType("player"), "trucks");
            Check(opted.TrucksDeleted == 2 && remainingOpted.Count == 3 &&
                  !remainingOpted.Contains(a) && !remainingOpted.Contains(b),
                  "显式二次确认后才按低置信删除这两辆车");

            return failures;
        }

        /// <summary>
        /// P1 regression: the tool used to write copies into status=1 garages.
        /// The game shows "garage unavailable" for them and crashes on迁移.
        /// Only the authoritative capacity statuses {2:3, 3:5, 6:1} are usable.
        /// Unknown statuses (e.g. 1) must report capacity 0 and be rejected —
        /// we must NOT fall back to the stored array length (status=1 with a
        /// length-5 array used to be misread as 5 usable slots).
        /// </summary>
        private static int TestFleetGarageUsability()
        {
            int failures = 0;

            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "OK   " : "FAIL ") + "[fleet-garage] " + label);
                if (!ok) failures++;
            }

            // 4 个车库：status=1（数组长度 5，不可用）、2、3、6。
            // 每个车库有一个空车位和一辆源卡车（有车牌、配置合法）。
            string garage(string name, int status, int slots)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("garage : garage." + name + " {\n");
                sb.Append(" vehicles: " + slots + "\n");
                sb.Append(" vehicles[0]: null\n");
                for (int i = 1; i < slots; i++) sb.Append(" vehicles[" + i + "]: null\n");
                sb.Append(" drivers: " + slots + "\n");
                for (int i = 0; i < slots; i++) sb.Append(" drivers[" + i + "]: null\n");
                sb.Append(" trailers: 0\n status: " + status + "\n");
                sb.Append(" profit_log: null\n productivity: 0\n}\n");
                return sb.ToString();
            }

            string sample =
                "SiiNunit\n{\n" +
                garage("s1", 1, 5) + garage("s2", 2, 3) +
                garage("s3", 3, 5) + garage("s6", 6, 1) +
                "vehicle : _nameless.9.0001.0001 {\n" +
                " license_plate: \"DW 123AB|poland\"\n license_plate_type: truck\n" +
                " accessories: 0\n}\n" +
                "profit_log : _nameless.9.0003.0001 {\n stats_data: 0\n" +
                " acc_distance_free: 0\n acc_distance_on_job: 0\n history_age: nil\n}\n" +
                "player : _nameless.9.0002.0001 {\n" +
                " trucks: 1\n trucks[0]: _nameless.9.0001.0001\n" +
                " truck_profit_logs: 1\n truck_profit_logs[0]: _nameless.9.0003.0001\n" +
                " trailers: 0\n trailer_utilization_logs: 0\n trailer_defs: 0\n" +
                " my_vehicles: 0\n drivers: 0\n}\n" +
                "}\n";

            string dir = CreateTempDir("fleet_garage_usability");

            // --- VehicleCapacity / IsUsable ---
            var doc0 = SiiParser.Parse(sample, BuiltInSiiSchema.Instance);
            var g1 = new Garage(doc0.GetUnitById("garage.s1"));
            var g2 = new Garage(doc0.GetUnitById("garage.s2"));
            var g3 = new Garage(doc0.GetUnitById("garage.s3"));
            var g6 = new Garage(doc0.GetUnitById("garage.s6"));

            Check(g1.Status == 1 && g1.VehicleCapacity == 0 && !g1.IsUsable,
                  "status=1 车库容量返回 0 且不可用（不回退数组长度 5）");
            Check(g2.VehicleCapacity == 3 && g2.IsUsable, "status=2 车库 3 车位且可用");
            Check(g3.VehicleCapacity == 5 && g3.IsUsable, "status=3 车库 5 车位且可用");
            Check(g6.VehicleCapacity == 1 && g6.IsUsable, "status=6 车库 1 车位且可用");

            // --- 与 VM 相同的目标过滤：status=1 不进 TargetGarages ---
            var usable = new List<Garage>();
            foreach (var g in Garage.AllFromDocument(doc0)) if (g.IsUsable) usable.Add(g);
            Check(usable.Count == 3 && !usable.Exists(g => g.Id == "garage.s1"),
                  "目标车库列表过滤后只剩 status=2/3/6，status=1 被排除");

            // --- 复制硬校验：status=1 拒绝，status=2/3/6 成功 ---
            string CopyOutcome(string garageId)
            {
                string path = Path.Combine(dir, "case_" + garageId + ".sii");
                File.WriteAllText(path, sample);
                var sf = new SaveFile();
                sf.Load(path);
                var d = sf.Document;
                var src = new Vehicle(d.GetUnitById("_nameless.9.0001.0001"), d);
                var target = new Garage(d.GetUnitById(garageId));
                try
                {
                    FleetDuplicator.DuplicateVehicle(d, src, target);
                    return "OK";
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            }

            string out1 = CopyOutcome("garage.s1");
            Check(out1.Contains("目标车库不可用") && out1.Contains("无法复制"),
                  "复制到 status=1 车库被拒绝并给出中文提示（" + out1 + "）");
            foreach (var pair in new[] { "garage.s2", "garage.s3", "garage.s6" })
            {
                string outcome = CopyOutcome(pair);
                Check(outcome == "OK", "复制到 " + pair + " 仍然成功");
            }

            return failures;
        }
    }
}
