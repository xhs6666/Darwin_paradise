using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：纯自养固着生物（无异养且无自主行动）草本植物形态适配器。
    /// 将原本的球体+双侧圆片重构为「纤细草茎 + 双层 6 片弧形叶簇」的草本植物样式，
    /// 保留 body / leaf_left / leaf_right 槽位 ID 以兼容既有回归测试与多值肤色基因。
    /// </summary>
    public static class HerbaceousPlantMorphology
    {
        private static readonly string[] BladeSlotIds =
        {
            "leaf_left",
            "leaf_right",
            "herb_blade_3",
            "herb_blade_4",
            "herb_blade_5",
            "herb_blade_6"
        };

        public static bool IsSessileAutotroph(HashSet<string> activeGenes)
        {
            if (activeGenes == null) return false;
            bool hasAutotrophy = activeGenes.Contains("gene_photosynthesis")
                || activeGenes.Contains("gene_mineral_autotrophy")
                || activeGenes.Contains("gene_aquatic_autotrophy");
            return hasAutotrophy
                && !activeGenes.Contains("gene_heterotrophy")
                && !activeGenes.Contains("gene_locomotion");
        }

        public static void Apply(
            List<ExpressedPart> parts,
            GenomeEvaluation evaluation,
            GeneInstance activeSkinColorGene)
        {
            if (parts == null || parts.Count == 0) return;

            ExpressedPart bodyPart = null;
            Color leafBaseColor = new Color(0.32f, 0.72f, 0.25f, 1f);
            float leafScaleMult = 1f;

            for (int i = parts.Count - 1; i >= 0; i--)
            {
                var p = parts[i];
                if (p.slotId == "body")
                {
                    bodyPart = p;
                }
                else if (p.slotId == "leaf_left" || p.slotId == "leaf_right")
                {
                    leafBaseColor = p.color;
                    leafScaleMult = Mathf.Clamp(p.scale.x / 0.76f, 0.75f, 1.45f);
                    parts.RemoveAt(i);
                }
            }

            if (bodyPart == null) return;

            // 1) 主干改为纤细锥形草茎（herb_stem_basic）
            if (MorphologyRegistry.TryPart("herb_stem_basic", out _))
            {
                bodyPart.partId = "herb_stem_basic";
            }
            float stemHeight = Mathf.Clamp(0.52f * Mathf.Lerp(0.85f, 1.25f, leafScaleMult - 0.75f), 0.42f, 0.78f);
            bodyPart.scale = new Vector3(0.18f, stemHeight, 0.18f);
            bodyPart.position = new Vector3(0f, stemHeight * 0.5f - 0.42f, 0f);

            // 若无肤色基因覆盖，则按吸收效率给出自然草本茎色
            if (activeSkinColorGene == null || !SkinColorGene.TryGetPartColor(activeSkinColorGene, "body", out _))
            {
                float eff = 0f;
                evaluation?.Attributes?.TryGetValue("absorbEfficiency", out eff);
                float t = Mathf.Clamp01(eff / 15f);
                bodyPart.color = Color.Lerp(new Color(0.32f, 0.58f, 0.24f, 1f), new Color(0.16f, 0.44f, 0.15f, 1f), t);
            }

            // 2) 在草茎基部与中上部生出双层 6 片弧形草叶（下层 3 片舒展、上层 3 片挺立嫩叶）
            Vector3 crownBase = new Vector3(0f, bodyPart.position.y - stemHeight * 0.18f, 0f);
            Vector3 upperBase = new Vector3(0f, bodyPart.position.y + stemHeight * 0.22f, 0f);

            for (int i = 0; i < BladeSlotIds.Length; i++)
            {
                bool upper = i >= 3;
                float yaw = (upper ? 60f : 0f) + (i % 3) * 120f;
                float pitch = upper ? 16f : 36f;
                Vector3 baseScale = upper
                    ? new Vector3(0.26f, 0.24f, 0.72f) * leafScaleMult
                    : new Vector3(0.34f, 0.28f, 0.90f) * leafScaleMult;

                Color bladeColor = upper
                    ? Color.Lerp(leafBaseColor, new Color(0.56f, 0.88f, 0.34f, 1f), 0.28f)
                    : leafBaseColor;

                string slotId = BladeSlotIds[i];
                if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, slotId, out Color custom))
                    bladeColor = custom;

                parts.Add(new ExpressedPart
                {
                    slotId = slotId,
                    partId = "leaf_basic",
                    position = upper ? upperBase : crownBase,
                    rotation = Quaternion.Euler(pitch, yaw, 0f),
                    scale = baseScale,
                    color = bladeColor
                });
            }
        }
    }
}
