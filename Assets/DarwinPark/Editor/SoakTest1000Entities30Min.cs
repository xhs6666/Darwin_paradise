using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Simulation;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using DarwinPark.UI;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    /// <summary>
    /// ★ 新增：1000 初始实体 30 分钟长时压测（每 3 分钟记录一次，共 11 个检查点：0m~30m）。
    /// 新增全维度计算统计项：ManagedHeapMB、活跃/休眠刚体数、Physics.Processing/MainThread 耗时、
    /// 生态位（含草本/树木/消费者/分解者/微生物）、健康/患病/寄生控制及 6 类累计死亡归因。
    /// </summary>
    [InitializeOnLoad]
    public static class SoakTest1000Entities30Min
    {
        private const string SessionKey = "DarwinPark.SoakTest1000_30Min";
        private const double TotalDurationSeconds = 7200.0;   // 120 分钟（2 小时）
        private const double IntervalSeconds = 180.0;         // 每 3 分钟记录一次（0m, 3m, 6m, ..., 120m）
        private const int TotalCheckpoints = 40;              // 0..40 共 41 个采样点
        private static bool _started;

        private static string OutputDir => Path.GetFullPath("Artifacts/SoakTest1000_30Min");

        private sealed class CheckpointRecord
        {
            public int MinuteMark;
            public double ElapsedRealSeconds;
            public float GameTimeSeconds;
            public int SampledFrames;
            public double MeanFps;
            public double MeanFrameMs;
            public double P95FrameMs;
            public double P99FrameMs;
            public double OnePercentLowFps;
            public double GcKbPerFrame;
            public double ManagedHeapMb;
            public double PhysicsMsPerFrame;
            public double MainThreadMsPerFrame;
            public int ActiveBodies;
            public int SleepingBodies;
            public int ResourceCount;
            public int TotalAlive;
            public int Infants;
            public int Adults;
            public int Elders;
            public int Producers;
            public int Consumers;
            public int Decomposers;
            public int Microbes;
            public int WoodyTrees;
            public int Healthy;
            public int Diseased;
            public int Controlled;
            public long DeathStarvation;
            public long DeathLifespan;
            public long DeathCombat;
            public long DeathTemperature;
            public long DeathDrowning;
            public long DeathDisease;
            // ★ 新增：基因变化与多样性检测项
            public double AvgGenesPerEntity;
            public int DistinctGeneTypes;
            public int DistinctGenomes;
            public double MeanGeneValue;
            public double StdGeneValue;
            public long MutationRounds;
            public int ImmuneCarriers;
            public int OviparousCarriers;
            // ★ 新增：个体变化检测项（体型/世代/生理状态/腐解/冰期/网格复用）
            public double MeanSize;
            public double MinSize;
            public double MaxSize;
            public double StdSize;
            public double MeanGeneration;
            public int MaxGeneration;
            public double MeanNutrient;
            public double MeanHealth;
            public int IncubatingEggs;
            public long DecayedResources;
            public int IceAgeActive;
            public long MeshBuilds;
            public long MeshReuses;
            // ★ 新增：消费者人口统计学指标（出生数/幼体夭折数/成年怀孕率/消费者实时占比）
            public long ConsumerBirths;
            public long ConsumerJuvenileDeaths;
            public double ConsumerPregnantPct;
            public double ConsumerSharePct;
            // ★ 新增：分动植物、分时间段出生率/死亡率与动物专属死因（基于 EcologyDemographicsTracker 快照差值）
            public DemographicSnapshot DemoSnap;
            public long IntAnimalBirths;
            public long IntAnimalDeaths;
            public long IntAnimalJuvDeaths;
            public long IntPlantBirths;
            public long IntPlantDeaths;
            public long IntMicrobeBirths;
            public long IntMicrobeDeaths;
            public double IntAnimalBirthRatePct;
            public double IntAnimalDeathRatePct;
            public double IntAnimalNetGrowthPct;
            public double IntAnimalJuvMortPct;
            public double IntPlantBirthRatePct;
            public double IntPlantDeathRatePct;
            public double IntPlantNetGrowthPct;
            public string IntAnimalCauses;
            // ★ 新增（阶段 2.1 遥测）：特异性免疫、病死尸体/水域传播与动物食果播撒种子统计。
            public int AntibodyCarriers;
            public long TropismRejects;
            public long SpecificBlocks;
            public long CrossBlocks;
            public long ImmuneKills;
            public long InfectedCorpsesReg;
            public long CorpseChecks;
            public long CorpseTransmissions;
            public long WaterZonesCreated;
            public long WaterChecks;
            public long WaterTransmissions;
            public long IngestedSeeds;
            public long DispersedSeedlings;
            public long LostSeeds;
            public long FailedSeedDeposits;
            public int PendingSeeds;
            // ★ 新增：生态位细分演替与基因等级（T1/T2/T3）演进观测指标。
            public int Herbivores;
            public int Carnivores;
            public int Omnivores;
            public int Scavengers;
            public int LandEntities;
            public int AmphibiousEntities;
            public int WaterEntities;
            public int ActivePopulations;
            public int Tier1Types;
            public int Tier2Types;
            public int Tier3Types;
            public int Tier2Carriers;
            public int Tier3Carriers;
            public double AvgTier2Genes;
            public double AvgTier3Genes;
            public string NewlyUnlockedHighTier;
        }

        static SoakTest1000Entities30Min()
        {
            EditorApplication.update += () =>
            {
                if (!_started && Application.isPlaying && SessionState.GetBool(SessionKey, false) && LanSession.Instance != null)
                {
                    _started = true;
                    LanSession.Instance.StartCoroutine(RunRoutine(exitOnFinish: Application.isBatchMode));
                }
            };
        }

        [MenuItem("DarwinPark/Performance/Run 1000-Entity 30-Min Soak Test")]
        public static void RunFromMenu()
        {
            _started = false;
            SessionState.SetBool(SessionKey, true);
            if (!Application.isPlaying)
            {
                EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
                EditorApplication.EnterPlaymode();
            }
            else if (LanSession.Instance != null)
            {
                _started = true;
                LanSession.Instance.StartCoroutine(RunRoutine(exitOnFinish: false));
            }
        }

        public static void RunBatch()
        {
            Application.runInBackground = true;
            _started = false;
            SessionState.SetBool(SessionKey, true);
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
            EditorApplication.EnterPlaymode();
        }

        private static IEnumerator RunRoutine(bool exitOnFinish)
        {
            Directory.CreateDirectory(OutputDir);
            string csvPath = Path.Combine(OutputDir, "checkpoints.csv");
            string logPath = Path.Combine(OutputDir, "checkpoints.log");
            string statusPath = Path.Combine(OutputDir, "status.txt");
            string reportPath = Path.Combine(OutputDir, "report.md");

            File.WriteAllText(statusPath, "INITIALIZING");
            File.WriteAllText(csvPath,
                "Minute,ElapsedRealSec,GameTimeSec,SampledFrames,MeanFPS,MeanMs,P95Ms,P99Ms,Low1PctFPS,GcKBPerFrame," +
                "ManagedHeapMB,PhysicsMs,MainThreadMs,ActiveBodies,SleepingBodies,Resources," +
                "TotalAlive,Infants,Adults,Elders,Producers,Consumers,Decomposers,Microbes,WoodyTrees," +
                "Healthy,Diseased,Controlled,DeathStarv,DeathLife,DeathCombat,DeathTemp,DeathDrown,DeathDisease," +
                "AvgGenes,DistinctGeneTypes,DistinctGenomes,MeanGeneVal,StdGeneVal,MutationRounds,ImmuneCarriers,OviparousCarriers," +
                "MeanSize,MinSize,MaxSize,StdSize,MeanGen,MaxGen,MeanNutrient,MeanHealth,IncubatingEggs,DecayedRes,IceAge,MeshBuilds,MeshReuses," +
                "ConsBirths,ConsJuvDeaths,ConsPregPct,ConsSharePct," +
                "IntAniBirth,IntAniDeath,IntAniBirthPct,IntAniDeathPct,IntAniNetPct,IntAniJuvMortPct,IntPltBirth,IntPltDeath,IntPltBirthPct,IntPltDeathPct,IntMicBirth,IntMicDeath," +
                "AntibodyCarriers,TropismRejects,SpecificBlocks,CrossBlocks,ImmuneKills,InfectedCorpsesReg,CorpseChecks,CorpseTrans,WaterZones,WaterChecks,WaterTrans,SeedsIngested,SeedsDispersed,SeedsLost,SeedsFailed,SeedsPending," +
                "Herbivores,Carnivores,Omnivores,Scavengers,Land,Amphibious,Water,ActivePops,T1Types,T2Types,T3Types,T2Carriers,T3Carriers,AvgT2Genes,AvgT3Genes\n");
            File.WriteAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] 开始 1000 初始实体 60 分钟（1 小时）动物稳定繁殖验证压测（主动求偶/有性0.7:0.3分摊/植物豁免体型捕食/幼体保护/食腐兼容）...\n");

            var session = Object.FindFirstObjectByType<WorldSessionManager>();
            if (session == null)
            {
                File.WriteAllText(statusPath, "FAIL: WorldSessionManager not found");
                Finish(exitOnFinish, 1);
                yield break;
            }

            session.autoSaveInterval = 36000;
            session.Create("1000实体30分钟压测v2", 20261205, 0.5f, 20f, 44f);
            while (session.Busy) yield return null;

            var clock = ServiceLocator.Get<SimulationClock>();
            clock.Pause();
            EntityPopulationLimit.UseSnapshot(new WorldGameSettings { entityLimit = 3000 });
            FramePacingSettings.SetLimit(0);

            var planet = EcologyQueries.Planet;
            var templates = EcologyDefaults.Current.templates;
            var producerTpl = templates.FirstOrDefault(t => t.id == "producer") ?? templates.First();
            var mobileTpl = templates.FirstOrDefault(t => t.id == "mobile") ?? templates.Last();
            var life = LifeCycleSettings.Load();

            int targetTotal = 1000;
            int needed = Mathf.Max(0, targetTotal - EntityRegistry.All.Count);
            int spawned = 0;
            bool clustered = NaturalPopulationPace.Current.clusteredInitialPlants;
            var landAnchors = new List<Vector3>(140);
            if (clustered)
            {
                const int probeCount = 600;
                for (int p = 0; p < probeCount && landAnchors.Count < 130; p++)
                {
                    float py = 1f - 2f * ((p + 0.5f) / probeCount);
                    float pa = p * 2.39996323f;
                    Vector3 pdir = new Vector3(Mathf.Sqrt(Mathf.Max(0f, 1f - py * py)) * Mathf.Cos(pa), py, Mathf.Sqrt(Mathf.Max(0f, 1f - py * py)) * Mathf.Sin(pa));
                    Vector3 ppt = EcologyQueries.Surface(planet.transform.position + pdir * (planet.radius + planet.heightScale));
                    if ((ppt - planet.transform.position).magnitude > planet.LocalWaterRadius(ppt) + 2.2f)
                        landAnchors.Add(ppt);
                }
            }

            for (int i = 0; i < needed * 5 && spawned < needed; i++)
            {
                Vector3 dir;
                Vector3 pt;
                if (clustered && landAnchors.Count > 0)
                {
                    // ★ 集群模式：围绕 130 个全球陆地斑块锚点成簇生成（每簇 ~8 实体），避免孤株被单点啃灭。
                    Vector3 anchor = landAnchors[(spawned / 8) % landAnchors.Count];
                    Vector3 up = EcologyQueries.Up(anchor);
                    Vector3 tangent = Vector3.ProjectOnPlane(UnityEngine.Random.onUnitSphere, up);
                    if (tangent.sqrMagnitude < 1e-4f) tangent = Vector3.Cross(up, Vector3.right);
                    tangent.Normalize();
                    pt = EcologyQueries.Surface(anchor + tangent * UnityEngine.Random.Range(2.0f, 10.5f));
                    dir = EcologyQueries.Up(pt);
                }
                else
                {
                    float y = 1f - 2f * ((i + 0.5f) / (needed * 5f));
                    float angle = i * 2.39996323f;
                    dir = new Vector3(
                        Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Cos(angle),
                        y,
                        Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Sin(angle));
                    pt = EcologyQueries.Surface(planet.transform.position + dir * (planet.radius + planet.heightScale));
                }
                if ((pt - planet.transform.position).magnitude <= planet.LocalWaterRadius(pt) + 1.6f) continue;

                // 按新平衡策划案配比：80% 生产者（含 ~22% 木本树木）、16% 消费者、2% 分解者、2% 微生物
                int roleMod = spawned % 100;
                Genome genome;
                if (roleMod < 80)
                {
                    genome = producerTpl.Recipe().CreateGenome();
                    if (roleMod < 22 && GeneDatabase.Get("gene_woody_trunk") != null)
                    {
                        genome.Add(GeneInstance.Create("gene_woody_trunk", (spawned % 3) switch { 0 => 22f, 1 => 52f, _ => 82f }, 2));
                        // ★ 适配（阶段 1.2 验证）：约半数初始乔木携带肉质果基因，确保开局即可观测动物食果播撒幼苗。
                        if (roleMod < 11 && GeneDatabase.Get("gene_fruit_seed") != null)
                            genome.Add(GeneInstance.Create("gene_fruit_seed", 82f, 3));
                    }
                }
                else if (roleMod < 96)
                {
                    genome = mobileTpl.Recipe().CreateGenome();
                    if (roleMod % 4 == 0 && GeneDatabase.Get("gene_immune") != null)
                        genome.Add(GeneInstance.Create("gene_immune", 55f, 2));
                    if ((roleMod % 3 == 1) && GeneDatabase.Get("gene_oviparous") != null)
                        genome.Add(GeneInstance.Create("gene_oviparous", 60f, 1));
                }
                else if (roleMod < 98)
                {
                    genome = mobileTpl.Recipe().CreateGenome();
                    if (GeneDatabase.Get("gene_scavenging") != null)
                        genome.Add(GeneInstance.Create("gene_scavenging", 82f, 1));
                }
                else
                {
                    genome = producerTpl.Recipe().CreateGenome();
                    if (GeneDatabase.Get("gene_microorganism") != null)
                        genome.Add(GeneInstance.Create("gene_microorganism", 50f, 1));
                    if (GeneDatabase.Get("gene_host_parasitism") != null)
                        genome.Add(GeneInstance.Create("gene_host_parasitism", 50f, 2));
                }

                var child = EntitySpawnCapture.Create(genome, pt + dir * 0.6f);
                if (child != null)
                {
                    int bucket = spawned % 10;
                    if (bucket < 3)
                    {
                        child.GetComponent<EntityLifeCycle>().RestoreProgress(UnityEngine.Random.Range(0f, life.adultProgress * 0.7f));
                        child.Genes.RestoreStageState(AgeState.Infant, 1, 1);
                    }
                    else if (bucket < 8)
                    {
                        child.GetComponent<EntityLifeCycle>().RestoreProgress(UnityEngine.Random.Range(life.adultProgress, Mathf.Lerp(life.adultProgress, life.elderProgress, 0.85f)));
                        child.Genes.RestoreStageState(AgeState.Adult, 3, 2);
                    }
                    else
                    {
                        child.GetComponent<EntityLifeCycle>().RestoreProgress(UnityEngine.Random.Range(life.elderProgress, Mathf.Lerp(life.elderProgress, life.deathProgress, 0.45f)));
                        child.Genes.RestoreStageState(AgeState.Elder, 7, 3);
                    }
                    child.Genes.Recalculate();
                    spawned++;
                }
                if (spawned % 40 == 0) yield return null;
            }

            clock.Play();
            yield return new WaitForSecondsRealtime(3.0f);

            var records = new List<CheckpointRecord>(48);
            var seenHighTierGenes = new HashSet<string>(StringComparer.Ordinal);
            DemographicSnapshot prevDemoSnap = EcologyDemographicsTracker.CaptureSnapshot();
            double testStart = EditorApplication.timeSinceStartup;
            int checkpointIndex = 0;

            var windowFrameMs = new List<double>(4096);
            double windowGcBytes = 0.0;
            int windowGcFrames = 0;
            double windowPhysicsNs = 0.0;
            int windowPhysicsFrames = 0;
            double windowMainNs = 0.0;
            int windowMainFrames = 0;

            using var gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            using var physRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Processing");
            using var mainRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");

            double prevFrame = EditorApplication.timeSinceStartup;
            File.WriteAllText(statusPath, $"RUNNING 0/{TotalDurationSeconds / 60.0:F0} min");

            while (checkpointIndex <= TotalCheckpoints)
            {
                yield return null;
                double now = EditorApplication.timeSinceStartup;
                double frameMs = (now - prevFrame) * 1000.0;
                prevFrame = now;

                if (frameMs > 0.01 && frameMs < 10000.0)
                    windowFrameMs.Add(frameMs);

                if (gcRecorder.Valid && gcRecorder.LastValue >= 0)
                {
                    windowGcBytes += gcRecorder.LastValue;
                    windowGcFrames++;
                }
                if (physRecorder.Valid && physRecorder.LastValue >= 0)
                {
                    windowPhysicsNs += physRecorder.LastValue;
                    windowPhysicsFrames++;
                }
                if (mainRecorder.Valid && mainRecorder.LastValue >= 0)
                {
                    windowMainNs += mainRecorder.LastValue;
                    windowMainFrames++;
                }

                double targetTime = checkpointIndex == 0 ? testStart + 5.0 : testStart + checkpointIndex * IntervalSeconds;
                if (now >= targetTime)
                {
                    int minuteMark = checkpointIndex * 3;
                    var rec = CaptureCheckpoint(
                        minuteMark, now - testStart, clock.GameTime,
                        windowFrameMs, windowGcBytes, windowGcFrames,
                        windowPhysicsNs, windowPhysicsFrames,
                        windowMainNs, windowMainFrames, prevDemoSnap, seenHighTierGenes);
                    prevDemoSnap = rec.DemoSnap;
                    records.Add(rec);
                    AppendCheckpoint(csvPath, logPath, rec);
                    File.WriteAllText(statusPath, $"RUNNING {minuteMark}/{TotalDurationSeconds / 60.0:F0} min (Alive={rec.TotalAlive}, Cons={rec.Consumers}, Decomp={rec.Decomposers}, FPS={rec.MeanFps:F1}, Res={rec.ResourceCount}, Decayed={rec.DecayedResources}, Size={rec.MeanSize:F2}±{rec.StdSize:F2}, MaxGen={rec.MaxGeneration})");

                    windowFrameMs.Clear();
                    windowGcBytes = 0.0; windowGcFrames = 0;
                    windowPhysicsNs = 0.0; windowPhysicsFrames = 0;
                    windowMainNs = 0.0; windowMainFrames = 0;
                    checkpointIndex++;
                    if (checkpointIndex > TotalCheckpoints || now - testStart >= TotalDurationSeconds + 10.0) break;
                }
            }

            string md = BuildMarkdownReport(records);
            File.WriteAllText(reportPath, md, new UTF8Encoding(false));
            string docsReportDir = Path.GetFullPath("Docs/05_测试与压测报告");
            Directory.CreateDirectory(docsReportDir);
            File.WriteAllText(Path.Combine(docsReportDir, "1000实体120分钟多核并行与2500实体压测报告_v17_全阶段收官与Burst优化.md"), md, new UTF8Encoding(false));

            File.WriteAllText(statusPath, "PASS");
            File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] 60 分钟动物稳定繁殖验证压测完成，报告已生成：{reportPath}\n");
            Debug.Log("[SoakTest1000] 60 分钟动物稳定繁殖验证压测完成！报告已写入 " + reportPath);
            Finish(exitOnFinish, 0);
        }

        private static CheckpointRecord CaptureCheckpoint(
            int minuteMark,
            double elapsedRealSec,
            float gameTimeSec,
            List<double> frameMsList,
            double gcBytes, int gcFrames,
            double physNs, int physFrames,
            double mainNs, int mainFrames,
            DemographicSnapshot prevDemoSnap,
            HashSet<string> seenHighTierGenes)
        {
            var snap = GlobalStatisticsSnapshot.Build();
            int woodyTrees = 0, activeBodies = 0, sleepingBodies = 0;
            int aliveCount = 0, totalGeneSlots = 0, immuneCarriers = 0, oviparousCarriers = 0, incubatingEggs = 0, maxGen = 0;
            int adultConsumers = 0, pregnantConsumers = 0;
            double sumSize = 0, sumSizeSq = 0, minSize = double.MaxValue, maxSize = 0;
            double sumGen = 0, sumNutrient = 0, sumHealth = 0;
            double sumGeneVal = 0, sumGeneValSq = 0;
            long totalGeneValCount = 0;
            var distinctGeneIds = new HashSet<string>(StringComparer.Ordinal);
            var distinctGenomes = new HashSet<ulong>();

            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e)) continue;
                aliveCount++;
                var genes = e.Genes;
                if (genes != null)
                {
                    if (genes.Capabilities.IsWoody) woodyTrees++;
                    if (genes.CurrentAge == AgeState.Adult && EcologyRoles.Classify(genes) == EcologyRole.Consumer)
                    {
                        adultConsumers++;
                        if (genes.IsGestating) pregnantConsumers++;
                    }
                    if (genes.Genome?.Genes != null)
                    {
                        var glist = genes.Genome.Genes;
                        totalGeneSlots += glist.Count;
                        ulong gHash = 14695981039346656037UL;
                        bool hasImmune = false, hasOvi = false;
                        for (int gi = 0; gi < glist.Count; gi++)
                        {
                            var inst = glist[gi];
                            if (inst == null || !inst.Enabled || string.IsNullOrEmpty(inst.DefinitionId)) continue;
                            distinctGeneIds.Add(inst.DefinitionId);
                            sumGeneVal += inst.Value;
                            sumGeneValSq += inst.Value * inst.Value;
                            totalGeneValCount++;
                            if (inst.DefinitionId == "gene_immune") hasImmune = true;
                            else if (inst.DefinitionId == "gene_oviparous") hasOvi = true;
                            unchecked
                            {
                                gHash ^= (ulong)inst.DefinitionId.GetHashCode();
                                gHash *= 1099511628211UL;
                                gHash ^= (ulong)Mathf.RoundToInt(inst.Value / 5f);
                                gHash *= 1099511628211UL;
                            }
                        }
                        distinctGenomes.Add(gHash);
                        if (hasImmune) immuneCarriers++;
                        if (hasOvi) oviparousCarriers++;
                    }
                }

                var stats = e.GetComponent<EntityStats>();
                float sz = 1f, nut = 0f, hp = 0f;
                if (stats != null)
                {
                    if (stats.TryGet("size", out float sVal)) sz = sVal;
                    if (stats.TryGet("nutrient", out float nVal)) nut = nVal;
                    if (stats.TryGet("health", out float hVal)) hp = hVal;
                }
                sumSize += sz;
                sumSizeSq += sz * sz;
                if (sz < minSize) minSize = sz;
                if (sz > maxSize) maxSize = sz;
                sumNutrient += nut;
                sumHealth += hp;

                int gen = e.Generation;
                sumGen += gen;
                if (gen > maxGen) maxGen = gen;

                var egg = OptionalComponent.Read<EggIncubation>(e);
                if (egg != null && egg.Incubating) incubatingEggs++;

                var rb = e.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    if (rb.isKinematic || rb.IsSleeping()) sleepingBodies++;
                    else activeBodies++;
                }
            }
            if (aliveCount == 0) minSize = 0;
            double meanSize = aliveCount > 0 ? sumSize / aliveCount : 0;
            double stdSize = aliveCount > 0 ? Math.Sqrt(Math.Max(0, sumSizeSq / aliveCount - meanSize * meanSize)) : 0;
            double meanGeneVal = totalGeneValCount > 0 ? sumGeneVal / totalGeneValCount : 0;
            double stdGeneVal = totalGeneValCount > 0 ? Math.Sqrt(Math.Max(0, sumGeneValSq / totalGeneValCount - meanGeneVal * meanGeneVal)) : 0;

            double meanMs = 0, p95Ms = 0, p99Ms = 0, meanFps = 0, low1Fps = 0;
            if (frameMsList.Count > 0)
            {
                frameMsList.Sort();
                meanMs = frameMsList.Average();
                p95Ms = frameMsList[Mathf.Clamp((int)(frameMsList.Count * 0.95f), 0, frameMsList.Count - 1)];
                p99Ms = frameMsList[Mathf.Clamp((int)(frameMsList.Count * 0.99f), 0, frameMsList.Count - 1)];
                meanFps = meanMs > 0.001 ? 1000.0 / meanMs : 0.0;
                low1Fps = p99Ms > 0.001 ? 1000.0 / p99Ms : 0.0;
            }

            double gcKb = gcFrames > 0 ? (gcBytes / 1024.0) / gcFrames : 0.0;
            double physMs = physFrames > 0 ? (physNs / 1_000_000.0) / physFrames : 0.0;
            double mainMs = mainFrames > 0 ? (mainNs / 1_000_000.0) / mainFrames : 0.0;
            double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);

            var curDemoSnap = EcologyDemographicsTracker.CaptureSnapshot();
            long dAniBirth = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.AnimalBirths - prevDemoSnap.AnimalBirths) : 0L;
            long dAniDeath = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.AnimalDeaths - prevDemoSnap.AnimalDeaths) : 0L;
            long dAniJuv = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.AnimalJuvenileDeaths - prevDemoSnap.AnimalJuvenileDeaths) : 0L;
            long dPltBirth = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.PlantBirths - prevDemoSnap.PlantBirths) : 0L;
            long dPltDeath = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.PlantDeaths - prevDemoSnap.PlantDeaths) : 0L;
            long dMicBirth = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.MicrobeBirths - prevDemoSnap.MicrobeBirths) : 0L;
            long dMicDeath = prevDemoSnap != null ? Math.Max(0L, curDemoSnap.MicrobeDeaths - prevDemoSnap.MicrobeDeaths) : 0L;
            double aBase = Math.Max(1.0, snap.Consumers + snap.Decomposers);
            double pBase = Math.Max(1.0, snap.Producers);
            double aJuvMort = dAniBirth > 0 ? (dAniJuv * 100.0 / dAniBirth) : (dAniDeath > 0 ? dAniJuv * 100.0 / dAniDeath : 0.0);

            // ★ 新增：记录本检查点首次出现的高阶（Tier 2 / Tier 3）基因，追踪基因等级演化时间线。
            var newlyUnlocked = new List<string>();
            for (int gi = 0; gi < snap.Genes.Count; gi++)
            {
                var g = snap.Genes[gi];
                if (g.Carriers > 0 && g.Tier >= 2 && seenHighTierGenes != null && seenHighTierGenes.Add(g.DefinitionId))
                    newlyUnlocked.Add($"{g.DisplayName}(T{g.Tier})");
            }
            string newlyUnlockedText = newlyUnlocked.Count > 0 ? string.Join("、", newlyUnlocked) : "";

            return new CheckpointRecord
            {
                MinuteMark = minuteMark,
                ElapsedRealSeconds = elapsedRealSec,
                GameTimeSeconds = gameTimeSec,
                SampledFrames = frameMsList.Count,
                MeanFps = meanFps,
                MeanFrameMs = meanMs,
                P95FrameMs = p95Ms,
                P99FrameMs = p99Ms,
                OnePercentLowFps = low1Fps,
                GcKbPerFrame = gcKb,
                ManagedHeapMb = heapMb,
                PhysicsMsPerFrame = physMs,
                MainThreadMsPerFrame = mainMs,
                ActiveBodies = activeBodies,
                SleepingBodies = sleepingBodies,
                ResourceCount = ColonyResource.All.Count(),
                TotalAlive = snap.TotalAlive,
                Infants = snap.Infants,
                Adults = snap.Adults,
                Elders = snap.Elders,
                Producers = snap.Producers,
                Consumers = snap.Consumers,
                Decomposers = snap.Decomposers,
                Microbes = snap.Microbes,
                WoodyTrees = woodyTrees,
                Healthy = snap.HealthyCount,
                Diseased = snap.DiseasedCount,
                Controlled = snap.ControlledCount,
                DeathStarvation = EntityDeathSettlement.LossCount(EntityLossCause.Starvation),
                DeathLifespan = EntityDeathSettlement.LossCount(EntityLossCause.Lifespan),
                DeathCombat = EntityDeathSettlement.LossCount(EntityLossCause.Combat),
                DeathTemperature = EntityDeathSettlement.LossCount(EntityLossCause.Temperature),
                DeathDrowning = EntityDeathSettlement.LossCount(EntityLossCause.Drowning) + EntityDeathSettlement.LossCount(EntityLossCause.DrowningAndTemperature),
                DeathDisease = EntityDeathSettlement.LossCount(EntityLossCause.Disease),
                AvgGenesPerEntity = aliveCount > 0 ? (double)totalGeneSlots / aliveCount : 0,
                DistinctGeneTypes = distinctGeneIds.Count,
                DistinctGenomes = distinctGenomes.Count,
                MeanGeneValue = meanGeneVal,
                StdGeneValue = stdGeneVal,
                MutationRounds = MutationRoundController.Rounds,
                ImmuneCarriers = immuneCarriers,
                OviparousCarriers = oviparousCarriers,
                MeanSize = meanSize,
                MinSize = minSize,
                MaxSize = maxSize,
                StdSize = stdSize,
                MeanGeneration = aliveCount > 0 ? sumGen / aliveCount : 0,
                MaxGeneration = maxGen,
                MeanNutrient = aliveCount > 0 ? sumNutrient / aliveCount : 0,
                MeanHealth = aliveCount > 0 ? sumHealth / aliveCount : 0,
                IncubatingEggs = incubatingEggs,
                DecayedResources = CorpseDecaySystem.DecayedCount,
                IceAgeActive = IceAgeSystem.IsIceAgeActive ? 1 : 0,
                MeshBuilds = EntityBodyView.MeshBuilds,
                MeshReuses = EntityBodyView.MeshReuses,
                ConsumerBirths = EcologyReproduction.ConsumerBirthCount,
                ConsumerJuvenileDeaths = EntityDeathSettlement.ConsumerJuvenileDeathCount,
                ConsumerPregnantPct = adultConsumers > 0 ? (pregnantConsumers * 100.0 / adultConsumers) : 0.0,
                ConsumerSharePct = snap.TotalAlive > 0 ? (snap.Consumers * 100.0 / snap.TotalAlive) : 0.0,
                DemoSnap = curDemoSnap,
                IntAnimalBirths = dAniBirth,
                IntAnimalDeaths = dAniDeath,
                IntAnimalJuvDeaths = dAniJuv,
                IntPlantBirths = dPltBirth,
                IntPlantDeaths = dPltDeath,
                IntMicrobeBirths = dMicBirth,
                IntMicrobeDeaths = dMicDeath,
                IntAnimalBirthRatePct = dAniBirth * 100.0 / aBase,
                IntAnimalDeathRatePct = dAniDeath * 100.0 / aBase,
                IntAnimalNetGrowthPct = (dAniBirth - dAniDeath) * 100.0 / aBase,
                IntAnimalJuvMortPct = aJuvMort,
                IntPlantBirthRatePct = dPltBirth * 100.0 / pBase,
                IntPlantDeathRatePct = dPltDeath * 100.0 / pBase,
                IntPlantNetGrowthPct = (dPltBirth - dPltDeath) * 100.0 / pBase,
                IntAnimalCauses = EcologyDemographicsTracker.FormatAnimalCauseSummary(prevDemoSnap, curDemoSnap),
                AntibodyCarriers = snap.AntibodyCarrierCount,
                TropismRejects = snap.TropismRejectCount,
                SpecificBlocks = snap.SpecificBlockCount,
                CrossBlocks = snap.CrossBlockCount,
                ImmuneKills = snap.ImmuneKillCount,
                InfectedCorpsesReg = DiseaseTransmissionSystem.InfectedCorpsesRegistered,
                CorpseChecks = DiseaseTransmissionSystem.CorpseExposureChecks,
                CorpseTransmissions = DiseaseTransmissionSystem.CorpseTransmissions,
                WaterZonesCreated = DiseaseTransmissionSystem.WaterZonesCreated,
                WaterChecks = DiseaseTransmissionSystem.WaterExposureChecks,
                WaterTransmissions = DiseaseTransmissionSystem.WaterTransmissions,
                IngestedSeeds = SeedCarrier.IngestedSeeds,
                DispersedSeedlings = SeedCarrier.DispersedSeedlings,
                LostSeeds = SeedCarrier.LostSeeds,
                FailedSeedDeposits = SeedCarrier.FailedDeposits,
                PendingSeeds = SeedCarrier.PendingSeeds,
                Herbivores = snap.Herbivores,
                Carnivores = snap.Carnivores,
                Omnivores = snap.Omnivores,
                Scavengers = snap.Scavengers,
                LandEntities = snap.LandCount,
                AmphibiousEntities = snap.AmphibiousCount,
                WaterEntities = snap.WaterCount,
                ActivePopulations = snap.ActivePopulationCount,
                Tier1Types = snap.Tier1DistinctTypes,
                Tier2Types = snap.Tier2DistinctTypes,
                Tier3Types = snap.Tier3DistinctTypes,
                Tier2Carriers = snap.Tier2Carriers,
                Tier3Carriers = snap.Tier3Carriers,
                AvgTier2Genes = aliveCount > 0 ? (double)snap.Tier2TotalSlots / aliveCount : 0,
                AvgTier3Genes = aliveCount > 0 ? (double)snap.Tier3TotalSlots / aliveCount : 0,
                NewlyUnlockedHighTier = newlyUnlockedText
            };
        }

        private static void AppendCheckpoint(string csvPath, string logPath, CheckpointRecord r)
        {
            string line =
                $"{r.MinuteMark},{r.ElapsedRealSeconds:F1},{r.GameTimeSeconds:F1},{r.SampledFrames}," +
                $"{r.MeanFps:F2},{r.MeanFrameMs:F2},{r.P95FrameMs:F2},{r.P99FrameMs:F2},{r.OnePercentLowFps:F2},{r.GcKbPerFrame:F2}," +
                $"{r.ManagedHeapMb:F1},{r.PhysicsMsPerFrame:F2},{r.MainThreadMsPerFrame:F2},{r.ActiveBodies},{r.SleepingBodies},{r.ResourceCount}," +
                $"{r.TotalAlive},{r.Infants},{r.Adults},{r.Elders},{r.Producers},{r.Consumers},{r.Decomposers},{r.Microbes},{r.WoodyTrees}," +
                $"{r.Healthy},{r.Diseased},{r.Controlled},{r.DeathStarvation},{r.DeathLifespan},{r.DeathCombat},{r.DeathTemperature},{r.DeathDrowning},{r.DeathDisease}," +
                $"{r.AvgGenesPerEntity:F2},{r.DistinctGeneTypes},{r.DistinctGenomes},{r.MeanGeneValue:F2},{r.StdGeneValue:F2},{r.MutationRounds},{r.ImmuneCarriers},{r.OviparousCarriers}," +
                $"{r.MeanSize:F3},{r.MinSize:F3},{r.MaxSize:F3},{r.StdSize:F3},{r.MeanGeneration:F2},{r.MaxGeneration},{r.MeanNutrient:F2},{r.MeanHealth:F1},{r.IncubatingEggs},{r.DecayedResources},{r.IceAgeActive},{r.MeshBuilds},{r.MeshReuses}," +
                $"{r.ConsumerBirths},{r.ConsumerJuvenileDeaths},{r.ConsumerPregnantPct:F1},{r.ConsumerSharePct:F1}," +
                $"{r.IntAnimalBirths},{r.IntAnimalDeaths},{r.IntAnimalBirthRatePct:F1},{r.IntAnimalDeathRatePct:F1},{r.IntAnimalNetGrowthPct:F1},{r.IntAnimalJuvMortPct:F1}," +
                $"{r.IntPlantBirths},{r.IntPlantDeaths},{r.IntPlantBirthRatePct:F1},{r.IntPlantDeathRatePct:F1},{r.IntMicrobeBirths},{r.IntMicrobeDeaths}," +
                $"{r.AntibodyCarriers},{r.TropismRejects},{r.SpecificBlocks},{r.CrossBlocks},{r.ImmuneKills},{r.InfectedCorpsesReg},{r.CorpseChecks},{r.CorpseTransmissions},{r.WaterZonesCreated},{r.WaterChecks},{r.WaterTransmissions},{r.IngestedSeeds},{r.DispersedSeedlings},{r.LostSeeds},{r.FailedSeedDeposits},{r.PendingSeeds}," +
                $"{r.Herbivores},{r.Carnivores},{r.Omnivores},{r.Scavengers},{r.LandEntities},{r.AmphibiousEntities},{r.WaterEntities},{r.ActivePopulations},{r.Tier1Types},{r.Tier2Types},{r.Tier3Types},{r.Tier2Carriers},{r.Tier3Carriers},{r.AvgTier2Genes:F2},{r.AvgTier3Genes:F2}\n";
            File.AppendAllText(csvPath, line);

            string logLine =
                $"[{DateTime.Now:HH:mm:ss}] T={r.MinuteMark:D2}m | FPS={r.MeanFps:F1} (1%Low={r.OnePercentLowFps:F1}, P95={r.P95FrameMs:F1}ms, GC={r.GcKbPerFrame:F1}KB/f, Heap={r.ManagedHeapMb:F0}MB) | " +
                $"RB(活{r.ActiveBodies}/眠{r.SleepingBodies}) Res={r.ResourceCount}(腐{r.DecayedResources}) | Alive={r.TotalAlive} (幼{r.Infants}/成{r.Adults}/老{r.Elders}) | " +
                $"生{r.Producers}(树{r.WoodyTrees})/消{r.Consumers}({r.ConsumerSharePct:F1}%)/分{r.Decomposers}/微{r.Microbes} | 生态位(草{r.Herbivores}/肉{r.Carnivores}/杂{r.Omnivores}/腐{r.Scavengers}|水{r.WaterEntities}/两{r.AmphibiousEntities}|群{r.ActivePopulations}) | " +
                $"阶(T1:{r.Tier1Types}/T2:{r.Tier2Types}[{r.Tier2Carriers}只]/T3:{r.Tier3Types}[{r.Tier3Carriers}只]) | 消人口(生{r.ConsumerBirths}/幼亡{r.ConsumerJuvenileDeaths}/孕率{r.ConsumerPregnantPct:F0}%) | 病{r.Diseased} | " +
                $"免疫(抗{r.AntibodyCarriers}/拒{r.TropismRejects}/特{r.SpecificBlocks}/交{r.CrossBlocks}/杀{r.ImmuneKills}) | 传(尸{r.CorpseTransmissions}/{r.CorpseChecks}/水{r.WaterTransmissions}/{r.WaterChecks}) | 播苗({r.DispersedSeedlings}/{r.IngestedSeeds}) | " +
                $"基因(均{r.AvgGenesPerEntity:F1}/种{r.DistinctGeneTypes}/型{r.DistinctGenomes}/值{r.MeanGeneValue:F1}±{r.StdGeneValue:F1}/变轮{r.MutationRounds}) | " +
                $"个体(体型{r.MeanSize:F2}[{r.MinSize:F2}~{r.MaxSize:F2}]±{r.StdSize:F2}/代均{r.MeanGeneration:F2}最高{r.MaxGeneration}/卵{r.IncubatingEggs}/网格{r.MeshBuilds}:{r.MeshReuses}) | " +
                $"亡(饥{r.DeathStarvation}/寿{r.DeathLifespan}/战{r.DeathCombat}/温{r.DeathTemperature}/溺{r.DeathDrowning}/病{r.DeathDisease})\n";
            File.AppendAllText(logPath, logLine);
            Debug.Log("[SoakTest1000] " + logLine.Trim());
        }

        private static string BuildMarkdownReport(List<CheckpointRecord> records)
        {
            var sb = new StringBuilder();
            int totalMin = records.Count > 0 ? records[records.Count - 1].MinuteMark : 0;
            sb.AppendLine($"# 1000 初始实体 {totalMin} 分钟压测与生态演替趋势报告（折线图版）");
            sb.AppendLine();
            sb.AppendLine($"- **测试日期**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"- **初始配置**：1000 实体（80% 生产者含 22% 木本与 11% 肉质果 / 16% 消费者 / 2% 分解者 / 2% 微生物；集群选项 `clusteredInitialPlants={NaturalPopulationPace.Current.clusteredInitialPlants}`）");
            sb.AppendLine($"- **采样周期**：{totalMin} 分钟，每 3 分钟采样（共 {records.Count} 个检查点；完整逐点原始数值见 `checkpoints.csv`）");

            if (records.Count > 0)
            {
                var first = records[0];
                var last = records[records.Count - 1];
                int peakAlive = records.Max(x => x.TotalAlive);
                int minAlive = records.Min(x => x.TotalAlive);
                int peakCons = records.Max(x => x.Consumers);
                int minCons = records.Min(x => x.Consumers);
                int peakDiseased = records.Max(x => x.Diseased);
                double avgFps = records.Average(x => x.MeanFps);
                double minLow1 = records.Min(x => x.OnePercentLowFps);
                sb.AppendLine($"- **核心里程碑**：存活 `{first.TotalAlive}` → 终局 `{last.TotalAlive}`（峰 `{peakAlive}` / 谷 `{minAlive}`）；消费者 `{first.Consumers}` → `{last.Consumers}`（峰 `{peakCons}` / 谷 `{minCons}`）；患病峰值 `{peakDiseased}`；全程均帧 `{avgFps:F1} FPS`（最低 1% Low `{minLow1:F1} FPS`）");
                sb.AppendLine($"- **阶段 1 传播与播撒遥测（累计）**：病死尸体登记 `{last.InfectedCorpsesReg}` / 尸体检定 `{last.CorpseChecks}` / **尸体传染 `{last.CorpseTransmissions}`**；水域污染区 `{last.WaterZonesCreated}` / 水源检定 `{last.WaterChecks}` / **水源传染 `{last.WaterTransmissions}`**；吞入种子 `{last.IngestedSeeds}` / **播撒幼苗 `{last.DispersedSeedlings}`**（丢失 `{last.LostSeeds}`，落点失败 `{last.FailedSeedDeposits}`）");
                sb.AppendLine($"- **特异性免疫遥测（累计）**：终局抗体携带 `{last.AntibodyCarriers}`；特异拦截 `{last.SpecificBlocks}` / 交叉拦截 `{last.CrossBlocks}` / 免疫杀灭 `{last.ImmuneKills}` / 靶向拒染 `{last.TropismRejects}`");
            }

            sb.AppendLine();
            sb.AppendLine("> **核心性能指标说明**：");
            sb.AppendLine("> - **平均 FPS**：3 分钟采样窗口内的平均每秒帧数，反映整体流畅度（越高越好，目标 ≥ 30~60）。");
            sb.AppendLine("> - **1% Low FPS**：采样窗口内最慢 1% 帧（即 P99 帧耗时）换算的帧率，反映**瞬间卡顿/掉帧下限**；即使平均帧高，1% Low 过低也会感到明显卡顿。");
            sb.AppendLine("> - **GC (KB/f)**：每帧产生的 C# 托管堆临时内存分配量（KB/帧）；数值越高，Unity 垃圾回收（GC）触发越频繁，越容易造成周期性瞬间卡顿（理想值 < 100 KB/f）。");

            // ★ 升级：使用 Mermaid xychart-beta 随时间折线图替代超长 41 行数据表；超过 21 个点时按步长 2 采样（始终保留末点）保证横轴清晰。
            var pts = SampleForChart(records, 21);

            sb.AppendLine();
            sb.AppendLine("## 一、性能与 GC 随时间趋势");
            sb.AppendLine();
            AppendLineChart(sb, "平均 FPS 与 1% Low FPS 趋势", "FPS", pts,
                ("平均 FPS", r => r.MeanFps),
                ("1% Low FPS", r => r.OnePercentLowFps));
            AppendLineChart(sb, "每帧 GC 分配趋势 (KB/f)", "KB/frame", pts,
                ("GC (KB/f)", r => r.GcKbPerFrame));

            sb.AppendLine("## 二、生态位实体数量随时间趋势");
            sb.AppendLine();
            AppendLineChart(sb, "总存活与主要生态位数量趋势", "个体数", pts,
                ("总存活", r => r.TotalAlive),
                ("生产者", r => r.Producers),
                ("木本树木", r => r.WoodyTrees),
                ("消费者", r => r.Consumers));
            AppendLineChart(sb, "分解者、微生物与患病/抗体携带趋势", "个体数", pts,
                ("分解者", r => r.Decomposers),
                ("微生物", r => r.Microbes),
                ("患病个体", r => r.Diseased),
                ("抗体携带", r => r.AntibodyCarriers));

            sb.AppendLine("## 三、年龄结构随时间趋势");
            sb.AppendLine();
            AppendLineChart(sb, "幼年 / 成年 / 老年数量变化趋势", "个体数", pts,
                ("幼年", r => r.Infants),
                ("成年", r => r.Adults),
                ("老年", r => r.Elders));

            sb.AppendLine("## 四、累计死亡归因随时间趋势");
            sb.AppendLine();
            AppendLineChart(sb, "主要累计死亡归因（战斗捕食 / 溺水窒息 / 饥饿）", "累计死亡数", pts,
                ("战斗捕食", r => r.DeathCombat),
                ("溺水窒息", r => r.DeathDrowning),
                ("饥饿", r => r.DeathStarvation));
            AppendLineChart(sb, "环境与疾病累计死亡归因（温度压力 / 疾病致死 / 寿终）", "累计死亡数", pts,
                ("温度压力", r => r.DeathTemperature),
                ("疾病致死", r => r.DeathDisease),
                ("寿终", r => r.DeathLifespan));

            sb.AppendLine("## 五、分时段动植物出生与死亡趋势");
            sb.AppendLine();
            AppendLineChart(sb, "每 3 分钟动物出生 vs 死亡数", "个体数/3m", pts,
                ("动物出生", r => r.IntAnimalBirths),
                ("动物死亡", r => r.IntAnimalDeaths),
                ("动物幼夭", r => r.IntAnimalJuvDeaths));
            AppendLineChart(sb, "每 3 分钟植物出生 vs 死亡数", "个体数/3m", pts,
                ("植物出生", r => r.IntPlantBirths),
                ("植物死亡", r => r.IntPlantDeaths));

            sb.AppendLine("## 六、阶段 1 传播、种子播撒与特异性免疫累计趋势");
            sb.AppendLine();
            AppendLineChart(sb, "尸体传染、水源传染与动物播撒幼苗累计曲线", "累计次数", pts,
                ("尸体传染", r => r.CorpseTransmissions),
                ("水源传染", r => r.WaterTransmissions),
                ("吞入种子", r => r.IngestedSeeds),
                ("播撒幼苗", r => r.DispersedSeedlings));
            AppendLineChart(sb, "特异性免疫拦截与清除累计曲线", "累计次数", pts,
                ("特异拦截", r => r.SpecificBlocks),
                ("交叉拦截", r => r.CrossBlocks),
                ("免疫杀灭", r => r.ImmuneKills),
                ("靶向拒染", r => r.TropismRejects));

            sb.AppendLine("## 七、生态位细分随时间演替趋势");
            sb.AppendLine();
            AppendLineChart(sb, "动物食性生态位演替（草食 / 肉食 / 杂食 / 食腐）", "个体数", pts,
                ("草食", r => r.Herbivores),
                ("肉食", r => r.Carnivores),
                ("杂食", r => r.Omnivores),
                ("食腐", r => r.Scavengers));
            AppendLineChart(sb, "栖息地与活跃种群演替（水生 / 两栖 / 活跃种群数）", "数量", pts,
                ("水生个体", r => r.WaterEntities),
                ("两栖个体", r => r.AmphibiousEntities),
                ("活跃种群数", r => r.ActivePopulations));

            sb.AppendLine("## 八、基因等级（T1 / T2 / T3）演进趋势");
            sb.AppendLine();
            AppendLineChart(sb, "高阶基因（Tier 2 / Tier 3）持有个体数演进", "个体数", pts,
                ("Tier 2 持有个体", r => r.Tier2Carriers),
                ("Tier 3 持有个体", r => r.Tier3Carriers));
            AppendLineChart(sb, "各等级独立基因种类数演进（T1 / T2 / T3）", "基因种数", pts,
                ("Tier 1 种数", r => r.Tier1Types),
                ("Tier 2 种数", r => r.Tier2Types),
                ("Tier 3 种数", r => r.Tier3Types));

            // 高阶基因首次演化解锁时间线
            bool anyTimeline = false;
            for (int i = 0; i < records.Count; i++)
            {
                if (string.IsNullOrEmpty(records[i].NewlyUnlockedHighTier)) continue;
                if (!anyTimeline)
                {
                    sb.AppendLine("### 高阶基因（T2 / T3）首次出现时间线");
                    sb.AppendLine();
                    anyTimeline = true;
                }
                string prefix = i == 0 ? "开局已有" : "新演化解锁";
                sb.AppendLine($"- **T={records[i].MinuteMark:D2}m**（{prefix}）：{records[i].NewlyUnlockedHighTier}");
            }
            if (anyTimeline) sb.AppendLine();

            return sb.ToString();
        }

        private static List<CheckpointRecord> SampleForChart(List<CheckpointRecord> records, int maxPoints)
        {
            if (records == null || records.Count <= maxPoints) return records ?? new List<CheckpointRecord>();
            var result = new List<CheckpointRecord>(maxPoints + 1);
            int step = Mathf.Max(1, Mathf.CeilToInt((float)(records.Count - 1) / (maxPoints - 1)));
            for (int i = 0; i < records.Count; i += step) result.Add(records[i]);
            if (result[result.Count - 1] != records[records.Count - 1]) result.Add(records[records.Count - 1]);
            return result;
        }

        private static readonly string[] ChartHexPalette = { "#38bdf8", "#f97316", "#22c55e", "#a855f7", "#ef4444", "#eab308" };
        private static readonly string[] ChartColorBadges = { "🔵", "🟠", "🟢", "🟣", "🔴", "🟡" };

        private static void AppendLineChart(
            StringBuilder sb,
            string title,
            string yLabel,
            List<CheckpointRecord> pts,
            params (string Name, Func<CheckpointRecord, double> Selector)[] series)
        {
            if (pts == null || pts.Count == 0 || series == null || series.Length == 0) return;
            double maxVal = 1.0;
            for (int s = 0; s < series.Length; s++)
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    double v = series[s].Selector(pts[i]);
                    if (v > maxVal) maxVal = v;
                }
            }
            long yMax = Math.Max(10L, (long)Math.Ceiling(maxVal * 1.15));

            // ★ 适配：显式锁定 Mermaid xychart-beta 调色板并在图前输出对应色点图例，使每条折线颜色与文字一一对应。
            var paletteBuilder = new StringBuilder();
            sb.Append("**图例**：");
            for (int s = 0; s < series.Length; s++)
            {
                if (s > 0) { sb.Append(" ｜ "); paletteBuilder.Append(','); }
                string hex = ChartHexPalette[s % ChartHexPalette.Length];
                string badge = ChartColorBadges[s % ChartColorBadges.Length];
                paletteBuilder.Append(hex);

                double v0 = Math.Max(0.0, series[s].Selector(pts[0]));
                double vEnd = Math.Max(0.0, series[s].Selector(pts[pts.Count - 1]));
                double vMax = v0;
                for (int i = 1; i < pts.Count; i++)
                {
                    double vv = series[s].Selector(pts[i]);
                    if (vv > vMax) vMax = vv;
                }
                sb.Append($"{badge} **{series[s].Name}** (`{v0:0.#} → {vEnd:0.#}`, 峰 `{vMax:0.#}`)");
            }
            sb.AppendLine();
            sb.AppendLine();

            sb.AppendLine("```mermaid");
            sb.AppendLine($"%%{{init: {{'themeVariables': {{'xyChart': {{'plotColorPalette': '{paletteBuilder}'}}}}}}}}%%");
            sb.AppendLine("xychart-beta");
            sb.AppendLine($"    title \"{title}\"");
            sb.Append("    x-axis [");
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append($"\"{pts[i].MinuteMark}m\"");
            }
            sb.AppendLine("]");
            sb.AppendLine($"    y-axis \"{yLabel}\" 0 --> {yMax}");
            for (int s = 0; s < series.Length; s++)
            {
                sb.Append($"    line \"{series[s].Name}\" [");
                for (int i = 0; i < pts.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    double v = Math.Max(0.0, series[s].Selector(pts[i]));
                    sb.Append(v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
                }
                sb.AppendLine("]");
            }
            sb.AppendLine("```");
            sb.AppendLine();
        }

        private static void Finish(bool exitOnFinish, int code)
        {
            SessionState.SetBool(SessionKey, false);
            _started = false;
            if (exitOnFinish) EditorApplication.Exit(code);
        }
    }
}
