using UnityEngine;

namespace DarwinPark.Entities
{
    /// <summary>
    /// ★ 新增：五档体型分类（微型 / 小型 / 中型 / 大型 / 巨型）。
    /// </summary>
    public enum BodySizeTier
    {
        Tiny = 0,
        Small = 1,
        Medium = 2,
        Large = 3,
        Giant = 4
    }

    /// <summary>
    /// ★ 新增：年龄分段平滑曲线与异速生长体型修正公式中心（零 GC 纯数学计算）。
    /// 统一提供：幼/成/老连续生长曲线、克莱伯定律基础代谢(S^0.75)、伯格曼法则温度热惯性、
    /// 速度/攻防/血量/寿命/水中体力/繁殖策略等倍率，供生命、代谢、战斗、环境与 UI 共享。
    /// </summary>
    public static class EntityAgeSizeModifiers
    {
        public static float ClampSize(float size) => Mathf.Clamp(size, 0.45f, 3.0f);

        public static BodySizeTier ClassifySize(float size)
        {
            if (size < 0.70f) return BodySizeTier.Tiny;
            if (size < 1.00f) return BodySizeTier.Small;
            if (size < 1.45f) return BodySizeTier.Medium;
            if (size < 2.10f) return BodySizeTier.Large;
            return BodySizeTier.Giant;
        }

        public static string SizeTierName(float size) => ClassifySize(size) switch
        {
            BodySizeTier.Tiny => "微型",
            BodySizeTier.Small => "小型",
            BodySizeTier.Medium => "中型",
            BodySizeTier.Large => "大型",
            _ => "巨型"
        };

        // ─── 年龄分段平滑曲线（progress ∈ [0, 100]） ───────────────────────────────

        /// <summary>连续年龄体型因子：幼年 0.50→0.92，成年 0.92→1.05，老年动物 1.05→0.98 / 木本古树 1.08→1.25。</summary>
        public static float AgeSizeFactor(AgeState age, float progress, bool isWoody)
        {
            float p = Mathf.Clamp(progress, 0f, 100f);
            if (age == AgeState.Infant)
                return Mathf.Lerp(0.50f, 0.92f, Mathf.Clamp01(p / 30f));
            if (age == AgeState.Adult)
            {
                float t = Mathf.Clamp01((p - 30f) / 15f);
                return Mathf.Lerp(0.92f, 1.05f, t);
            }
            float elderT = Mathf.Clamp01((p - 80f) / 20f);
            return isWoody ? Mathf.Lerp(1.08f, 1.25f, elderT) : Mathf.Lerp(1.05f, 0.98f, elderT);
        }

        /// <summary>年龄段生命上限倍率：幼年 0.55→0.90，成年 1.00，老年 0.90→0.72。</summary>
        public static float AgeHealthMultiplier(AgeState age, float progress)
        {
            float p = Mathf.Clamp(progress, 0f, 100f);
            if (age == AgeState.Infant) return Mathf.Lerp(0.55f, 0.90f, Mathf.Clamp01(p / 30f));
            if (age == AgeState.Elder) return Mathf.Lerp(0.90f, 0.72f, Mathf.Clamp01((p - 80f) / 20f));
            return 1.00f;
        }

        /// <summary>年龄段攻击力倍率：幼年 0.45→0.85，成年 1.00，老年 0.88→0.68。</summary>
        public static float AgeAttackMultiplier(AgeState age, float progress)
        {
            float p = Mathf.Clamp(progress, 0f, 100f);
            if (age == AgeState.Infant) return Mathf.Lerp(0.45f, 0.85f, Mathf.Clamp01(p / 30f));
            if (age == AgeState.Elder) return Mathf.Lerp(0.88f, 0.68f, Mathf.Clamp01((p - 80f) / 20f));
            return 1.00f;
        }

        /// <summary>年龄段移动速度倍率：幼年 0.78→0.98，成年 1.00，老年 0.90→0.72。</summary>
        public static float AgeMoveSpeedMultiplier(AgeState age, float progress)
        {
            float p = Mathf.Clamp(progress, 0f, 100f);
            if (age == AgeState.Infant) return Mathf.Lerp(0.78f, 0.98f, Mathf.Clamp01(p / 30f));
            if (age == AgeState.Elder) return Mathf.Lerp(0.90f, 0.72f, Mathf.Clamp01((p - 80f) / 20f));
            return 1.00f;
        }

        /// <summary>年龄段基础代谢倍率：幼年 1.08（温和生长代谢），成年 1.00，老年 0.85（衰老低代谢）。</summary>
        public static float AgeMetabolismMultiplier(AgeState age) => age switch
        {
            AgeState.Infant => 1.08f,
            AgeState.Elder => 0.85f,
            _ => 1.00f
        };

        /// <summary>年龄段免疫清除倍率：幼年 0.75，成年 1.00，老年 0.70。</summary>
        public static float AgeImmunityMultiplier(AgeState age) => age switch
        {
            AgeState.Infant => 0.75f,
            AgeState.Elder => 0.70f,
            _ => 1.00f
        };

        /// <summary>年龄段温度伤害倍率：幼年与老年对极端温差略脆弱（1.12x 压力）。</summary>
        public static float AgeTempDamageMultiplier(AgeState age) => age == AgeState.Adult ? 1.00f : 1.12f;

