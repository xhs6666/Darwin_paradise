using System;
using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：全局基因随时间变化趋势采样历史。
    /// 定期记录各基因的携带实体数、生效实体数与均值，供「全局基因统计」页绘制时间序列趋势曲线。
    /// </summary>
    public static class GlobalGeneTrendHistory
    {
        public struct GenePoint
        {
            public int Carriers;
            public int Expressed;
            public float AverageValue;
        }

        public sealed class Sample
        {
            public float GameTime;
            public int TotalAlive;
            public readonly Dictionary<string, GenePoint> Genes = new(StringComparer.Ordinal);
        }

        public const int MaxSamples = 120;
        public const float SampleIntervalGameSeconds = 5f;

        private static readonly List<Sample> _samples = new();
        private static float _lastSampleTime = -999f;

        public static IReadOnlyList<Sample> Samples => _samples;

        public static void SampleIfDue()
        {
            if (!WorldRuntimeGate.Ready) return;
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            if (_samples.Count > 0 && now >= _lastSampleTime && now - _lastSampleTime < SampleIntervalGameSeconds)
                return;

            var sample = new Sample { GameTime = now };
            var accum = new Dictionary<string, (int carriers, int expressed, float sum)>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var seenExp = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entity in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(entity) || entity.Genes?.Evaluation?.Genes == null) continue;
                sample.TotalAlive++;
                seen.Clear();
                seenExp.Clear();
                var evalGenes = entity.Genes.Evaluation.Genes;
                for (int i = 0; i < evalGenes.Count; i++)
                {
                    var ev = evalGenes[i];
                    if (ev.Definition == null) continue;
                    string id = ev.Definition.Id;
                    accum.TryGetValue(id, out var cur);
                    if (seen.Add(id))
                    {
                        cur.carriers++;
                        cur.sum += ev.Gene.Value;
                    }
                    if (ev.IsActive && seenExp.Add(id))
                        cur.expressed++;
                    accum[id] = cur;
                }
            }

            foreach (var kv in accum)
            {
                sample.Genes[kv.Key] = new GenePoint
                {
                    Carriers = kv.Value.carriers,
                    Expressed = kv.Value.expressed,
                    AverageValue = kv.Value.carriers > 0 ? kv.Value.sum / kv.Value.carriers : 0f
                };
            }

            AppendSample(sample);
        }

        public static void RecordFromSnapshot(GlobalStatisticsSnapshot snap)
        {
            if (snap == null) return;
            if (_samples.Count > 0 && snap.SampleGameTime >= _lastSampleTime && snap.SampleGameTime - _lastSampleTime < SampleIntervalGameSeconds)
                return;

            var sample = new Sample
            {
                GameTime = snap.SampleGameTime,
                TotalAlive = snap.TotalAlive
            };
            for (int i = 0; i < snap.Genes.Count; i++)
            {
                var g = snap.Genes[i];
                if (g.Carriers <= 0 && g.Expressed <= 0) continue;
                sample.Genes[g.DefinitionId] = new GenePoint
                {
                    Carriers = g.Carriers,
                    Expressed = g.Expressed,
                    AverageValue = g.AverageValue
                };
            }

            AppendSample(sample);
        }

        private static void AppendSample(Sample sample)
        {
            if (_samples.Count > 0 && sample.GameTime < _lastSampleTime)
                _samples.Clear();
            _samples.Add(sample);
            if (_samples.Count > MaxSamples)
                _samples.RemoveAt(0);
            _lastSampleTime = sample.GameTime;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            _samples.Clear();
            _lastSampleTime = -999f;
        }
    }
}
