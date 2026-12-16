using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class FounderArchiveRecord
    {
        public string founderHexId;
        public string displayName;
        public string templateName;
        public float createdGameTime;
    }

    [Serializable]
    public sealed class GeneOriginArchiveRecord
    {
        public string originGeneId;
        public string definitionId;
        public string originEntityHexId;
        public string originEntityName;
        public string founderHexId;
        public int generation;
        public float discoveredGameTime;
        public string mutationKind;
    }

    [Serializable]
    public sealed class GlobalOriginArchiveSave
    {
        public int version = 1;
        public List<FounderArchiveRecord> founders = new();
        public List<GeneOriginArchiveRecord> origins = new();
    }

    /// <summary>
    /// ★ 新增：世界级始祖与基因起源档案。
    /// 即使最早变异的实体或初始始祖已死亡，仍可在全局统计页面回溯基因起源株系与初始实体关系。
    /// </summary>
    public static class GlobalGeneOriginArchive
    {
        private static readonly Dictionary<string, FounderArchiveRecord> Founders = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, GeneOriginArchiveRecord> Origins = new(StringComparer.Ordinal);

        public static IReadOnlyDictionary<string, FounderArchiveRecord> AllFounders => Founders;
        public static IReadOnlyDictionary<string, GeneOriginArchiveRecord> AllOrigins => Origins;

        public static void RecordFounder(DarwinEntity entity, string templateName = null)
        {
            if (entity == null) return;
            string hex = entity.EnsureEntityHexId();
            if (!string.IsNullOrEmpty(templateName))
                entity.FounderTemplateName = templateName;
            string founderId = string.IsNullOrEmpty(entity.FounderEntityHexId) ? hex : entity.FounderEntityHexId;
            if (Founders.ContainsKey(founderId)) return;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            Founders[founderId] = new FounderArchiveRecord
            {
                founderHexId = founderId,
                displayName = string.IsNullOrWhiteSpace(entity.DisplayName) ? "初始实体" : entity.DisplayName,
                templateName = string.IsNullOrWhiteSpace(entity.FounderTemplateName) ? "自由投放" : entity.FounderTemplateName,
                createdGameTime = now
            };
        }

        public static void RecordFounderIfMissing(DarwinEntity entity)
        {
            if (entity == null) return;
            string hex = entity.EnsureEntityHexId();
            string founderId = string.IsNullOrEmpty(entity.FounderEntityHexId) ? hex : entity.FounderEntityHexId;
            if (!Founders.ContainsKey(founderId)) RecordFounder(entity, entity.FounderTemplateName);
        }

        public static void RecordOrigin(string originGeneId, string definitionId, DarwinEntity entity, string mutationKind)
        {
            if (string.IsNullOrEmpty(originGeneId) || string.IsNullOrEmpty(definitionId) || entity == null) return;
            if (Origins.ContainsKey(originGeneId)) return;

            RecordFounderIfMissing(entity);
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            Origins[originGeneId] = new GeneOriginArchiveRecord
            {
                originGeneId = originGeneId,
                definitionId = definitionId,
                originEntityHexId = entity.EnsureEntityHexId(),
                originEntityName = string.IsNullOrWhiteSpace(entity.DisplayName) ? "未知实体" : entity.DisplayName,
                founderHexId = entity.FounderEntityHexId,
                generation = entity.Generation,
                discoveredGameTime = now,
                mutationKind = mutationKind ?? ""
            };
        }

        public static void ObserveEntityGenes(DarwinEntity entity, string mutationKind = "Mutation")
        {
            if (entity?.Genes?.Genome?.Genes == null) return;
            var genes = entity.Genes.Genome.Genes;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                if (!string.IsNullOrEmpty(g.OriginGeneId) && !Origins.ContainsKey(g.OriginGeneId))
                    RecordOrigin(g.OriginGeneId, g.DefinitionId, entity, mutationKind);
            }
        }

        public static FounderArchiveRecord FindFounder(string founderHexId)
            => !string.IsNullOrEmpty(founderHexId) && Founders.TryGetValue(founderHexId, out var r) ? r : null;

        public static GeneOriginArchiveRecord FindOrigin(string originGeneId)
            => !string.IsNullOrEmpty(originGeneId) && Origins.TryGetValue(originGeneId, out var r) ? r : null;

        public static GlobalOriginArchiveSave Capture()
        {
            var save = new GlobalOriginArchiveSave { version = 1 };
            foreach (var f in Founders.Values)
                save.founders.Add(new FounderArchiveRecord
                {
                    founderHexId = f.founderHexId,
                    displayName = f.displayName,
                    templateName = f.templateName,
                    createdGameTime = f.createdGameTime
                });
            foreach (var o in Origins.Values)
                save.origins.Add(new GeneOriginArchiveRecord
                {
                    originGeneId = o.originGeneId,
                    definitionId = o.definitionId,
                    originEntityHexId = o.originEntityHexId,
                    originEntityName = o.originEntityName,
                    founderHexId = o.founderHexId,
                    generation = o.generation,
                    discoveredGameTime = o.discoveredGameTime,
                    mutationKind = o.mutationKind
                });
            return save;
        }

        public static void Restore(GlobalOriginArchiveSave save)
        {
            Founders.Clear();
            Origins.Clear();
            if (save == null) return;
            if (save.founders != null)
            {
                foreach (var f in save.founders)
                    if (f != null && !string.IsNullOrEmpty(f.founderHexId)) Founders[f.founderHexId] = f;
            }
            if (save.origins != null)
            {
                foreach (var o in save.origins)
                    if (o != null && !string.IsNullOrEmpty(o.originGeneId)) Origins[o.originGeneId] = o;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            Founders.Clear();
            Origins.Clear();
        }
    }
}
