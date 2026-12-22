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
                // ★ 修复（草本与树木区分）：移除覆盖草茎的球状动物储粮/外壳部件，避免草本呈现米色大球而与乔木混淆。
                else if (p.slotId == "storage" || p.slotId == "cover" || p.slotId == "exchange")
                {
                    parts.RemoveAt(i);
                }
            }

            if (bodyPart == null) return;

            // 1) 优先装配丰茂草丛基簇（herb_grass_clump），底部齐平 y=0 稳固扎根；兼容旧库回退 herb_stem_basic
            bool hasGrassClump = MorphologyRegistry.TryPart("herb_grass_clump", out _);
            if (hasGrassClump)
            {
                bodyPart.partId = "herb_grass_clump";
                float clumpH = Mathf.Clamp(0.98f * leafScaleMult, 0.78f, 1.48f);
                float clumpW = Mathf.Clamp(0.92f * leafScaleMult, 0.72f, 1.40f);
                bodyPart.scale = new Vector3(clumpW, clumpH, clumpW);
                // ★ 修复（植物悬浮）：基础碰撞体半径为 0.50m，草丛网格底面须落在 y=-0.54 处才能彻底扎根地表、杜绝坡顶悬空。
                bodyPart.position = new Vector3(0f, -0.54f, 0f);
            }
            else if (MorphologyRegistry.TryPart("herb_stem_basic", out _))
            {
                bodyPart.partId = "herb_stem_basic";
                float stemHeight = Mathf.Clamp(0.52f * Mathf.Lerp(0.85f, 1.25f, leafScaleMult - 0.75f), 0.42f, 0.78f);
                bodyPart.scale = new Vector3(0.18f, stemHeight, 0.18f);
                bodyPart.position = new Vector3(0f, stemHeight * 0.5f - 0.42f, 0f);
            }

            // 若无肤色基因覆盖，则按吸收效率给出自然鲜嫩草色
            float absorbEff = 0f;
            evaluation?.Attributes?.TryGetValue("absorbEfficiency", out absorbEff);
            if (activeSkinColorGene == null || !SkinColorGene.TryGetPartColor(activeSkinColorGene, "body", out _))
            {
                float t = Mathf.Clamp01(absorbEff / 15f);
                bodyPart.color = Color.Lerp(new Color(0.36f, 0.72f, 0.26f, 1f), new Color(0.18f, 0.52f, 0.18f, 1f), t);
            }

            // 2) 若启用了丰茂草丛，用 2 簇错角外层叶簇 + 可选野花花簇替代 6 片细碎单叶（面数更省、草地更丰茂）
            if (hasGrassClump)
            {
                Color outerCol = leafBaseColor;
                if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, "leaf_left", out Color cLeft))
                    outerCol = cLeft;
                Color innerCol = Color.Lerp(leafBaseColor, new Color(0.58f, 0.88f, 0.34f, 1f), 0.28f);
                if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, "leaf_right", out Color cRight))
                    innerCol = cRight;

                parts.Add(new ExpressedPart
                {
                    slotId = "leaf_left",
                    partId = "herb_grass_clump",
                    position = new Vector3(0.06f, -0.54f, 0.04f),
                    rotation = Quaternion.Euler(0f, 48f, 0f),
                    scale = bodyPart.scale * 0.88f,
                    color = outerCol
                });
                parts.Add(new ExpressedPart
                {
                    slotId = "leaf_right",
                    partId = "herb_grass_clump",
                    position = new Vector3(-0.05f, -0.54f, -0.05f),
                    rotation = Quaternion.Euler(0f, 132f, 0f),
                    scale = new Vector3(bodyPart.scale.x * 0.78f, bodyPart.scale.y * 1.08f, bodyPart.scale.z * 0.78f),
                    color = innerCol
                });

                // 具备繁殖/授粉潜力或较高光合效率的草本开出明快野花花簇
                if (MorphologyRegistry.TryPart("herb_wildflower_tuft", out var flowerDef) && absorbEff >= 3.5f)
                {
                    Color bloomCol = flowerDef.ParsedColor;
                    if (absorbEff >= 9f) bloomCol = new Color(0.98f, 0.58f, 0.68f, 1f); // 暖粉野花
                    else if (absorbEff >= 6f) bloomCol = new Color(0.98f, 0.96f, 0.84f, 1f); // 乳白雏菊
                    parts.Add(new ExpressedPart
                    {
                        slotId = "herb_flower_top",
                        partId = "herb_wildflower_tuft",
                        position = new Vector3(0f, -0.52f, 0f),
                        rotation = Quaternion.Euler(0f, (absorbEff * 53f) % 360f, 0f),
                        scale = Vector3.one * Mathf.Clamp(0.55f * leafScaleMult, 0.42f, 0.85f),
                        color = bloomCol
                    });
                }
                return;
            }

            // 兼容回退：原始 6 片弧形叶簇
            float fallbackStemH = bodyPart.scale.y;
            Vector3 crownBase = new Vector3(0f, bodyPart.position.y - fallbackStemH * 0.18f, 0f);
            Vector3 upperBase = new Vector3(0f, bodyPart.position.y + fallbackStemH * 0.22f, 0f);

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
