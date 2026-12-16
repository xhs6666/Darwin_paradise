using System;
using System.Collections.Generic;
using System.Threading;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Genetics
{
    // ★ 适配：升级为 32 分片锁条带 + 无字符串拼接的结构化零分配查询缓存，支持多核工作线程安全并发读取与插入。
    public static class GeneExpressionCache
    {
        private const int StripeCount = 32;
        private const int StripeMask = StripeCount - 1;

        private sealed class Value
        {
            public int index;
            public GeneDefinition definition;
            public GeneStateDefinition state;
            public float suppression, strength, environment, role;
            public bool gestating, missingRequirements;
            public KeyValuePair<string, float>[] attributes;
        }

        private readonly struct CachedGeneKey
        {
            public readonly string definitionId;
            public readonly int valueBits;
            public readonly int copyStrengthBits;
            public readonly int tier;
            public readonly bool enabled;
            public readonly string[] missingStateIds;
            public readonly int roleBits;

            public CachedGeneKey(GeneInstance gene, float role)
            {
                definitionId = gene.DefinitionId;
                valueBits = BitConverter.SingleToInt32Bits(gene.Value);
                copyStrengthBits = BitConverter.SingleToInt32Bits(gene.CopyStrength);
                tier = gene.Tier;
                enabled = gene.Enabled;
                roleBits = BitConverter.SingleToInt32Bits(role);
                if (gene.MissingStateIds != null && gene.MissingStateIds.Count > 0)
                {
                    missingStateIds = new string[gene.MissingStateIds.Count];
                    for (int i = 0; i < missingStateIds.Length; i++) missingStateIds[i] = gene.MissingStateIds[i];
                }
                else
                {
                    missingStateIds = Array.Empty<string>();
                }
            }
        }

        private sealed class CacheSlot
        {
            public ulong Hash;
            public int CatalogVersion;
            public bool Gestating;
            public int SuppressionBits;
            public string Exempt;
            public CachedGeneKey[] Genes;
            public Value[] Values;
            public KeyValuePair<string, float>[] Attributes;
            public CacheSlot BucketNext;

            public bool Matches(int catalogVersion, Genome genome, bool gestating, int suppressionBits, string exempt, IReadOnlyDictionary<string, float> roles)
            {
                if (CatalogVersion != catalogVersion || Gestating != gestating || SuppressionBits != suppressionBits) return false;
                if (!string.Equals(Exempt, exempt, StringComparison.Ordinal)) return false;

                var gList = genome.Genes;
                if (Genes.Length != gList.Count) return false;

                for (int i = 0; i < Genes.Length; i++)
                {
                    ref readonly var ck = ref Genes[i];
                    var g = gList[i];
                    if (ck.tier != g.Tier || ck.enabled != g.Enabled) return false;
                    if (ck.valueBits != BitConverter.SingleToInt32Bits(g.Value)) return false;
                    if (ck.copyStrengthBits != BitConverter.SingleToInt32Bits(g.CopyStrength)) return false;
                    if (!string.Equals(ck.definitionId, g.DefinitionId, StringComparison.Ordinal)) return false;

                    float role = 0f;
                    if (roles != null && g.DefinitionId != null) roles.TryGetValue(g.DefinitionId, out role);
                    if (ck.roleBits != BitConverter.SingleToInt32Bits(role)) return false;

                    var m = g.MissingStateIds;
                    int mCount = m?.Count ?? 0;
                    if (ck.missingStateIds.Length != mCount) return false;
                    for (int j = 0; j < mCount; j++)
                    {
                        if (!string.Equals(ck.missingStateIds[j], m[j], StringComparison.Ordinal)) return false;
                    }
                }
                return true;
            }
        }

        private sealed class Stripe
        {
            public readonly object Sync = new object();
            public readonly Dictionary<ulong, CacheSlot> Buckets = new Dictionary<ulong, CacheSlot>();
            public readonly Queue<CacheSlot> Order = new Queue<CacheSlot>();

            public CacheSlot Find(ulong hash, int catalogVersion, Genome genome, bool gestating, int suppressionBits, string exempt, IReadOnlyDictionary<string, float> roles)
            {
                if (!Buckets.TryGetValue(hash, out var node)) return null;
                while (node != null)
                {
                    if (node.Hash == hash && node.Matches(catalogVersion, genome, gestating, suppressionBits, exempt, roles))
                        return node;
                    node = node.BucketNext;
                }
                return null;
            }

            public void Insert(CacheSlot slot)
            {
                Buckets.TryGetValue(slot.Hash, out var head);
                slot.BucketNext = head;
                Buckets[slot.Hash] = slot;
                Order.Enqueue(slot);
            }

            public bool EvictOldest()
            {
                if (Order.Count == 0) return false;
                var victim = Order.Dequeue();
                if (!Buckets.TryGetValue(victim.Hash, out var head)) return false;
                if (ReferenceEquals(head, victim))
                {
                    if (victim.BucketNext != null) Buckets[victim.Hash] = victim.BucketNext;
                    else Buckets.Remove(victim.Hash);
                    victim.BucketNext = null;
                    return true;
                }
                var prev = head;
                var curr = head.BucketNext;
                while (curr != null)
                {
                    if (ReferenceEquals(curr, victim))
                    {
                        prev.BucketNext = curr.BucketNext;
                        curr.BucketNext = null;
                        return true;
                    }
                    prev = curr;
                    curr = curr.BucketNext;
                }
                return false;
            }

            public void Clear()
            {
                Buckets.Clear();
                Order.Clear();
            }
        }

        private static readonly Stripe[] Stripes = CreateStripes();
        private static long _hits;
        private static long _misses;
        private static int _totalCount;
        private static int _evictCursor;

        public static long Hits => Interlocked.Read(ref _hits);
        public static long Misses => Interlocked.Read(ref _misses);
        public static int Count => Volatile.Read(ref _totalCount);

        private static Stripe[] CreateStripes()
        {
            var arr = new Stripe[StripeCount];
            for (int i = 0; i < StripeCount; i++) arr[i] = new Stripe();
            return arr;
        }

        private static ulong Mix(ulong h, ulong v)
        {
            h ^= v;
            h *= 1099511628211UL;
            return h;
        }

        private static ulong HashString(ulong h, string text)
        {
            if (text == null) return Mix(h, 0x9E3779B97F4A7C15UL);
            h = Mix(h, (uint)text.Length);
            unchecked
            {
                h = Mix(h, (uint)StringComparer.Ordinal.GetHashCode(text));
            }
            return h;
        }

        private static ulong ComputeHash(int catalogVersion, Genome genome, bool gestating, int suppressionBits, string exempt, IReadOnlyDictionary<string, float> roles)
        {
            ulong h = 14695981039346656037UL;
            h = Mix(h, (uint)catalogVersion);
            h = Mix(h, gestating ? 1UL : 0UL);
            h = Mix(h, (uint)suppressionBits);
            h = HashString(h, exempt);

            var genes = genome.Genes;
            h = Mix(h, (uint)genes.Count);
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                h = HashString(h, g.DefinitionId);
                h = Mix(h, (uint)BitConverter.SingleToInt32Bits(g.Value));
                h = Mix(h, (uint)BitConverter.SingleToInt32Bits(g.CopyStrength));
                h = Mix(h, (uint)g.Tier);
                h = Mix(h, g.Enabled ? 1UL : 0UL);

                var m = g.MissingStateIds;
                int mCount = m?.Count ?? 0;
                h = Mix(h, (uint)mCount);
                for (int j = 0; j < mCount; j++) h = HashString(h, m[j]);

                float role = 0f;
                if (roles != null && g.DefinitionId != null) roles.TryGetValue(g.DefinitionId, out role);
                h = Mix(h, (uint)BitConverter.SingleToInt32Bits(role));
            }
            // 最后雪崩一次，保证低 5 位分片下标分布均匀
            h ^= h >> 33;
            h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33;
            return h;
        }

        private static KeyValuePair<string, float>[] SnapshotDict(Dictionary<string, float> dict)
        {
            if (dict == null || dict.Count == 0) return Array.Empty<KeyValuePair<string, float>>();
            var arr = new KeyValuePair<string, float>[dict.Count];
            int i = 0;
            foreach (var kv in dict) arr[i++] = kv;
            return arr;
        }

        private static Dictionary<string, float> CloneDict(KeyValuePair<string, float>[] pairs)
        {
            if (pairs == null || pairs.Length == 0) return new Dictionary<string, float>();
            var dict = new Dictionary<string, float>(pairs.Length);
            for (int i = 0; i < pairs.Length; i++) dict[pairs[i].Key] = pairs[i].Value;
            return dict;
        }

        private static GenomeEvaluation Materialize(CacheSlot slot, Genome genome)
        {
            var genes = genome.Genes;
            var result = new GenomeEvaluation
            {
                Attributes = CloneDict(slot.Attributes)
            };
            result.Genes.Capacity = slot.Values.Length;
            for (int i = 0; i < slot.Values.Length; i++)
            {
                var v = slot.Values[i];
                result.Genes.Add(new GeneEvaluation
                {
                    Gene = genes[v.index],
                    GenomeIndex = v.index,
                    Definition = v.definition,
                    State = v.state,
                    MissingRequirements = v.missingRequirements,
                    SuppressionAmount = v.suppression,
                    EffectiveStrength = v.strength,
                    EnvironmentSuppression = v.environment,
                    RoleSuppression = v.role,
                    GestatingAtEvaluation = v.gestating,
                    AttributeContributions = CloneDict(v.attributes)
                });
            }
            return result;
        }

        public static GenomeEvaluation Resolve(Genome genome, bool gestating, float suppression, string exempt, IReadOnlyDictionary<string, float> roles)
        {
            var settings = SimulationOptimization.Current;
            if (!settings.expressionCache || genome == null)
                return GeneValueResolver.ResolveUncached(genome, gestating, suppression, exempt, roles);

            GeneDatabase.EnsureLoaded();
            int catalogVersion = CompiledGeneCatalog.Current?.Version ?? 0;
            int suppressionBits = BitConverter.SingleToInt32Bits(suppression);
            ulong hash = ComputeHash(catalogVersion, genome, gestating, suppressionBits, exempt, roles);
            var stripe = Stripes[(int)(hash & StripeMask)];

            lock (stripe.Sync)
            {
                var cached = stripe.Find(hash, catalogVersion, genome, gestating, suppressionBits, exempt, roles);
                if (cached != null)
                {
                    Interlocked.Increment(ref _hits);
                    return Materialize(cached, genome);
                }
            }

            // 缓存未命中时在锁外执行纯求值，避免同一分片上的并发线程相互阻塞。
            var evaluated = GeneValueResolver.ResolveUncached(genome, gestating, suppression, exempt, roles);

            var gList = genome.Genes;
            var cachedKeys = new CachedGeneKey[gList.Count];
            for (int i = 0; i < gList.Count; i++)
            {
                var g = gList[i];
                float role = 0f;
                if (roles != null && g.DefinitionId != null) roles.TryGetValue(g.DefinitionId, out role);
                cachedKeys[i] = new CachedGeneKey(g, role);
            }

            var values = new Value[evaluated.Genes.Count];
            for (int i = 0; i < evaluated.Genes.Count; i++)
            {
                var v = evaluated.Genes[i];
                values[i] = new Value
                {
                    index = v.GenomeIndex,
                    definition = v.Definition,
                    state = v.State,
                    missingRequirements = v.MissingRequirements,
                    suppression = v.SuppressionAmount,
                    strength = v.EffectiveStrength,
                    environment = v.EnvironmentSuppression,
                    role = v.RoleSuppression,
                    gestating = v.GestatingAtEvaluation,
                    attributes = SnapshotDict(v.AttributeContributions)
                };
            }

            var newSlot = new CacheSlot
            {
                Hash = hash,
                CatalogVersion = catalogVersion,
                Gestating = gestating,
                SuppressionBits = suppressionBits,
                Exempt = exempt,
                Genes = cachedKeys,
                Values = values,
                Attributes = SnapshotDict(evaluated.Attributes)
            };

            int limit = settings.expressionCacheLimit;
            int perStripeTarget = Math.Max(1, limit / StripeCount);

            lock (stripe.Sync)
            {
                // 二次检查：若另一线程刚完成相同键求值并写入，计为未命中但不重复插入条目。
                if (stripe.Find(hash, catalogVersion, genome, gestating, suppressionBits, exempt, roles) != null)
                {
                    Interlocked.Increment(ref _misses);
                    return evaluated;
                }

                Interlocked.Increment(ref _misses);
                while (stripe.Order.Count >= perStripeTarget && Volatile.Read(ref _totalCount) >= limit)
                {
                    if (stripe.EvictOldest()) Interlocked.Decrement(ref _totalCount);
                    else break;
                }

                stripe.Insert(newSlot);
                Interlocked.Increment(ref _totalCount);
            }

            // 全局总容量超出上限时（例如配置较小的 expressionCacheLimit），按轮询从其它分片淘汰最旧项。
            int attempts = 0;
            while (Volatile.Read(ref _totalCount) > limit && attempts < StripeCount * 2)
            {
                attempts++;
                int idx = Interlocked.Increment(ref _evictCursor) & StripeMask;
                var victimStripe = Stripes[idx];
                lock (victimStripe.Sync)
                {
                    if (Volatile.Read(ref _totalCount) <= limit) break;
                    if (victimStripe.EvictOldest()) Interlocked.Decrement(ref _totalCount);
                }
            }

            return evaluated;
        }

        public static void Clear()
        {
            for (int i = 0; i < StripeCount; i++)
            {
                lock (Stripes[i].Sync)
                {
                    Stripes[i].Clear();
                }
            }
            Volatile.Write(ref _totalCount, 0);
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => Clear();
    }
}
