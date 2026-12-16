using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;

namespace DarwinPark.Entities.Logic
{
    /// <summary>★ 新增：宿主寄生基因逻辑，挂载微生物寄生行为组件并驱动三态寄生周期。</summary>
    public sealed class HostParasitismGeneLogic : IGeneLogic
    {
        private HostParasitismBehavior _parasite;

        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            if (controller == null) return;
            _parasite = OptionalComponent.Read<HostParasitismBehavior>(controller)
                ?? controller.gameObject.AddComponent<HostParasitismBehavior>();
        }

        public void OnUpdate(float deltaTime)
        {
        }

        public string GetTooltipInfo()
        {
            if (_parasite == null) return "等待附着宿主";
            if (_parasite.Host != null)
            {
                string disease = _parasite.ActiveDisease != null ? _parasite.ActiveDisease.displayName : "未知疾病";
                return $"寄生宿主：{_parasite.Host.DisplayName}（状态：{disease}）";
            }
            return _parasite.ActiveDisease != null
                ? $"游离传播中（形态：{_parasite.ActiveDisease.displayName}）"
                : "寻找存活宿主进行寄生";
        }
    }
}
