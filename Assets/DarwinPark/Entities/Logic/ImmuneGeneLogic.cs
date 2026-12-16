using DarwinPark.Genetics;

namespace DarwinPark.Entities.Logic
{
    /// <summary>
    /// ★ 新增：免疫防御基因逻辑。
    /// 提供基础抗感染率（先天免疫）、长期抗体记忆（适应性免疫）与消耗营养加速清除病原（发热清除）。
    /// </summary>
    public sealed class ImmuneGeneLogic : IGeneLogic
    {
        private EntityGeneController _genes;
        private GeneInstance _source;

        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            _genes = controller;
            _source = gene;
        }

        public void OnUpdate(float deltaTime) { }

        public string GetTooltipInfo()
            => "免疫防御：降低传染病感染概率、加速病程清除并在痊愈后形成株系抗体记忆；发热清除状态会消耗额外营养快速杀灭病原。";
    }
}
