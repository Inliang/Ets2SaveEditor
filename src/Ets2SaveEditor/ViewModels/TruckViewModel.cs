using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ets2SaveEditor.Core.Domain;
using Ets2SaveEditor.Core.Domain.TypedUnits;
using Ets2SaveEditor.Services;

namespace Ets2SaveEditor.ViewModels
{
    public partial class TruckViewModel : ObservableObject
    {
        [ObservableProperty] private ObservableCollection<Vehicle> _items = new();
        [ObservableProperty] private ObservableCollection<Garage> _targetGarages = new();
        [ObservableProperty] private Garage? _selectedTargetGarage;
        [ObservableProperty] private string _copyMessage = string.Empty;

        /// <summary>
        /// 目标车库下拉框的提示文案。存档里若没有权威容量映射内的车库
        /// （status ∈ {2,3,6}），下拉框会为空，这里给出明确说明而不是空白。
        /// </summary>
        [ObservableProperty] private string _garageHint = string.Empty;

        private SaveFile? _sf;

        private readonly DialogService _dialogs = new DialogService();

        /// <summary>
        /// 上一次「修复车牌」时确认过的副本 id。
        /// <para>
        /// 修好车牌后，副本就不再满足「车牌与某辆原车差一个字符」的识别特征；
        /// 记住这份名单，删除副本时就能把它们一并清掉（先修后删也一次到位）。
        /// </para>
        /// </summary>
        private readonly List<string> _knownCopyIds = new List<string>();

        public void LoadFrom(SaveFile sf)
        {
            _sf = sf;
            Refresh();
            OnPropertyChanged(nameof(CanRepair));
        }
        public void ApplyToModel() { }

        /// <summary>是否可以修复副本车牌（需要先打开存档）。</summary>
        public bool CanRepair => _sf != null;

        /// <summary>是否有可删除的副本（没有副本时按钮禁用）。</summary>
        public bool CanDeleteCopies { get; private set; }

        private void Refresh()
        {
            string previousGarageId = SelectedTargetGarage != null ? SelectedTargetGarage.Id : string.Empty;

            // 只允许把车复制进权威容量映射内的车库（status ∈ {2,3,6}）。
            // status=1 等未知车库在游戏里显示「车库不可用」，往里写车会导致迁移闪退；
            // 这里直接不把它们放进目标下拉框。
            var garages = new List<Garage>();
            if (_sf != null)
            {
                foreach (var garage in _sf.GetGarages())
                {
                    if (garage.IsUsable) garages.Add(garage);
                }
            }
            TargetGarages = new ObservableCollection<Garage>(garages);

            GarageHint = garages.Count == 0 && _sf != null
                ? "当前存档没有可用的目标车库（只有 status=1 等非标准车库），无法复制。"
                : string.Empty;

            SelectedTargetGarage = null;
            foreach (var garage in TargetGarages)
            {
                if (garage.Id == previousGarageId)
                {
                    SelectedTargetGarage = garage;
                    break;
                }
            }

            if (_sf == null)
            {
                Items = new ObservableCollection<Vehicle>();
                OwnedCount = 0;
                return;
            }

            var all = _sf.GetVehicles();
            if (OnlyInGarage)
            {
                // 存档里会保留玩家卖掉的车对应的 vehicle 单元，
                // 只有还停在车库车位上的才算「拥有」。
                var owned = new List<Vehicle>();
                foreach (var v in all) if (v.IsInGarage) owned.Add(v);
                Items = new ObservableCollection<Vehicle>(owned);
            }
            else
            {
                Items = new ObservableCollection<Vehicle>(all);
            }

            OwnedCount = 0;
            foreach (var v in all) if (v.IsInGarage) OwnedCount++;

            UpdateDeleteAvailability();
        }

        /// <summary>
        /// 已知副本 id：本次会话记住的 + 工具侧清单里登记的。
        /// <para>
        /// 修好车牌之后副本就失去了「车牌差一个字符」的识别特征；工具侧清单是唯一
        /// 能在不改动存档结构的前提下继续认出它们的办法。
        /// </para>
        /// </summary>
        private List<string> KnownCopyIds()
        {
            var ids = new List<string>(_knownCopyIds);
            if (_sf != null)
            {
                foreach (string id in CopyLedger.Default.KnownCopies(_sf.Path))
                {
                    if (!ids.Contains(id)) ids.Add(id);
                }
            }
            return ids;
        }

        /// <summary>刷新「删除副本」按钮的可用状态。</summary>
        private void UpdateDeleteAvailability()
        {
            bool available = false;
            if (_sf != null)
            {
                var preview = FleetDuplicator.PreviewCopies(_sf.Document, KnownCopyIds());
                available = preview.TrucksDeleted > 0 || preview.TrailersDeleted > 0;
            }

            if (CanDeleteCopies == available) return;
            CanDeleteCopies = available;
            OnPropertyChanged(nameof(CanDeleteCopies));
        }

        /// <summary>
        /// 只显示当前停在车库里的卡车（存档里还留着已售出车辆的历史单元）。
        /// </summary>
        [ObservableProperty] private bool _onlyInGarage;

        /// <summary>实际停在车库里的卡车数量。</summary>
        [ObservableProperty] private int _ownedCount;

        partial void OnOnlyInGarageChanged(bool value) => Refresh();

        /// <summary>修理全部卡车。</summary>
        [RelayCommand]
        private void RepairAll() { foreach (var v in Items) v.Repair(); Refresh(); }

