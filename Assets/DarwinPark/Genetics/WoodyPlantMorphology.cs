using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：木本植物（树木/灌木）程序化形态适配器。
    /// 根据 gene_woody_trunk 状态（shrub 灌木 / conifer 针叶乔木 / broadleaf 阔叶乔木）、
    /// 树干高度/半径、树冠半径及果实基因，装配由「木质主干 + 枝干 + 树冠层 + 可选果实」组成的树木外观。
    /// </summary>
    public static class WoodyPlantMorphology
    {
        public static bool IsWoodyPlant(HashSet<string> activeGenes)
            => activeGenes != null && activeGenes.Contains("gene_woody_trunk");

        public static void Apply(
            List<ExpressedPart> parts,
            GenomeEvaluation evaluation,
            GeneInstance activeSkinColorGene)
        {
            if (parts == null || parts.Count == 0 || evaluation == null) return;

            ExpressedPart bodyPart = null;
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                var p = parts[i];
                if (p.slotId == "body") bodyPart = p;
                else if (p.slotId == "leaf_left" || p.slotId == "leaf_right" || p.slotId.StartsWith("herb_blade_")
                    || p.slotId == "storage" || p.slotId == "cover" || p.slotId == "exchange")
                    parts.RemoveAt(i);
            }
            if (bodyPart == null) return;

            string woodyState = "broadleaf";
            bool hasFruit = false;
            bool denseCrown = false;
            foreach (var g in evaluation.Genes)
            {
                if (!g.IsActive || g.Definition == null) continue;
                if (g.Definition.Id == "gene_woody_trunk" && g.State != null)
                    woodyState = g.State.StateId;
                else if (g.Definition.Id == "gene_fruit_seed" && g.State?.StateId == "fleshy_fruit")
                    hasFruit = true;
                else if (g.Definition.Id == "gene_canopy_branching" && g.State?.StateId == "dense_crown")
                    denseCrown = true;
            }

            evaluation.Attributes.TryGetValue("trunkHeight", out float trunkH);
            evaluation.Attributes.TryGetValue("trunkRadius", out float trunkR);
            evaluation.Attributes.TryGetValue("canopyRadius", out float canopyR);
            evaluation.Attributes.TryGetValue("absorbEfficiency", out float absorbEff);

            trunkH = Mathf.Clamp(trunkH > 0.1f ? trunkH : 1.9f, 0.7f, 4.2f);
            trunkR = Mathf.Clamp(trunkR > 0.05f ? trunkR : 0.28f, 0.14f, 0.65f);
            canopyR = Mathf.Clamp(canopyR > 0.2f ? canopyR : 1.35f, 0.7f, 2.8f);
            if (denseCrown) canopyR = Mathf.Min(3.0f, canopyR * 1.18f);

            float effT = Mathf.Clamp01(absorbEff / 15f);
            Color barkColor = new Color(0.36f, 0.25f, 0.15f, 1f);
            if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, "body", out Color customBark))
                barkColor = customBark;

            // 1) 主干（优先使用根基外扩的 woody_trunk_tapered，兼容旧库回退 tree_trunk_basic）
            string trunkPartId = MorphologyRegistry.TryPart("woody_trunk_tapered", out _)
                ? "woody_trunk_tapered"
                : (MorphologyRegistry.TryPart("tree_trunk_basic", out _) ? "tree_trunk_basic" : bodyPart.partId);
            bodyPart.partId = trunkPartId;

            // ★ 修复（草本与树木区分）：确保木本主干显著高于草本（灌木 >= 0.95m、乔木 >= 1.55m）并呈现深褐木质色，一眼可辨草木差异。
            float visualTrunkH = woodyState == "shrub" ? Mathf.Clamp(trunkH * 0.60f, 0.95f, 1.45f) : Mathf.Max(1.55f, trunkH * 0.88f);
            float visualTrunkW = trunkR * (woodyState == "shrub" ? 0.85f : 1.25f);
            bodyPart.scale = new Vector3(visualTrunkW, visualTrunkH, visualTrunkW);
            bodyPart.position = new Vector3(0f, visualTrunkH * 0.5f - 0.56f, 0f);
            bodyPart.color = barkColor;

            float crownBaseY = bodyPart.position.y + visualTrunkH * 0.46f;

            if (woodyState == "conifer")
            {
                // 针叶乔木：3 层递减圆锥树冠，深松针绿
                Color needleBase = Color.Lerp(new Color(0.16f, 0.42f, 0.23f, 1f), new Color(0.08f, 0.28f, 0.16f, 1f), effT);
                string[] slots = { "leaf_left", "leaf_right", "tree_cone_top" };
                for (int i = 0; i < 3; i++)
                {
                    float frac = i / 2f;
                    float layerR = canopyR * Mathf.Lerp(1.05f, 0.48f, frac);
                    float layerH = canopyR * Mathf.Lerp(0.88f, 0.72f, frac);
                    float y = crownBaseY + i * (layerH * 0.48f);
                    Color col = Color.Lerp(needleBase, new Color(0.22f, 0.52f, 0.28f, 1f), frac * 0.35f);
                    if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, slots[i], out Color c)) col = c;

                    parts.Add(new ExpressedPart
                    {
                        slotId = slots[i],
                        partId = MorphologyRegistry.TryPart("woody_pine_tier", out _) ? "woody_pine_tier" : "canopy_cone_basic",
                        position = new Vector3(0f, y, 0f),
                        rotation = Quaternion.Euler(0f, i * 40f, 0f),
                        scale = new Vector3(layerR, layerH, layerR),
                        color = col
                    });
                }
            }
            else if (woodyState == "shrub")
            {
                // 灌木：低矮宽阔的 4 团叶簇
                Color bushBase = Color.Lerp(new Color(0.32f, 0.62f, 0.24f, 1f), new Color(0.18f, 0.46f, 0.18f, 1f), effT);
                string[] slots = { "leaf_left", "leaf_right", "tree_bush_3", "tree_bush_4" };
                Vector3[] offsets =
                {
                    new(-0.34f, 0.08f, 0.12f),
                    new(0.34f, 0.06f, -0.10f),
                    new(0.02f, 0.12f, 0.34f),
                    new(0.0f, 0.28f, -0.04f)
                };
                for (int i = 0; i < slots.Length; i++)
                {
                    float s = canopyR * (i == 3 ? 0.72f : 0.64f);
                    Color col = Color.Lerp(bushBase, new Color(0.45f, 0.74f, 0.28f, 1f), i * 0.1f);
                    if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, slots[i], out Color c)) col = c;

                    parts.Add(new ExpressedPart
                    {
                        slotId = slots[i],
                        partId = MorphologyRegistry.TryPart("shrub_leafy_mound", out _) ? "shrub_leafy_mound" : "canopy_cluster_basic",
                        position = new Vector3(0f, crownBaseY, 0f) + offsets[i] * canopyR,
                        rotation = Quaternion.Euler(0f, i * 72f, 0f),
                        scale = new Vector3(s, s * 0.76f, s),
                        color = col
                    });
                }
            }
            else
            {
                // 阔叶乔木：主冠 + 3 团侧冠 + 2 根斜生枝干
                Color foliageBase = Color.Lerp(new Color(0.26f, 0.60f, 0.22f, 1f), new Color(0.13f, 0.42f, 0.16f, 1f), effT);
                // 2 根侧枝
                for (int b = 0; b < 2; b++)
                {
                    float sign = b == 0 ? -1f : 1f;
                    parts.Add(new ExpressedPart
                    {
                        slotId = b == 0 ? "tree_branch_left" : "tree_branch_right",
                        partId = trunkPartId,
                        position = new Vector3(sign * visualTrunkW * 0.85f, crownBaseY - 0.12f, 0f),
                        rotation = Quaternion.Euler(0f, b * 180f, sign * -36f),
                        scale = new Vector3(visualTrunkW * 0.48f, visualTrunkH * 0.42f, visualTrunkW * 0.48f),
                        color = barkColor
                    });
                }

                string[] slots = { "leaf_left", "leaf_right", "tree_crown_front", "tree_crown_top" };
                Vector3[] offsets =
                {
                    new(-0.42f, 0.14f, 0.14f),
                    new(0.42f, 0.16f, -0.12f),
                    new(0.04f, 0.12f, 0.40f),
                    new(0.0f, 0.44f, 0.0f)
                };
                for (int i = 0; i < slots.Length; i++)
                {
                    float s = canopyR * (i == 3 ? 0.92f : 0.74f);
                    Color col = Color.Lerp(foliageBase, new Color(0.42f, 0.72f, 0.28f, 1f), i * 0.12f);
                    if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, slots[i], out Color c)) col = c;

                    parts.Add(new ExpressedPart
                    {
                        slotId = slots[i],
                        partId = MorphologyRegistry.TryPart("woody_canopy_cluster", out _) ? "woody_canopy_cluster" : "canopy_cluster_basic",
                        position = new Vector3(0f, crownBaseY, 0f) + offsets[i] * canopyR,
                        rotation = Quaternion.Euler(i * 15f, i * 85f, 0f),
                        scale = new Vector3(s, s * 0.78f, s),
                        color = col
                    });
                }
            }

            // 3) 若表达肉质果实，在树冠外缘挂 4 颗鲜橙红色带蒂浆果（辨识度与视频对齐）
            if (hasFruit)
            {
                Color fruitCol = new Color(0.96f, 0.34f, 0.16f, 1f);
                string fruitPartId = MorphologyRegistry.TryPart("fruit_berry_pendant", out _) ? "fruit_berry_pendant" : "body_basic";
                for (int f = 0; f < 4; f++)
                {
                    float ang = (f * 90f + 22f) * Mathf.Deg2Rad;
                    float yOff = (f & 1) == 0 ? 0.04f : 0.22f;
                    Vector3 fPos = new Vector3(Mathf.Cos(ang) * canopyR * 0.54f, crownBaseY + yOff, Mathf.Sin(ang) * canopyR * 0.54f);
                    parts.Add(new ExpressedPart
                    {
                        slotId = "tree_fruit_" + (f + 1),
                        partId = fruitPartId,
                        position = fPos,
                        rotation = Quaternion.identity,
                        scale = Vector3.one * Mathf.Clamp(canopyR * 0.20f, 0.18f, 0.36f),
                        color = fruitCol
                    });
                }
            }
        }
    }
}
