using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Vitals;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;
using UnityEngine;

namespace DarwinPark.Entities.Simulation
{
    /// <summary>
    /// ★ 新增：稀缺谱系/相似基因群体在环境压力下的有利适应性变异增强器。
    /// 当一定范围内（65m）与本个体基因相同或高度相似的同类数量降低（< 15）且处于环境/生理压力下时，
    /// 显著提高定向变异出有利适应基因（耐温、免疫、储能、修复等）的概率，增强濒危谱系演化韧性。
    /// </summary>
    public static class AdaptiveMutationPressure
    {
        private const int ScarcityThreshold = 15;
        private const float IndexRefreshInterval = 1.0f;
        // ★ 优化：按突变周期缓存谱系计数与量化基因指纹哈希表，将每实体相似同类查询从 O(K·G²) 降至 O(1)。
        private static readonly Dictionary<string, int> FounderCounts = new(128, StringComparer.Ordinal);
        private static readonly Dictionary<uint, int> FingerprintCounts = new(256);
        private static float _lastIndexTime = -999f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache()
        {
            FounderCounts.Clear();
            FingerprintCounts.Clear();
            _lastIndexTime = -999f;
        }

        public static void Apply(DarwinEntity entity, GeneMutationSettings settings)
        {
            if (entity == null || entity.Genes == null || settings == null) return;
            var genes = entity.Genes;

            settings.AdaptationGeneId = genes.EnvironmentGeneId;
            settings.AdaptationMutationChance = genes.EnvironmentMutationChance;
            settings.AdaptationTargetValue = genes.EnvironmentAdaptationTarget;

            // 1) O(1) 查表统计同谱系或高度相似基因指纹的存活同类数量
            int similarCount = CountSimilarFast(entity);
            if (similarCount >= ScarcityThreshold) return;

            float scarcity = Mathf.Clamp01(1f - similarCount / (float)ScarcityThreshold); // 越稀缺越接近 1.0

            // 2) 评估综合环境与生存压力（温度/溺水压力、患病压力、饥饿/受伤压力）
            var hazard = OptionalComponent.Read<EntityEnvironmentHazard>(entity);
            float envStress = hazard != null ? Mathf.Clamp01(hazard.StressLevel) : 0f;

            var disease = EntityDiseaseHost.Read(genes);
            bool diseased = disease != null && disease.IsDiseased;

            var stats = entity.GetComponent<EntityStats>();
            float lowHpStress = (stats != null && stats.TryGet("health", out float hp) && hp < 60f) ? (60f - hp) / 60f : 0f;
            float lowNutStress = (stats != null && stats.TryGet("nutrient", out float nut) && nut < 5f) ? (5f - nut) / 5f : 0f;

            float totalStress = Mathf.Clamp01(Mathf.Max(envStress, Mathf.Max(diseased ? 0.75f : 0f, Mathf.Max(lowHpStress, lowNutStress))));
            // 即使当前压力较轻，极度稀缺谱系（<= 5 只）也获得基础适应性演化激励
            float effectiveStress = Mathf.Max(totalStress, similarCount <= 5 ? 0.35f : 0.15f);

            // 3) 若当前尚未定向到具体环境基因，则根据所受压力选择最有利的适应目标基因
            if (string.IsNullOrEmpty(settings.AdaptationGeneId))
            {
                if (diseased && GeneDatabase.Get("gene_immune") != null)
                {
                    settings.AdaptationGeneId = "gene_immune";
                    settings.AdaptationTargetValue = 75f;
                }
                else if (lowNutStress >= lowHpStress && lowNutStress > 0.2f && GeneDatabase.Get("gene_storage") != null)
                {
                    settings.AdaptationGeneId = "gene_storage";
                    settings.AdaptationTargetValue = 80f;
                }
                else if (lowHpStress > 0.2f && GeneDatabase.Get("gene_repair") != null)
                {
                    settings.AdaptationGeneId = "gene_repair";
                    settings.AdaptationTargetValue = 75f;
                }
                else if (GeneDatabase.Get("gene_environment") != null)
                {
                    settings.AdaptationGeneId = "gene_environment";
                    settings.AdaptationTargetValue = 50f;
                }
            }

            // 4) 按稀缺度 × 压力大幅提升有利基因定向变异概率（最高至 0.85）
            float boostedChance = Mathf.Clamp(settings.AdaptationMutationChance + scarcity * effectiveStress * 0.65f, 0f, 0.85f);
            settings.AdaptationMutationChance = boostedChance;
        }

        private static void EnsureIndexFresh()
        {
            float now = Time.unscaledTime;
            if (now - _lastIndexTime < IndexRefreshInterval && FingerprintCounts.Count > 0)
                return;
            _lastIndexTime = now;
            FounderCounts.Clear();
            FingerprintCounts.Clear();

            foreach (var e in EntityRegistry.All)
            {
                if (e == null || !EcologyQueries.Alive(e)) continue;

                string founder = e.FounderEntityHexId;
                if (!string.IsNullOrEmpty(founder))
                {
                    FounderCounts.TryGetValue(founder, out int fc);
                    FounderCounts[founder] = fc + 1;
                }

                var genes = e.Genes?.Genome?.Genes;
                if (genes != null && genes.Count > 0)
                {
                    uint fp = ComputeGenomeFingerprint(genes);
                    FingerprintCounts.TryGetValue(fp, out int pc);
                    FingerprintCounts[fp] = pc + 1;
                }
            }
        }

        private static int CountSimilarFast(DarwinEntity self)
        {
            var myGenes = self.Genes?.Genome?.Genes;
            if (myGenes == null || myGenes.Count == 0) return ScarcityThreshold;
            EnsureIndexFresh();

            int founderCount = 0;
            string myFounder = self.FounderEntityHexId;
            if (!string.IsNullOrEmpty(myFounder))
                FounderCounts.TryGetValue(myFounder, out founderCount);

            uint fp = ComputeGenomeFingerprint(myGenes);
            FingerprintCounts.TryGetValue(fp, out int fpCount);

            // 扣除自身 1 只
            return Mathf.Max(0, Mathf.Max(founderCount, fpCount) - 1);
        }

        // ★ 新增：顺序无关的 32 位量化基因指纹（每基因按 20 单位分桶），O(G) 无 GC 计算相似基因群桶键。
        private static uint ComputeGenomeFingerprint(List<GeneInstance> genes)
        {
            uint sum = 0u;
            uint xor = 2166136261u;
            int enabledCount = 0;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                if (g == null || !g.Enabled || string.IsNullOrEmpty(g.DefinitionId)) continue;
                enabledCount++;
                uint h = (uint)g.DefinitionId.GetHashCode();
                uint bucket = (uint)Mathf.Clamp(Mathf.RoundToInt(g.Value * 0.05f), 0, 8);
                uint mix = (h ^ (bucket * 2654435761u)) * 0x85ebca6bu;
                mix ^= mix >> 13;
                sum += mix;
                xor ^= mix;
            }
            return sum ^ (xor * 16777619u) ^ (uint)(enabledCount * 73856093);
        }
    }
}
