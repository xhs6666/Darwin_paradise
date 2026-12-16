using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class UnlockedGeneRecord
    {
        public string geneId;
        public float unlockedGameTime;
        public string source;
    }

    /// <summary>
    /// ★ 新增：生存模式玩家谱系已解锁基因图鉴档案。
    /// 记录本局玩家谱系（初始实体、三代内及后续全部后代）曾经获得或激活过的基因 ID，
    /// 供「新生个体基因类型配置」筛选与「G 键只读基因树图鉴」展示，随 PlayerLineageSave 自动存档持久化。
    /// </summary>
    public static class PlayerUnlockedGeneArchive
    {
        private static readonly Dictionary<string, UnlockedGeneRecord> Records = new(StringComparer.Ordinal);

        public static int Count => Records.Count;
        public static IReadOnlyDictionary<string, UnlockedGeneRecord> All => Records;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnReload() => Records.Clear();

        public static void Clear() => Records.Clear();

        public static bool IsUnlocked(string geneId)
            => !string.IsNullOrEmpty(geneId) && Records.ContainsKey(geneId);

        public static bool TryGet(string geneId, out UnlockedGeneRecord record)
        {
            if (string.IsNullOrEmpty(geneId))
            {
                record = null;
                return false;
            }
            return Records.TryGetValue(geneId, out record);
        }

        public static bool Unlock(string geneId, string source = "演化")
        {
            if (string.IsNullOrEmpty(geneId) || Records.ContainsKey(geneId))
                return false;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            Records[geneId] = new UnlockedGeneRecord
            {
                geneId = geneId,
                unlockedGameTime = now,
                source = string.IsNullOrEmpty(source) ? "演化" : source
            };
            return true;
        }

        /// <summary>扫描指定实体当前基因组，登记所有已持有的基因类型。</summary>
        public static void ObserveEntity(DarwinEntity entity, string source = "谱系持有")
        {
            var genes = entity?.Genes?.Genome?.Genes;
            if (genes == null) return;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                if (g != null && !string.IsNullOrEmpty(g.DefinitionId))
                    Unlock(g.DefinitionId, source);
            }
        }

        public static void CaptureTo(List<UnlockedGeneRecord> target)
        {
            if (target == null) return;
            target.Clear();
            foreach (var r in Records.Values)
            {
                target.Add(new UnlockedGeneRecord
                {
                    geneId = r.geneId,
                    unlockedGameTime = r.unlockedGameTime,
                    source = r.source
                });
            }
        }

        public static void RestoreFrom(List<UnlockedGeneRecord> source)
        {
            Records.Clear();
            if (source == null) return;
            for (int i = 0; i < source.Count; i++)
            {
                var r = source[i];
                if (r == null || string.IsNullOrEmpty(r.geneId)) continue;
                Records[r.geneId] = new UnlockedGeneRecord
                {
                    geneId = r.geneId,
                    unlockedGameTime = r.unlockedGameTime,
                    source = r.source ?? "存档恢复"
                };
            }
        }
    }
}
