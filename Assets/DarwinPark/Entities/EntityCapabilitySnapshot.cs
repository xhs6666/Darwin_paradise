using DarwinPark.Genetics;

namespace DarwinPark.Entities
{
    /// <summary>
    /// ★ 新增：实体热路径强类型能力快照（值类型 struct，零堆分配）。
    /// 仅在基因评估（Recalculate / CommitEvaluation）变化时重建，
    /// 消除 PlanetGroundPhysics、LocomotionGeneLogic、EntityEnvironmentHazard 每帧反复字符串字典查表。
    /// </summary>
    public struct EntityCapabilitySnapshot
    {
        public float BaseMoveSpeed;
        public float BaseSwimSpeed;
        public float WaterBreathing;
        public float ImmuneResistance;

        private byte _flags;
        private const byte FlagMicrobe = 1 << 0;
        private const byte FlagStrictlyAquatic = 1 << 1;
        private const byte FlagWoody = 1 << 2;
        private const byte FlagPureAutotroph = 1 << 3;
        private const byte FlagHasLocomotion = 1 << 4;

        public bool IsMicrobe => (_flags & FlagMicrobe) != 0;
        public bool IsStrictlyAquatic => (_flags & FlagStrictlyAquatic) != 0;
        public bool IsWoody => (_flags & FlagWoody) != 0;
        public bool IsPureAutotroph => (_flags & FlagPureAutotroph) != 0;
        public bool HasLocomotion => (_flags & FlagHasLocomotion) != 0;
        public bool IsSessilePlant => (IsPureAutotroph || IsWoody) && !HasLocomotion && BaseMoveSpeed <= 0f;

        public static EntityCapabilitySnapshot Build(GenomeEvaluation evaluation)
        {
            var snap = default(EntityCapabilitySnapshot);
            if (evaluation == null) return snap;

            var attrs = evaluation.Attributes;
            if (attrs != null)
            {
                attrs.TryGetValue("moveSpeed", out snap.BaseMoveSpeed);
                attrs.TryGetValue("swimSpeed", out snap.BaseSwimSpeed);
                attrs.TryGetValue("waterBreathing", out snap.WaterBreathing);
                attrs.TryGetValue("immuneResistance", out snap.ImmuneResistance);
            }

            bool hasAuto = false, hasHetero = false, hasLoco = false, isMicrobe = false, isWoody = false;
            var genes = evaluation.Genes;
            if (genes != null)
            {
                for (int i = 0; i < genes.Count; i++)
                {
                    var g = genes[i];
                    if (!g.IsActive || g.Definition == null) continue;
                    string id = g.Definition.Id;
                    if (id == "gene_microorganism") isMicrobe = true;
                    else if (id == "gene_woody_trunk") isWoody = true;
                    else if (id == "gene_locomotion") hasLoco = true;
                    else if (id == "gene_heterotrophy") hasHetero = true;
                    else if (id == "gene_photosynthesis" || id == "gene_mineral_autotrophy" || id == "gene_aquatic_autotrophy")
                        hasAuto = true;
                }
            }

            byte flags = 0;
            if (isMicrobe) flags |= FlagMicrobe;
            if (isWoody) flags |= FlagWoody;
            if (hasLoco) flags |= FlagHasLocomotion;
            if (hasAuto && !hasHetero) flags |= FlagPureAutotroph;
            if (snap.WaterBreathing > 0f && SpawnHabitatRegistry.Resolve(evaluation) == SpawnHabitat.Water)
                flags |= FlagStrictlyAquatic;

            snap._flags = flags;
            return snap;
        }
    }
}
