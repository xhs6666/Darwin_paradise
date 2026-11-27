using DarwinPark.Genetics;
namespace DarwinPark.Entities.Logic
{
    // ★ 新增：阳光与矿物各自结算主副本，基础营养只提供代谢，不重复生产或因移动被归零。
    public sealed class AutotrophyGeneLogic:IGeneLogic
    {
        private EntityGeneController _genes;private GeneInstance _source;
        private GenomeEvaluation _evaluation;
        private Ecology.EcologyBalanceSettings _settings;
        private float _share;
        private string _state;
        public void Initialize(EntityGeneController genes,GeneInstance source){_genes=genes;_source=source;}
        public void OnUpdate(float dt)
        {
            if(dt<=0)return;
            var settings=Ecology.EcologyBalanceSettings.Current;
            var evaluation=_genes.Evaluation;
            // ★ 修复（防Bug回归）：主副本及吸收份额只随表达变化，子步继续按真实光照和矿物余额结算。
            if(!ReferenceEquals(_evaluation,evaluation)||!ReferenceEquals(_settings,settings))
            {
                _evaluation=evaluation;_settings=settings;_state=null;_share=0;
                if(GeneCapabilities.Active(_genes,_source.DefinitionId)?.Gene==_source)
                    _share=Ecology.EcologyEnergyBudget.AutotrophyShare(evaluation,_source.DefinitionId,settings,out _state,_genes.GetEvaluation(_source));
            }
            if(_share!=0)Ecology.EcologyEnergyBudget.Produce(_genes,settings,_state,_share,dt);
        }
        public string GetTooltipInfo()=>"按独立营养部件获取资源；阳光自养受太阳高度影响，矿石自养扣除真实矿产，复制基因不重复结算。";
    }
    public sealed class NutrientParasitismGeneLogic:IGeneLogic
    {
        public void Initialize(EntityGeneController genes,GeneInstance source){if(genes.GetComponent<Ecology.NutritionParasite>()==null)genes.gameObject.AddComponent<Ecology.NutritionParasite>();}
        public void OnUpdate(float dt){}
        public string GetTooltipInfo()=>"独立营养寄生能力，附着并吸取宿主营养；不改变基础异养口部。";
    }
}
