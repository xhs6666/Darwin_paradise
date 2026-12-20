using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：单趟 O(N) 全局实体与基因统计聚合快照。
    /// 供全局统计页面按需采样使用，避免 UI 帧内反复遍历与 LINQ 分配。
    /// </summary>
    public sealed class GlobalStatisticsSnapshot
    {
        public sealed class GeneStatRow
        {
            public string DefinitionId;
            public string DisplayName;
            public GeneCategory Category;
            public int Tier;
            public int Carriers;
            public int Expressed;
            public int Failed;
            public float ValueSum;
            public float AverageValue => Carriers > 0 ? ValueSum / Carriers : 0f;
            public readonly HashSet<string> DistinctOrigins = new(StringComparer.Ordinal);
            public readonly Dictionary<string, int> StateCounts = new(StringComparer.Ordinal);
            public readonly Dictionary<string, int> FailureReasons = new(StringComparer.Ordinal);
        }

        public sealed class OriginStrainRow
        {
            public string OriginGeneId;
            public string DefinitionId;
            public string GeneDisplayName;
            public int StrainIndex;
            public string OriginEntityHexId;
            public string OriginEntityName;
            public bool OriginEntityAlive;
            public string FounderHexId;
            public string FounderName;
            public string FounderTemplate;
            public int Generation;
            public float DiscoveredGameTime;
            public string MutationKind;
            public int LivingCarriers;
            public int DirectFounderCarriers;
            public int CrossFounderCarriers;
            public readonly Dictionary<string, int> FounderBreakdown = new(StringComparer.Ordinal);
            public readonly HashSet<string> GroupIds = new(StringComparer.Ordinal);

            public string ReadableLabel => $"{GeneDisplayName} · 突变株 #{StrainIndex:D2}";
        }

        public sealed class FounderLineageRow
        {
            public string FounderHexId;
            public string FounderName;
            public string TemplateName;
            public bool FounderAlive;
            public int LivingDescendants;
            public int MaxGeneration;
            public int Infants, Adults, Elders;
            public int Producers, Consumers, Decomposers, Microbes;
            public int OriginatedStrainCount;
            public int ForeignOriginGenesCarried;
            public readonly List<OriginStrainRow> OriginatedStrains = new();
        }

        public sealed class EntityRow
        {
            public DarwinEntity Entity;
            public string DisplayName;
            public string EntityHexId;
            public AgeState Age;
            public string RoleLabel;
            public string StateLabel;
            public int Generation;
            public string FounderHexId;
            public string FounderName;
            // ★ 新增：所属种群 ID 与后续突变基因集合，供「按实体/按种群查看基因树」视图直接消费。
            public string GroupId;
            public bool IsDiseased;
            public bool IsControlParasitized;
            public readonly HashSet<string> GeneIds = new(StringComparer.Ordinal);
            public readonly HashSet<string> MutatedGeneIds = new(StringComparer.Ordinal);
            public readonly HashSet<string> OriginGeneIds = new(StringComparer.Ordinal);
        }

        public float SampleGameTime;
        public int TotalAlive;
        public int Infants, Adults, Elders;
        public int Producers, Consumers, Decomposers, Microbes, Unclassified;
        public int LandCount, WaterCount, AmphibiousCount;
        // ★ 新增：细分化食性生态位与基因等级（T1/T2/T3）演进统计，使生态位分化与高阶基因跃迁可观测。
        public int Herbivores, Carnivores, Omnivores, Scavengers, ActivePopulationCount;
        public int Tier1DistinctTypes, Tier2DistinctTypes, Tier3DistinctTypes;
        public int Tier2Carriers, Tier3Carriers;
        public int Tier1TotalSlots, Tier2TotalSlots, Tier3TotalSlots;
        public int HealthyCount, DiseasedCount, ControlledCount;
        public int SurvivalLineageCount;
        // ★ 新增（阶段 2.1 遥测）：特异性免疫、病死尸体/水域传播与动物食果种子播撒统计。
        public int AntibodyCarrierCount;
        public long TropismRejectCount, SpecificBlockCount, CrossBlockCount, ImmuneKillCount;
        public long CorpseTransmissions, WaterTransmissions, InfectedCorpsesRegistered, WaterZonesCreated;
        public long IngestedSeeds, DispersedSeedlings;
        public readonly Dictionary<string, int> DiseaseCounts = new(StringComparer.Ordinal);
        public readonly List<GeneStatRow> Genes = new();
        public readonly List<OriginStrainRow> Strains = new();
        public readonly List<FounderLineageRow> Founders = new();
        public readonly List<EntityRow> Entities = new();

        public static GlobalStatisticsSnapshot Build()
        {
            var snap = new GlobalStatisticsSnapshot
            {
                SampleGameTime = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f,
                TropismRejectCount = SpecificImmunityBank.TropismRejectCount,
                SpecificBlockCount = SpecificImmunityBank.SpecificBlockCount,
                CrossBlockCount = SpecificImmunityBank.CrossBlockCount,
                ImmuneKillCount = SpecificImmunityBank.ImmuneKillCount,
                CorpseTransmissions = DiseaseTransmissionSystem.CorpseTransmissions,
                WaterTransmissions = DiseaseTransmissionSystem.WaterTransmissions,
                InfectedCorpsesRegistered = DiseaseTransmissionSystem.InfectedCorpsesRegistered,
                WaterZonesCreated = DiseaseTransmissionSystem.WaterZonesCreated,
                IngestedSeeds = SeedCarrier.IngestedSeeds,
                DispersedSeedlings = SeedCarrier.DispersedSeedlings
            };

            var geneMap = new Dictionary<string, GeneStatRow>(StringComparer.Ordinal);
            foreach (var def in GeneDatabase.All)
            {
                var row = new GeneStatRow
                {
                    DefinitionId = def.Id,
                    DisplayName = string.IsNullOrWhiteSpace(def.DisplayName) ? def.Id : def.DisplayName,
                    Category = def.Category,
                    Tier = def.Tier
                };
                geneMap[def.Id] = row;
                snap.Genes.Add(row);
            }

            var aliveHexes = new HashSet<string>(StringComparer.Ordinal);
            var strainMap = new Dictionary<string, OriginStrainRow>(StringComparer.Ordinal);
            var founderMap = new Dictionary<string, FounderLineageRow>(StringComparer.Ordinal);
            var seenGeneIds = new HashSet<string>(StringComparer.Ordinal);
            var seenExpressedIds = new HashSet<string>(StringComparer.Ordinal);
            var seenOriginIds = new HashSet<string>(StringComparer.Ordinal);
            var activeGroups = new HashSet<string>(StringComparer.Ordinal);

            // 预加载已知始祖档案
            foreach (var rec in GlobalGeneOriginArchive.AllFounders.Values)
            {
                founderMap[rec.founderHexId] = new FounderLineageRow
                {
                    FounderHexId = rec.founderHexId,
                    FounderName = rec.displayName,
                    TemplateName = rec.templateName
                };
            }

            // 预加载已知基因来源档案
            foreach (var rec in GlobalGeneOriginArchive.AllOrigins.Values)
            {
                var geneDef = GeneDatabase.Get(rec.definitionId);
                var fRec = GlobalGeneOriginArchive.FindFounder(rec.founderHexId);
                strainMap[rec.originGeneId] = new OriginStrainRow
                {
                    OriginGeneId = rec.originGeneId,
                    DefinitionId = rec.definitionId,
                    GeneDisplayName = geneDef != null ? geneDef.DisplayName : rec.definitionId,
                    OriginEntityHexId = rec.originEntityHexId,
                    OriginEntityName = rec.originEntityName,
                    FounderHexId = rec.founderHexId,
                    FounderName = fRec != null ? fRec.displayName : rec.originEntityName,
                    FounderTemplate = fRec != null ? fRec.templateName : "自由投放",
                    Generation = rec.generation,
                    DiscoveredGameTime = rec.discoveredGameTime,
                    MutationKind = rec.mutationKind
                };
            }

            foreach (var entity in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(entity) || entity.Genes == null) continue;
                snap.TotalAlive++;
                string hex = entity.EnsureEntityHexId();
                aliveHexes.Add(hex);

                if (entity.HasTrait("survival_lineage")) snap.SurvivalLineageCount++;

                var genes = entity.Genes;
                switch (genes.CurrentAge)
                {
                    case AgeState.Infant: snap.Infants++; break;
                    case AgeState.Adult: snap.Adults++; break;
                    case AgeState.Elder: snap.Elders++; break;
                }

                bool isMicrobe = MicroorganismGeneLogic.IsMicroorganism(genes);
                var role = EcologyRoles.Classify(genes);
                string roleLabel;
                if (isMicrobe) { snap.Microbes++; roleLabel = "无实体微生物"; }
                else if (role == EcologyRole.Producer) { snap.Producers++; roleLabel = "生产者"; }
                else if (role == EcologyRole.Consumer) { snap.Consumers++; roleLabel = "消费者"; }
                else if (role == EcologyRole.Decomposer) { snap.Decomposers++; roleLabel = "分解者"; }
                else { snap.Unclassified++; roleLabel = "未分类"; }

                var habitat = SpawnHabitatRegistry.Resolve(genes.Evaluation);
                if (habitat == SpawnHabitat.Water) snap.WaterCount++;
                else if (habitat == SpawnHabitat.Amphibious) snap.AmphibiousCount++;
                else snap.LandCount++;

                // ★ 新增：细分化移动动物食性生态位（草食/肉食/杂食/食腐）。
                if (!isMicrobe && !genes.Capabilities.IsSessilePlant)
                {
                    if (EcologyQueries.Active(genes, "gene_scavenging") != null) snap.Scavengers++;
                    else
                    {
                        string diet = GeneCapabilities.Diet(genes);
                        if (diet == "herbivore") snap.Herbivores++;
                        else if (diet == "carnivore") snap.Carnivores++;
                        else snap.Omnivores++;
                    }
                }

                var diseaseHost = EntityDiseaseHost.Read(entity);
                var immunityBank = SpecificImmunityBank.Read(entity);
                if (immunityBank != null && immunityBank.HasAnyActiveAntibody()) snap.AntibodyCarrierCount++;
                bool diseased = diseaseHost != null && diseaseHost.IsDiseased;
                bool controlled = diseaseHost != null && diseaseHost.IsControlParasitized;
                if (controlled) snap.ControlledCount++;
                else if (diseased) snap.DiseasedCount++;
                else snap.HealthyCount++;

                if (diseased && !string.IsNullOrEmpty(diseaseHost.ActiveDiseaseName))
                {
                    snap.DiseaseCounts.TryGetValue(diseaseHost.ActiveDiseaseName, out int dc);
                    snap.DiseaseCounts[diseaseHost.ActiveDiseaseName] = dc + 1;
                }

                string founderId = string.IsNullOrEmpty(entity.FounderEntityHexId) ? hex : entity.FounderEntityHexId;
                if (!founderMap.TryGetValue(founderId, out var founderRow))
                {
                    founderRow = new FounderLineageRow
                    {
                        FounderHexId = founderId,
                        FounderName = string.IsNullOrWhiteSpace(entity.DisplayName) ? "初始实体" : entity.DisplayName,
                        TemplateName = string.IsNullOrWhiteSpace(entity.FounderTemplateName) ? "自由投放" : entity.FounderTemplateName
                    };
                    founderMap[founderId] = founderRow;
                }

                founderRow.LivingDescendants++;
                if (entity.Generation > founderRow.MaxGeneration) founderRow.MaxGeneration = entity.Generation;
                switch (genes.CurrentAge)
                {
                    case AgeState.Infant: founderRow.Infants++; break;
                    case AgeState.Adult: founderRow.Adults++; break;
                    case AgeState.Elder: founderRow.Elders++; break;
                }
                if (isMicrobe) founderRow.Microbes++;
                else if (role == EcologyRole.Producer) founderRow.Producers++;
                else if (role == EcologyRole.Consumer) founderRow.Consumers++;
                else if (role == EcologyRole.Decomposer) founderRow.Decomposers++;

                var stateCtrl = OptionalComponent.Read<EntityStateController>(entity);
                string stateLabel = stateCtrl?.Current?.displayName ?? "自由";
                var pop = OptionalComponent.Read<PopulationBehavior>(entity);
                string groupId = pop != null && pop.Active ? pop.GroupId : null;
                if (!string.IsNullOrEmpty(groupId)) activeGroups.Add(groupId);

                var entityRow = new EntityRow
                {
                    Entity = entity,
                    DisplayName = entity.DisplayName,
                    EntityHexId = hex,
                    Age = genes.CurrentAge,
                    RoleLabel = roleLabel,
                    StateLabel = stateLabel,
                    Generation = entity.Generation,
                    FounderHexId = founderId,
                    FounderName = founderRow.FounderName,
                    GroupId = groupId ?? "",
                    IsDiseased = diseased,
                    IsControlParasitized = controlled
                };

                seenGeneIds.Clear();
                seenExpressedIds.Clear();
                seenOriginIds.Clear();

                bool hasTier2 = false, hasTier3 = false;
                if (genes.Evaluation?.Genes != null)
                {
                    var evalGenes = genes.Evaluation.Genes;
                    for (int i = 0; i < evalGenes.Count; i++)
                    {
                        var ev = evalGenes[i];
                        if (ev.Definition == null) continue;
                        string defId = ev.Definition.Id;
                        entityRow.GeneIds.Add(defId);
                        if (ev.IsActive)
                        {
                            int tier = ev.Definition.Tier;
                            if (tier <= 1) snap.Tier1TotalSlots++;
                            else if (tier == 2) { snap.Tier2TotalSlots++; hasTier2 = true; }
                            else { snap.Tier3TotalSlots++; hasTier3 = true; }
                        }

                        if (geneMap.TryGetValue(defId, out var gRow))
                        {
                            if (seenGeneIds.Add(defId))
                            {
                                gRow.Carriers++;
                                gRow.ValueSum += ev.Gene.Value;
                            }
                            if (ev.IsActive)
                            {
                                if (seenExpressedIds.Add(defId)) gRow.Expressed++;
                                if (ev.State != null)
                                {
                                    string stName = string.IsNullOrEmpty(ev.State.DisplayName) ? ev.State.StateId : ev.State.DisplayName;
                                    gRow.StateCounts.TryGetValue(stName, out int sc);
                                    gRow.StateCounts[stName] = sc + 1;
                                }
                            }
                            else
                            {
                                string reason = GeneFailureReasons.Summary(ev);
                                if (!string.IsNullOrEmpty(reason))
                                {
                                    gRow.FailureReasons.TryGetValue(reason, out int fc);
                                    gRow.FailureReasons[reason] = fc + 1;
                                }
                            }
                        }

                        string originId = ev.Gene.OriginGeneId;
                        if (!string.IsNullOrEmpty(originId))
                        {
                            entityRow.OriginGeneIds.Add(originId);
                            entityRow.MutatedGeneIds.Add(defId);
                            if (geneMap.TryGetValue(defId, out var gr)) gr.DistinctOrigins.Add(originId);

                            if (!strainMap.TryGetValue(originId, out var strain))
                            {
                                strain = new OriginStrainRow
                                {
                                    OriginGeneId = originId,
                                    DefinitionId = defId,
                                    GeneDisplayName = ev.Definition.DisplayName,
                                    OriginEntityHexId = originId.Length > 8 ? originId.Substring(0, 8) : hex,
                                    OriginEntityName = entity.DisplayName,
                                    FounderHexId = founderId,
                                    FounderName = founderRow.FounderName,
                                    FounderTemplate = founderRow.TemplateName,
                                    Generation = entity.Generation
                                };
                                strainMap[originId] = strain;
                            }

                            if (seenOriginIds.Add(originId))
                            {
                                strain.LivingCarriers++;
                                if (string.Equals(strain.FounderHexId, founderId, StringComparison.Ordinal))
                                    strain.DirectFounderCarriers++;
                                else
                                {
                                    strain.CrossFounderCarriers++;
                                    founderRow.ForeignOriginGenesCarried++;
                                }
                                strain.FounderBreakdown.TryGetValue(founderRow.FounderName, out int fb);
                                strain.FounderBreakdown[founderRow.FounderName] = fb + 1;
                                if (!string.IsNullOrEmpty(groupId)) strain.GroupIds.Add(groupId);
                            }
                        }
                    }
                }

                if (hasTier2) snap.Tier2Carriers++;
                if (hasTier3) snap.Tier3Carriers++;
                snap.Entities.Add(entityRow);
            }

            snap.ActivePopulationCount = activeGroups.Count;
            foreach (var g in snap.Genes)
            {
                g.Failed = Mathf.Max(0, g.Carriers - g.Expressed);
                if (g.Carriers > 0)
                {
                    if (g.Tier <= 1) snap.Tier1DistinctTypes++;
                    else if (g.Tier == 2) snap.Tier2DistinctTypes++;
                    else snap.Tier3DistinctTypes++;
                }
            }

            // 为每个基因的变异株系分配可读编号 (#01, #02...)，并回填始祖存活与起源株系清单
            var strainCounters = new Dictionary<string, int>(StringComparer.Ordinal);
            var sortedStrains = new List<OriginStrainRow>(strainMap.Values);
            sortedStrains.Sort((a, b) =>
            {
                int cmp = b.LivingCarriers.CompareTo(a.LivingCarriers);
                return cmp != 0 ? cmp : a.DiscoveredGameTime.CompareTo(b.DiscoveredGameTime);
            });
            for (int i = 0; i < sortedStrains.Count; i++)
            {
                var s = sortedStrains[i];
                s.OriginEntityAlive = aliveHexes.Contains(s.OriginEntityHexId);
                strainCounters.TryGetValue(s.DefinitionId, out int idx);
                idx++;
                strainCounters[s.DefinitionId] = idx;
                s.StrainIndex = idx;
                snap.Strains.Add(s);

                if (!string.IsNullOrEmpty(s.FounderHexId) && founderMap.TryGetValue(s.FounderHexId, out var f))
                {
                    f.OriginatedStrainCount++;
                    f.OriginatedStrains.Add(s);
                }
            }

            foreach (var f in founderMap.Values)
            {
                f.FounderAlive = aliveHexes.Contains(f.FounderHexId);
                snap.Founders.Add(f);
            }
            snap.Founders.Sort((a, b) => b.LivingDescendants.CompareTo(a.LivingDescendants));
            snap.Genes.Sort((a, b) => b.Carriers.CompareTo(a.Carriers));
            // ★ 适配：按需采样快照时同步记录时间序列趋势点。
            GlobalGeneTrendHistory.RecordFromSnapshot(snap);
            return snap;
        }
    }
}
