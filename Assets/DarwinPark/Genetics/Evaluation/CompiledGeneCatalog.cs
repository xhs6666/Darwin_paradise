using System;
using System.Collections.Generic;
using System.Threading;

namespace DarwinPark.Genetics
{
    // ★ 新增：不可变的编译期基因目录快照；主线程构建一次后可供工作线程无锁并发只读查表。
    public sealed class CompiledGeneCatalog
    {
        public readonly struct CompiledRule
        {
            public readonly int TargetIndex;
            public readonly string TargetId;
            public readonly float Coefficient;

            public CompiledRule(int targetIndex, string targetId, float coefficient)
            {
                TargetIndex = targetIndex;
                TargetId = targetId;
                Coefficient = coefficient;
            }
        }

        public sealed class Entry
        {
            public int Index;
            public string Id;
            public GeneDefinition Definition;
            public int Tier;
            public int Priority;
            public bool IsLocomotion;
            public bool SuppressionOnlyWhileGestating;
            public int[] RequiresIndices;
            public CompiledRule[] SuppressionRules;
        }

        private static int _versionCounter;
        private static volatile CompiledGeneCatalog _current;

        public static CompiledGeneCatalog Current => _current;

        public readonly int Version;
        public readonly int Count;
        public readonly Entry[] Entries;
        private readonly Dictionary<string, int> _idToIndex;

        private CompiledGeneCatalog(int version, Entry[] entries, Dictionary<string, int> idToIndex)
        {
            Version = version;
            Count = entries.Length;
            Entries = entries;
            _idToIndex = idToIndex;
        }

        public bool TryGetEntry(string id, out Entry entry)
        {
            if (id != null && _idToIndex.TryGetValue(id, out int index))
            {
                entry = Entries[index];
                return true;
            }
            entry = null;
            return false;
        }

        public static CompiledGeneCatalog Build(IReadOnlyDictionary<string, GeneDefinition> definitions)
        {
            if (definitions == null || definitions.Count == 0)
            {
                _current = null;
                return null;
            }

            var orderedIds = new List<string>(definitions.Keys);
            orderedIds.Sort(StringComparer.Ordinal);

            int count = orderedIds.Count;
            var entries = new Entry[count];
            var idToIndex = new Dictionary<string, int>(count, StringComparer.Ordinal);

            for (int i = 0; i < count; i++)
            {
                string id = orderedIds[i];
                var def = definitions[id];
                idToIndex[id] = i;
                entries[i] = new Entry
                {
                    Index = i,
                    Id = id,
                    Definition = def,
                    Tier = def.Tier,
                    Priority = def.Priority,
                    IsLocomotion = def.Category == GeneCategory.Locomotion,
                    SuppressionOnlyWhileGestating = def.SuppressionOnlyWhileGestating || id == "gene_reproduction"
                };
            }

            for (int i = 0; i < count; i++)
            {
                var entry = entries[i];
                var def = entry.Definition;

                if (def.RequiresGenes != null && def.RequiresGenes.Count > 0)
                {
                    var req = new int[def.RequiresGenes.Count];
                    for (int r = 0; r < req.Length; r++)
                    {
                        string reqId = def.RequiresGenes[r];
                        req[r] = reqId != null && idToIndex.TryGetValue(reqId, out int idx) ? idx : -1;
                    }
                    entry.RequiresIndices = req;
                }
                else
                {
                    entry.RequiresIndices = Array.Empty<int>();
                }

                if (def.SuppressionRules != null && def.SuppressionRules.Count > 0)
                {
                    var rules = new List<CompiledRule>(def.SuppressionRules.Count);
                    for (int r = 0; r < def.SuppressionRules.Count; r++)
                    {
                        var rule = def.SuppressionRules[r];
                        if (rule.TargetGeneId == null) continue;
                        int targetIndex = idToIndex.TryGetValue(rule.TargetGeneId, out int idx) ? idx : -1;
                        rules.Add(new CompiledRule(targetIndex, rule.TargetGeneId, rule.Coefficient));
                    }
                    entry.SuppressionRules = rules.ToArray();
                }
                else
                {
                    entry.SuppressionRules = Array.Empty<CompiledRule>();
                }
            }

            int version = Interlocked.Increment(ref _versionCounter);
            var catalog = new CompiledGeneCatalog(version, entries, idToIndex);
            _current = catalog;
            return catalog;
        }

        public static void Clear()
        {
            Interlocked.Increment(ref _versionCounter);
            _current = null;
        }
    }
}
