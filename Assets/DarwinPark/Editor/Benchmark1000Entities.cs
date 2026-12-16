using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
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
    /// ★ 新增：1000 实体综合性能与 FPS 基准测试器。
    /// 支持编辑器菜单一键测试（DarwinPark/Performance/Run 1000-Entity FPS Benchmark）及批处理运行，
    /// 投放 60% 固着植物（草本 + 树木）+ 40% 移动生物，采样 300 帧输出平均 FPS、1% Low FPS、P95 帧耗时与 GC 分配。
    /// </summary>
    [InitializeOnLoad]
    public static class Benchmark1000Entities
    {
        private const string SessionKey = "DarwinPark.Benchmark1000";
        private static bool _started;
        private static string OutputDir => Path.GetFullPath("Artifacts/Benchmark1000");

        static Benchmark1000Entities()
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

        [MenuItem("DarwinPark/Performance/Run 1000-Entity FPS Benchmark")]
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
            string reportPath = Path.Combine(OutputDir, "fps_report.txt");
            File.WriteAllText(reportPath, "RUNNING...");

            var session = Object.FindFirstObjectByType<WorldSessionManager>();
            if (session == null)
            {
                File.WriteAllText(reportPath, "FAIL: WorldSessionManager not found");
                Finish(exitOnFinish, 1);
                yield break;
            }

            session.autoSaveInterval = 36000;
            session.Create("1000实体FPS基准测试", 10001000, 0.5f, 20f, 44f);
            while (session.Busy) yield return null;

            var clock = ServiceLocator.Get<SimulationClock>();
            clock.Pause();
            EntityPopulationLimit.UseSnapshot(new WorldGameSettings { entityLimit = 1200 });
            FramePacingSettings.SetLimit(0);

            var planet = EcologyQueries.Planet;
            var templates = EcologyDefaults.Current.templates;
            var producerTpl = templates.FirstOrDefault(t => t.id == "producer") ?? templates.First();
            var mobileTpl = templates.FirstOrDefault(t => t.id == "mobile") ?? templates.Last();

            int targetTotal = 1000;
            int needed = Mathf.Max(0, targetTotal - EntityRegistry.All.Count);
            int spawned = 0;

            for (int i = 0; i < needed * 4 && spawned < needed; i++)
            {
                float y = 1f - 2f * ((i + 0.5f) / (needed * 4f));
                float angle = i * 2.39996323f;
                Vector3 dir = new Vector3(Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Cos(angle), y, Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)) * Mathf.Sin(angle));
                Vector3 pt = EcologyQueries.Surface(planet.transform.position + dir * (planet.radius + planet.heightScale));
                if ((pt - planet.transform.position).magnitude <= planet.LocalWaterRadius(pt) + 1.5f) continue;

                bool isPlant = (spawned % 10) < 6;
                var genome = (isPlant ? producerTpl : mobileTpl).Recipe().CreateGenome();
                if (isPlant && (spawned % 5 == 0) && GeneDatabase.Get("gene_woody_trunk") != null)
                {
                    genome.Add(GeneInstance.Create("gene_woody_trunk", 65f, 2));
                }
                var child = EntitySpawnCapture.Create(genome, pt + dir * 0.6f);
                if (child != null)
                {
                    child.Genes.mutationChance = 0f;
                    spawned++;
                }
                if (spawned % 40 == 0) yield return null;
            }

            // 预热 2 秒让刚体落地、网格构建与空间索引稳定
            clock.Play();
            yield return new WaitForSecondsRealtime(2.0f);

            int startCount = EntityRegistry.All.Count;
            var frameTimesMs = new List<double>(360);
            using var gcRecorder = new ProfilerRecorder(ProfilerCategory.Internal, "GC.Alloc", 65536, ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            if (gcRecorder.Valid) gcRecorder.Start();

            double startTime = EditorApplication.timeSinceStartup;
            double prev = startTime;
            while (frameTimesMs.Count < 300 && EditorApplication.timeSinceStartup - startTime < 15.0)
            {
                yield return null;
                double now = EditorApplication.timeSinceStartup;
                frameTimesMs.Add((now - prev) * 1000.0);
                prev = now;
            }
            if (gcRecorder.Valid) gcRecorder.Stop();

            long totalGcBytes = 0;
            if (gcRecorder.Valid)
            {
                for (int i = 0; i < gcRecorder.Count; i++)
                    totalGcBytes += gcRecorder.GetSample(i).Value;
            }

            frameTimesMs.Sort();
            double meanMs = frameTimesMs.Average();
            double meanFps = meanMs > 0.001 ? 1000.0 / meanMs : 0.0;
            double p95Ms = frameTimesMs[Mathf.Clamp((int)(frameTimesMs.Count * 0.95f), 0, frameTimesMs.Count - 1)];
            double p99Ms = frameTimesMs[Mathf.Clamp((int)(frameTimesMs.Count * 0.99f), 0, frameTimesMs.Count - 1)];
            double onePercentLowFps = p99Ms > 0.001 ? 1000.0 / p99Ms : 0.0;
            double gcKbPerFrame = frameTimesMs.Count > 0 ? (totalGcBytes / 1024.0) / frameTimesMs.Count : 0.0;

            string summary =
                $"=== Darwin Paradise 1000-Entity FPS Benchmark ===\n" +
                $"Entities: {startCount} -> {EntityRegistry.All.Count}\n" +
                $"Sampled Frames: {frameTimesMs.Count}\n" +
                $"Mean FPS: {meanFps:F1} FPS ({meanMs:F2} ms/frame)\n" +
                $"1% Low FPS: {onePercentLowFps:F1} FPS (P99: {p99Ms:F2} ms)\n" +
                $"P95 Frame Time: {p95Ms:F2} ms\n" +
                $"GC Alloc: {gcKbPerFrame:F2} KB/frame\n" +
                $"Resolution: {Screen.width}x{Screen.height}\n";

            File.WriteAllText(reportPath, summary);
            Debug.Log(summary);
            Finish(exitOnFinish, 0);
        }

        private static void Finish(bool exitOnFinish, int code)
        {
            SessionState.SetBool(SessionKey, false);
            _started = false;
            if (exitOnFinish) EditorApplication.Exit(code);
        }
    }
}
