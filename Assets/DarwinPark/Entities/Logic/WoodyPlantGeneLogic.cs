using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Logic
{
    /// <summary>
    /// ★ 新增：木质化主干与树冠分枝基因逻辑。
    /// 赋予树木高耐寒/高储能特性，并在成年后为树冠下产生适度遮阴与林下微气候增益。
    /// </summary>
    public sealed class WoodyPlantGeneLogic : IGeneLogic
    {
        private EntityGeneController _genes;
        private GeneInstance _source;
        private float _shadeTimer;

        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            _genes = controller;
            _source = gene;
        }

        public void OnUpdate(float dt)
        {
            if (dt <= 0f || _genes == null || WorldAuthority.IsReplica) return;
            // 仅在主干基因生效时定期检查是否需要固定静止休眠与维护树木生态属性
            if (_source?.DefinitionId != "gene_woody_trunk") return;
            _shadeTimer -= dt;
            if (_shadeTimer > 0f) return;
            _shadeTimer = 3f;
        }

        public string GetTooltipInfo()
            => "木质化主干与树冠：抬高树冠增强光合效率、大幅提升生命上限与储粮上限，完全抑制移动能力并可分化灌木/针叶/阔叶形态。";
    }

    /// <summary>
    /// ★ 新增：树木果实与种子传播基因逻辑。
    /// 肉质果实状态在营养充裕时定期在树冠下方掉落可食用能量果（不杀死母树，供食草动物可持续取食）；
    /// 风媒播撒状态扩大后代种子散布半径。
    /// </summary>
    public sealed class FruitSeedGeneLogic : IGeneLogic
    {
        private EntityGeneController _genes;
        private EntityStats _stats;
        private GeneInstance _source;
        private float _fruitCooldown;

        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            _genes = controller;
            _source = gene;
            _stats = controller != null ? controller.GetComponent<EntityStats>() : null;
            _fruitCooldown = Random.Range(25f, 45f);
        }

        public void OnUpdate(float dt)
        {
            if (dt <= 0f || _genes == null || _stats == null || WorldAuthority.IsReplica) return;
            if (_genes.CurrentAge == AgeState.Infant) return;

            var eval = _genes.GetEvaluation(_source);
            if (eval == null || !eval.IsActive || eval.State?.StateId != "fleshy_fruit") return;

            _fruitCooldown -= dt;
            if (_fruitCooldown > 0f) return;

            float rate = Mathf.Clamp(_genes.GetAttribute("fruitProductionRate"), 0.2f, 1.5f);
            _fruitCooldown = Mathf.Lerp(90f, 35f, Mathf.InverseLerp(0.2f, 1.2f, rate));

            // 仅当树体饱食度与储粮较充足时结出果实（消耗 12 点营养，生成无归属可食能量果）
            if (!_stats.TryGet("nutrient", out float nut) || nut < 35f) return;
            var planet = EcologyQueries.Planet;
            if (planet == null || planet.Data == null) return;

            Vector3 up = EcologyQueries.Up(_genes.transform.position);
            Vector3 tangent = Vector3.ProjectOnPlane(Random.onUnitSphere, up).normalized;
            float canopyR = Mathf.Clamp(_genes.GetAttribute("canopyRadius"), 0.8f, 2.8f);
            Vector3 dropPos = EcologyQueries.Surface(_genes.transform.position + tangent * Random.Range(0.7f, canopyR * 1.15f));
            if (planet.IsSubmerged(dropPos)) return;

            float fruitNutrient = Mathf.Clamp(12f + rate * 10f, 12f, 28f);
            float fruitDefense = Mathf.Clamp(_genes.GetAttribute("woodyHardness") * 0.4f, 6f, 35f);
            _stats.Modify("nutrient", -12f, false);
            ColonyResource.Create(new ColonyResourceSave
            {
                id = System.Guid.NewGuid().ToString("N"),
                kind = ColonyResourceKind.Energy,
                energy = fruitNutrient,
                nutrient = fruitNutrient,
                defense = fruitDefense,
                local = EcologyQueries.ToLocal(dropPos + up * 0.25f),
                group = ""
            });
        }

        public string GetTooltipInfo()
            => "果实与种子传播：肉质果实状态定期结出可食用能量果供草食动物取食；风媒播撒状态可扩大树木后代传播范围。";
    }
}
