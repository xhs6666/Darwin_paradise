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

            // 2) 食性偏好（gene_feeding_preference: hunt 捕猎态生出双獠牙）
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

            // 3) 游泳基因（gene_swimming）：背部背鳍
            if (activeGenes.Contains("gene_swimming") && MorphologyRegistry.TryPart("fin_dorsal", out var finDef))
            {
                evaluation.Attributes.TryGetValue("swimSpeed", out float swim);
                float fH = Quantize(Mathf.Clamp(0.22f + swim * 0.03f, 0.22f, 0.52f));
                float fL = Quantize(fH * 1.35f);
                TryAdd(parts, maxParts, "fin_dorsal", "fin_dorsal",
                    body.position + new Vector3(0f, body.scale.y * 0.52f, -body.scale.z * 0.05f),
                    Quaternion.Euler(-22f, 0f, 0f), new Vector3(Quantize(0.08f), fH, fL), finDef.ParsedColor);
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
