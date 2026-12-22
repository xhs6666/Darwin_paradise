using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增（基因—部件—营养一体化重构 Phase A）：
    /// 64 位部件机能位掩码（O(1) 位运算判断实体是否拥有特定物理器官，零字符串/列表遍历）。
    /// </summary>
    public static class OrganCapabilities
    {
        public const ulong None        = 0UL;
        public const ulong Storage     = 1UL << 0;  // 储脂囊 / 根茎 / 树干髓心
        public const ulong CheekPouch  = 1UL << 1;  // 颊囊（额外携种 2->4 颗 + 繁殖储粮缓冲）
        public const ulong FruitBeak   = 1UL << 2;  // 独立果喙（采果 +45%）
        public const ulong LimbReach   = 1UL << 3;  // 伸展前肢（高冠采果，无视 85% 木质减伤）
        public const ulong Fang        = 1UL << 4;  // 捕猎双獠牙（破甲）
        public const ulong ScavengeBeak = 1UL << 5; // 食腐弯喙
        public const ulong DorsalFin   = 1UL << 6;  // 背鳍/尾鳍（水生推进）
        public const ulong BarkArmor   = 1UL << 7;  // 厚树皮护甲片
        public const ulong ShellCover  = 1UL << 8;  // 动物甲壳/毛皮覆盖
        public const ulong Foliage     = 1UL << 9;  // 光合叶片/树冠
        public const ulong FleshyFruit = 1UL << 10; // 肉质果实簇
        public const ulong Antenna     = 1UL << 11; // 蚁群触角
        public const ulong LeaderCrest = 1UL << 12; // 狼群/领地头冠
    }

    /// <summary>
    /// ★ 新增（Phase A）：四维特殊营养门控位掩码（由 ParallelVitalsBatch Burst 内核每帧零 GC 输出）。
    /// </summary>
    public static class NutrientGateFlags
    {
        public const byte None       = 0;
        public const byte LowFruit   = 1 << 0; // 缺生殖果糖：繁殖转化 -25%，丰年快繁休眠
        public const byte LowProtein = 1 << 1; // 缺动物蛋白：捕猎攻击 -20%
        public const byte LowMineral = 1 << 2; // 缺矿质钙磷：护甲/厚树皮防御 -35%
        public const byte LowPhyto   = 1 << 3; // 缺植化免疫素：免疫清除 -30%
    }

    /// <summary>
    /// ★ 新增（Phase A）：实体器官机能烘焙快照（固定 64 字节 = 1 个 CPU Cache Line，纯非托管值类型，兼容 Burst）。
    /// 仅在出生 / 变龄 / 变异 / 形态编辑 4 类低频事件由 OrganProfileBaker 重算；热循环 100% O(1) 只读，零部件遍历、零 GC。
    /// </summary>
    public struct BakedOrganProfile
    {
        public float StorageVolume;       // 储藏器官物理容积总和 -> 决定 MaxStoredNutrient
        public float FoliageArea;         // 叶片/树冠受光面积倍率 -> 决定光合产粮基数
        public float ArmorFactor;         // 护甲片/树皮甲综合减伤系数
        public float FruitHarvestMult;    // 果喙/伸展前肢采果效率倍率
        public float BitePierceMult;      // 獠牙/大颚破甲倍率
        public float LocomotionThrust;    // 肢体/鳍推进系数
        public Vector4 SpecialYield;      // 被啃食时的 4 维特殊营养产出配方 (x=Fruit, y=Protein, z=Mineral, w=Phyto)
        public ulong PartCapabilityMask;  // 64 位部件机能位掩码
        public byte PlantClass;           // 0=Animal, 1=Herb, 2=Woody, 3=Microbe（彻底隔离草本/木本/动物）
        public byte RequiredNutrientMask; // 高阶基因所需的特殊营养门控掩码
        public ushort Revision;

        public bool HasCapability(ulong flag) => (PartCapabilityMask & flag) != 0UL;
        public bool IsHerb => PlantClass == 1;
        public bool IsWoody => PlantClass == 2;
    }
}
