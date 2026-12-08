using System;
using System.Collections.Generic;
using System.Globalization;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Domain.TypedUnits;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Copies a truck or trailer into another garage without touching drivers.
    /// <para>
    /// A copy is a new <c>vehicle</c>/<c>trailer</c> unit plus freshly cloned
    /// accessory units. A trailer definition is cloned as well: the game owns
    /// each <c>player.trailer_defs[]</c> entry exclusively and refuses to load
    /// a save that references one definition twice. The player's parallel
    /// arrays and the target garage arrays are updated so the game can actually
    /// see and load the new vehicle.
    /// </para>
    /// </summary>
    public static class FleetDuplicator
    {
        private const string AccessoriesAttribute = "accessories";

        /// <summary>
        /// Copies one truck into <paramref name="target"/>. The original stays
        /// where it is; the copy has a new id, new accessories and a new plate.
        /// </summary>
        /// <param name="doc">Document containing both units.</param>
        /// <param name="source">Truck to copy.</param>
        /// <param name="target">Garage that receives the copy.</param>
        /// <returns>A typed wrapper around the new truck.</returns>
        public static Vehicle DuplicateVehicle(SiiDocument doc, Vehicle source, Garage target)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var sourceUnit = RequireSourceUnit(doc, source.Unit, Constants.VehicleType);
            var targetUnit = RequireTargetUnit(target);
            int slot = FindFreeVehicleSlot(target);

            // Fail before adding anything if the save cannot accept the copy.
            var player = RequirePlayer(doc);
            RequireParallelArrays(player, "trucks", "truck_profit_logs");

            // 经销商库存车没有车牌：游戏解析空车牌会失败（game.log 里
            // "Failed to decompose license plate:"），这类车不允许复制。
            RequireLicensePlate(sourceUnit);

            var clone = sourceUnit.CloneUnit();

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string profitLogId = CreateProfitLog(doc);

            // 主单元最后取 id：配件/日志已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            // 注意：这里**不**创建 player_vehicles 包装、也**不**追加
            // player.my_vehicles[]。权威实现（truck-save-editor）明确说明：
            // 包装是「每种车型模式（卡车/大巴/小汽车）各一个」的运行时记录，
            // my_vehicles 恒为 3，与拥有多少辆车无关；复制车辆不会新建包装。
            AppendReference(player, "trucks", clone.Id);
            AppendReference(player, "truck_profit_logs", profitLogId);

            var slots = targetUnit.GetArrayItems("vehicles");
            slots[slot] = new ReferenceValue(clone.Id);
            targetUnit.SetArrayItems("vehicles", slots);

            doc.InvalidateIndex();
            return new Vehicle(clone, doc);
        }

        /// <summary>
        /// Copies one trailer into <paramref name="target"/>. The original stays
        /// where it is; the copy has a new id, new accessories and a new plate.
        /// <para>
        /// The trailer definition is <b>shared</b>: the game registers every
        /// trailer type once in <c>player.trailer_defs[]</c>, and all trailers of
        /// that type point at the same definition unit. The copy therefore keeps
        /// the source's <c>trailer_definition</c> and <c>player.trailer_defs[]</c>
        /// is left untouched (it must stay the same length as the number of
        /// trailer types, not the number of trailers).
        /// </para>
        /// <para>
        /// 这正是 v0.0.18 存档损坏的真正原因：当时把同一个 def id 第二次追加进
        /// trailer_defs，游戏判定「该 unit 已被别人占用」而拒绝加载存档。
        /// 现在完全不动 trailer_defs，自然不会出现重复引用。
        /// </para>
        /// </summary>
        /// <param name="doc">Document containing both units.</param>
        /// <param name="source">Trailer to copy.</param>
        /// <param name="target">Garage that receives the copy.</param>
        /// <returns>A typed wrapper around the new trailer.</returns>
        public static Trailer DuplicateTrailer(SiiDocument doc, Trailer source, Garage target)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var sourceUnit = RequireSourceUnit(doc, source.Unit, Constants.TrailerType);
            var targetUnit = RequireTargetUnit(target);
            RequireArray(targetUnit, "trailers");
            EnsureTrailerCapacity(targetUnit);

            // trailers 与 trailer_utilization_logs 一一对应（每辆挂车一条用量记录），
            // 两者等长并同时 +1；trailer_defs 不是平行数组，完全不碰。
            var player = RequirePlayer(doc);
            RequireParallelArrays(player, "trailers", "trailer_utilization_logs");

            // 挂车同样要求有合法车牌：游戏解析不了空车牌或坏标记的车牌。
            RequireLicensePlate(sourceUnit);

            // trailer_def 与原挂车共享：既不克隆 def 单元，也不追加 trailer_defs。
            string definitionId = RequireSharedTrailerDefinition(sourceUnit);

            var clone = sourceUnit.CloneUnit();
            clone.SetScalar("trailer_definition", new ReferenceValue(definitionId));

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string utilizationLogId = CreateTrailerUtilizationLog(doc);

            // 主单元最后取 id：配件/日志已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            AppendReference(player, "trailers", clone.Id);
            AppendReference(player, "trailer_utilization_logs", utilizationLogId);

            var parked = targetUnit.GetArrayItems("trailers");
            parked.Add(new ReferenceValue(clone.Id));
            targetUnit.SetArrayItems("trailers", parked);

            doc.InvalidateIndex();
            return new Trailer(clone, doc);
        }

        /// <summary>
        /// Repairs license plates that older versions of the tool damaged:
        /// placeholders whose HTML markup was broken are rebuilt and empty
        /// plates on owned vehicles are filled in.
        /// <para>
        /// The candidate set is provable copies (empty plate / cloned trailer
        /// definition) plus <see cref="FleetWrapperRepair.DetectDamagedPlates"/>
        /// plus the low-confidence profit-log hits. All of them are remembered so
        /// that a following "delete copies" still recognises them after their
        /// plates have been repaired. Every judgement is based on a state the game
        /// never produces, so ordinary vehicles are left alone.
        /// </para>
        /// </summary>
        /// <param name="doc">Document to repair.</param>
        /// <returns>What was repaired; a zero report when there was nothing to do.</returns>
        public static WrapperRepairReport RepairCopyLicensePlates(SiiDocument doc)
        {
            var report = new WrapperRepairReport();
            if (doc == null) return report;

            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null) return report;

            // 修复候选 = 可证明副本 ∪ 损坏车牌：
            //   - 可证明副本（空牌 / 克隆 def）要记入清单，供「先修后删」时使用；
            //   - 损坏车牌（标记/模板被改坏）虽然不影响删除判据，但必须修好，
            //     否则游戏解析车牌会失败。
            // 两条判据都基于「游戏绝不产生」的状态，不会碰到玩家自己的车。
            var damaged = FleetWrapperRepair.DetectDamagedPlates(doc, player);
            var candidates = new List<string>();
            candidates.AddRange(FleetCopyDetector.DetectProvableCopies(doc, player, false));
            candidates.AddRange(FleetCopyDetector.DetectProvableCopies(doc, player, true));
            foreach (string id in damaged)
            {
                if (!candidates.Contains(id)) candidates.Add(id);
            }
            // 低置信命中也要记入清单：它们车牌合法、不需要修，但如果不记下来，
            // 「先修后删」时删除路径就认不出它们了。这里用统一的低置信入口，
            // 与删除预览/删除看到的清单保持一致。
            foreach (string id in FleetCopyDetector.DetectAllLowConfidenceCopies(doc, player))
            {
                if (!candidates.Contains(id)) candidates.Add(id);
            }

            report.LicensePlatesRepaired = FleetWrapperRepair.RepairLicensePlates(doc, candidates);
            report.EmptyPlatesFilled = FleetWrapperRepair.FillEmptyLicensePlates(doc, candidates);
            report.RepairedCopyIds.AddRange(candidates);

            if (report.LicensePlatesRepaired > 0 || report.EmptyPlatesFilled > 0) doc.InvalidateIndex();
            return report;
        }

        /// <summary>Reads the unit ids of an array attribute.</summary>
        private static List<string> ReferenceIds(SiiUnit unit, string name)
        {
            var result = new List<string>();
            foreach (var item in unit.GetArrayItems(name))
            {
                string id = item.AsReferenceId();
                if (!string.IsNullOrEmpty(id)) result.Add(id);
            }
            return result;
        }

        /// <summary>
        /// Removes the copies that older versions of the editor created.
        /// <para>
        /// 详见 <see cref="FleetCopyDeleter"/>：会同时清理副本车/挂车、它们专属的
        /// 日志与配件、只被副本用过的克隆 trailer_def，以及多余�� player_vehicles。
        /// </para>
        /// </summary>
        /// <param name="doc">Document to clean up.</param>
        /// <returns>What was removed.</returns>
        public static CopyDeletionReport DeleteCopies(
            SiiDocument doc, IEnumerable<string> knownCopyIds = null, bool includeLowConfidence = false)
        {
            return FleetCopyDeleter.DeleteCopies(doc, knownCopyIds, includeLowConfidence);
        }

        /// <summary>Counts the copies <see cref="DeleteCopies"/> would remove.</summary>
        /// <param name="doc">Document to inspect.</param>
        /// <returns>How many trucks and trailers would be removed.</returns>
        public static CopyDeletionReport PreviewCopies(
            SiiDocument doc, IEnumerable<string> knownCopyIds = null)
        {
            return FleetCopyDeleter.PreviewCopies(doc, knownCopyIds);
        }

        /// <summary>Validates that the source unit really belongs to this document.</summary>
        private static SiiUnit RequireSourceUnit(SiiDocument doc, SiiUnit unit, string expectedType)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (unit == null) throw new ArgumentException("The source unit is missing.", nameof(unit));
            if (unit.Type != expectedType)
            {
                throw new ArgumentException("Expected a " + expectedType + " unit, got " + unit.Type + ".", nameof(unit));
            }
            if (doc.GetUnitById(unit.Id) != unit)
            {
                throw new ArgumentException("The source unit does not belong to this document.", nameof(unit));
            }
            return unit;
        }

        /// <summary>
        /// Validates the garage wrapper and its underlying unit.
        /// <para>
        /// 最后一道防线（UI 可能绕过下拉框过滤）：只接受权威容量映射内的车库。
        /// status=1 等未知车库在游戏里显示「车库不可用」，往里写车会导致迁移闪退。
        /// 注意这里只拒绝「不可证明有车位」的目标，不修改车库 status 本身。
        /// </para>
        /// </summary>
        private static SiiUnit RequireTargetUnit(Garage target)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (target.Unit == null || target.Unit.Type != Constants.GarageType)
            {
                throw new ArgumentException("The target is not a garage unit.", nameof(target));
            }
            if (!target.IsUsable)
            {
                throw new InvalidOperationException("目标车库不可用（status=" +
                    target.Status.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    "），无法复制。请选择 status=2/3/6 的可用车库。");
            }
            return target.Unit;
        }

        /// <summary>
        /// Finds an empty parking slot. Only slots the garage status actually
        /// enables are considered; unused slots hold the literal reference
        /// <c>null</c>.
        /// </summary>
        private static int FindFreeVehicleSlot(Garage garage)
        {
            // 权威存档里 vehicles 与 drivers 是平行槽位数组；若 drivers 存在，
            // 长度必须与 vehicles 一致，否则车库结构异常，拒绝写入。
            // 简化的测试车库可能没有 drivers 数组（复制不涉及司机槽位），此时跳过。
            var slots = RequireArray(garage.Unit, "vehicles");
            var driversAttribute = garage.Unit.GetAttribute("drivers");
            if (driversAttribute != null)
            {
                var driverSlots = garage.Unit.GetArrayItems("drivers");
                // drivers 长度为 0 表示简化车库（测试样本 / 未启用司机槽位），
                // 不是结构损坏；只在确实有司机槽位却与车位不等长时拒绝。
                if (driverSlots.Count > 0 && slots.Count != driverSlots.Count)
                {
                    throw new InvalidOperationException(
                        "目标车库结构异常（车位与司机槽位数量不一致），无法复制。");
                }
            }

            int capacity = garage.VehicleCapacity;
            if (capacity <= 0)
            {
                throw new InvalidOperationException("目标车库不可用，无法复制。");
            }
            int limit = capacity < slots.Count ? capacity : slots.Count;

            for (int i = 0; i < limit; i++)
            {
                if (string.IsNullOrEmpty(slots[i].AsReferenceId())) return i;
            }

            throw new InvalidOperationException(
                "车库已满（最多 " + capacity.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " 辆），无法复制。");
        }

        /// <summary>Returns the items of an array that must already exist.</summary>
        private static List<SiiValue> RequireArray(SiiUnit unit, string name)
        {
            if (unit == null || unit.GetAttribute(name) == null)
            {
                throw new InvalidOperationException("Required array is missing: " + name);
            }
            return unit.GetArrayItems(name);
        }

        /// <summary>Finds the player unit that owns the parallel fleet arrays.</summary>
        private static SiiUnit RequirePlayer(SiiDocument doc)
        {
            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null)
            {
                throw new InvalidOperationException("The save has no player unit.");
            }
            return player;
        }

        /// <summary>Ensures the parallel arrays have the same length before appending.</summary>
        private static void RequireParallelArrays(SiiUnit player, params string[] names)
        {
            if (player == null || names == null || names.Length == 0) return;

            int expected = -1;
            foreach (string name in names)
            {
                int count = RequireArray(player, name).Count;
                if (expected < 0) expected = count;
                else if (count != expected)
                {
                    throw new InvalidOperationException(
                        "Player arrays are out of sync: " + name + " has " + count +
                        " entries, expected " + expected + ".");
                }
            }
        }

        /// <summary>Appends one reference to an existing player array.</summary>
        private static void AppendReference(SiiUnit player, string name, string id)
        {
            var items = RequireArray(player, name);
            items.Add(new ReferenceValue(id));
            player.SetArrayItems(name, items);
        }

        /// <summary>
        /// Clones every accessory referenced by the unit and rewrites the
        /// cloned unit's array to point at the new accessory ids.
        /// </summary>
        private static void CloneAccessories(SiiDocument doc, SiiUnit clone)
        {
            var items = clone.GetArrayItems(AccessoriesAttribute);
            if (items.Count == 0) return;

            var updated = new List<SiiValue>(items.Count);
            foreach (var item in items)
            {
                string id = item.AsReferenceId();
                var accessory = string.IsNullOrEmpty(id) ? null : doc.GetUnitById(id);

                if (accessory == null)
                {
                    // 引用缺失时保留原值：删掉引用只会让游戏丢配件。
                    updated.Add(item != null ? item.Clone() : null);
                    continue;
                }

                var accessoryClone = accessory.CloneUnit();
                accessoryClone.Id = NamelessId.Next(doc);
                doc.AddUnit(accessoryClone);
                updated.Add(new ReferenceValue(accessoryClone.Id));
            }

            clone.SetArrayItems(AccessoriesAttribute, updated);
        }

        /// <summary>
        /// Gives the copy a plate that differs from every plate currently in
        /// the document while preserving the <c>|country</c> suffix.
        /// <para>
        /// 只有「可见文字」可以被改写：标签内部（&lt;align&gt;…&lt;/align&gt;、
        /// &lt;img …&gt; 等）与国家码一个字节都不动 —— 改坏标签会让游戏解析车牌失败
        /// （game.log: "Failed to decompose license plate:"），这也是旧版本工具
        /// 造成副本闪退的真正原因。
        /// </para>
        /// </summary>
        private static void AssignUniqueLicensePlate(SiiDocument doc, SiiUnit clone)
        {
            string current = clone.GetString("license_plate");
            if (string.IsNullOrEmpty(current)) return;

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) used.Add(plate);
            }
            used.Add(current);

            // 只改可见文字里的一个字母/数字：标签（含 <img> 底图与属性）与
            // |国家码 逐字节不变。候选与 used 集合都是完整车牌字符串，
            // 因此唯一性判断对 HTML 型车牌同样有效。
            string mutated = LicensePlateRules.MutateVisibleText(current, plate => used.Contains(plate));
            if (mutated == null)
            {
                // 纯图片车牌（完全没有可见文字）无法改写：与权威实现一致保持原样，
                // 代价是副本与源车同牌（真实存档里不存在这种格式），但格式必须合法。
                if (!LicensePlateRules.IsValidLicensePlate(current))
                {
                    throw new InvalidOperationException("车牌格式不合法，无法复制这辆车。");
                }
                return;
            }

            if (!LicensePlateRules.IsValidLicensePlate(mutated))
            {
                throw new InvalidOperationException("车牌格式不合法，拒绝写入。");
            }

            clone.SetScalarPreserveStyle("license_plate", mutated);
        }

        /// <summary>Returns whether the character is an ASCII letter or digit.</summary>
        private static bool IsAsciiAlphaNumeric(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'z') ||
                   (c >= 'A' && c <= 'Z');
        }

        /// <summary>Cycles an ASCII letter or digit by <paramref name="delta"/>.</summary>
        private static char MutateChar(char c, int delta)
        {
            if (c >= '0' && c <= '9') return (char)('0' + ((c - '0' + delta) % 10));
            if (c >= 'a' && c <= 'z') return (char)('a' + ((c - 'a' + delta) % 26));
            if (c >= 'A' && c <= 'Z') return (char)('A' + ((c - 'A' + delta) % 26));
            return c;
        }

        /// <summary>
        /// Returns the trailer definition the copy has to share.
        /// <para>
        /// 挂车定义（trailer_def）是「每种车型一个」的共享定义：游戏在
        /// player.trailer_defs[] 里每个类型只登记一次，同类型的挂车都指向同一个
        /// def 单元。因此副本必须沿用源挂车的 def id，既不克隆 def 单元，
        /// 也不往 trailer_defs 追加任何内容。
        /// </para>
        /// </summary>
        private static string RequireSharedTrailerDefinition(SiiUnit trailer)
        {
            var attribute = trailer.GetAttribute("trailer_definition");
            string sourceId = attribute != null ? attribute.Value.AsReferenceId() : string.Empty;

            if (string.IsNullOrEmpty(sourceId))
            {
                throw new InvalidOperationException("挂车缺少 trailer_definition，无法安全复制。");
            }

            return sourceId;
        }

        /// <summary>
        /// Rejects vehicles without a license plate (dealer stock trucks).
        /// <para>
        /// 游戏解析空车牌会失败（game.log 里崩溃前最后一行就是
        /// "Failed to decompose license plate:"），所以这类车不能复制。
        /// </para>
        /// </summary>
        private static void RequireLicensePlate(SiiUnit vehicle)
        {
            string plate = vehicle.GetString("license_plate");
            if (string.IsNullOrEmpty(plate))
            {
                throw new InvalidOperationException("该车没有车牌（经销商库存车），无法复制。");
            }

            if (!LicensePlateRules.IsValidLicensePlate(plate))
            {
                throw new InvalidOperationException("该车车牌格式不合法，无法复制。");
            }
        }

        /// <summary>
        /// Checks that the garage still has room for one more trailer.
        /// <para>
        /// 游戏允许的车位规则：挂车数量必须小于该车库的车位槽数（权威实现
        /// <c>Kind::Trailer =&gt; garage.items("trailers").len() &lt; slots.len()</c>）。
        /// </para>
        /// </summary>
        private static void EnsureTrailerCapacity(SiiUnit garage)
        {
            int slots = garage.GetArrayItems("vehicles").Count;
            int trailers = garage.GetArrayItems("trailers").Count;

            if (trailers < slots) return;

            throw new InvalidOperationException(
                "车库挂车已满（最多 " + slots.ToString(CultureInfo.InvariantCulture) +
                " 个），无法复制。");
        }

        /// <summary>Creates an empty profit log for a copied truck.</summary>
        private static string CreateProfitLog(SiiDocument doc)
        {
            var unit = new SiiUnit(Constants.ProfitLogType, NamelessId.Next(doc));
            unit.SetArrayItems("stats_data", new List<SiiValue>());
            unit.SetScalar("acc_distance_free", 0L);
            unit.SetScalar("acc_distance_on_job", 0L);
            unit.SetScalar("history_age", 0L);
            doc.AddUnit(unit);
            return unit.Id;
        }

        /// <summary>
        /// Creates an empty utilization log for a copied trailer. The field
        /// names and their zero values mirror a real save-file sample.
        /// </summary>
        private static string CreateTrailerUtilizationLog(SiiDocument doc)
        {
            var unit = new SiiUnit("trailer_utilization_log", NamelessId.Next(doc));
            unit.SetArrayItems("entries", new List<SiiValue>());
            unit.SetScalar("total_driven_distance_km", 0L);
            unit.SetScalar("total_transported_cargoes", 0L);
            unit.SetScalar("total_transported_weight", 0L);
            doc.AddUnit(unit);
            return unit.Id;
        }
    }
}
