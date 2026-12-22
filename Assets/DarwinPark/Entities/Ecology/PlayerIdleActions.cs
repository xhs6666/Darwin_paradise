using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：玩家第一人称操控空闲期主动行为系统（零额外建模，复用既有生态/基因/种群组件）：
    /// - C 键【休整蓄力】：静止休整时基础代谢降至 0.45x，自然回血 2x，并将富余饱食度平滑转化为繁殖储粮；
    /// - Q 键【生态感知】：按 senseRange 扫描周边，播报最近适龄配偶、食物、天敌与气候带方向；
    /// - V 键【族群呼唤 / 求偶鸣叫】：召回 28m 内同群/同谱系成员，或独居时吸引周边适龄配偶靠近。
    /// </summary>
    public static class PlayerIdleActions
    {
        private static readonly List<EntityCoordinate> ScanBuffer = new(48);
        private const float SenseCooldown = 8f;
        private const float CallCooldown = 12f;
        private const float RallyRadius = 28f;

        private static DarwinEntity _restingEntity;
        private static float _nextSenseTime;
        private static float _nextCallTime;
        private static string _lastBiomeKey = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            _restingEntity = null;
            _nextSenseTime = 0f;
            _nextCallTime = 0f;
            _lastBiomeKey = "";
            ScanBuffer.Clear();
        }

        public static bool IsResting(EntityGeneController genes)
            => genes != null && _restingEntity != null && _restingEntity.Genes == genes;

        public static bool IsResting(DarwinEntity entity)
            => entity != null && _restingEntity == entity;

        public static void CancelRest(DarwinEntity entity = null)
        {
            if (entity == null || _restingEntity == entity)
                _restingEntity = null;
        }

        /// <summary>切换休整蓄力状态（C 键）。</summary>
        public static void ToggleRest(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity)) return;
            if (_restingEntity == entity)
            {
                _restingEntity = null;
                EntityCombat.EmitPlayerFeedback("已结束休整，恢复自由活动", false);
                return;
            }
            _restingEntity = entity;
            EntityCombat.EmitPlayerFeedback("💤 进入休整蓄力（代谢 0.45× · 加速回血与转存繁殖储粮，移动自动取消）", false);
        }

        /// <summary>每帧推进休整回血、储粮转化及跨气候探索提示。</summary>
        public static void TickControlled(DarwinEntity entity, float dt, bool isMoving)
        {
            if (entity == null || !EcologyQueries.Alive(entity))
            {
                _restingEntity = null;
                return;
            }

            if (_restingEntity == entity)
            {
                if (isMoving)
                {
                    _restingEntity = null;
                }
                else if (dt > 0f)
                {
                    var stats = entity.GetComponent<EntityStats>();
                    if (stats != null)
                    {
                        // 休整加速自然回血
                        if (stats.CapacityRemaining("health") > 0f)
                            stats.Modify("health", 1.5f * dt, false);

                        // 将富余饱食度（>50% 上限）平滑转入繁殖储备粮
                        if (stats.TryGet("nutrient", out float nut) && stats.TryGetMaximum("nutrient", out float maxNut)
                            && maxNut > 0f && nut > maxNut * 0.50f && stats.CapacityRemaining("storedNutrient") > 0.05f)
                        {
                            float transfer = Mathf.Min(1.2f * dt, nut - maxNut * 0.50f, stats.CapacityRemaining("storedNutrient"));
                            if (transfer > 0f)
                            {
                                stats.Modify("nutrient", -transfer, false);
                                stats.Modify("storedNutrient", transfer, false);
                            }
                        }
                    }
                }
            }

            // 跨气候带探索轻反馈（进入新温带/寒带/热带时给予探索演化契机提示）
            if (PlanetClimateSystem.Instance != null)
            {
                var c = PlanetClimateSystem.Instance.GetClimateAt(entity.transform.position);
                string zone = c.Temperature < 5f ? "寒带" : (c.Temperature > 29f ? "热带" : (c.Humidity > 70f ? "湿润林区" : "温带"));
                if (!string.IsNullOrEmpty(_lastBiomeKey) && zone != _lastBiomeKey)
                    EntityCombat.EmitPlayerFeedback($"🧭 进入新生态区【{zone}】({c.Temperature:F0}°C)，环境压力将促进适应性变异", false);
                _lastBiomeKey = zone;
            }
        }

        /// <summary>生态感知 / 嗅探脉冲（Q 键）：播报最近配偶、食物与天敌方位。</summary>
        public static void TriggerSensePulse(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes == null) return;
            float now = Time.unscaledTime;
            if (now < _nextSenseTime)
            {
                EntityCombat.EmitPlayerFeedback($"感知冷却中（还剩 {_nextSenseTime - now:F0} 秒）", true);
                return;
            }
            _nextSenseTime = now + SenseCooldown;

            float sense = Mathf.Clamp(entity.Genes.GetAttribute("senseRange") * 1.4f, 24f, 65f);
            Vector3 pos = entity.transform.position;
            Vector3 up = EcologyQueries.Up(pos);
            Vector3 fwd = Vector3.ProjectOnPlane(entity.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.right);
            fwd.Normalize();

            var ownStats = entity.GetComponent<EntityStats>();
            float ownSize = ownStats != null && ownStats.TryGet("size", out float s) ? s : 1f;
            var ownSex = entity.Genes.Evaluation?.Sex ?? Genetics.ReproductiveSex.Unspecified;

            DarwinEntity bestMate = null; float bestMateDist = float.MaxValue;
            DarwinEntity bestFood = null; float bestFoodDist = float.MaxValue;
            DarwinEntity bestThreat = null; float bestThreatDist = float.MaxValue;

            ScanBuffer.Clear();
            EntityCoordinateGrid.Query(pos, sense, ScanBuffer);

            for (int i = 0; i < ScanBuffer.Count; i++)
            {
                var cand = ScanBuffer[i].entity;
                if (cand == null || cand == entity || !EcologyQueries.Alive(cand) || cand.Genes == null) continue;
                float d = Vector3.Distance(pos, cand.transform.position);

                if (cand.Genes.Capabilities.IsSessilePlant)
                {
                    var cs = cand.GetComponent<EntityStats>();
                    if (d < bestFoodDist && cs != null && cs.TryGet("nutrient", out float pn) && pn > 5f)
                    { bestFood = cand; bestFoodDist = d; }
                    continue;
                }

                if (cand.Genes.Capabilities.IsMicrobe) continue;

                // 潜在配偶（同物种/同谱系或可交配成年个体）
                if (cand.Genes.CurrentAge == AgeState.Adult && d < bestMateDist)
                {
                    var cSex = cand.Genes.Evaluation?.Sex ?? Genetics.ReproductiveSex.Unspecified;
                    bool sexOk = ownSex == Genetics.ReproductiveSex.Unspecified || cSex == Genetics.ReproductiveSex.Unspecified || ownSex != cSex;
                    if (sexOk && cand.FounderEntityHexId == entity.FounderEntityHexId)
                    { bestMate = cand; bestMateDist = d; }
                }

                // 潜在天敌（体型更大且非同种群）
                var cStats = cand.GetComponent<EntityStats>();
                float cSize = cStats != null && cStats.TryGet("size", out float csVal) ? csVal : 1f;
                if (cSize > ownSize * 1.25f && d < bestThreatDist && GeneCapabilities.Diet(cand.Genes) != "herbivore")
                { bestThreat = cand; bestThreatDist = d; }
            }
            ScanBuffer.Clear();

            string parts = "";
            if (bestThreat != null) parts += $"⚠天敌({RelativeDir(pos, bestThreat.transform.position, up, fwd)} {bestThreatDist:F0}m) ";
            if (bestMate != null) parts += $"❤配偶({RelativeDir(pos, bestMate.transform.position, up, fwd)} {bestMateDist:F0}m) ";
            if (bestFood != null) parts += $"🌿食物({RelativeDir(pos, bestFood.transform.position, up, fwd)} {bestFoodDist:F0}m)";
            if (string.IsNullOrEmpty(parts)) parts = $"周围 {sense:F0}m 内暂无显著目标，建议向远处迁徙探索";
            EntityCombat.EmitPlayerFeedback($"🔍 生态感知：{parts.Trim()}", bestThreat != null);
        }

        /// <summary>族群呼唤 / 求偶鸣叫（V 键）：召回周边同群/同谱系成员，或吸引适龄配偶。</summary>
        public static void TriggerRallyOrMatingCall(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes == null) return;
            float now = Time.unscaledTime;
            if (now < _nextCallTime)
            {
                EntityCombat.EmitPlayerFeedback($"鸣叫冷却中（还剩 {_nextCallTime - now:F0} 秒）", true);
                return;
            }
            _nextCallTime = now + CallCooldown;

            Vector3 pos = entity.transform.position;
            var pop = OptionalComponent.Read<PopulationBehavior>(entity);
            int rallied = 0;

            ScanBuffer.Clear();
            EntityCoordinateGrid.QueryMobile(pos, RallyRadius, ScanBuffer);
            for (int i = 0; i < ScanBuffer.Count; i++)
            {
                var cand = ScanBuffer[i].entity;
                if (cand == null || cand == entity || !EcologyQueries.Alive(cand) || cand.Genes == null) continue;
                if (cand.Genes.Capabilities.IsMicrobe || cand.Genes.Capabilities.IsSessilePlant) continue;

                bool sameGroup = pop != null && pop.Active && pop.SameGroup(cand);
                bool sameLineage = !string.IsNullOrEmpty(entity.FounderEntityHexId) && cand.FounderEntityHexId == entity.FounderEntityHexId;
                if (!sameGroup && !sameLineage) continue;

                var rb = cand.GetComponent<Rigidbody>();
                if (rb != null && !rb.isKinematic)
                {
                    Vector3 up = EcologyQueries.Up(cand.transform.position);
                    Vector3 toPlayer = Vector3.ProjectOnPlane(pos - cand.transform.position, up);
                    if (toPlayer.sqrMagnitude > 4f)
                    {
                        rb.AddForce(toPlayer.normalized * 2.4f, ForceMode.VelocityChange);
                        rallied++;
                    }
                }
            }
            ScanBuffer.Clear();

            if (rallied > 0)
                EntityCombat.EmitPlayerFeedback($"📣 族群呼唤：附近 {rallied} 只同族成员已响应并向你靠拢", false);
            else
                EntityCombat.EmitPlayerFeedback($"📣 发出求偶/寻群鸣叫（{RallyRadius:F0}m 内暂无同族响应，可按 X 感知探索）", false);
        }

        private static string RelativeDir(Vector3 from, Vector3 to, Vector3 up, Vector3 fwd)
        {
            Vector3 d = Vector3.ProjectOnPlane(to - from, up);
            if (d.sqrMagnitude < 1e-4f) return "附近";
            d.Normalize();
            float f = Vector3.Dot(fwd, d);
            float r = Vector3.Dot(Vector3.Cross(up, fwd), d);
            if (f > 0.55f) return "前方";
            if (f < -0.55f) return "后方";
            return r >= 0f ? "右侧" : "左侧";
        }
    }
}
