using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Logic
{
    /// <summary>
    /// ★ 新增：无实体微生物基因逻辑（细菌/病毒类生物）。
    /// 屏蔽实体物理碰撞体与三维形体依赖，固定无性繁殖，并确保自带多胎基因与宿主寄生行为组件。
    /// </summary>
    public sealed class MicroorganismGeneLogic : IGeneLogic
    {
        private EntityGeneController _controller;
        private bool _ensuredCompanionGenes;
        private bool _appliedIncorporeal;

        public static bool IsMicroorganism(EntityGeneController genes)
        {
            if (genes?.Evaluation == null) return false;
            var doc = DiseaseEntityStateRegistry.Current;
            return EcologyQueries.Active(genes, doc.microorganismGeneId) != null;
        }

        public static void EnsureCompanionGenes(EntityGeneController controller)
        {
            if (controller?.Genome == null || WorldAuthority.IsReplica) return;
            var doc = DiseaseEntityStateRegistry.Current;
            bool changed = false;

            if (!System.Linq.Enumerable.Any(controller.Genome.FindByDefinition(doc.asexualGeneId)))
            {
                var def = GeneDatabase.Get(doc.asexualGeneId);
                if (def != null)
                {
                    controller.Genome.Add(GeneInstance.Create(def.Id, 20f, def.Tier));
                    changed = true;
                }
            }

            // ★ 适配：固定无性繁殖；若同时携带主繁殖基因，压回无性分支区间。
            foreach (var mainRepro in controller.Genome.FindByDefinition("gene_reproduction"))
            {
                if (mainRepro.Value > 40f)
                {
                    mainRepro.Value = 20f;
                    changed = true;
                }
            }

            if (!System.Linq.Enumerable.Any(controller.Genome.FindByDefinition(doc.multipleBirthGeneId)))
            {
                var def = GeneDatabase.Get(doc.multipleBirthGeneId);
                if (def != null)
                {
                    controller.Genome.Add(GeneInstance.Create(def.Id, 60f, def.Tier));
                    changed = true;
                }
            }

            if (changed) controller.Recalculate();
        }

        public static void ApplyIncorporealPhysics(EntityGeneController controller)
        {
            if (controller == null) return;
            foreach (var col in controller.GetComponentsInChildren<Collider>(true))
            {
                if (col != null && col.enabled) col.enabled = false;
            }

            var rb = controller.GetComponent<Rigidbody>();
            if (rb != null && (!rb.isKinematic || rb.detectCollisions))
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
                rb.detectCollisions = false;
                rb.isKinematic = true;
            }
        }

        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            _controller = controller;
            if (controller == null) return;
            if (!_ensuredCompanionGenes)
            {
                _ensuredCompanionGenes = true;
                EnsureCompanionGenes(controller);
            }
            ApplyIncorporealPhysics(controller);
            _appliedIncorporeal = true;
        }

        public void OnUpdate(float deltaTime)
        {
            if (_controller == null) return;
            if (!_appliedIncorporeal || _controller.GetComponent<Rigidbody>()?.isKinematic == false)
            {
                ApplyIncorporealPhysics(_controller);
                _appliedIncorporeal = true;
            }
        }

        public string GetTooltipInfo() => "无实体微生物：无物理碰撞与实体形态，固定无性繁殖并自带多胎基因";
    }
}
