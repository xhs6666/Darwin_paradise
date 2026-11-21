using System;
using System.Runtime.CompilerServices;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：补给插队只在属性、角色、表达、配置或当前计划变化时重新评估，跨帧继续复用有效结果。
    public static class ColonyFeedDecision
    {
        private sealed class Entry
        {
            public EntityStats stats; public EntityTaskPlanSave plan; public int genes, options;
            public long values; public string role; public bool prepared, feeding, queued, result;
        }
        private static ConditionalWeakTable<AntColonyMember, Entry> _entries = new();
        public static long Computations { get; private set; }
        public static long Hits { get; private set; }
        private static bool Queued(EntityTaskPlanSave plan) => plan?.tasks != null && plan.tasks.Count > 0 && plan.tasks[0].kind == PlannedTaskKind.Feed;
        public static bool Read(AntColonyMember member)
        {
            using var timing=PerformanceTimings.Measure(PerformanceTimings.Area.FeedDecision);
            if (member == null || member.Entity == null || !member.Entity.isActiveAndEnabled || member.Genes.IsIncubating) return false;
            var entry = _entries.GetOrCreateValue(member);
            if (entry.stats == null) entry.stats = OptionalComponent.Read<EntityStats>(member);
            var stats = entry.stats; if (stats == null) return false;
            var settings = AntColonySettings.Current; var tuning = GameplayTuning.Current;
            int options = HashCode.Combine(settings.memberFeedThreshold, settings.queenFeedThreshold, settings.queenReserveTarget, tuning.memberFeedResume, tuning.queenReserveBuffer);
            var plan = member.State.plan;
            if (entry.prepared && entry.values == stats.ValueRevision && entry.genes == member.Genes.LogicRevision && entry.role == member.State.role && entry.options == options && ReferenceEquals(entry.plan, plan) && entry.feeding == (plan?.feeding ?? false) && entry.queued == Queued(plan))
            { Hits++; return entry.result; }
            Computations++;
            bool result = member.Active && EntityTaskPlan.EvaluateFeeding(member, stats);
            entry.prepared = true; entry.values = stats.ValueRevision; entry.genes = member.Genes.LogicRevision;
            entry.role = member.State.role; entry.options = options;
            entry.plan = member.State.plan; entry.feeding = entry.plan?.feeding ?? false; entry.queued = Queued(entry.plan); entry.result = result;
            return result;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { _entries = new(); Computations = Hits = 0; }
    }
}
