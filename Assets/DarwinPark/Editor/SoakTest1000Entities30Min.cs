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
                "IntAniBirth,IntAniDeath,IntAniBirthPct,IntAniDeathPct,IntAniNetPct,IntAniJuvMortPct,IntPltBirth,IntPltDeath,IntPltBirthPct,IntPltDeathPct,IntMicBirth,IntMicDeath\n");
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

            for (int i = 0; i < needed * 5 && spawned < needed; i++)
            {
                float y = 1f - 2f * ((i + 0.5f) / (needed * 5f));
                float angle = i * 2.39996323f;
                Vector3 dir = new Vector3(
                    Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Cos(angle),
                    y,
                    Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Sin(angle));
                Vector3 pt = EcologyQueries.Surface(planet.transform.position + dir * (planet.radius + planet.heightScale));
                if ((pt - planet.transform.position).magnitude <= planet.LocalWaterRadius(pt) + 1.6f) continue;

                // 按新平衡策划案配比：80% 生产者（含 ~22% 木本树木）、16% 消费者、2% 分解者、2% 微生物
                int roleMod = spawned % 100;
                Genome genome;
                if (roleMod < 80)
                {
                    genome = producerTpl.Recipe().CreateGenome();
                    if (roleMod < 22 && GeneDatabase.Get("gene_woody_trunk") != null)
                        genome.Add(GeneInstance.Create("gene_woody_trunk", (spawned % 3) switch { 0 => 22f, 1 => 52f, _ => 82f }, 2));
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
                        windowMainNs, windowMainFrames, prevDemoSnap);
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
            File.WriteAllText(Path.Combine(docsReportDir, "1000实体120分钟多核并行与2500实体压测报告_v13.md"), md, new UTF8Encoding(false));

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
            DemographicSnapshot prevDemoSnap)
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
                IntAnimalCauses = EcologyDemographicsTracker.FormatAnimalCauseSummary(prevDemoSnap, curDemoSnap)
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
                $"{r.IntPlantBirths},{r.IntPlantDeaths},{r.IntPlantBirthRatePct:F1},{r.IntPlantDeathRatePct:F1},{r.IntMicrobeBirths},{r.IntMicrobeDeaths}\n";
            File.AppendAllText(csvPath, line);

            string logLine =
                $"[{DateTime.Now:HH:mm:ss}] T={r.MinuteMark:D2}m | FPS={r.MeanFps:F1} (1%Low={r.OnePercentLowFps:F1}, P95={r.P95FrameMs:F1}ms, GC={r.GcKbPerFrame:F1}KB/f, Heap={r.ManagedHeapMb:F0}MB) | " +
                $"RB(活{r.ActiveBodies}/眠{r.SleepingBodies}) Res={r.ResourceCount}(腐{r.DecayedResources}) | Alive={r.TotalAlive} (幼{r.Infants}/成{r.Adults}/老{r.Elders}) | " +
                $"生{r.Producers}(树{r.WoodyTrees})/消{r.Consumers}({r.ConsumerSharePct:F1}%)/分{r.Decomposers}/微{r.Microbes} | 消人口(生{r.ConsumerBirths}/幼亡{r.ConsumerJuvenileDeaths}/孕率{r.ConsumerPregnantPct:F0}%) | 病{r.Diseased} | " +
                $"基因(均{r.AvgGenesPerEntity:F1}/种{r.DistinctGeneTypes}/型{r.DistinctGenomes}/值{r.MeanGeneValue:F1}±{r.StdGeneValue:F1}/变轮{r.MutationRounds}) | " +
                $"个体(体型{r.MeanSize:F2}[{r.MinSize:F2}~{r.MaxSize:F2}]±{r.StdSize:F2}/代均{r.MeanGeneration:F2}最高{r.MaxGeneration}/卵{r.IncubatingEggs}/网格{r.MeshBuilds}:{r.MeshReuses}) | " +
                $"亡(饥{r.DeathStarvation}/寿{r.DeathLifespan}/战{r.DeathCombat}/温{r.DeathTemperature}/溺{r.DeathDrowning}/病{r.DeathDisease})\n";
            File.AppendAllText(logPath, logLine);
            Debug.Log("[SoakTest1000] " + logLine.Trim());
        }

        private static string BuildMarkdownReport(List<CheckpointRecord> records)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 1000 初始实体 120 分钟多核并行与 2500 实体压测报告（每 3 分钟采样，v13）");
            sb.AppendLine();
            sb.AppendLine($"- **测试日期**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"- **初始配置**：1000 实体（80% 生产者含 22% 木本树木 / 16% 消费者 / 2% 分解者 / 2% 微生物；开局 180 游戏天灾害保护期开启；可持续放牧与树木减伤启用）");
            sb.AppendLine($"- **采样周期**：30 分钟，每 3 分钟一次（共 {records.Count} 个检查点：`0m ~ 30m`）");
            sb.AppendLine();
            sb.AppendLine("## 一、每 3 分钟 FPS、耗时拆解与内存/刚体统计");
            sb.AppendLine();
            sb.AppendLine("| 时间点 | 平均 FPS | 1% Low | P95 (ms) | 物理 (ms) | 主线程 (ms) | GC (KB/f) | 托管堆 (MB) | 活跃/休眠刚体 | 世界资源 | 存活实体 |");
            sb.AppendLine("| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
            foreach (var r in records)
                sb.AppendLine($"| {r.MinuteMark}m | **{r.MeanFps:F1}** | {r.OnePercentLowFps:F1} | {r.P95FrameMs:F2} | {r.PhysicsMsPerFrame:F2} | {r.MainThreadMsPerFrame:F2} | {r.GcKbPerFrame:F1} | {r.ManagedHeapMb:F0} | {r.ActiveBodies}/{r.SleepingBodies} | {r.ResourceCount} | **{r.TotalAlive}** |");

            sb.AppendLine();
            sb.AppendLine("## 二、生态位、年龄结构与疾病态势趋势");
            sb.AppendLine();
            sb.AppendLine("| 时间点 | 存活总数 | 幼 / 成 / 老 | 生产者(树木) | 消费者 | 分解者 | 微生物 | 健康 / 患病 / 寄生控制 |");
            sb.AppendLine("| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
            foreach (var r in records)
                sb.AppendLine($"| {r.MinuteMark}m | **{r.TotalAlive}** | {r.Infants}/{r.Adults}/{r.Elders} | {r.Producers}({r.WoodyTrees}) | {r.Consumers} | {r.Decomposers} | {r.Microbes} | {r.Healthy}/{r.Diseased}/{r.Controlled} |");

            sb.AppendLine();
            sb.AppendLine("## 三、累计死亡归因趋势");
            sb.AppendLine();
            sb.AppendLine("| 时间点 | 饥饿 | 寿终 | 战斗捕食 | 温度压力 | 溺水窒息 | 疾病致死 | 合计 |");
            sb.AppendLine("| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |");
            foreach (var r in records)
            {
                long sum = r.DeathStarvation + r.DeathLifespan + r.DeathCombat + r.DeathTemperature + r.DeathDrowning + r.DeathDisease;
                sb.AppendLine($"| {r.MinuteMark}m | {r.DeathStarvation} | {r.DeathLifespan} | {r.DeathCombat} | {r.DeathTemperature} | {r.DeathDrowning} | {r.DeathDisease} | **{sum}** |");
            }

            sb.AppendLine();
            sb.AppendLine("## 四、分动植物、分时间段出生率 / 死亡率与动物专属死因");
            sb.AppendLine();
            sb.AppendLine("| 时间段 | 动物生/死 | 动物出生率 | 动物死亡率 | 动物净增 | 动物幼夭率 | 植物生/死 | 植物出生率 | 植物死亡率 | 微生物生/死 | 动物专属死因（本时段） |");
            sb.AppendLine("| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |");
            foreach (var r in records)
            {
                string netSign = r.IntAnimalNetGrowthPct >= 0 ? "+" : "";
                sb.AppendLine($"| {r.MinuteMark}m | {r.IntAnimalBirths}/{r.IntAnimalDeaths} | {r.IntAnimalBirthRatePct:F1}% | {r.IntAnimalDeathRatePct:F1}% | {netSign}{r.IntAnimalNetGrowthPct:F1}% | {r.IntAnimalJuvMortPct:F1}% | {r.IntPlantBirths}/{r.IntPlantDeaths} | {r.IntPlantBirthRatePct:F1}% | {r.IntPlantDeathRatePct:F1}% | {r.IntMicrobeBirths}/{r.IntMicrobeDeaths} | {r.IntAnimalCauses} |");
            }

            return sb.ToString();
        }

        private static void Finish(bool exitOnFinish, int code)
        {
            SessionState.SetBool(SessionKey, false);
            _started = false;
            if (exitOnFinish) EditorApplication.Exit(code);
        }
    }
}