        /// <summary>给全部卡车加满油。</summary>
        [RelayCommand]
        private void RefuelAll() { foreach (var v in Items) v.Refuel(); Refresh(); }

        /// <summary>只修理指定的一辆车。</summary>
        [RelayCommand]
        private void RepairOne(Vehicle v) { if (v == null) return; v.Repair(); Refresh(); }

        /// <summary>只给指定的一辆车加满油。</summary>
        [RelayCommand]
        private void RefuelOne(Vehicle v) { if (v == null) return; v.Refuel(); Refresh(); }

        /// <summary>把指定的一辆车复制到选中的车库（原件保留）。</summary>
        [RelayCommand]
        private void CopyOne(Vehicle v)
        {
            if (_sf == null || v == null)
            {
                CopyMessage = "请选择一辆卡车。";
                return;
            }
            if (SelectedTargetGarage == null)
            {
                CopyMessage = "请先选择目标车库。";
                return;
            }

            try
            {
                string city = SelectedTargetGarage.CityName;
                var copy = FleetDuplicator.DuplicateVehicle(_sf.Document, v, SelectedTargetGarage);
                CopyLedger.Default.Remember(_sf.Path, new[] { copy.Unit.Id });
                Refresh();
                CopyMessage = "已复制车牌 " + copy.LicensePlate + " 到 " + city + " 车库";
            }
            catch (Exception ex)
            {
                CopyMessage = "复制失败：" + ex.Message;
            }
        }

        /// <summary>删除旧版本工具复制出来的副本（破坏性操作，删除前必须确认）。</summary>
        [RelayCommand]
        private void DeleteCopies()
        {
            if (_sf == null)
            {
                CopyMessage = "请先打开一个存档文件。";
                return;
            }

            var preview = FleetDuplicator.PreviewCopies(_sf.Document, KnownCopyIds());
            int certainCount = preview.TrucksDeleted + preview.TrailersDeleted;
            if (certainCount == 0)
            {
                CopyMessage = "没有找到可以确认删除的副本。";
                return;
            }

            string message =
                "将删除 " + preview.TrucksDeleted + " 辆卡车副本、" + preview.TrailersDeleted + " 辆挂车副本" +
                (preview.WrappersDeleted > 0
                    ? "，并清理 " + preview.WrappersDeleted + " 个多余记录"
                    : string.Empty) +
                "。\n\n" +
                (preview.EmptyPlateCopies > 0
                    ? "其中 " + preview.EmptyPlateCopies + " 辆没有车牌（非法状态，游戏会因此闪退），也会一并删除。\n"
                    : string.Empty) +
                "这些是旧版本工具复制出来的副本（原件保留），删除后不可撤销。\n" +
                "建议先备份存档（或另存为一份）再执行删除。\n\n" +
                "确认删除上述 " + certainCount + " 项吗？";

            // 低置信命中逐项列出：可能是刚买还没跑单的原车，默认不删。
            // 只有用户在下面单独确认后，才会额外删除这些项。
            bool includeLowConfidence = false;
            if (preview.LowConfidenceCopies.Count > 0)
            {
                message += "\n\n另有 " + preview.LowConfidenceCopies.Count +
                           " 项低置信命中，可能是刚买还没跑单的原车，默认不删：\n";
                foreach (string id in preview.LowConfidenceCopies)
                {
                    string plate = _sf.Document.GetUnitById(id)?.GetString("license_plate") ?? string.Empty;
                    message += "  · " + (string.IsNullOrEmpty(plate) ? "无车牌 (" + id + ")" : plate) + "\n";
                }
            }

            if (!_dialogs.Confirm(message, "删除副本"))
            {
                CopyMessage = "已取消删除副本。";
                return;
            }

            if (preview.LowConfidenceCopies.Count > 0)
            {
                string second =
                    "低置信命中的 " + preview.LowConfidenceCopies.Count +
                    " 项可能是刚买还没跑单的原车，删错了无法恢复。\n\n" +
                    "是否额外删除这些低置信项？选「否」只删除已确认的 " + certainCount + " 项。";
                includeLowConfidence = _dialogs.Confirm(second, "低置信副本二次确认");
            }

            try
            {
                var report = FleetDuplicator.DeleteCopies(
                    _sf.Document, KnownCopyIds(), includeLowConfidence);
                CopyMessage = report.Summary;
                _knownCopyIds.Clear();
                if (_sf != null) CopyLedger.Default.Forget(_sf.Path, report.DeletedIds);
                Refresh();
            }
            catch (Exception ex)
            {
                CopyMessage = "删除失败：" + ex.Message;
            }
        }

        /// <summary>修复旧版工具复制出来的副本车牌（被改坏的占位文本 / 空车牌）。</summary>
        [RelayCommand]
        private void RepairPlates()
        {
            if (_sf == null)
            {
                CopyMessage = "请先打开一个存档文件。";
                return;
            }

            try
            {
                var report = FleetDuplicator.RepairCopyLicensePlates(_sf.Document);
                _knownCopyIds.Clear();
                _knownCopyIds.AddRange(report.RepairedCopyIds);
                if (_sf != null) CopyLedger.Default.Remember(_sf.Path, report.RepairedCopyIds);

                CopyMessage = report.Summary + "保存后生效。";
                if (report.RepairedCopyIds.Count > 0)
                {
                    CopyMessage += "如需清理这些旧副本，请先点「删除副本」再点「修复车牌」——顺序反了可能残留副本。";
                }
                Refresh();
            }
            catch (Exception ex)
            {
                CopyMessage = "修复失败：" + ex.Message;
            }
        }
    }
}
