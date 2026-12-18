using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Vitals
{
    /// <summary>
    /// ★ 新增：水中体力系统。
    /// 非水下呼吸的移动实体落水后先消耗水中体力（普通陆生 18~34s 应急游泳，游泳基因 60~120s），
    /// 体力 > 0 时可游泳脱困且不扣溺水血；体力耗尽后无法继续游泳并转入溺水状态。
    /// 上岸或踏上冰期海冰后快速恢复体力。
    /// </summary>
    [RequireComponent(typeof(EntityGeneController))]
    public sealed class EntityWaterStamina : MonoBehaviour
    {
        private const float SwimMoveDrainPerSec = 1.0f;
        private const float TreadWaterDrainPerSec = 0.45f;
        private const float LandRecoveryPerSec = 2.5f;
        private const float ShoreEscapeThreshold = 0.45f;

        private EntityGeneController _genes;
        private EntityStats _stats;
        private bool _initialized;

        public float Stamina { get; private set; } = 24f;
        public float MaxStamina { get; private set; } = 24f;
        public bool IsInWater { get; private set; }
        public float Ratio => MaxStamina > 0.001f ? Mathf.Clamp01(Stamina / MaxStamina) : 1f;

        /// <summary>水下呼吸、微生物或无移动能力的固着植物不走水中体力条。</summary>
        public bool IsExempt
        {
            get
            {
                if (_genes == null) return true;
                var cap = _genes.Capabilities;
                return cap.WaterBreathing > 0f || cap.IsMicrobe || cap.IsSessilePlant || (cap.BaseMoveSpeed <= 0f && cap.BaseSwimSpeed <= 0f);
            }
        }

        public bool IsExhausted => !IsExempt && Stamina <= 0.001f;
        public bool NeedsShoreEscape => !IsExempt && IsInWater && Ratio < ShoreEscapeThreshold;
        public bool ShouldShowBar => !IsExempt && (IsInWater || Ratio < 0.99f);

        private void Awake()
        {
            _genes = GetComponent<EntityGeneController>();
            _stats = GetComponent<EntityStats>();
        }

        public void RefreshMaxStamina()
        {
            if (_genes == null) return;
            var cap = _genes.Capabilities;
            float size = 1f;
            if (_stats != null && _stats.TryGet("size", out float s)) size = Mathf.Clamp(s, 0.45f, 3f);

            float newMax;
            float sizeStaminaMult = EntityAgeSizeModifiers.SizeWaterStaminaMultiplier(size);
            if (cap.BaseSwimSpeed > 0f)
                newMax = Mathf.Clamp((60f + cap.BaseSwimSpeed * 12f) * sizeStaminaMult, 50f, 145f);
            else
                newMax = Mathf.Clamp((18f + cap.BaseMoveSpeed * 2.2f) * sizeStaminaMult, 14f, 44f);

            if (!_initialized)
            {
                MaxStamina = newMax;
                Stamina = newMax;
                _initialized = true;
            }
            else if (Mathf.Abs(newMax - MaxStamina) > 0.5f)
            {
                float ratio = Ratio;
                MaxStamina = newMax;
                Stamina = Mathf.Clamp(ratio * newMax, 0f, newMax);
            }
        }

        public void Advance(float dt, bool submerged, bool onSeaIce, float immersionDepth, float horizontalSpeed)
        {
            if (dt <= 0f) return;
            RefreshMaxStamina();
            if (IsExempt)
            {
                IsInWater = false;
                Stamina = MaxStamina;
                return;
            }

            if (submerged && !onSeaIce)
            {
                IsInWater = true;
                float baseDrain = horizontalSpeed > 0.25f ? SwimMoveDrainPerSec : TreadWaterDrainPerSec;
                // 具备游泳基因的两栖/浅水实体体力消耗减半；呼吸道飞沫瘟疫使水中体力消耗增至 2.2x
                if (_genes.Capabilities.BaseSwimSpeed > 0f) baseDrain *= 0.5f;
                if (Ecology.EntityDiseaseHost.Read(this)?.HasRespiratoryPlague == true) baseDrain *= 2.2f;
                float depthMult = 1f + Mathf.Clamp01(immersionDepth / 2.5f) * 0.35f;
                Stamina = Mathf.Max(0f, Stamina - baseDrain * depthMult * dt);
            }
            else
            {
                IsInWater = false;
                if (Stamina < MaxStamina)
                    Stamina = Mathf.Min(MaxStamina, Stamina + LandRecoveryPerSec * dt);
            }
        }
    }
}
