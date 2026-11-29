using System;
using System.Diagnostics;
using System.Globalization;

namespace OvernightTiming
{
    public sealed class OvernightTimingPlugin : IMod
    {
        private ModLog _log;

        public void Init(ModManifest manifest)
        {
            _log = new ModLog(manifest);
            try
            {
                OvernightProbe.PruneStableLiquids = ModConfig.For(manifest.ID).Define(
                    "prune_stable_liquids",
                    true,
                    "过夜实验",
                    () => "首轮后跳过稳定液体",
                    () => "先完整执行第一轮，再将已核对且自然降温与反应都保持不变的独立容器移出后续轮次。关闭后运行原版模拟。");
            }
            catch (Exception ex)
            {
                _log.Warning("无法读取稳定液体设置，按原版模拟。 " + ex.Message);
            }
        }

        public void OnEnable()
        {
            OvernightProbe.Log = _log;
            _log.Log("已启用。过夜结束后查找 [过夜计时]、[逐秒清单] 和 [逐秒热点]。");
            if (!ItemTickDispatchPatch.Installed)
            {
                _log.Warning("当前逐秒模拟方法未匹配明细计时点，仍会记录过夜各阶段耗时。");
            }
        }

        public void OnDisable()
        {
            OvernightProbe.Log = null;
        }
    }

    internal enum Stage
    {
        CloseUi,
        Night,
        ItemTicks,
        DayEndEvents,
        BeginDay,
        Save,
        EncodeInventory,
        WriteSlot,
        Count
    }

    internal static class OvernightProbe
    {
        [ThreadStatic]
        internal static NightSample Pending;

        [ThreadStatic]
        internal static NightSample InBlack;

        internal static ModLog Log { get; set; }

        internal static ConfigEntry<bool> PruneStableLiquids { get; set; }

        internal static void WrapTransition(ref Action duringBlack, ref Action afterBlack)
        {
            NightSample sample = Pending;
            if (sample == null || duringBlack == null || afterBlack == null)
            {
                return;
            }

            Pending = null;
            Action originalDuring = duringBlack;
            Action originalAfter = afterBlack;
            duringBlack = () => RunBlack(sample, originalDuring);
            afterBlack = () => RunAfterBlack(sample, originalAfter);
        }

        private static void RunBlack(NightSample sample, Action callback)
        {
            NightSample previous = InBlack;
            InBlack = sample;
            long start = Stopwatch.GetTimestamp();
            try
            {
                callback();
            }
            catch
            {
                sample.BlackFailed = true;
                throw;
            }
            finally
            {
                sample.BlackTicks = Stopwatch.GetTimestamp() - start;
                InBlack = previous;
            }
        }

        private static void RunAfterBlack(NightSample sample, Action callback)
        {
            long start = Stopwatch.GetTimestamp();
            bool failed = false;
            try
            {
                callback();
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                long finish = Stopwatch.GetTimestamp();
                ModLog log = Log;
                if (log != null)
                {
                    log.Log(sample.Format(finish, finish - start, failed));
                    if (sample.TickDetails != null)
                    {
                        foreach (string line in sample.TickDetails.DetailLines())
                        {
                            log.Log(line);
                        }
                    }
                }
            }
        }
    }

    internal sealed class NightSample
    {
        private readonly int _day;
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly long[] _ticks = new long[(int)Stage.Count];
        private readonly int[] _calls = new int[(int)Stage.Count];
        private readonly int[] _depth = new int[(int)Stage.Count];

        internal long BlackTicks;
        internal bool BlackFailed;
        internal int OwnedScans;
        internal int MaxOwnedScan;
        internal int ItemTickScan = -1;
        internal long EncodedNodes;
        internal ItemTickDetails TickDetails;
        internal bool PruneStableLiquids { get; }
        internal string StableLiquidStatus = "未执行";

        internal NightSample(int day, bool pruneStableLiquids)
        {
            _day = day;
            PruneStableLiquids = pruneStableLiquids;
        }

        internal bool IsInside(Stage stage)
        {
            return _depth[(int)stage] > 0;
        }

        internal void Enter(Stage stage)
        {
            _depth[(int)stage]++;
        }

        internal void Leave(Stage stage, long elapsed)
        {
            int index = (int)stage;
            // Count sequential calls and only the outermost occurrence if a stage is re-entered.
            if (--_depth[index] == 0)
            {
                _ticks[index] += elapsed;
                _calls[index]++;
            }
        }

        internal string Format(long finished, long morningTicks, bool morningFailed)
        {
            string status = BlackFailed ? "黑屏回调异常" : morningFailed ? "晨间回调异常" : "完成";
            string tickScan = ItemTickScan >= 0 ? ItemTickScan.ToString(CultureInfo.InvariantCulture) : "未采集";
            string tickDetails = TickDetails?.Summary() ?? "逐秒明细=未采集";
            string stableLiquids = PruneStableLiquids ? StableLiquidStatus : "关闭";
            return $"[过夜计时] 第{_day}天 | {status} | 整段（含动画）={Milliseconds(finished - _started)} | " +
                $"黑屏工作={Milliseconds(BlackTicks)} | 晨间收尾={Milliseconds(morningTicks)} | 关闭界面={Duration(Stage.CloseUi)} | " +
                $"夜间={Duration(Stage.Night)}（逐秒={Duration(Stage.ItemTicks)}） | " +
                $"日末事件={Duration(Stage.DayEndEvents)} | 次日初始化={Duration(Stage.BeginDay)} | " +
                $"存档={Duration(Stage.Save)}（库存编码={Duration(Stage.EncodeInventory)}，槽文件打包写入={Duration(Stage.WriteSlot)}） | " +
                $"自有库存扫描={OwnedScans}次/峰值{MaxOwnedScan}件，逐秒筛选前扫描={tickScan}，存档节点={EncodedNodes} | {tickDetails} | 稳定液体={stableLiquids}";
        }

        private string Duration(Stage stage)
        {
            int index = (int)stage;
            if (_calls[index] == 0)
            {
                return "未执行";
            }
            string duration = Milliseconds(_ticks[index]);
            return _calls[index] > 1 ? $"{duration}/{_calls[index]}次" : duration;
        }

        internal static string Milliseconds(long ticks)
        {
            return (ticks * 1000.0 / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture) + "ms";
        }
    }

    internal readonly struct StageTimer
    {
        private readonly NightSample _sample;
        private readonly Stage _stage;
        private readonly long _start;

        private StageTimer(NightSample sample, Stage stage)
        {
            _sample = sample;
            _stage = stage;
            _start = Stopwatch.GetTimestamp();
            _sample.Enter(_stage);
        }

        internal static StageTimer Start(Stage stage)
        {
            NightSample sample = OvernightProbe.InBlack;
            return sample == null ? default : new StageTimer(sample, stage);
        }

        internal void Finish()
        {
            _sample?.Leave(_stage, Stopwatch.GetTimestamp() - _start);
        }
    }
}