        /// <summary>年龄段感知范围倍率：幼年 0.80，成年 1.00，老年 1.15（族群哨兵经验）。</summary>
        public static float AgePerceptionMultiplier(AgeState age) => age switch
        {
            AgeState.Infant => 0.80f,
            AgeState.Elder => 1.15f,
            _ => 1.00f
        };

        /// <summary>植物年龄产粮倍率：幼苗 0.80，成熟 1.00，老株 0.95。</summary>
        public static float AgePlantProductionMultiplier(AgeState age) => age switch
        {
            AgeState.Infant => 0.80f,
            AgeState.Elder => 0.95f,
            _ => 1.00f
        };

        // ─── 异速生长体型公式（S ∈ [0.45, 3.0]） ──────────────────────────────────

        /// <summary>最大生命值 ∝ S^1.35。</summary>
        public static float SizeMaxHealthMultiplier(float size) => Mathf.Pow(ClampSize(size), 1.35f);

        /// <summary>攻击力 ∝ S^1.20。</summary>
        public static float SizeAttackMultiplier(float size) => Mathf.Pow(ClampSize(size), 1.20f);

        /// <summary>基础代谢 ∝ S^0.75（克莱伯定律：大动物单位体重更省粮、更耐饥饿）。</summary>
        public static float SizeMetabolismMultiplier(float size) => Mathf.Pow(ClampSize(size), 0.75f);

        /// <summary>储粮上限 ∝ S^1.25。</summary>
        public static float SizeStorageMultiplier(float size) => Mathf.Pow(ClampSize(size), 1.25f);

        /// <summary>移速修正：小体型敏捷(1.12x)，巨型沉稳(0.68x)。</summary>
        public static float SizeMoveSpeedMultiplier(float size) => Mathf.Clamp(1.18f - 0.18f * ClampSize(size), 0.68f, 1.12f);

        /// <summary>寿命倍率 ∝ S^0.45（大体型长寿慢发育，小体型短命快迭代）。</summary>
        public static float SizeLifespanMultiplier(float size) => Mathf.Clamp(Mathf.Pow(ClampSize(size), 0.45f), 0.72f, 1.65f);

        /// <summary>水中体力上限 ∝ S^0.50。</summary>
        public static float SizeWaterStaminaMultiplier(float size) => Mathf.Pow(ClampSize(size), 0.50f);

        /// <summary>伯格曼法则温度修正（单位 °C）：大体型耐寒(+8*(S-1))但微怕酷热(+5*max(0,S-1.3))。</summary>
        public static float BergmannEffectiveDeviation(float rawDeviation, float size, bool isColdHazard)
        {
            float s = ClampSize(size);
            if (isColdHazard)
            {
                // ★ 修复（v14 首冬幼兽团灭根因）：避免 s<1 时 coldBuffer 为负值叠加 +4.4°C 暴击；
                // 大体型获正向抗寒缓冲，小体型仅承受温和散失（最高 +1.0°C）。
                float coldBuffer = Mathf.Max(0f, 8f * (s - 1f));
                float smallColdLoss = Mathf.Max(0f, 2.5f * (0.85f - s));
                return Mathf.Max(0f, rawDeviation + smallColdLoss - coldBuffer);
            }
            else
            {
                float heatPenalty = 5f * Mathf.Max(0f, s - 1.3f);
                float smallHeatBuffer = 4f * Mathf.Max(0f, 0.9f - s);
                return Mathf.Max(0f, rawDeviation + heatPenalty - smallHeatBuffer);
            }
        }

        /// <summary>五档体型繁殖储粮门槛系数（微型 0.65x → 巨型 1.45x）。</summary>
        public static float SizeReserveScale(float size) => ClassifySize(size) switch
        {
            BodySizeTier.Tiny => 0.65f,
            BodySizeTier.Small => 0.85f,
            BodySizeTier.Medium => 1.00f,
            BodySizeTier.Large => 1.20f,
            _ => 1.45f
        };

        /// <summary>五档体型育幼营养继承比例（微型 25% → 巨型 55%）。</summary>
        public static float SizeOffspringNutritionRatio(float size) => ClassifySize(size) switch
        {
            BodySizeTier.Tiny => 0.25f,
            BodySizeTier.Small => 0.30f,
            BodySizeTier.Medium => 0.35f,
            BodySizeTier.Large => 0.45f,
            _ => 0.55f
        };

        /// <summary>辅助读取实体的当前生命进度与体型（零分配）。</summary>
        public static void ReadAgeAndSize(EntityGeneController genes, out AgeState age, out float progress, out float size)
        {
            age = genes != null ? genes.CurrentAge : AgeState.Adult;
            progress = age switch
            {
                AgeState.Infant => 15f,
                AgeState.Elder => 90f,
                _ => 50f
            };
            size = 1f;
            if (genes == null) return;
            var life = Core.OptionalComponent.Read<EntityLifeCycle>(genes);
            if (life != null) progress = life.Progress;
            var stats = Core.OptionalComponent.Read<Stats.EntityStats>(genes);
            if (stats != null && stats.TryGet("size", out float s)) size = ClampSize(s);
        }
    }
}
