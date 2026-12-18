using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：微生物宿主靶向配置（由 64 位抗原哈希确定性生成，圈定可感染的宿主基因与数值区间）。
    /// 运行时通过 ulong 位掩码执行 O(1) 匹配，零字符串分配、零字典查找。
    /// </summary>
    public struct MicrobeTropismProfile
    {
        public ulong AntigenHash;
        public uint EpitopeFamily;
        public uint ExactStrain;
        public ulong RequiredGeneMask;
        public int PrimaryGeneBit;
        public int SecondaryGeneBit;
        public bool UseValueBand;
        public float BandMin;
        public float BandMax;
        public string DerivedDiseaseId;

        public bool IsValid => AntigenHash != 0UL && RequiredGeneMask != 0UL;
    }

    /// <summary>
    /// ★ 新增：64 位双层抗原哈希与 O(1) 基因位掩码靶向引擎。
    /// - 高 32 位 (EpitopeFamily)：基因 ID + 基因值步长 20 粗量化，决定表位家族与宿主靶向范围；
    /// - 低 32 位 (ExactStrain)：基因 ID + 基因值步长 5 细量化，决定精确毒株身份。
    /// 微幅漂变保留高 32 位实现交叉免疫，大幅变异改变高 32 位实现免疫逃逸与跨物种跳跃。
    /// </summary>
    public static class AntigenHashUtility
    {
        public const int MaxGeneBits = 64;

        // 18 个具有鲜明生态位区分度的宿主受体基因池
        private static readonly string[] ReceptorGeneIds =
        {
            // 植物/林木类 (0..5)
            "gene_photosynthesis",
            "gene_woody_trunk",
            "gene_canopy_branching",
            "gene_fruit_seed",
            "gene_aquatic_autotrophy",
            "gene_mineral_autotrophy",
            // 运动/栖息类 (6..9)
            "gene_locomotion",
            "gene_swimming",
            "gene_aquatic_respiration",
            "gene_environment",
            // 食性/行为类 (10..14)
            "gene_heterotrophy",
            "gene_scavenging",
            "gene_feeding_preference",
            "gene_population",
            "gene_territory",
            // 繁殖/生理类 (15..17)
            "gene_oviparous",
            "gene_viviparous",
            "gene_nervous_system"
        };

        private static readonly Dictionary<string, int> GeneBitMap = new(StringComparer.Ordinal);
        private static readonly string[] BitToGeneId = new string[MaxGeneBits];
        private static int _nextBitIndex;
        private static int[] _receptorBits;
        private static bool _initialized;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            GeneBitMap.Clear();
            Array.Clear(BitToGeneId, 0, BitToGeneId.Length);
            _nextBitIndex = 0;
            _receptorBits = null;
            _initialized = false;
        }

        private static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            _receptorBits = new int[ReceptorGeneIds.Length];
            for (int i = 0; i < ReceptorGeneIds.Length; i++)
                _receptorBits[i] = GetOrAssignGeneBit(ReceptorGeneIds[i]);
        }

        public static int GetOrAssignGeneBit(string geneId)
        {
            if (string.IsNullOrEmpty(geneId)) return -1;
            if (GeneBitMap.TryGetValue(geneId, out int idx)) return idx;
            if (_nextBitIndex >= MaxGeneBits) return (Math.Abs(geneId.GetHashCode()) % MaxGeneBits);
            idx = _nextBitIndex++;
            GeneBitMap[geneId] = idx;
            BitToGeneId[idx] = geneId;
            return idx;
        }

        public static string GetGeneIdByBit(int bit)
        {
            if (bit < 0 || bit >= MaxGeneBits) return "";
            return BitToGeneId[bit] ?? "";
        }

        /// <summary>计算实体的 64 位活跃基因位掩码与基因值快照（仅在 LogicRevision 变更时调用）。</summary>
        public static ulong BuildHostGeneSnapshot(Genome genome, float[] geneValuesBuffer)
        {
            EnsureInitialized();
            if (geneValuesBuffer != null)
                Array.Clear(geneValuesBuffer, 0, geneValuesBuffer.Length);
            if (genome?.Genes == null) return 0UL;

            ulong mask = 0UL;
            var list = genome.Genes;
            for (int i = 0; i < list.Count; i++)
            {
                var g = list[i];
                if (g == null || !g.Enabled || string.IsNullOrEmpty(g.DefinitionId)) continue;
                int bit = GetOrAssignGeneBit(g.DefinitionId);
                if (bit < 0 || bit >= MaxGeneBits) continue;
                mask |= 1UL << bit;
                if (geneValuesBuffer != null && bit < geneValuesBuffer.Length)
                    geneValuesBuffer[bit] = Mathf.Clamp(g.Value, 0f, 100f);
            }
            return mask;
        }

        /// <summary>根据微生物所有启用基因及其基因值生成 64 位双层抗原哈希与宿主靶向配置。</summary>
        public static MicrobeTropismProfile ComputeMicrobeProfile(Genome genome, string activeParasiteStateId)
        {
            EnsureInitialized();
            var profile = new MicrobeTropismProfile { PrimaryGeneBit = -1, SecondaryGeneBit = -1 };
            if (genome?.Genes == null || genome.Genes.Count == 0) return profile;

            // 栈上收集按位索引有序的基因值（避免 List/Sort 堆分配）
            Span<int> presentBits = stackalloc int[MaxGeneBits];
            Span<float> bitValues = stackalloc float[MaxGeneBits];
            for (int i = 0; i < MaxGeneBits; i++) presentBits[i] = 0;

            var list = genome.Genes;
            for (int i = 0; i < list.Count; i++)
            {
                var g = list[i];
                if (g == null || !g.Enabled || string.IsNullOrEmpty(g.DefinitionId)) continue;
                int bit = GetOrAssignGeneBit(g.DefinitionId);
                if (bit < 0 || bit >= MaxGeneBits) continue;
                presentBits[bit] = 1;
                bitValues[bit] = Mathf.Clamp(g.Value, 0f, 100f);
            }

            uint familyHash = 2166136261u;
            uint strainHash = 2166136261u;
            int count = 0;
            for (int bit = 0; bit < MaxGeneBits; bit++)
            {
                if (presentBits[bit] == 0) continue;
                count++;
                uint qCoarse = (uint)Mathf.Clamp(Mathf.RoundToInt(bitValues[bit] / 20f), 0, 5);
                uint qFine = (uint)Mathf.Clamp(Mathf.RoundToInt(bitValues[bit] / 5f), 0, 20);

                unchecked
                {
                    familyHash = (familyHash ^ (uint)bit) * 16777619u;
                    familyHash = (familyHash ^ qCoarse) * 16777619u;

                    strainHash = (strainHash ^ (uint)bit) * 16777619u;
                    strainHash = (strainHash ^ qFine) * 16777619u;
                }
            }

            if (count == 0) return profile;
            if (familyHash == 0u) familyHash = 1u;
            if (strainHash == 0u) strainHash = 1u;

            profile.EpitopeFamily = familyHash;
            profile.ExactStrain = strainHash;
            profile.AntigenHash = ((ulong)familyHash << 32) | strainHash;

            // ─── 哈希 → 宿主基因靶向算法（Host Tropism） ───
            bool isControlParasite = activeParasiteStateId == "control_parasitism";
            int poolStart = isControlParasite ? 6 : 0; // 控制寄生仅靶向移动动物受体池
            int poolSpan = ReceptorGeneIds.Length - poolStart;

            int primarySlot = poolStart + (int)(Mix32(familyHash) % (uint)poolSpan);
            int primaryBit = _receptorBits[primarySlot];
            ulong reqMask = 1UL << primaryBit;
            int secondaryBit = -1;

            // 35% 概率追加第二个兼容协同受体基因（窄谱专一病原）
            if ((Mix32(familyHash ^ 0x9E3779B9u) % 100u) < 35u)
            {
                int candSlot = poolStart + (int)(Mix32(familyHash ^ 0x85EBCA6Bu) % (uint)poolSpan);
                if (candSlot != primarySlot && IsCompatibleReceptorPair(primarySlot, candSlot))
                {
                    secondaryBit = _receptorBits[candSlot];
                    reqMask |= 1UL << secondaryBit;
                }
            }

            // 50% 概率为主受体基因附加敏感值区间（宽 44~68），推动宿主基因值定向演化避病
            bool useBand = (Mix32(familyHash ^ 0xC2B2AE35u) & 1u) == 1u;
            float center = (Mix32(familyHash ^ 0x27D4EB2Fu) % 81u) + 10f; // 10 ~ 90
            float halfW = 22f + (Mix32(familyHash ^ 0x165667B1u) % 13u);  // 22 ~ 34

            profile.PrimaryGeneBit = primaryBit;
            profile.SecondaryGeneBit = secondaryBit;
            profile.RequiredGeneMask = reqMask;
            profile.UseValueBand = useBand;
            profile.BandMin = Mathf.Max(0f, center - halfW);
            profile.BandMax = Mathf.Min(100f, center + halfW);

            // 根据寄生主分支与哈希低位派生 7 大致病型
            bool targetsPlant = primarySlot <= 5;
            profile.DerivedDiseaseId = ResolveDerivedDiseaseId(activeParasiteStateId, targetsPlant, strainHash);
            return profile;
        }

        /// <summary>O(1) 判定目标宿主是否落入该微生物的靶向感染范围内。</summary>
        public static bool MatchesTropism(in MicrobeTropismProfile tropism, ulong hostGeneMask, float[] hostGeneValues)
        {
            if (!tropism.IsValid) return true;
            if ((hostGeneMask & tropism.RequiredGeneMask) != tropism.RequiredGeneMask) return false;
            if (tropism.UseValueBand && tropism.PrimaryGeneBit >= 0 && hostGeneValues != null && tropism.PrimaryGeneBit < hostGeneValues.Length)
            {
                float v = hostGeneValues[tropism.PrimaryGeneBit];
                if (v < tropism.BandMin || v > tropism.BandMax) return false;
            }
            return true;
        }

        private static bool IsCompatibleReceptorPair(int slotA, int slotB)
        {
            bool plantA = slotA <= 5;
            bool plantB = slotB <= 5;
            // 不允许植物固着基因与动物移动/卵胎生基因矛盾组合
            if (plantA != plantB) return false;
            // 不允许卵生(15)与胎生(16)同时要求
            if ((slotA == 15 && slotB == 16) || (slotA == 16 && slotB == 15)) return false;
            return true;
        }

        private static string ResolveDerivedDiseaseId(string activeParasiteStateId, bool targetsPlant, uint strainHash)
        {
            if (targetsPlant) return "vascular_wilt";
            if (activeParasiteStateId == "control_parasitism") return "neuro_parasitism";
            if (activeParasiteStateId == "health_parasitism")
            {
                return (strainHash % 10u) switch
                {
                    0 or 1 => "respiratory_plague",
                    2 => "thermo_hypersensitivity",
                    _ => "hemorrhagic_fever"
                };
            }
            // nutrient_parasitism 或默认分支
            return (strainHash % 10u) switch
            {
                0 or 1 => "respiratory_plague",
                2 => "reproductive_sterility",
                3 => "thermo_hypersensitivity",
                _ => "nutrient_blight"
            };
        }

        private static uint Mix32(uint x)
        {
            unchecked
            {
                x ^= x >> 16;
                x *= 0x7FEB352Du;
                x ^= x >> 15;
                x *= 0x846CA68Bu;
                x ^= x >> 16;
                return x;
            }
        }
    }
}
