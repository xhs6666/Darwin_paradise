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
using Unity.Profiling;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：游戏内运行时长时压测与生态基因监测器（入口位于主/暂停菜单“设置 -> 长时压测”）。
    /// 不依赖 UnityEditor，可在正式打包版与编辑器运行中执行 15/30/60/90 分钟压测，
    /// 实时采集 FPS、GC、内存、生态位、基因变化、个体体型/世代、资源腐解与网格复用并自动输出 Markdown 报告。
    /// </summary>
    public sealed class RuntimeSoakTestRunner : MonoBehaviour
    {
        public static RuntimeSoakTestRunner Instance { get; private set; }

        public bool IsRunning { get; private set; }
        public int DurationMinutes { get; private set; } = 90;
        public int IntervalMinutes { get; private set; } = 3;
        public int CurrentMinuteMark { get; private set; }
        public string LastStatus { get; private set; } = "未运行";
        public string LastReportDir { get; private set; } = "";
        public string LastReportPath { get; private set; } = "";

        private Coroutine _routine;
        private bool _stopRequested;
        private GUIStyle _hudStyle;

        public static RuntimeSoakTestRunner Ensure(GameObject owner)
        {
            if (Instance != null) return Instance;
            Instance = owner.GetComponent<RuntimeSoakTestRunner>() ?? owner.AddComponent<RuntimeSoakTestRunner>();
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public void StartTest(WorldSessionManager session, int durationMinutes, int intervalMinutes, bool seedTo1000, Action onEnterWorld)
        {
            if (IsRunning) return;
            DurationMinutes = Mathf.Clamp(durationMinutes, 3, 180);
            IntervalMinutes = Mathf.Clamp(intervalMinutes, 1, 15);
            _stopRequested = false;
            IsRunning = true;
            CurrentMinuteMark = 0;
            LastStatus = "正在准备测试环境...";
            _routine = StartCoroutine(RunRoutine(session, seedTo1000, onEnterWorld));
        }

        public void StopTest()
        {
            if (!IsRunning) return;
            _stopRequested = true;
            LastStatus = "正在停止并保存报告...";
        }

        private sealed class SampleRecord
        {
            public int MinuteMark;
            public double ElapsedSec;
            public float GameTimeSec;
            public double MeanFps, OnePctLowFps, P95Ms, GcKb, HeapMb;
            public int ActiveRb, SleepRb, Resources, TotalAlive, Infants, Adults, Elders;
            public int Producers, Consumers, Decomposers, Microbes, WoodyTrees, Diseased;
            public long DeathStarv, DeathLife, DeathCombat, DeathTemp, DeathDrown, DeathDisease;
            public double AvgGenes, MeanGeneVal, StdGeneVal, MeanSize, MinSize, MaxSize, StdSize, MeanGen;
            public int DistinctGeneTypes, DistinctGenomes, ImmuneCarriers, OviparousCarriers, MaxGen, IncubatingEggs;
            public long MutationRounds, DecayedRes, MeshBuilds, MeshReuses;
        }

        private IEnumerator RunRoutine(WorldSessionManager session, bool seedTo1000, Action onEnterWorld)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string dir = Path.Combine(GamePaths.Root, "SoakReports", $"Soak_{DurationMinutes}m_{stamp}");
            Directory.CreateDirectory(dir);
            LastReportDir = dir;
            string csvPath = Path.Combine(dir, "checkpoints.csv");
            string logPath = Path.Combine(dir, "checkpoints.log");
            string reportPath = Path.Combine(dir, $"长时压测报告_{DurationMinutes}分钟.md");
            LastReportPath = reportPath;

            // 若当前未进入世界，自动创建一个标准压测世界
            if (!WorldRuntimeGate.Ready && session != null)
            {
                LastStatus = "正在创建压测世界...";
                session.Create($"游戏内压测_{DurationMinutes}m", 20261205, 0.5f, 20f, 44f);
                while (session.Busy) yield return null;
            }

            onEnterWorld?.Invoke();
            yield return null;

            if (!WorldRuntimeGate.Ready || !ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                LastStatus = "启动失败：世界未就绪";
                IsRunning = false;
                yield break;
            }

            if (seedTo1000)
            {
                LastStatus = "正在补足至 1000 初始生态实体...";
                clock.Pause();
                EntityPopulationLimit.UseSnapshot(new WorldGameSettings { entityLimit = Mathf.Max(3000, EntityPopulationLimit.Maximum) });
                yield return SeedTo1000();
                clock.Play();
            }
            else if (!clock.IsRunning)
            {
                clock.Play();
            }

            File.WriteAllText(csvPath,
                "Minute,ElapsedSec,GameTimeSec,MeanFPS,Low1PctFPS,P95Ms,GcKB,HeapMB,ActiveRB,SleepRB,Resources,DecayedRes," +
                "TotalAlive,Infants,Adults,Elders,Producers,Consumers,Decomposers,Microbes,WoodyTrees,Diseased," +
                "DeathStarv,DeathLife,DeathCombat,DeathTemp,DeathDrown,DeathDisease," +
                "AvgGenes,DistinctGeneTypes,DistinctGenomes,MeanGeneVal,StdGeneVal,MutationRounds,ImmuneCarriers,OviparousCarriers," +
                "MeanSize,MinSize,MaxSize,StdSize,MeanGen,MaxGen,IncubatingEggs,MeshBuilds,MeshReuses\n",
                new UTF8Encoding(false));
            File.WriteAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] 游戏内开始 {DurationMinutes} 分钟长时压测（每 {IntervalMinutes} 分钟采样）...\n", new UTF8Encoding(false));

            yield return new WaitForSecondsRealtime(2.0f);

            int totalCheckpoints = DurationMinutes / IntervalMinutes;
            double intervalSec = IntervalMinutes * 60.0;
            double startReal = Time.realtimeSinceStartupAsDouble;
            double prevFrame = startReal;
            int checkpointIndex = 0;

            var records = new List<SampleRecord>(totalCheckpoints + 2);
            var frameMsList = new List<double>(4096);
            double gcBytes = 0;
            int gcFrames = 0;

            using var gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");

            while (!_stopRequested && checkpointIndex <= totalCheckpoints)
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                double dtMs = (now - prevFrame) * 1000.0;
                prevFrame = now;
                if (dtMs > 0.01 && dtMs < 10000.0) frameMsList.Add(dtMs);
                if (gcRecorder.Valid && gcRecorder.LastValue >= 0) { gcBytes += gcRecorder.LastValue; gcFrames++; }

                double target = checkpointIndex == 0 ? startReal + 4.0 : startReal + checkpointIndex * intervalSec;
                if (now >= target)
                {
                    int minuteMark = checkpointIndex * IntervalMinutes;
                    CurrentMinuteMark = minuteMark;
                    var rec = Capture(minuteMark, now - startReal, clock.GameTime, frameMsList, gcBytes, gcFrames);
                    records.Add(rec);
                    AppendSample(csvPath, logPath, rec);
                    LastStatus = $"运行中 {minuteMark}/{DurationMinutes}m | FPS {rec.MeanFps:F1} | 活体 {rec.TotalAlive} | 资源 {rec.Resources}(腐{rec.DecayedRes}) | 体型 {rec.MeanSize:F2}±{rec.StdSize:F2}";
                    frameMsList.Clear();
                    gcBytes = 0;
                    gcFrames = 0;
                    checkpointIndex++;
                }
            }

            if (_stopRequested && frameMsList.Count > 5)
            {
                double elapsed = Time.realtimeSinceStartupAsDouble - startReal;
                var rec = Capture(Mathf.RoundToInt((float)(elapsed / 60.0)), elapsed, clock.GameTime, frameMsList, gcBytes, gcFrames);
                records.Add(rec);
                AppendSample(csvPath, logPath, rec);
            }

            string md = BuildReport(records);
            File.WriteAllText(reportPath, md, new UTF8Encoding(false));
            LastStatus = _stopRequested
                ? $"已手动停止（共 {records.Count} 个采样点），报告已保存"
                : $"压测完成（{DurationMinutes} 分钟 / {records.Count} 点），报告已保存";
            IsRunning = false;
            _routine = null;
        }

        private static IEnumerator SeedTo1000()
        {
            var planet = EcologyQueries.Planet;
            if (planet == null) yield break;
            var templates = EcologyDefaults.Current.templates;
            var producerTpl = templates.FirstOrDefault(t => t.id == "producer") ?? templates.First();
            var mobileTpl = templates.FirstOrDefault(t => t.id == "mobile") ?? templates.Last();
            var life = LifeCycleSettings.Load();

            int needed = Mathf.Max(0, 1000 - EntityRegistry.All.Count);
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
                    if (roleMod % 4 == 1 && GeneDatabase.Get("gene_oviparous") != null)
                        genome.Add(GeneInstance.Create("gene_oviparous", 60f, 1));
                }
                else if (roleMod < 98)
                {
                    genome = mobileTpl.Recipe().CreateGenome();
                    if (GeneDatabase.Get("gene_scavenging") != null)
                        genome.Add(GeneInstance.Create("gene_scavenging", 65f, 1));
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
        }

        private static SampleRecord Capture(int minuteMark, double elapsedSec, float gameTimeSec, List<double> frameMsList, double gcBytes, int gcFrames)
        {
            var snap = GlobalStatisticsSnapshot.Build();
            int woodyTrees = 0, activeRb = 0, sleepRb = 0, alive = 0, totalGeneSlots = 0, immune = 0, ovi = 0, eggs = 0, maxGen = 0;
            double sumSize = 0, sumSizeSq = 0, minSize = double.MaxValue, maxSize = 0, sumGen = 0, sumGeneVal = 0, sumGeneValSq = 0;
            long totalGeneVals = 0;
            var distinctIds = new HashSet<string>(StringComparer.Ordinal);
            var distinctGenomes = new HashSet<ulong>();

            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e)) continue;
                alive++;
                if (e.Genes != null)
                {
                    if (e.Genes.Capabilities.IsWoody) woodyTrees++;
                    var glist = e.Genes.Genome?.Genes;
                    if (glist != null)
                    {
                        totalGeneSlots += glist.Count;
                        ulong h = 14695981039346656037UL;
                        bool hasImm = false, hasOvi = false;
                        for (int i = 0; i < glist.Count; i++)
                        {
                            var g = glist[i];
                            if (g == null || !g.Enabled || string.IsNullOrEmpty(g.DefinitionId)) continue;
                            distinctIds.Add(g.DefinitionId);
                            sumGeneVal += g.Value;
                            sumGeneValSq += g.Value * g.Value;
                            totalGeneVals++;
                            if (g.DefinitionId == "gene_immune") hasImm = true;
                            else if (g.DefinitionId == "gene_oviparous") hasOvi = true;
                            unchecked { h ^= (ulong)g.DefinitionId.GetHashCode(); h *= 1099511628211UL; h ^= (ulong)Mathf.RoundToInt(g.Value / 5f); h *= 1099511628211UL; }
                        }
                        distinctGenomes.Add(h);
                        if (hasImm) immune++;
                        if (hasOvi) ovi++;
                    }
                }
                float sz = 1f;
                var stats = e.GetComponent<EntityStats>();
                if (stats != null && stats.TryGet("size", out float sVal)) sz = sVal;
                sumSize += sz; sumSizeSq += sz * sz;
                if (sz < minSize) minSize = sz;
                if (sz > maxSize) maxSize = sz;
                sumGen += e.Generation;
                if (e.Generation > maxGen) maxGen = e.Generation;
                var egg = OptionalComponent.Read<EggIncubation>(e);
                if (egg != null && egg.Incubating) eggs++;
                var rb = e.GetComponent<Rigidbody>();
                if (rb != null) { if (rb.isKinematic || rb.IsSleeping()) sleepRb++; else activeRb++; }
            }
            if (alive == 0) minSize = 0;
            double meanSize = alive > 0 ? sumSize / alive : 0;
            double stdSize = alive > 0 ? Math.Sqrt(Math.Max(0, sumSizeSq / alive - meanSize * meanSize)) : 0;
            double meanGene = totalGeneVals > 0 ? sumGeneVal / totalGeneVals : 0;
            double stdGene = totalGeneVals > 0 ? Math.Sqrt(Math.Max(0, sumGeneValSq / totalGeneVals - meanGene * meanGene)) : 0;

            double meanMs = 0, p95 = 0, meanFps = 0, low1 = 0;
            if (frameMsList.Count > 0)
            {
                frameMsList.Sort();
                meanMs = frameMsList.Average();
                p95 = frameMsList[Mathf.Clamp((int)(frameMsList.Count * 0.95f), 0, frameMsList.Count - 1)];
                double p99 = frameMsList[Mathf.Clamp((int)(frameMsList.Count * 0.99f), 0, frameMsList.Count - 1)];
                meanFps = meanMs > 0.001 ? 1000.0 / meanMs : 0;
                low1 = p99 > 0.001 ? 1000.0 / p99 : 0;
            }

            return new SampleRecord
            {
                MinuteMark = minuteMark,
                ElapsedSec = elapsedSec,
                GameTimeSec = gameTimeSec,
                MeanFps = meanFps,
                OnePctLowFps = low1,
                P95Ms = p95,
                GcKb = gcFrames > 0 ? (gcBytes / 1024.0) / gcFrames : 0,
                HeapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0),
                ActiveRb = activeRb,
                SleepRb = sleepRb,
                Resources = ColonyResource.All.Count(),
                TotalAlive = snap.TotalAlive,
                Infants = snap.Infants,
                Adults = snap.Adults,
                Elders = snap.Elders,
                Producers = snap.Producers,
                Consumers = snap.Consumers,
                Decomposers = snap.Decomposers,
                Microbes = snap.Microbes,
                WoodyTrees = woodyTrees,
                Diseased = snap.DiseasedCount,
                DeathStarv = EntityDeathSettlement.LossCount(EntityLossCause.Starvation),
                DeathLife = EntityDeathSettlement.LossCount(EntityLossCause.Lifespan),
                DeathCombat = EntityDeathSettlement.LossCount(EntityLossCause.Combat),
                DeathTemp = EntityDeathSettlement.LossCount(EntityLossCause.Temperature),
                DeathDrown = EntityDeathSettlement.LossCount(EntityLossCause.Drowning) + EntityDeathSettlement.LossCount(EntityLossCause.DrowningAndTemperature),
                DeathDisease = EntityDeathSettlement.LossCount(EntityLossCause.Disease),
                AvgGenes = alive > 0 ? (double)totalGeneSlots / alive : 0,
                DistinctGeneTypes = distinctIds.Count,
                DistinctGenomes = distinctGenomes.Count,
                MeanGeneVal = meanGene,
                StdGeneVal = stdGene,
                MutationRounds = MutationRoundController.Rounds,
                ImmuneCarriers = immune,
                OviparousCarriers = ovi,
                MeanSize = meanSize,
                MinSize = minSize,
                MaxSize = maxSize,
                StdSize = stdSize,
                MeanGen = alive > 0 ? sumGen / alive : 0,
                MaxGen = maxGen,
                IncubatingEggs = eggs,
                DecayedRes = CorpseDecaySystem.DecayedCount,
                MeshBuilds = EntityBodyView.MeshBuilds,
                MeshReuses = EntityBodyView.MeshReuses
            };
        }

        private static void AppendSample(string csvPath, string logPath, SampleRecord r)
        {
            File.AppendAllText(csvPath,
                $"{r.MinuteMark},{r.ElapsedSec:F1},{r.GameTimeSec:F1},{r.MeanFps:F2},{r.OnePctLowFps:F2},{r.P95Ms:F2},{r.GcKb:F2},{r.HeapMb:F1}," +
                $"{r.ActiveRb},{r.SleepRb},{r.Resources},{r.DecayedRes},{r.TotalAlive},{r.Infants},{r.Adults},{r.Elders}," +
                $"{r.Producers},{r.Consumers},{r.Decomposers},{r.Microbes},{r.WoodyTrees},{r.Diseased}," +
                $"{r.DeathStarv},{r.DeathLife},{r.DeathCombat},{r.DeathTemp},{r.DeathDrown},{r.DeathDisease}," +
                $"{r.AvgGenes:F2},{r.DistinctGeneTypes},{r.DistinctGenomes},{r.MeanGeneVal:F2},{r.StdGeneVal:F2},{r.MutationRounds},{r.ImmuneCarriers},{r.OviparousCarriers}," +
                $"{r.MeanSize:F3},{r.MinSize:F3},{r.MaxSize:F3},{r.StdSize:F3},{r.MeanGen:F2},{r.MaxGen},{r.IncubatingEggs},{r.MeshBuilds},{r.MeshReuses}\n",
                new UTF8Encoding(false));
            File.AppendAllText(logPath,
                $"[{DateTime.Now:HH:mm:ss}] T={r.MinuteMark:D2}m | FPS={r.MeanFps:F1} (1%Low={r.OnePctLowFps:F1}, GC={r.GcKb:F1}KB/f, Heap={r.HeapMb:F0}MB) | " +
                $"Alive={r.TotalAlive} 生{r.Producers}(树{r.WoodyTrees})/消{r.Consumers}/分{r.Decomposers}/微{r.Microbes} | Res={r.Resources}(腐{r.DecayedRes}) | " +
                $"基因(型{r.DistinctGenomes}/值{r.MeanGeneVal:F1}±{r.StdGeneVal:F1}) | 体型{r.MeanSize:F2}±{r.StdSize:F2} 代均{r.MeanGen:F2}(最高{r.MaxGen}) | 网格{r.MeshBuilds}:{r.MeshReuses}\n",
                new UTF8Encoding(false));
        }

        private string BuildReport(List<SampleRecord> records)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# 游戏内长时压测与生态基因演替报告（{DurationMinutes} 分钟）");
            sb.AppendLine();
            sb.AppendLine($"- **生成时间**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"- **采样间隔**：每 {IntervalMinutes} 分钟一次（共 {records.Count} 个检查点）");
            sb.AppendLine();
            sb.AppendLine("| 时间 | FPS | 1% Low | P95(ms) | GC(KB/f) | Heap(MB) | 存活 | 生(树)/消/分/微 | 资源(腐解) | 基因型 | 体型(均±标) | 最高代 | 溺亡/战亡 | 网格(建:复) |");
            sb.AppendLine("| :---: | ---: | ---: | ---: | ---: | ---: | ---: | :---: | :---: | ---: | :---: | ---: | :---: | :---: |");
            foreach (var r in records)
                sb.AppendLine($"| {r.MinuteMark}m | {r.MeanFps:F1} | {r.OnePctLowFps:F1} | {r.P95Ms:F1} | {r.GcKb:F1} | {r.HeapMb:F0} | {r.TotalAlive} | {r.Producers}({r.WoodyTrees})/{r.Consumers}/{r.Decomposers}/{r.Microbes} | {r.Resources}({r.DecayedRes}) | {r.DistinctGenomes} | {r.MeanSize:F2}±{r.StdSize:F2} | {r.MaxGen} | {r.DeathDrown}/{r.DeathCombat} | {r.MeshBuilds}:{r.MeshReuses} |");
            return sb.ToString();
        }

        private void OnGUI()
        {
            if (!IsRunning || !WorldRuntimeGate.Ready) return;
            if (_hudStyle == null)
            {
                _hudStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.MiddleLeft };
            }
            float w = 440f, h = 30f;
            var rect = new Rect(Screen.width - w - 16f, 52f, w, h);
            var prev = GUI.color;
            GUI.color = new Color(0.05f, 0.08f, 0.14f, 0.82f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(rect.x + 8f, rect.y, rect.width - 72f, rect.height), LastStatus, _hudStyle);
            if (GUI.Button(new Rect(rect.xMax - 60f, rect.y + 3f, 54f, 24f), "停止"))
                StopTest();
            GUI.color = prev;
        }
    }
}
