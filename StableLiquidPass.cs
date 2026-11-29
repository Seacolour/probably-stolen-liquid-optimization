using System;
using System.Collections.Generic;
using HarmonyLib;

namespace OvernightTiming
{
    internal sealed class StableLiquidPass
    {
        private static readonly Action<GameItem, GameInventory, SlotMarker> NativeLiquidTick =
            AccessTools.Field(typeof(ChemicalHelper), "containerTempTick")?.GetValue(null)
                as Action<GameItem, GameInventory, SlotMarker>;

        private static readonly Dictionary<Type, string> ReviewedMachineTicks = new Dictionary<Type, string>
        {
            [typeof(MachineAutoButcher)] = "<CreateAutoButcher>b__16",
            [typeof(MachineChemFinisher)] = "<ChemFinisher>b__3",
            [typeof(MachineHeatingPlate)] = "<HeatingPlate>b__4"
        };

        [ThreadStatic]
        internal static StableLiquidPass Active;

        private readonly NightSample _sample;
        private readonly HashSet<GameItem> _completedLiquidTicks = new HashSet<GameItem>();
        private int _round;
        private bool _reviewedCallbacks;

        internal StableLiquidPass(NightSample sample)
        {
            _sample = sample;
        }

        internal void BeforeNativeRound(List<GameItem> candidates)
        {
            _round++;
            if (_round == 1)
            {
                try
                {
                    // The reaction predicates below were checked against this native build.
                    if (PlayerStore.VERSION != "VERSION 100-Rev13")
                    {
                        _sample.StableLiquidStatus = "未核对的游戏版本，保留原版";
                        return;
                    }

                    _reviewedCallbacks = NativeLiquidTick != null && candidates.TrueForAll(HasReviewedCallback);
                    if (!_reviewedCallbacks)
                    {
                        _sample.StableLiquidStatus = "存在未核对的逐秒回调，保留原版";
                    }
                }
                catch (Exception ex)
                {
                    _sample.StableLiquidStatus = "筛选未启动，保留原版 (" + ex.GetType().Name + "，" + ex.Message + ")";
                }
                return;
            }

            if (_round != 2 || !_reviewedCallbacks)
            {
                return;
            }

            // A successful first native tick preserves the regular state and UI refresh.
            // Recheck delegates before removing anything, in case a first tick changed one.
            try
            {
                if (!candidates.TrueForAll(HasReviewedCallback))
                {
                    _sample.StableLiquidStatus = "逐秒回调发生变化，保留原版";
                    return;
                }

                GameGridInventory mainInventory = EmporiumEntry.Instance?.invElement;
                if (mainInventory == null)
                {
                    _sample.StableLiquidStatus = "未找到主库存，保留原版";
                    return;
                }

                // Determine the entire removal set before mutating the native list.
                _completedLiquidTicks.RemoveWhere(item => !CanRemove(item, mainInventory));
                int removed = candidates.RemoveAll(_completedLiquidTicks.Contains);
                _sample.StableLiquidStatus = $"首轮后移出={removed}，后续保留={candidates.Count}";
            }
            catch (Exception ex)
            {
                _sample.StableLiquidStatus = "筛选失败，保留原版 (" + ex.GetType().Name + "，" + ex.Message + ")";
            }
        }

        internal void RecordCompletedTick(GameItem item, Action<GameItem, GameInventory, SlotMarker> callback)
        {
            if (_round == 1 && _reviewedCallbacks && ReferenceEquals(callback, NativeLiquidTick))
            {
                _completedLiquidTicks.Add(item);
            }
        }

        private static bool HasReviewedCallback(GameItem item)
        {
            var callback = item.onOneSecondItemFunc;
            if (callback == null || ReferenceEquals(callback, NativeLiquidTick))
            {
                return true;
            }

            if (callback.GetInvocationList().Length != 1)
            {
                return false;
            }

            var method = callback.Method;
            Type owner = method.DeclaringType?.DeclaringType;
            return owner != null && ReviewedMachineTicks.TryGetValue(owner, out string expectedName)
                && method.Name == expectedName;
        }

        private static bool CanRemove(GameItem item, GameGridInventory mainInventory)
        {
            if (!ReferenceEquals(item.onOneSecondItemFunc, NativeLiquidTick)
                || (item is GameItemElement element && element.IsDestroyed())
                || !item.IsTag("LIQUID_CONTAINER_TAG")
                || item.IsTag("WINE_CONTAINER_TAG")
                || item.IsTag("HEATING_TAG")
                || !IsPassiveStorage(item, mainInventory))
            {
                return false;
            }

            double temperature = item.GetTagReadonly("CONTAINER_TEMP_TAG").GetDouble();
            // Only room-temperature cases are reviewed. Checking the actual recurrence
            // handles representable values a few ULPs away from the nominal 26 °C.
            if (!(temperature >= 25.99999999 && temperature <= 26.00000001))
            {
                return false;
            }

            long volume = 0;
            bool acid = false;
            bool alkali = false;
            bool microbe = false;
            bool stabilizer = false;
            foreach (Liquid liquid in Liquid.Liquids)
            {
                int amount = item.GetTagReadonly(liquid.currentPart).GetInt();
                if (amount < 0 || (liquid.isEvaporative && temperature > liquid.boilingPoint))
                {
                    return false;
                }

                if (amount == 0)
                {
                    continue;
                }

                switch (liquid.identifier)
                {
                    case "acid":
                        acid = true;
                        break;
                    case "base":
                        alkali = true;
                        break;
                    case "microbe":
                        microbe = true;
                        break;
                    case "stabilizing_agent":
                        stabilizer = true;
                        break;
                    case "water":
                    case "reducing_agent":
                    case "lipobond_agent":
                    case "methylol":
                    case "chemical_contaminant":
                    case "physical_contaminant":
                    case "heavy_metal":
                        break;
                    default:
                        return false;
                }
                volume += amount;
            }

            // Within the reviewed components and temperature range, these are the
            // possible changing reactions. The full first tick may already have cleared them.
            if (volume <= 0 || volume > int.MaxValue
                || (acid && alkali) || ((acid || alkali) && (microbe || stabilizer)))
            {
                return false;
            }

            double coolingRate = 0.05 / (Math.Sqrt(volume) + 1.0 + 10.0);
            double nextTemperature = 26.0 + (temperature - 26.0) * Math.Exp((0.0 - coolingRate) * 125.0);
            return temperature == nextTemperature;
        }

        private static bool IsPassiveStorage(GameItem item, GameGridInventory mainInventory)
        {
            if (ReferenceEquals(item.parentInventory, mainInventory))
            {
                return true;
            }

            GameItem storage = item.parentInventory?.GetParentItem();
            return storage != null && storage.identifier == "storage_bay_chem"
                && storage.onOneSecondItemFunc == null
                && ReferenceEquals(storage.parentInventory, mainInventory);
        }
    }
}
