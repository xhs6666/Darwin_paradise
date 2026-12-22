using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities
{
    // ★ 修复（防Bug回归）：同步生成用注册事件取得身份，避免每个旧实体再次线性Contains旧数组的平方查找。
    public static class EntitySpawnCapture
    {
        public static long Captured { get; private set; }
        public static DarwinEntity Create(Genome genome, Vector3 position, string name = "")
        {
            DarwinEntity child = null;
            void Registered(DarwinEntity entity)
            {
                using var timing = PerformanceTimings.Measure(PerformanceTimings.Area.BirthIdentity);
                if (child == null) { child = entity; Captured++; }
            }
            EntityRegistry.OnRegistered += Registered;
            try { DarwinEntity.Spawner?.Invoke(genome, position, name); }
            finally { EntityRegistry.OnRegistered -= Registered; }
            // ★ 修复：实体出生首帧立即对齐星球径向法线，确保赤道/南半球植物与动物出生即直立，不会横躺或倒插。
            if (child != null && Ecology.EcologyQueries.Planet != null)
            {
                Vector3 up = Ecology.EcologyQueries.Up(child.transform.position);
                if (up.sqrMagnitude > 0.5f)
                {
                    Vector3 fwd = Vector3.ProjectOnPlane(child.transform.forward, up);
                    if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.right);
                    if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.forward);
                    Quaternion rot = Quaternion.LookRotation(fwd.normalized, up);
                    child.transform.rotation = rot;
                    var rb = child.CachedRigidbody;
                    if (rb != null) rb.rotation = rot;
                }
            }
            return child;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => Captured = 0;
    }
}
