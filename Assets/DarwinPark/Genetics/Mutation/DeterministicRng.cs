using System;

namespace DarwinPark.Genetics
{
    // ★ 新增：线程安全且可复现的 SplitMix64 确定性伪随机数生成器，用于多核并行基因突变与性别初始化。
    public struct DeterministicRng
    {
        private ulong _state;

        public DeterministicRng(ulong seed)
        {
            _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        }

        public static ulong Mix(ulong a, ulong b)
        {
            ulong z = a ^ (b * 0x9E3779B97F4A7C15UL + 0xBF58476D1CE4E5B9UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public ulong NextUInt64()
        {
            ulong z = (_state += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>返回 [0, 1) 区间内的浮点值。</summary>
        public float NextFloat01()
        {
            return (NextUInt64() >> 40) * (1.0f / 16777216.0f);
        }

        /// <summary>与 UnityEngine.Random.Range(int, int) 一致：返回 [minInclusive, maxExclusive)。</summary>
        public int Range(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            ulong span = (ulong)(uint)(maxExclusive - minInclusive);
            return minInclusive + (int)(NextUInt64() % span);
        }

        /// <summary>与 UnityEngine.Random.Range(float, float) 一致：返回 [minInclusive, maxInclusive]。</summary>
        public float Range(float minInclusive, float maxInclusive)
        {
            float t = (NextUInt64() >> 40) * (1.0f / 16777215.0f);
            return minInclusive + (maxInclusive - minInclusive) * t;
        }
    }
}
