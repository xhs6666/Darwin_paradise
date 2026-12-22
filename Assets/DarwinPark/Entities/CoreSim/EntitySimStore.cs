using System;
using System.Collections.Generic;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Logic;
using DarwinPark.Genetics;
using Unity.Collections;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ Phase II（万级实体 SoA 内核）：轻量非托管实体句柄（8 字节），支持 Swap-Back 紧凑数组与版本号防悬挂。
    /// </summary>
    public readonly struct EntityHandle : IEquatable<EntityHandle>
    {
        public readonly int Id;
        public readonly int Version;

        public bool IsValid => Id > 0;

        public EntityHandle(int id, int version)
        {
            Id = id;
            Version = version;
        }

        public bool Equals(EntityHandle other) => Id == other.Id && Version == other.Version;
        public override bool Equals(object obj) => obj is EntityHandle other && Equals(other);
        public override int GetHashCode() => unchecked((Id * 397) ^ Version);
    }

    [Flags]
    public enum SimEntityFlags : uint
    {
        None = 0,
        Sessile = 1u << 0,
        Microbe = 1u << 1,
        Underwater = 1u << 2,
        AquaticOnly = 1u << 3,
        CanSwim = 1u << 4,
        Asleep = 1u << 5,
        PlayerControlled = 1u << 6,
        Gestating = 1u << 7,
        Dormant = 1u << 8,
        Dead = 1u << 9,
        ProxyOffloaded = 1u << 10
    }

    /// <summary>
    /// ★ 紧凑运动与空间状态（64 字节，Cache-Line 对齐，100% Burst Blittable）。
    /// </summary>
    public struct SimTransform
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 SurfaceNormal;
        public float BodyRadius;
        public float Altitude;
        public uint Flags;
        public int ArchetypeId;
        public int CellId;
    }

    /// <summary>
    /// ★ 紧凑生理、四维特殊营养与生命周期状态（Burst Blittable）。
    /// </summary>
    public struct SimVitals
    {
        public float Hp;
        public float MaxHp;
        public float Nutrient;
        public float MaxNutrient;
        public float Stored;
        public float MaxStored;
        public Vector4 SpecialNutrients;
        public float MetabolismRate;
        public float Size;
        public float ReproCooldown;
        public byte NutrientGateMask;
        public byte LifeStage;
        public byte RoleKind; // 0=Producer, 1=Herbivore, 2=Omnivore, 3=Carnivore, 4=Scavenger, 5=Microbe
        public byte SleepBits;
    }

    /// <summary>
    /// ★ Phase II（Hybrid DOD 核心数据仓库）：
    /// 将全星球所有实体的高频运动、生理、营养与 64B 部件烘焙数据存入连续非托管 NativeArray（SoA），
    /// 删除时采用 O(1) Swap-Back 保持数组 100% 稠密，为全链路 Burst Job 管线与 Phase III 去 GameObject 化奠定底座。
    /// </summary>
    public static class EntitySimStore
    {
        public const int InitialCapacity = 1024;

        private static int _count;
        private static int _capacity;
        private static int _nextId = 1;
        private static bool _hookedQuit;

        // 稠密 SoA 非托管数组（索引为 denseSlot: 0 .. _count - 1）
        private static NativeArray<SimTransform> _transforms;
        private static NativeArray<SimVitals> _vitals;
        private static NativeArray<BakedOrganProfile> _organs;
        private static NativeArray<int> _denseToId;

        // 托管桥接（Phase II 期间与现有 DarwinEntity 双向同步；Phase III 去壳后允许为 null）
        private static DarwinEntity[] _managed = Array.Empty<DarwinEntity>();
        private static readonly Dictionary<int, int> IdToDense = new(1024);
        private static readonly Dictionary<int, int> IdToVersion = new(1024);
        private static readonly Dictionary<DarwinEntity, EntityHandle> ManagedToHandle = new(1024);

        public static int Count => _count;
        public static bool IsCreated => _transforms.IsCreated;
        public static NativeArray<SimTransform> Transforms => _transforms;
        public static NativeArray<SimVitals> Vitals => _vitals;
        public static NativeArray<BakedOrganProfile> Organs => _organs;
        public static NativeArray<int> DenseToId => _denseToId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            DisposeAll();
            if (!_hookedQuit)
            {
                _hookedQuit = true;
                Application.quitting += DisposeAll;
            }
        }

        public static void DisposeAll()
        {
            if (_transforms.IsCreated) _transforms.Dispose();
            if (_vitals.IsCreated) _vitals.Dispose();
            if (_organs.IsCreated) _organs.Dispose();
            if (_denseToId.IsCreated) _denseToId.Dispose();
            _managed = Array.Empty<DarwinEntity>();
            IdToDense.Clear();
            IdToVersion.Clear();
            ManagedToHandle.Clear();
            _count = 0;
            _capacity = 0;
            _nextId = 1;
        }

        private static void EnsureCapacity(int needed)
        {
            if (_transforms.IsCreated && _capacity >= needed) return;
            int newCap = Mathf.Max(InitialCapacity, _capacity == 0 ? InitialCapacity : _capacity * 2);
            while (newCap < needed) newCap *= 2;

            var newTransforms = new NativeArray<SimTransform>(newCap, Allocator.Persistent);
            var newVitals = new NativeArray<SimVitals>(newCap, Allocator.Persistent);
            var newOrgans = new NativeArray<BakedOrganProfile>(newCap, Allocator.Persistent);
            var newDenseToId = new NativeArray<int>(newCap, Allocator.Persistent);
            var newManaged = new DarwinEntity[newCap];

            if (_count > 0 && _transforms.IsCreated)
            {
                NativeArray<SimTransform>.Copy(_transforms, newTransforms, _count);
                NativeArray<SimVitals>.Copy(_vitals, newVitals, _count);
                NativeArray<BakedOrganProfile>.Copy(_organs, newOrgans, _count);
                NativeArray<int>.Copy(_denseToId, newDenseToId, _count);
                Array.Copy(_managed, newManaged, _count);
            }

            if (_transforms.IsCreated) _transforms.Dispose();
            if (_vitals.IsCreated) _vitals.Dispose();
            if (_organs.IsCreated) _organs.Dispose();
            if (_denseToId.IsCreated) _denseToId.Dispose();

            _transforms = newTransforms;
            _vitals = newVitals;
            _organs = newOrgans;
            _denseToId = newDenseToId;
            _managed = newManaged;
            _capacity = newCap;
        }

        /// <summary>向非托管 SoA 仓库注册一个实体（Phase II 桥接入口）。</summary>
        public static EntityHandle Register(DarwinEntity entity)
        {
            if (entity == null) return default;
            if (ManagedToHandle.TryGetValue(entity, out var existing))
                return existing;

            EnsureCapacity(_count + 1);
            int id = _nextId++;
            int ver = 1;
            int slot = _count++;

            var handle = new EntityHandle(id, ver);
            _denseToId[slot] = id;
            _managed[slot] = entity;
            IdToDense[id] = slot;
            IdToVersion[id] = ver;
            ManagedToHandle[entity] = handle;

            SyncSlotFromManaged(slot, entity);
            return handle;
        }

        /// <summary>O(1) Swap-Back 注销实体，保证 SoA 数组始终 100% 稠密无空洞。</summary>
        public static void Unregister(DarwinEntity entity)
        {
            if (entity == null || !ManagedToHandle.TryGetValue(entity, out var handle)) return;
            ManagedToHandle.Remove(entity);
            Unregister(handle);
        }

        public static void Unregister(EntityHandle handle)
        {
            if (!handle.IsValid || !IdToDense.TryGetValue(handle.Id, out int slot)) return;
            if (IdToVersion.TryGetValue(handle.Id, out int ver) && ver != handle.Version) return;

            int last = _count - 1;
            if (slot != last)
            {
                _transforms[slot] = _transforms[last];
                _vitals[slot] = _vitals[last];
                _organs[slot] = _organs[last];
                int movedId = _denseToId[last];
                _denseToId[slot] = movedId;
                _managed[slot] = _managed[last];
                IdToDense[movedId] = slot;
            }

            _managed[last] = null;
            _count--;
            IdToDense.Remove(handle.Id);
            IdToVersion.Remove(handle.Id);
        }

        public static bool TryGetDenseSlot(EntityHandle handle, out int slot)
        {
            slot = -1;
            if (!handle.IsValid || !IdToDense.TryGetValue(handle.Id, out slot)) return false;
            return IdToVersion.TryGetValue(handle.Id, out int ver) && ver == handle.Version;
        }

        public static DarwinEntity GetManagedByDenseSlot(int denseSlot)
            => (uint)denseSlot < (uint)_count ? _managed[denseSlot] : null;

        /// <summary>★ Phase III：向已从 PhysX 卸载的远景移动实体写入 Burst 运动学目标速度（零刚体 API 调用）。</summary>
        public static void SetVelocity(EntityHandle handle, Vector3 velocity)
        {
            if (!_transforms.IsCreated || !TryGetDenseSlot(handle, out int slot)) return;
            var tr = _transforms[slot];
            tr.Velocity = velocity;
            _transforms[slot] = tr;
        }

        public static EntityHandle GetHandleByDenseSlot(int denseSlot)
        {
            if ((uint)denseSlot >= (uint)_count) return default;
            int id = _denseToId[denseSlot];
            int ver = IdToVersion.TryGetValue(id, out int v) ? v : 1;
            return new EntityHandle(id, ver);
        }

        /// <summary>从当前托管实体批量同步高频状态至非托管 SoA（单帧一次，零 GC）。</summary>
        public static void SyncAllFromManaged()
        {
            if (_count == 0 || !_transforms.IsCreated) return;
            for (int i = 0; i < _count; i++)
            {
                var entity = _managed[i];
                if (entity != null)
                    SyncSlotFromManaged(i, entity);
            }
        }

        private static void SyncSlotFromManaged(int slot, DarwinEntity entity)
        {
            var tr = entity.transform;
            var rb = entity.CachedRigidbody;
            var genes = entity.Genes;
            var stats = entity.CachedStats;

            uint flags = 0u;
            byte roleKind = 0;
            byte lifeStage = 0;
            if (genes != null)
            {
                var caps = genes.Capabilities;
                if (caps.IsSessilePlant) flags |= (uint)SimEntityFlags.Sessile;
                if (caps.IsMicrobe) flags |= (uint)SimEntityFlags.Microbe;
                if (caps.IsStrictlyAquatic) flags |= (uint)SimEntityFlags.AquaticOnly;
                if (caps.BaseSwimSpeed > 0f || caps.WaterBreathing > 0f) flags |= (uint)SimEntityFlags.CanSwim;
                if (genes.IsGestating) flags |= (uint)SimEntityFlags.Gestating;
                if (genes.Plant != null && genes.Plant.Dormant) flags |= (uint)SimEntityFlags.Dormant;
                lifeStage = (byte)genes.CurrentAge;

                if (caps.IsMicrobe) roleKind = 5;
                else if (caps.IsSessilePlant) roleKind = 0;
                else
                {
                    string diet = GeneCapabilities.Diet(genes);
                    roleKind = diet == "herbivore" ? (byte)1 : (diet == "hunt" ? (byte)3 : (byte)2);
                }

                _organs[slot] = genes.OrganProfile;
            }
            if (rb == null || rb.isKinematic) flags |= (uint)SimEntityFlags.Asleep;

            float hp = 0f, maxHp = 10f, nut = 0f, maxNut = 10f, stored = 0f, maxStored = 10f, size = 1f;
            Vector4 special = default;
            byte gateMask = 0;
            if (stats != null)
            {
                stats.TryGet("health", out hp);
                stats.TryGetMaximum("health", out maxHp);
                stats.TryGet("nutrient", out nut);
                stats.TryGetMaximum("nutrient", out maxNut);
                stats.TryGet("storedNutrient", out stored);
                stats.TryGetMaximum("storedNutrient", out maxStored);
                if (!stats.TryGet("size", out size) || size <= 0.05f) size = 1f;
                special = stats.SpecialNutrients;
                gateMask = stats.NutrientGateMask;
                if (hp <= 0f) flags |= (uint)SimEntityFlags.Dead;
            }

            Vector3 pos = tr.position;
            _transforms[slot] = new SimTransform
            {
                Position = pos,
                Velocity = rb != null ? rb.linearVelocity : Vector3.zero,
                SurfaceNormal = tr.up,
                BodyRadius = Mathf.Clamp(size * 0.45f, 0.2f, 3.5f),
                Altitude = 0f,
                Flags = flags,
                ArchetypeId = 0,
                CellId = -1
            };

            _vitals[slot] = new SimVitals
            {
                Hp = hp,
                MaxHp = maxHp,
                Nutrient = nut,
                MaxNutrient = maxNut,
                Stored = stored,
                MaxStored = maxStored,
                SpecialNutrients = special,
                MetabolismRate = 0f,
                Size = size,
                ReproCooldown = 0f,
                NutrientGateMask = gateMask,
                LifeStage = lifeStage,
                RoleKind = roleKind,
                SleepBits = (byte)((flags & (uint)(SimEntityFlags.Sessile | SimEntityFlags.Dormant)) != 0 ? 1 : 0)
            };
        }
    }
}
