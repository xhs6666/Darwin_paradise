using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增（基因—部件—营养一体化重构 Phase A）：
    /// 事件驱动器官机能烘焙器。将基因评估结果与实际表达的物理部件列表（<= 24 槽）一次性烘焙为 64B BakedOrganProfile，
    /// 实现「无器官无机能」的原生一体化耦合，且运行期热循环零部件遍历、零 GC。
    /// </summary>
    public static class OrganProfileBaker
    {
        public static BakedOrganProfile Bake(GenomeEvaluation evaluation, IReadOnlyList<ExpressedPart> parts, ushort revision)
        {
            var profile = new BakedOrganProfile
            {
                StorageVolume = 0.35f,
                FoliageArea = 1.0f,
                ArmorFactor = 0f,
                FruitHarvestMult = 1.0f,
                BitePierceMult = 1.0f,
                LocomotionThrust = 1.0f,
                SpecialYield = new Vector4(0.15f, 0.25f, 0.15f, 0.20f),
                PartCapabilityMask = OrganCapabilities.None,
                PlantClass = 0,
                RequiredNutrientMask = NutrientGateFlags.None,
                Revision = revision
            };

            if (evaluation == null) return profile;

            bool isMicrobe = false, isWoody = false, isAutotroph = false, isHeterotroph = false, hasFleshyFruit = false;
            bool hasBarkArmor = false, hasImmune = false, hasBoom = false, isHunt = false, hasMineralAuto = false;

            var evalGenes = evaluation.Genes;
            for (int i = 0; i < evalGenes.Count; i++)
            {
                var g = evalGenes[i];
                if (!g.IsActive || g.Definition == null) continue;
                string id = g.Definition.Id;
                if (id == "gene_microorganism") isMicrobe = true;
                else if (id == "gene_woody_trunk") isWoody = true;
                else if (id == "gene_photosynthesis" || id == "gene_aquatic_autotrophy") isAutotroph = true;
                else if (id == "gene_mineral_autotrophy") { isAutotroph = true; hasMineralAuto = true; }
                else if (id == "gene_heterotrophy") isHeterotroph = true;
                else if (id == "gene_fruit_seed" && g.State?.StateId == "fleshy_fruit") hasFleshyFruit = true;
                else if (id == "gene_bark_armor") hasBarkArmor = true;
                else if (id == "gene_immune" || id == "gene_cytokine_burst" || id == "gene_antibody_inheritance") hasImmune = true;
                else if (id == "gene_boom_breeding") hasBoom = true;
                else if (id == "gene_feeding_preference" && g.State?.StateId == "hunt") isHunt = true;
            }

            if (isMicrobe) profile.PlantClass = 3;
            else if (isWoody) profile.PlantClass = 2;
            else if (isAutotroph && !isHeterotroph) profile.PlantClass = 1;
            else profile.PlantClass = 0;

            // 高阶基因特殊营养门控位掩码
            byte reqMask = 0;
            if (hasBoom) reqMask |= NutrientGateFlags.LowFruit;
            if (isHunt) reqMask |= NutrientGateFlags.LowProtein;
            if (hasBarkArmor || isWoody) reqMask |= NutrientGateFlags.LowMineral;
            if (hasImmune) reqMask |= NutrientGateFlags.LowPhyto;
            profile.RequiredNutrientMask = reqMask;

            // 按实际物理部件几何尺寸烘焙各项机能（容积 / 受光面积 / 护甲 / 采果 / 破甲 / 推力）
            float storageVol = 0f;
            float foliageArea = 0f;
            float armorSum = 0f;
            float thrustSum = 0f;
            int limbCount = 0;
            ulong capMask = 0UL;

            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts[i];
                    if (p == null || string.IsNullOrEmpty(p.partId)) continue;
                    Vector3 sc = p.scale;
                    float vol = Mathf.Max(0.001f, sc.x * sc.y * sc.z);
                    float area = Mathf.Max(0.01f, sc.x * sc.z + sc.x * sc.y * 0.5f);

                    switch (p.partId)
                    {
                        case "storage_basic":
                            capMask |= OrganCapabilities.Storage;
                            storageVol += vol * 2.4f;
                            break;
                        case "cheek_pouch":
                            capMask |= OrganCapabilities.Storage | OrganCapabilities.CheekPouch;
                            storageVol += vol * 3.0f;
                            profile.FruitHarvestMult += 0.20f;
                            break;
                        case "root_basic":
                            capMask |= OrganCapabilities.Storage;
                            storageVol += vol * 1.8f;
                            break;
                        case "tree_trunk_basic":
                            capMask |= OrganCapabilities.Storage;
                            storageVol += vol * 1.35f;
                            armorSum += area * 12f;
                            break;
                        case "leaf_basic":
                        case "canopy_cone_basic":
                        case "canopy_cluster_basic":
                            capMask |= OrganCapabilities.Foliage;
                            foliageArea += area;
                            break;
                        case "fruit_beak":
                            capMask |= OrganCapabilities.FruitBeak;
                            profile.FruitHarvestMult += 0.45f;
                            break;
                        case "limb_reach":
                            capMask |= OrganCapabilities.LimbReach;
                            profile.FruitHarvestMult += 0.35f;
                            break;
                        case "fang_basic":
                            capMask |= OrganCapabilities.Fang;
                            profile.BitePierceMult += 0.14f;
                            break;
                        case "beak_scavenge":
                            capMask |= OrganCapabilities.ScavengeBeak;
                            profile.BitePierceMult += 0.10f;
                            break;
                        case "fin_dorsal":
                        case "fin_basic":
                        case "tail_basic":
                            capMask |= OrganCapabilities.DorsalFin;
                            thrustSum += area * 0.45f;
                            limbCount++;
                            break;
                        case "leg_basic":
                            thrustSum += Mathf.Max(sc.y, sc.z) * 0.55f;
                            limbCount++;
                            break;
                        case "bark_ridge":
                            capMask |= OrganCapabilities.BarkArmor;
                            armorSum += area * 28f;
                            break;
                        case "cover_basic":
                            capMask |= OrganCapabilities.ShellCover;
                            armorSum += area * 18f;
                            break;
                        case "antenna_basic":
                            capMask |= OrganCapabilities.Antenna;
                            break;
                        case "crest_leader":
                            capMask |= OrganCapabilities.LeaderCrest;
                            break;
                    }
                }
            }

            if (hasFleshyFruit) capMask |= OrganCapabilities.FleshyFruit;

            // 归一化储藏容积（动物保底 0.35，草木按根茎/树干容积）
            evaluation.Attributes.TryGetValue("storageCapacity", out float geneStorageAttr);
            float density = 1f + Mathf.Clamp01(geneStorageAttr / 120f) * 0.85f;
            profile.StorageVolume = Mathf.Clamp(Mathf.Max(0.35f, storageVol) * density, 0.35f, 8.0f);

            // 归一化叶冠受光面积倍率（限制在 0.72x ~ 1.45x，保持生态平衡不失控）
            profile.FoliageArea = foliageArea > 0.01f
                ? Mathf.Clamp(0.72f + Mathf.Sqrt(foliageArea) * 0.24f, 0.72f, 1.45f)
                : 1.0f;

            profile.ArmorFactor = Mathf.Clamp(armorSum, 0f, 120f);
            profile.FruitHarvestMult = Mathf.Clamp(profile.FruitHarvestMult, 1.0f, 2.15f);
            profile.BitePierceMult = Mathf.Clamp(profile.BitePierceMult, 1.0f, 1.45f);
            profile.LocomotionThrust = limbCount > 0 ? Mathf.Clamp(0.88f + thrustSum * 0.14f, 0.85f, 1.30f) : 1.0f;
            profile.PartCapabilityMask = capMask;

            // 差异化五维特殊营养产出配方 (x=Fruit生殖果糖, y=Protein动物蛋白, z=Mineral矿质钙磷, w=Phyto植化免疫素)
            if (profile.PlantClass == 1) // 草本植物：高植化免疫素 + 少量果糖
            {
                profile.SpecialYield = hasMineralAuto
                    ? new Vector4(0.15f, 0.05f, 0.85f, 0.45f)
                    : new Vector4(0.25f, 0.05f, 0.20f, 0.90f);
            }
            else if (profile.PlantClass == 2) // 木本乔木：肉质果极高生殖果糖 + 树皮高矿质
            {
                profile.SpecialYield = hasFleshyFruit
                    ? new Vector4(0.95f, 0.08f, 0.45f, 0.35f)
                    : new Vector4(0.20f, 0.05f, 0.75f, 0.50f);
            }
            else if (profile.PlantClass == 0) // 移动动物：极高动物蛋白 + 甲壳/骨骼矿质
            {
                float mineral = (capMask & OrganCapabilities.ShellCover) != 0UL ? 0.65f : 0.30f;
                profile.SpecialYield = new Vector4(0.15f, 0.95f, mineral, 0.15f);
            }
            else // 微生物
            {
                profile.SpecialYield = new Vector4(0.10f, 0.25f, 0.10f, 0.20f);
            }

            return profile;
        }
    }
}
