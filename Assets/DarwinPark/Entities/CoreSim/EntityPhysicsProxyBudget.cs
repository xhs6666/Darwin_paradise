using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ Phase III（零副作用轻量物理脚本裁剪池 EntityPhysicsProxyBudget）：
    /// - 保留所有实体的 Collider 与移动刚体状态（确保任意拉远视角下 AI 正常移动模拟、右键信息面板与左键选中 100% 可用）；
    /// - 仅对固着植物与非玩家远景实体关闭冗余的逐实体 FixedUpdate 组件（EntitySurfaceAnchor、EntityJumpMotor），
    ///   在零功能副作用的前提下消除千级实体每帧 2,000+ 次 Unity C++→C# FixedUpdate 跨界回调。
    /// </summary>
    public static class EntityPhysicsProxyBudget
    {
        public const float NearProxyRadius = 40f;
        public const float NearProxyRadiusSqr = NearProxyRadius * NearProxyRadius;
        private const int ReclassifyIntervalFrames = 8;

        private sealed class ProxyState
        {
            public bool FixedHooksDisabled;
            public EntitySurfaceAnchor Anchor;
            public EntityJumpMotor JumpMotor;
            public EntityManualControl Manual;
            public bool CachedComponents;
        }

        private static readonly Dictionary<DarwinEntity, ProxyState> States = new(1024);
        private static int _lastReclassifyFrame = -1;
        public static int OffloadedCount { get; private set; }
        public static int ActiveProxyCount { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            States.Clear();
            _lastReclassifyFrame = -1;
            OffloadedCount = 0;
            ActiveProxyCount = 0;
        }

        public static void Unregister(DarwinEntity entity)
        {
            if (entity != null) States.Remove(entity);
        }

        public static bool IsOffloaded(DarwinEntity entity)
            => entity != null && States.TryGetValue(entity, out var s) && s.FixedHooksDisabled;

        /// <summary>由 EntityCoreTickBatch.Update 每帧调用：周期裁剪固着植物与远景非玩家实体的冗余 FixedUpdate 组件。</summary>
        public static void Tick(float dt)
        {
            int count = EntitySimStore.Count;
            if (count < 64 || !EntitySimStore.IsCreated) return;

            int frame = Time.frameCount;
            if (frame - _lastReclassifyFrame < ReclassifyIntervalFrames && _lastReclassifyFrame >= 0)
                return;
            _lastReclassifyFrame = frame;

            var cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            bool hasCam = cam != null;

            int active = 0;
            int offloaded = 0;

            for (int i = 0; i < count; i++)
            {
                var entity = EntitySimStore.GetManagedByDenseSlot(i);
                if (entity == null || !entity.isActiveAndEnabled) continue;

                if (!States.TryGetValue(entity, out var state))
                {
                    state = new ProxyState();
                    States[entity] = state;
                }
                if (!state.CachedComponents)
                {
                    state.Anchor = OptionalComponent.Read<EntitySurfaceAnchor>(entity);
                    state.JumpMotor = OptionalComponent.Read<EntityJumpMotor>(entity);
                    state.Manual = OptionalComponent.Read<EntityManualControl>(entity);
                    state.CachedComponents = true;
                }

                bool isPlayer = state.Manual != null && state.Manual.IsControlled;
                bool isSessile = entity.Genes != null && entity.Genes.Capabilities.IsSessilePlant;
                bool isNear = !isSessile && hasCam && (entity.transform.position - camPos).sqrMagnitude <= NearProxyRadiusSqr;

                // ★ 仅玩家主控与近景移动动物保留 EntityJumpMotor / EntitySurfaceAnchor 独立 FixedUpdate；
                // 所有实体均保留完整 Collider 与移动刚体，确保拉远观察时移动模拟与右键信息面板完全不受影响。
                bool keepFixedHooks = isPlayer || isNear;
                if (keepFixedHooks)
                {
                    active++;
                    if (state.FixedHooksDisabled)
                    {
                        state.FixedHooksDisabled = false;
                        if (state.Anchor != null && !state.Anchor.enabled) state.Anchor.enabled = true;
                        if (state.JumpMotor != null && !state.JumpMotor.enabled) state.JumpMotor.enabled = true;
                    }
                }
                else
                {
                    offloaded++;
                    if (!state.FixedHooksDisabled)
                    {
                        state.FixedHooksDisabled = true;
                        if (state.Anchor != null && state.Anchor.enabled) state.Anchor.enabled = false;
                        if (state.JumpMotor != null && state.JumpMotor.enabled) state.JumpMotor.enabled = false;
                    }
                }
            }

            ActiveProxyCount = active;
            OffloadedCount = offloaded;
        }
    }
}
