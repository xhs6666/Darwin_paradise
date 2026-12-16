using UnityEngine;
using DarwinPark.Genetics;

namespace DarwinPark.Entities.Logic
{
    public interface IGeneLogic
    {
        void Initialize(EntityGeneController controller, GeneInstance gene);
        void OnUpdate(float deltaTime);
        string GetTooltipInfo(); // ★ 新增：返回悬浮框里的额外信息
    }

    public static class GeneLogicRegistry
    {
        public static IGeneLogic CreateLogic(string scriptId)
        {
            switch (scriptId)
            {
                case "GrowthGeneLogic": return new GrowthGeneLogic();
                case "RepairGeneLogic": return new RepairGeneLogic();
                case "NutritionGeneLogic": return new NutritionGeneLogic(); // ★ 这里
                // ★ 适配：能量块基因独立注册，不混入光合/化生生产。
                case "EnergyBlockGeneLogic": return new EnergyBlockGeneLogic();
                // ★ 适配：异养、食腐、卵寄生分别注册，营养寄生不复用旧繁殖寄生逻辑。
                case "HeterotrophyGeneLogic": return new HeterotrophyGeneLogic();
                case "ScavengingGeneLogic": return new ScavengingGeneLogic();
                case "EggParasiticGeneLogic": return new EggParasiticGeneLogic();
                case "StorageGeneLogic": return new StorageGeneLogic();     // ★ 补上这个
                case "LocomotionGeneLogic": return new LocomotionGeneLogic();
                case "CentralGeneLogic": return new CentralGeneLogic();
                case "AutotrophyGeneLogic": return new AutotrophyGeneLogic();
                case "NutrientParasitismGeneLogic": return new NutrientParasitismGeneLogic();
                case "ObservationGeneLogic": return new ObservationGeneLogic();
                // ★ 适配：多胎沿用繁殖状态并接入独立胎数策略。
                case "MultipleBirthGeneLogic": return new MultipleBirthGeneLogic();
                case "ReproductionGeneLogic": return new ReproductionGeneLogic();
                case "EnvironmentAdaptationGeneLogic": return new EnvironmentAdaptationGeneLogic();
                // ★ 新增：三种社会/寄生逻辑和卵生前置均显式注册，避免配置存在但运行无行为。
                case "TerritoryGeneLogic": return new TerritoryGeneLogic();
                case "PopulationGeneLogic": return new PopulationGeneLogic();
                case "ParasiticGeneLogic": return new ParasiticGeneLogic();
                case "HostParasitismGeneLogic": return new HostParasitismGeneLogic();
                case "MicroorganismGeneLogic": return new MicroorganismGeneLogic();
                case "OviparousGeneLogic": return new OviparousGeneLogic();
                // ★ 新增：树木（木质化主干/树冠/果实种子）与免疫防御基因逻辑注册。
                case "WoodyPlantGeneLogic": return new WoodyPlantGeneLogic();
                case "FruitSeedGeneLogic": return new FruitSeedGeneLogic();
                case "ImmuneGeneLogic": return new ImmuneGeneLogic();
                default:
                    Debug.LogWarning($"[Gene] 未注册的基因逻辑脚本: {scriptId}");
                    return null;
            }
        }
    }
}
