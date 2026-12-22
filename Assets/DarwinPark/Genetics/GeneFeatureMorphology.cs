using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增（阶段 2.5）：高辨识度生态/战斗/免疫/树皮基因的特征部件程序化形态适配器。
    /// - 严格遵守单实体 <= maximumParts (24) 部件上限，缩放按 0.15 步长量化以最大化 Mesh 缓存复用；
    /// - 远景自动由 FarBodyBatchRenderer 简化代理网格替代，零远景渲染开销；
    /// - 全部部件通过 MorphologyRegistry.TryPart 非抛异常校验，严格兼容旧存档。
    /// </summary>
    public static class GeneFeatureMorphology
    {
        public static void Apply(
            List<ExpressedPart> parts,
            GenomeEvaluation evaluation,
            HashSet<string> activeGenes,
            int maxParts)
        {
            if (parts == null || parts.Count == 0 || evaluation == null || activeGenes == null) return;
            if (activeGenes.Contains("gene_microorganism")) return;

            ExpressedPart body = null;
            ExpressedPart head = null;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (p.slotId == "body") body = p;
                else if (p.slotId == "head") head = p;
            }
            if (body == null) return;

            // 1) 木本厚树皮护甲（gene_bark_armor）：主干两侧加厚棱状护甲片
            if (activeGenes.Contains("gene_woody_trunk"))
            {
                if (activeGenes.Contains("gene_bark_armor") && MorphologyRegistry.TryPart("bark_ridge", out var barkDef))
                {
                    evaluation.Attributes.TryGetValue("barkArmor", out float armor);
                    float t = Quantize(Mathf.Clamp01(armor / 90f));
                    float w = Quantize(body.scale.x * (0.28f + 0.18f * t));
                    float h = Quantize(body.scale.y * 0.72f);
                    Color c = Color.Lerp(barkDef.ParsedColor, new Color(0.24f, 0.15f, 0.08f, 1f), t);
                    TryAdd(parts, maxParts, "bark_ridge_l", "bark_ridge",
                        body.position + new Vector3(-body.scale.x * 0.48f, 0f, 0f),
                        Quaternion.identity, new Vector3(w, h, w * 1.15f), c);
                    TryAdd(parts, maxParts, "bark_ridge_r", "bark_ridge",
                        body.position + new Vector3(body.scale.x * 0.48f, 0f, 0f),
                        Quaternion.identity, new Vector3(w, h, w * 1.15f), c);
                }
                return;
            }

            // 纯草本植物跳过动物特征部件
            if (HerbaceousPlantMorphology.IsSessileAutotroph(activeGenes)) return;

            Vector3 anchorHead = head != null ? head.position : body.position + new Vector3(0f, body.scale.y * 0.25f, body.scale.z * 0.45f);
            Vector3 headScale = head != null ? head.scale : body.scale * 0.55f;

            // 2) 食性偏好（gene_feeding_preference: hunt 捕猎态生出双獠牙；herbivore/omnivore 生出独立采果喙 fruit_beak）
            string feedState = FindActiveState(evaluation, "gene_feeding_preference");
            if (feedState == "hunt" && MorphologyRegistry.TryPart("fang_basic", out var fangDef))
            {
                evaluation.Attributes.TryGetValue("attack", out float atk);
                float len = Quantize(Mathf.Clamp(0.14f + atk * 0.008f, 0.14f, 0.34f));
                float rad = Quantize(len * 0.32f);
                Vector3 fScale = new Vector3(rad, len, rad);
                Quaternion fRot = Quaternion.Euler(145f, 0f, 0f);
                TryAdd(parts, maxParts, "fang_left", "fang_basic",
                    anchorHead + new Vector3(-headScale.x * 0.28f, -headScale.y * 0.22f, headScale.z * 0.48f),
                    fRot, fScale, fangDef.ParsedColor);
                TryAdd(parts, maxParts, "fang_right", "fang_basic",
                    anchorHead + new Vector3(headScale.x * 0.28f, -headScale.y * 0.22f, headScale.z * 0.48f),
                    fRot, fScale, fangDef.ParsedColor);
            }
            else if ((feedState == "herbivore" || feedState == "omnivore") && MorphologyRegistry.TryPart("fruit_beak", out var fbDef))
            {
                float bSize = Quantize(Mathf.Clamp(headScale.z * 0.48f, 0.12f, 0.28f));
                TryAdd(parts, maxParts, "fruit_beak", "fruit_beak",
                    anchorHead + new Vector3(0f, -headScale.y * 0.06f, headScale.z * 0.52f),
                    Quaternion.identity, new Vector3(bSize, Quantize(bSize * 0.85f), Quantize(bSize * 1.15f)), fbDef.ParsedColor);
            }

            // 2b) 攀援伸展采果前肢（gene_locomotion + gene_growth 偏高时生出 limb_reach）
            evaluation.Attributes.TryGetValue("sys_size", out float curSz);
            if (activeGenes.Contains("gene_locomotion") && curSz >= 0.95f && feedState != "hunt" && MorphologyRegistry.TryPart("limb_reach", out var reachDef))
            {
                float rLen = Quantize(Mathf.Clamp(body.scale.y * 0.72f, 0.24f, 0.58f));
                float rRad = Quantize(rLen * 0.22f);
                TryAdd(parts, maxParts, "limb_reach_l", "limb_reach",
                    body.position + new Vector3(-body.scale.x * 0.48f, body.scale.y * 0.10f, body.scale.z * 0.36f),
                    Quaternion.Euler(52f, 0f, -14f), new Vector3(rRad, rLen, rRad), reachDef.ParsedColor);
                TryAdd(parts, maxParts, "limb_reach_r", "limb_reach",
                    body.position + new Vector3(body.scale.x * 0.48f, body.scale.y * 0.10f, body.scale.z * 0.36f),
                    Quaternion.Euler(52f, 0f, 14f), new Vector3(rRad, rLen, rRad), reachDef.ParsedColor);
            }

            // 2c) 颊囊（gene_storage 较高时口侧生出 cheek_pouch，提升储粮与携种能力）
            if (activeGenes.Contains("gene_storage") && MorphologyRegistry.TryPart("cheek_pouch", out var pouchDef))
            {
                evaluation.Attributes.TryGetValue("storageCapacity", out float capAttr);
                if (capAttr >= 25f)
                {
                    float pRad = Quantize(Mathf.Clamp(headScale.x * 0.38f, 0.10f, 0.26f));
                    Vector3 pScale = new Vector3(pRad, Quantize(pRad * 0.85f), Quantize(pRad * 1.05f));
                    TryAdd(parts, maxParts, "cheek_pouch_l", "cheek_pouch",
                        anchorHead + new Vector3(-headScale.x * 0.46f, -headScale.y * 0.10f, headScale.z * 0.18f),
                        Quaternion.identity, pScale, pouchDef.ParsedColor);
                    TryAdd(parts, maxParts, "cheek_pouch_r", "cheek_pouch",
                        anchorHead + new Vector3(headScale.x * 0.46f, -headScale.y * 0.10f, headScale.z * 0.18f),
                        Quaternion.identity, pScale, pouchDef.ParsedColor);
                }
            }

            // 3) 游泳基因（gene_swimming）：流线背鳍 + 双侧胸鳍（优先新低模，兼容旧库回退 fin_dorsal）
            if (activeGenes.Contains("gene_swimming"))
            {
                evaluation.Attributes.TryGetValue("swimSpeed", out float swim);
                string dorsalId = MorphologyRegistry.TryPart("fin_dorsal_crest", out var finDef)
                    ? "fin_dorsal_crest"
                    : (MorphologyRegistry.TryPart("fin_dorsal", out finDef) ? "fin_dorsal" : null);
                if (dorsalId != null)
                {
                    float fH = Quantize(Mathf.Clamp(0.24f + swim * 0.03f, 0.24f, 0.54f));
                    float fL = Quantize(fH * 1.35f);
                    TryAdd(parts, maxParts, "fin_dorsal", dorsalId,
                        body.position + new Vector3(0f, body.scale.y * 0.48f, -body.scale.z * 0.05f),
                        Quaternion.Euler(-12f, 0f, 0f), new Vector3(Quantize(0.16f), fH, fL), finDef.ParsedColor);
                }
                if (MorphologyRegistry.TryPart("fin_pectoral_pair", out var pecDef))
                {
                    float pS = Quantize(Mathf.Clamp(body.scale.x * 0.55f, 0.18f, 0.45f));
                    TryAdd(parts, maxParts, "fin_pec_l", "fin_pectoral_pair",
                        body.position + new Vector3(-body.scale.x * 0.44f, -body.scale.y * 0.12f, body.scale.z * 0.12f),
                        Quaternion.Euler(0f, 180f, -10f), new Vector3(pS, Quantize(pS * 0.45f), pS), pecDef.ParsedColor);
                    TryAdd(parts, maxParts, "fin_pec_r", "fin_pectoral_pair",
                        body.position + new Vector3(body.scale.x * 0.44f, -body.scale.y * 0.12f, body.scale.z * 0.12f),
                        Quaternion.Euler(0f, 0f, -10f), new Vector3(pS, Quantize(pS * 0.45f), pS), pecDef.ParsedColor);
                }
            }

            // 3b) 灵动黑亮双眼（触发 OrganismParts.shader 眼睛强高光）：有头部的移动动物自动装配
            if (head != null && MorphologyRegistry.TryPart("eyes_glossy_pair", out var eyeDef))
            {
                float eyeS = Quantize(Mathf.Clamp(headScale.x * 0.22f, 0.06f, 0.16f));
                Vector3 eScale = Vector3.one * eyeS;
                TryAdd(parts, maxParts, "glossy_eye_l", "eyes_glossy_pair",
                    anchorHead + new Vector3(-headScale.x * 0.28f, headScale.y * 0.14f, headScale.z * 0.42f),
                    Quaternion.identity, eScale, eyeDef.ParsedColor);
                TryAdd(parts, maxParts, "glossy_eye_r", "eyes_glossy_pair",
                    anchorHead + new Vector3(headScale.x * 0.28f, headScale.y * 0.14f, headScale.z * 0.42f),
                    Quaternion.identity, eScale, eyeDef.ParsedColor);
            }

            // 3c) 六角棱面甲壳背穹（有防御/体表护甲基因时生出 shell_carapace_dome）
            if ((activeGenes.Contains("gene_body_cover") || activeGenes.Contains("gene_defense"))
                && MorphologyRegistry.TryPart("shell_carapace_dome", out var shellDef))
            {
                evaluation.Attributes.TryGetValue("defense", out float defAttr);
                if (defAttr >= 6f)
                {
                    TryAdd(parts, maxParts, "shell_carapace", "shell_carapace_dome",
                        body.position + new Vector3(0f, body.scale.y * 0.22f, 0f),
                        Quaternion.identity,
                        new Vector3(Quantize(body.scale.x * 0.92f), Quantize(body.scale.y * 0.65f), Quantize(body.scale.z * 0.95f)),
                        Color.Lerp(shellDef.ParsedColor, body.color, 0.35f));
                }
            }

            // 3d) 陆生圆润短足（无游泳或两栖陆行生物，提升四足步态辨识度）
            if (activeGenes.Contains("gene_locomotion") && !activeGenes.Contains("gene_swimming")
                && MorphologyRegistry.TryPart("limb_stubby_quad", out var limbDef))
            {
                float lW = Quantize(Mathf.Clamp(body.scale.x * 0.26f, 0.08f, 0.22f));
                float lH = Quantize(Mathf.Clamp(body.scale.y * 0.46f, 0.14f, 0.36f));
                Vector3 lScale = new Vector3(lW, lH, lW);
                Color lCol = Color.Lerp(limbDef.ParsedColor, body.color, 0.55f);
                float offX = body.scale.x * 0.34f;
                float offY = -body.scale.y * 0.40f;
                float offZ = body.scale.z * 0.28f;
                TryAdd(parts, maxParts, "stub_leg_fl", "limb_stubby_quad", body.position + new Vector3(-offX, offY, offZ), Quaternion.identity, lScale, lCol);
                TryAdd(parts, maxParts, "stub_leg_fr", "limb_stubby_quad", body.position + new Vector3(offX, offY, offZ), Quaternion.identity, lScale, lCol);
                TryAdd(parts, maxParts, "stub_leg_bl", "limb_stubby_quad", body.position + new Vector3(-offX, offY, -offZ), Quaternion.identity, lScale, lCol);
                TryAdd(parts, maxParts, "stub_leg_br", "limb_stubby_quad", body.position + new Vector3(offX, offY, -offZ), Quaternion.identity, lScale, lCol);
            }

            // 4) 食腐基因（gene_scavenging）：深色弯钩食腐喙
            if (activeGenes.Contains("gene_scavenging") && MorphologyRegistry.TryPart("beak_scavenge", out var beakDef))
            {
                float bLen = Quantize(Mathf.Clamp(headScale.z * 0.55f, 0.14f, 0.32f));
                TryAdd(parts, maxParts, "beak_scavenge", "beak_scavenge",
                    anchorHead + new Vector3(0f, -headScale.y * 0.08f, headScale.z * 0.55f),
                    Quaternion.Euler(108f, 0f, 0f), new Vector3(Quantize(bLen * 0.45f), bLen, Quantize(bLen * 0.45f)), beakDef.ParsedColor);
            }

            // 5) 领地/种群基因：蚁群双触角 或 狼群/领地头冠
            string popState = FindActiveState(evaluation, "gene_population");
            if (popState == "ant" && MorphologyRegistry.TryPart("antenna_basic", out var antDef))
            {
                float aLen = Quantize(Mathf.Clamp(headScale.y * 0.70f, 0.15f, 0.35f));
                Vector3 aScale = new Vector3(Quantize(0.04f), aLen, Quantize(0.04f));
                TryAdd(parts, maxParts, "antenna_left", "antenna_basic",
                    anchorHead + new Vector3(-headScale.x * 0.24f, headScale.y * 0.46f, headScale.z * 0.24f),
                    Quaternion.Euler(28f, 0f, 24f), aScale, antDef.ParsedColor);
                TryAdd(parts, maxParts, "antenna_right", "antenna_basic",
                    anchorHead + new Vector3(headScale.x * 0.24f, headScale.y * 0.46f, headScale.z * 0.24f),
                    Quaternion.Euler(28f, 0f, -24f), aScale, antDef.ParsedColor);
            }
            else if ((popState == "wolf" || activeGenes.Contains("gene_territory")) && MorphologyRegistry.TryPart("crest_leader", out var crestDef))
            {
                float cH = Quantize(Mathf.Clamp(headScale.y * 0.42f, 0.12f, 0.28f));
                TryAdd(parts, maxParts, "crest_leader", "crest_leader",
                    anchorHead + new Vector3(0f, headScale.y * 0.48f, -headScale.z * 0.05f),
                    Quaternion.Euler(-16f, 0f, 0f), new Vector3(Quantize(0.09f), cH, Quantize(cH * 1.4f)), crestDef.ParsedColor);
            }

            // 6) 免疫基因（gene_immune）：发热清除态叠加暖橙微色（零额外部件）
            string immuneState = FindActiveState(evaluation, "gene_immune");
            if (immuneState == "fever_response")
            {
                body.color = Color.Lerp(body.color, new Color(0.95f, 0.46f, 0.26f, 1f), 0.28f);
            }
        }

        private static string FindActiveState(GenomeEvaluation evaluation, string geneId)
        {
            var genes = evaluation.Genes;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                if (g.IsActive && g.Definition != null && g.Definition.Id == geneId)
                    return g.State?.StateId ?? "";
            }
            return "";
        }

        private static float Quantize(float v) => Mathf.Max(0.03f, Mathf.Round(v / 0.15f) * 0.15f);

        private static void TryAdd(
            List<ExpressedPart> parts, int maxParts,
            string slotId, string partId,
            Vector3 position, Quaternion rotation, Vector3 scale, Color color)
        {
            if (parts.Count >= maxParts) return;
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].slotId == slotId) return;
            parts.Add(new ExpressedPart
            {
                slotId = slotId,
                partId = partId,
                position = position,
                rotation = rotation,
                scale = scale,
                color = color
            });
        }
    }
}
