using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ets2SaveEditor.Core.Domain;
using Ets2SaveEditor.Core.Domain.TypedUnits;

namespace Ets2SaveEditor.ViewModels
{
    public partial class TruckViewModel : ObservableObject
    {
        [ObservableProperty] private ObservableCollection<Vehicle> _items = new();
        [ObservableProperty] private ObservableCollection<Garage> _targetGarages = new();
        [ObservableProperty] private Garage? _selectedTargetGarage;
        [ObservableProperty] private string _copyMessage = string.Empty;

        private SaveFile? _sf;

        public void LoadFrom(SaveFile sf)
        {
            _sf = sf;
            Refresh();
            OnPropertyChanged(nameof(CanRepair));
        }
        public void ApplyToModel() { }

        /// <summary>是否可以修复副本（需要先打开存档）。</summary>
        public bool CanRepair => _sf != null;

        private void Refresh()
        {
            string previousGarageId = SelectedTargetGarage != null ? SelectedTargetGarage.Id : string.Empty;

            var garages = _sf != null ? _sf.GetGarages() : new List<Garage>();
            TargetGarages = new ObservableCollection<Garage>(garages);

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
                Refresh();
                CopyMessage = "已复制车牌 " + copy.LicensePlate + " 到 " + city + " 车库";
            }
            catch (Exception ex)
            {
                CopyMessage = "复制失败：" + ex.Message;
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
                CopyMessage = report.Summary + "保存后生效。";
                Refresh();
            }
            catch (Exception ex)
            {
                CopyMessage = "修复失败：" + ex.Message;
            }
        }
    }
}
