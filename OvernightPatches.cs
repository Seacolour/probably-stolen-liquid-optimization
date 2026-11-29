using System;
using System.Collections.Generic;
using HarmonyLib;

namespace OvernightTiming
{
    [HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.OnEndDayButtonClick))]
    internal static class EndDayButtonPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out NightSample __state)
        {
            __state = OvernightProbe.Pending;
            if (OvernightProbe.Log != null)
            {
                OvernightProbe.Pending = new NightSample(
                    StoreStation.GetDayCounter(),
                    OvernightProbe.PruneStableLiquids?.Value ?? false);
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(NightSample __state)
        {
            OvernightProbe.Pending = __state;
        }
    }

    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.StartBlackscreenSequence))]
    internal static class OvernightTransitionPatch
    {
        [HarmonyPrefix]
        private static void Prefix(bool playFullSequence, ref Action actionDuringBlack, ref Action actionAfterBlack)
        {
            if (playFullSequence)
            {
                OvernightProbe.WrapTransition(ref actionDuringBlack, ref actionAfterBlack);
            }
        }
    }

    [HarmonyPatch(typeof(StoreUIManager), nameof(StoreUIManager.CloseAllUI))]
    internal static class CloseUiPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.CloseUi);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EndNight))]
    internal static class EndNightPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.Night);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(ChemicalHelper), nameof(ChemicalHelper.RunNightlyChemicalSimulation))]
    internal static class ItemTicksPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out (StageTimer Timer, StableLiquidPass PreviousPass) __state)
        {
            __state = (StageTimer.Start(Stage.ItemTicks), StableLiquidPass.Active);
            StableLiquidPass.Active = null;
            NightSample sample = OvernightProbe.InBlack;
            if (sample != null && ItemTickDispatchPatch.Installed)
            {
                sample.TickDetails ??= new ItemTickDetails();
                if (sample.PruneStableLiquids)
                {
                    if (ItemTickDispatchPatch.PruningInstalled)
                    {
                        StableLiquidPass.Active = new StableLiquidPass(sample);
                    }
                    else
                    {
                        sample.StableLiquidStatus = "未匹配轮次入口，保留原版";
                    }
                }
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer((StageTimer Timer, StableLiquidPass PreviousPass) __state)
        {
            StableLiquidPass.Active = __state.PreviousPass;
            __state.Timer.Finish();
        }
    }

    [HarmonyPatch(typeof(StoreEventManager), nameof(StoreEventManager.OnDayEnd))]
    internal static class DayEndEventsPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.DayEndEvents);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.BeginDay))]
    internal static class BeginDayPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.BeginDay);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SaveGame))]
    internal static class SavePatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.Save);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EncodeSaveItem))]
    internal static class EncodeSaveItemPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.EncodeInventory);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.EncodeItem))]
    internal static class EncodeItemPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.EncodeInventory);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), "WriteSlotFile")]
    internal static class WriteSlotPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out StageTimer __state) => __state = StageTimer.Start(Stage.WriteSlot);

        [HarmonyFinalizer]
        private static void Finalizer(StageTimer __state) => __state.Finish();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.FindAllItem))]
    internal static class OwnedInventoryCounter
    {
        [HarmonyPostfix]
        private static void Postfix(bool isOwn, List<GameItem> __result)
        {
            NightSample sample = OvernightProbe.InBlack;
            if (sample != null && isOwn && __result != null && sample.IsInside(Stage.Night))
            {
                sample.OwnedScans++;
                sample.MaxOwnedScan = Math.Max(sample.MaxOwnedScan, __result.Count);
            }
        }
    }

    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.GetAllItems))]
    internal static class ItemTickInventoryCounter
    {
        [HarmonyPostfix]
        private static void Postfix(List<GameItem> __result)
        {
            NightSample sample = OvernightProbe.InBlack;
            if (sample != null && sample.ItemTickScan < 0 && __result != null && sample.IsInside(Stage.ItemTicks))
            {
                sample.ItemTickScan = __result.Count;
            }
        }
    }

    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.EncodeNodes))]
    internal static class EncodedNodeCounter
    {
        [HarmonyPostfix]
        private static void Postfix(List<SaveItemNode> __result)
        {
            NightSample sample = OvernightProbe.InBlack;
            if (sample != null && __result != null && sample.IsInside(Stage.EncodeInventory))
            {
                sample.EncodedNodes += __result.Count;
            }
        }
    }
}
