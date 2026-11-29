using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;

namespace OvernightTiming
{
    [HarmonyPatch(typeof(ChemicalHelper), nameof(ChemicalHelper.RunNightlyChemicalSimulation))]
    internal static class ItemTickDispatchPatch
    {
        internal static bool Installed { get; private set; }

        internal static bool PruningInstalled { get; private set; }

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var add = AccessTools.Method(typeof(List<GameItem>), nameof(List<GameItem>.Add));
            var invoke = AccessTools.Method(typeof(Action<GameItem, GameInventory, SlotMarker>), "Invoke");
            var getEnumerator = AccessTools.Method(typeof(List<GameItem>), nameof(List<GameItem>.GetEnumerator));
            var code = instructions.ToList();
            PruningInstalled = false;
            var addSites = new List<int>(1);
            var invokeSites = new List<int>(1);

            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Callvirt)
                {
                    continue;
                }
                if (code[i].Calls(add))
                {
                    addSites.Add(i);
                }
                if (code[i].Calls(invoke))
                {
                    invokeSites.Add(i);
                }
            }

            // An unrecognized layout can still run the general overnight phase timer.
            Installed = addSites.Count == 1 && invokeSites.Count == 1 && addSites[0] < invokeSites[0];
            if (!Installed)
            {
                return code;
            }

            // The source-inventory foreach is before the candidate Add. Only match
            // the enumerator between Add and Invoke, inside the 360-round loop.
            int[] tickEnumerators = Enumerable.Range(addSites[0] + 1, invokeSites[0] - addSites[0] - 1)
                .Where(i => code[i].opcode == OpCodes.Callvirt && code[i].Calls(getEnumerator))
                .ToArray();
            if (tickEnumerators.Length == 1)
            {
                int i = tickEnumerators[0];
                code[i] = new CodeInstruction(code[i])
                {
                    opcode = OpCodes.Call,
                    operand = AccessTools.Method(typeof(ItemTickDispatchPatch), nameof(GetTickEnumerator))
                };
                PruningInstalled = true;
            }

            code[addSites[0]] = new CodeInstruction(code[addSites[0]])
            {
                opcode = OpCodes.Call,
                operand = AccessTools.Method(typeof(ItemTickDispatchPatch), nameof(AddCandidate))
            };
            code[invokeSites[0]] = new CodeInstruction(code[invokeSites[0]])
            {
                opcode = OpCodes.Call,
                operand = AccessTools.Method(typeof(ItemTickDispatchPatch), nameof(InvokeCallback))
            };
            return code;
        }

        private static void AddCandidate(List<GameItem> items, GameItem item)
        {
            items.Add(item);
            OvernightProbe.InBlack?.TickDetails?.RecordCandidate(item);
        }

        private static List<GameItem>.Enumerator GetTickEnumerator(List<GameItem> candidates)
        {
            StableLiquidPass.Active?.BeforeNativeRound(candidates);
            return candidates.GetEnumerator();
        }

        private static void InvokeCallback(
            Action<GameItem, GameInventory, SlotMarker> callback, GameItem item, GameInventory inventory, SlotMarker slot)
        {
            ItemTickDetails details = OvernightProbe.InBlack?.TickDetails;
            if (details == null || callback == null)
            {
                callback(item, inventory, slot);
                return;
            }

            TickGroup group = details.GroupForCall(item, callback);
            long start = Stopwatch.GetTimestamp();
            try
            {
                callback(item, inventory, slot);
            }
            finally
            {
                group.RecordCall(Stopwatch.GetTimestamp() - start);
            }
            StableLiquidPass.Active?.RecordCompletedTick(item, callback);
        }
    }

    internal sealed class ItemTickDetails
    {
        private sealed class Candidate
        {
            internal string ItemId;
            internal Action<GameItem, GameInventory, SlotMarker> Callback;
            internal TickGroup Group;
        }

        private const int RosterChunkSize = 6;
        private const int TopGroupCount = 8;

        private readonly Dictionary<GameItem, Candidate> _candidates = new Dictionary<GameItem, Candidate>();
        private readonly Dictionary<(string, string), TickGroup> _groups = new Dictionary<(string, string), TickGroup>();

        internal void RecordCandidate(GameItem item)
        {
            GroupForCall(item, item.onOneSecondItemFunc).Candidates++;
        }

        internal TickGroup GroupForCall(GameItem item, Action<GameItem, GameInventory, SlotMarker> callback)
        {
            if (!_candidates.TryGetValue(item, out Candidate candidate))
            {
                candidate = new Candidate { ItemId = item.identifier ?? "(未知物品)" };
                _candidates.Add(item, candidate);
            }

            if (candidate.Group == null || !ReferenceEquals(candidate.Callback, callback))
            {
                string callbackName = CallbackName(callback);
                var key = (candidate.ItemId, callbackName);
                if (!_groups.TryGetValue(key, out TickGroup group))
                {
                    group = new TickGroup(candidate.ItemId, callbackName);
                    _groups.Add(key, group);
                }
                candidate.Callback = callback;
                candidate.Group = group;
            }

            return candidate.Group;
        }

        internal string Summary()
        {
            return $"逐秒实际入选={_groups.Values.Sum(group => group.Candidates)}，" +
                $"派发={_groups.Values.Sum(group => group.Calls)}次，" +
                $"回调实测累计={NightSample.Milliseconds(_groups.Values.Sum(group => group.ElapsedTicks))}";
        }

        internal IEnumerable<string> DetailLines()
        {
            var roster = _groups.Values
                .Where(group => group.Candidates > 0)
                .OrderBy(group => group.ItemId, StringComparer.Ordinal)
                .ThenBy(group => group.CallbackName, StringComparer.Ordinal)
                .ToList();

            if (roster.Count == 0)
            {
                yield return "[逐秒清单] 无入选物品。";
            }

            for (int i = 0; i < roster.Count; i += RosterChunkSize)
            {
                var chunk = roster.Skip(i).Take(RosterChunkSize)
                    .Select(group => $"{group.ItemId} / {group.CallbackName} ×{group.Candidates}");
                yield return "[逐秒清单] " + string.Join(" | ", chunk);
            }

            int rank = 0;
            foreach (TickGroup group in _groups.Values
                .Where(group => group.Calls > 0)
                .OrderByDescending(group => group.ElapsedTicks)
                .ThenBy(group => group.ItemId, StringComparer.Ordinal)
                .ThenBy(group => group.CallbackName, StringComparer.Ordinal)
                .Take(TopGroupCount))
            {
                yield return $"[逐秒热点] #{++rank} {group.ItemId} / {group.CallbackName} | " +
                    $"执行={group.Calls}次 | 累计={NightSample.Milliseconds(group.ElapsedTicks)} | " +
                    $"最慢单次={NightSample.Milliseconds(group.MaxTicks)}";
            }
        }

        private static string CallbackName(Action<GameItem, GameInventory, SlotMarker> callback)
        {
            if (callback == null)
            {
                return "(无回调)";
            }

            return string.Join(" + ", callback.GetInvocationList().Select(listener =>
            {
                var method = listener.Method;
                string typeName = method.DeclaringType?.FullName;
                return typeName == null ? method.Name : $"{typeName}.{method.Name}";
            }));
        }
    }

    internal sealed class TickGroup
    {
        internal string ItemId { get; }
        internal string CallbackName { get; }
        internal int Candidates;
        internal int Calls { get; private set; }
        internal long ElapsedTicks { get; private set; }
        internal long MaxTicks { get; private set; }

        internal TickGroup(string itemId, string callbackName)
        {
            ItemId = itemId;
            CallbackName = callbackName;
        }

        internal void RecordCall(long elapsed)
        {
            Calls++;
            ElapsedTicks += elapsed;
            MaxTicks = Math.Max(MaxTicks, elapsed);
        }
    }
}
