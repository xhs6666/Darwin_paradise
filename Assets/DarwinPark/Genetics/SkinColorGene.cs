using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：多值肤色基因辅助逻辑。
    /// 每个表达部件对应 3 个基因值（R/G/B，范围 0~100），基因值数量由实体部件数量决定；
    /// 默认显示与同步头部的红色基因值，其余部件及 G/B 通道在 UI 双击后展开显示。
    /// </summary>
    public static class SkinColorGene
    {
        public const string DefaultHeadSlotId = "head";

        public static bool IsMultiPartColor(GeneDefinition definition)
            => definition != null && definition.IsMultiPartColor;

        public static bool IsMultiPartColor(string definitionId)
        {
            if (string.IsNullOrEmpty(definitionId)) return false;
            var catalog = CompiledGeneCatalog.Current;
            if (catalog != null && catalog.TryGetEntry(definitionId, out var entry))
                return entry.Definition != null && entry.Definition.IsMultiPartColor;
            return GeneDatabase.Get(definitionId)?.IsMultiPartColor == true;
        }

        public static bool TryGetPartColor(GeneInstance gene, string slotId, out Color color)
        {
            color = Color.white;
            if (gene?.PartColorValues == null || string.IsNullOrEmpty(slotId)) return false;
            var list = gene.PartColorValues;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].slotId, slotId, StringComparison.Ordinal))
                {
                    color = new Color(
                        Mathf.Clamp01(list[i].r / 100f),
                        Mathf.Clamp01(list[i].g / 100f),
                        Mathf.Clamp01(list[i].b / 100f),
                        1f);
                    return true;
                }
            }
            return false;
        }

        public static float GetHeadRedValue(GeneInstance gene)
        {
            if (gene?.PartColorValues != null)
            {
                for (int i = 0; i < gene.PartColorValues.Count; i++)
                {
                    if (string.Equals(gene.PartColorValues[i].slotId, DefaultHeadSlotId, StringComparison.Ordinal))
                        return gene.PartColorValues[i].r;
                }
                if (gene.PartColorValues.Count > 0)
                    return gene.PartColorValues[0].r;
            }
            return gene?.Value ?? 50f;
        }

        public static void SyncHeadRedFromValue(GeneInstance gene)
        {
            if (gene?.PartColorValues == null) return;
            float clamped = Mathf.Clamp(gene.Value, 0f, 100f);
            for (int i = 0; i < gene.PartColorValues.Count; i++)
            {
                if (string.Equals(gene.PartColorValues[i].slotId, DefaultHeadSlotId, StringComparison.Ordinal))
                {
                    var item = gene.PartColorValues[i];
                    item.r = clamped;
                    gene.PartColorValues[i] = item;
                    return;
                }
            }
        }

        public static bool SetChannel(GeneInstance gene, string slotId, int channel, float value)
        {
            if (gene == null || string.IsNullOrEmpty(slotId) || channel < 0 || channel > 2) return false;
            if (gene.PartColorValues == null) gene.PartColorValues = new List<PartColorChannelValues>();
            float clamped = Mathf.Clamp(value, 0f, 100f);
            for (int i = 0; i < gene.PartColorValues.Count; i++)
            {
                if (!string.Equals(gene.PartColorValues[i].slotId, slotId, StringComparison.Ordinal)) continue;
                var item = gene.PartColorValues[i];
                if (channel == 0) item.r = clamped;
                else if (channel == 1) item.g = clamped;
                else item.b = clamped;
                gene.PartColorValues[i] = item;
                if (channel == 0 && string.Equals(slotId, DefaultHeadSlotId, StringComparison.Ordinal))
                    gene.Value = clamped;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 确保肤色基因的多值列表与当前表达出的部件列表一一对应（每部件 3 个 RGB 值）。
        /// </summary>
        public static void SyncWithSlots(GeneInstance gene, IReadOnlyList<string> activeSlotIds, IReadOnlyDictionary<string, string> slotPartIds, bool randomizeNew)
        {
            if (gene == null || activeSlotIds == null) return;
            var rng = default(DeterministicRng);
            SyncWithSlotsInternal(gene, activeSlotIds, slotPartIds, randomizeNew, false, ref rng);
        }

        private static void SyncWithSlotsInternal(
            GeneInstance gene,
            IReadOnlyList<string> activeSlotIds,
            IReadOnlyDictionary<string, string> slotPartIds,
            bool randomizeNew,
            bool useDeterministicRng,
            ref DeterministicRng rng)
        {
            if (gene == null || activeSlotIds == null) return;
            if (gene.PartColorValues == null) gene.PartColorValues = new List<PartColorChannelValues>();

            var existing = new Dictionary<string, PartColorChannelValues>(StringComparer.Ordinal);
            for (int i = 0; i < gene.PartColorValues.Count; i++)
            {
                var item = gene.PartColorValues[i];
                if (!string.IsNullOrEmpty(item.slotId) && !existing.ContainsKey(item.slotId))
                    existing[item.slotId] = item;
            }

            var updated = new List<PartColorChannelValues>(activeSlotIds.Count);
            for (int i = 0; i < activeSlotIds.Count; i++)
            {
                string slotId = activeSlotIds[i];
                if (existing.TryGetValue(slotId, out var current))
                {
                    updated.Add(current);
                    continue;
                }

                float r, g, b;
                if (randomizeNew)
                {
                    // ★ 修复：并行突变工作线程使用 DeterministicRng，禁止在子线程调用 UnityEngine.Random.Range 引发 AggregateException。
                    if (useDeterministicRng)
                    {
                        r = rng.Range(10f, 95f);
                        g = rng.Range(10f, 95f);
                        b = rng.Range(10f, 95f);
                    }
                    else
                    {
                        r = UnityEngine.Random.Range(10f, 95f);
                        g = UnityEngine.Random.Range(10f, 95f);
                        b = UnityEngine.Random.Range(10f, 95f);
                    }
                }
                else
                {
                    Color baseColor = Color.white;
                    if (slotPartIds != null && slotPartIds.TryGetValue(slotId, out string partId))
                        baseColor = MorphologyRegistry.Part(partId).ParsedColor;
                    r = Mathf.Clamp(baseColor.r * 100f, 0f, 100f);
                    g = Mathf.Clamp(baseColor.g * 100f, 0f, 100f);
                    b = Mathf.Clamp(baseColor.b * 100f, 0f, 100f);
                    if (string.Equals(slotId, DefaultHeadSlotId, StringComparison.Ordinal))
                        r = Mathf.Clamp(gene.Value, 0f, 100f);
                }

                updated.Add(new PartColorChannelValues { slotId = slotId, r = r, g = g, b = b });
            }

            gene.PartColorValues.Clear();
            gene.PartColorValues.AddRange(updated);
            gene.Value = GetHeadRedValue(gene);
        }

        public static void InitializeForGenome(GeneInstance gene, Genome genome, bool randomizeColors)
        {
            var rng = default(DeterministicRng);
            InitializeForGenomeInternal(gene, genome, randomizeColors, false, ref rng);
        }

        // ★ 新增：多线程确定性肤色初始化重载，供 Parallel.For 突变管线安全调用。
        public static void InitializeForGenome(GeneInstance gene, Genome genome, bool randomizeColors, ref DeterministicRng rng)
        {
            InitializeForGenomeInternal(gene, genome, randomizeColors, true, ref rng);
        }

        private static void InitializeForGenomeInternal(GeneInstance gene, Genome genome, bool randomizeColors, bool useDeterministicRng, ref DeterministicRng rng)
        {
            if (gene == null || genome == null) return;
            var evaluation = GeneValueResolver.Resolve(genome);
            var parts = MorphologyExpression.ResolveThreadSafe(genome, evaluation);
            var slots = new List<string>(parts.Count);
            var partMap = new Dictionary<string, string>(parts.Count, StringComparer.Ordinal);
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (string.IsNullOrEmpty(p.slotId)) continue;
                var def = MorphologyRegistry.Part(p.partId);
                if (def != null && def.hidden) continue;
                slots.Add(p.slotId);
                partMap[p.slotId] = p.partId;
            }
            SyncWithSlotsInternal(gene, slots, partMap, randomizeColors, useDeterministicRng, ref rng);
        }

        public static void MutateRandomChannel(GeneInstance gene, float maxDelta)
        {
            if (gene?.PartColorValues == null || gene.PartColorValues.Count == 0) return;
            int idx = UnityEngine.Random.Range(0, gene.PartColorValues.Count);
            int channel = UnityEngine.Random.Range(0, 3);
            float delta = UnityEngine.Random.Range(-maxDelta, maxDelta);
            var item = gene.PartColorValues[idx];
            if (channel == 0) item.r = Mathf.Clamp(item.r + delta, 0f, 100f);
            else if (channel == 1) item.g = Mathf.Clamp(item.g + delta, 0f, 100f);
            else item.b = Mathf.Clamp(item.b + delta, 0f, 100f);
            gene.PartColorValues[idx] = item;
            gene.Value = GetHeadRedValue(gene);
        }

        public static void MutateRandomChannel(GeneInstance gene, float maxDelta, ref DeterministicRng rng)
        {
            if (gene?.PartColorValues == null || gene.PartColorValues.Count == 0) return;
            int idx = rng.Range(0, gene.PartColorValues.Count);
            int channel = rng.Range(0, 3);
            float delta = rng.Range(-maxDelta, maxDelta);
            var item = gene.PartColorValues[idx];
            if (channel == 0) item.r = Mathf.Clamp(item.r + delta, 0f, 100f);
            else if (channel == 1) item.g = Mathf.Clamp(item.g + delta, 0f, 100f);
            else item.b = Mathf.Clamp(item.b + delta, 0f, 100f);
            gene.PartColorValues[idx] = item;
            gene.Value = GetHeadRedValue(gene);
        }
    }
}
