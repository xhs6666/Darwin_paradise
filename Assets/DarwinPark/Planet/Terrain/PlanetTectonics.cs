using UnityEngine;

namespace DarwinPark.Planet
{
    // ★ 新增：用同一种子划分球面板块，以欧拉旋转的相对速度计算挤压和张裂地形。
    internal sealed class PlanetTectonics
    {
        private readonly Vector3[] _sites;
        private readonly Vector3[] _rotationAxes;
        private readonly ImprovedNoise _noise;
        private readonly LandformSettings _settings;
        private readonly float _boundarySine;

        public PlanetTectonics(int seed, LandformSettings settings)
        {
            _settings = settings;
            _boundarySine = Mathf.Sin(settings.plateBoundaryDegrees * Mathf.Deg2Rad);
            _noise = new ImprovedNoise(unchecked(seed + 8677));
            var random = new DeterministicRandom(unchecked(seed + 4507));
            var rotation = Quaternion.AngleAxis(360f * random.NextFloat(), RandomDirection(random));
            _sites = new Vector3[settings.tectonicPlateCount];
            _rotationAxes = new Vector3[_sites.Length];
            const float goldenAngle = 2.39996323f;
            for (int i = 0; i < _sites.Length; i++)
            {
                // ★ 新增：等面积近似布点避免小板块扎堆，随机旋转让不同种子的边界方向变化。
                float y = 1f - 2f * (i + .5f) / _sites.Length;
                _sites[i] = rotation * Direction(y, i * goldenAngle);
                _rotationAxes[i] = RandomDirection(random) * Mathf.Lerp(.5f, 1f, random.NextFloat());
            }
        }

        public float Relief(Vector3 direction)
        {
            int first = 0, second = 1;
            float nearest = Vector3.Dot(direction, _sites[first]);
            float next = Vector3.Dot(direction, _sites[second]);
            if (next > nearest)
            {
                (first, second) = (second, first);
                (nearest, next) = (next, nearest);
            }
            for (int i = 2; i < _sites.Length; i++)
            {
                float alignment = Vector3.Dot(direction, _sites[i]);
                if (alignment > nearest)
                {
                    second = first;
                    next = nearest;
                    first = i;
                    nearest = alignment;
                }
                else if (alignment > next)
                {
                    second = i;
                    next = alignment;
                }
            }

            // ★ 新增：固定板块对的顺序保证两侧使用同一个有符号距离，跨界时山脊连续。
            int a = Mathf.Min(first, second), b = Mathf.Max(first, second);
            var boundaryNormal = (_sites[b] - _sites[a]).normalized;
            float distance = Vector3.Dot(direction, boundaryNormal) / _boundarySine;
            if (Mathf.Abs(distance) >= 1f + _settings.plateBoundaryBend) return 0;
            distance += _noise.Noise(direction * _settings.plateBoundaryNoiseFrequency) * _settings.plateBoundaryBend;
            float band = Mathf.SmoothStep(0, 1, 1 - Mathf.Abs(distance));
            if (band <= 0) return 0;

            // ★ 新增：在共同边界一点比较双方速度。剪切分量不抬升地面。
            Vector3 boundaryPoint = (direction - boundaryNormal * Vector3.Dot(direction, boundaryNormal)).normalized;
            Vector3 relativeVelocity = Vector3.Cross(_rotationAxes[a] - _rotationAxes[b], boundaryPoint);
            float compression = Vector3.Dot(relativeVelocity, boundaryNormal) * .5f;
            float roughness = .75f + .25f * _noise.Noise(direction * (3f * _settings.plateBoundaryNoiseFrequency));
            return compression >= 0
                ? compression * _settings.plateUplift * band * roughness
                : compression * _settings.plateRiftDepth * band;
        }

        private static Vector3 RandomDirection(DeterministicRandom random) =>
            Direction(2f * random.NextFloat() - 1f, 2f * Mathf.PI * random.NextFloat());

        private static Vector3 Direction(float y, float azimuth)
        {
            float radius = Mathf.Sqrt(Mathf.Max(0, 1 - y * y));
            return new Vector3(radius * Mathf.Cos(azimuth), y, radius * Mathf.Sin(azimuth));
        }
    }
}
