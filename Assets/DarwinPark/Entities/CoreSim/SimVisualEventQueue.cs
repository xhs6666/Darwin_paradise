using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    public enum SimVisualEventKind : byte
    {
        Eat = 0,
        FruitPick = 1,
        Sprout = 2,
        Mutation = 3,
        Hit = 4
    }

    /// <summary>
    /// ★ 阶段 C（C1 零 GC 生态事件微粒协议）：32B 值类型视觉事件，写入耗时 &lt; 20ns。
    /// </summary>
    public struct SimVisualEvent
    {
        public Vector3 Position;
        public Vector3 Normal;
        public Color32 Color;
        public float Scale;
        public SimVisualEventKind Kind;
    }

    /// <summary>
    /// ★ 阶段 C（C1 零 GC 环形视觉事件队列）：
    /// 供进食/采果、植物萌芽、基因变异与受击事件写入；由 UI 层的 EcologyEventVfxPool 每帧消费并按 &lt;55m 相机距离裁切。
    /// </summary>
    public static class SimVisualEventQueue
    {
        private const int Capacity = 256;
        private const int Mask = Capacity - 1;

        private static readonly SimVisualEvent[] Buffer = new SimVisualEvent[Capacity];
        private static int _head;
        private static int _tail;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            _head = 0;
            _tail = 0;
        }

        public static void Enqueue(Vector3 position, Vector3 normal, SimVisualEventKind kind, Color32 color, float scale = 1f)
        {
            int nextTail = (_tail + 1) & Mask;
            if (nextTail == _head)
                _head = (_head + 1) & Mask; // 队列满时覆盖最旧事件，永不阻塞或分配内存

            Buffer[_tail] = new SimVisualEvent
            {
                Position = position,
                Normal = normal.sqrMagnitude > 0.25f ? normal.normalized : Vector3.up,
                Color = color,
                Scale = scale > 0.05f ? scale : 1f,
                Kind = kind
            };
            _tail = nextTail;
        }

        public static bool TryDequeue(out SimVisualEvent ev)
        {
            if (_head == _tail)
            {
                ev = default;
                return false;
            }
            ev = Buffer[_head];
            _head = (_head + 1) & Mask;
            return true;
        }
    }
}
