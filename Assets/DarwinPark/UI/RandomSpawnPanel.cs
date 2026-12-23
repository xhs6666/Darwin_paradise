using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Genetics;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：第二页的全星球快速生成栏，与原有默认/模板的定点放置操作并列。
    public sealed class RandomSpawnPanel : MonoBehaviour
    {
        public int defaultCount=10;
        public float leftOffset=440,preferredWidth=240;
        private RandomPlanetSpawner _spawner;private Button _source;private InputField _count;private Button _range,_generate,_cancel,_maintain;private Text _status;
        private RectTransform _maintenanceCard;
        private MapPopulationListUI _populationCard;
        private MapEcologicalNicheUI _nicheCard;
        private Dropdown _maintenanceChoices;
        private Button _toggleMaintenanceCard;
        private Text _maintenanceStatus,_toggleMaintenanceText;
        private (string id,string name,bool selected)[] _choices=Array.Empty<(string,string,bool)>();
        private float _nextMaintenanceRefresh;
        private const float CardGap=12;
        private bool _landOnly=true;
        public bool LandOnly=>_landOnly;
        public RandomSpawnRecipe Recipe {get;private set;}
        public static void Attach(Transform parent)
        {
            if(parent.Find("RandomSpawn")!=null)return;
            var go=UIFactory.NewRect("RandomSpawn",parent,typeof(Image));UIVisualTheme.Paint(go.GetComponent<Image>());go.AddComponent<RandomSpawnPanel>();
        }
        private void Start()
        {
            _spawner=RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject);Recipe=new RandomSpawnRecipe{template=RandomSpawnRecipe.DefaultGenome()};Build();RefreshSources();EntityTemplateManager.OnTemplatesChanged+=RefreshSources;
        }
        private void OnDestroy()
        {
            EntityTemplateManager.OnTemplatesChanged-=RefreshSources;
            if(_maintenanceCard!=null)Destroy(_maintenanceCard.gameObject);
        }
        private void Build()
        {
            var title=UIFactory.NewText("Title",transform,"随机生成 · 全星球",15);Place(title.rectTransform,0,-6,1,24);
            // ★ 新增：选择实体后打开模板/基因条件两列界面，两种来源互斥，不能把模板偷偷改成受约束随机基因。
            _source=UIFactory.NewButton("Source",transform,"选择实体",()=>RandomSpawnWorkbench.Ensure().Open(this),new Vector2(220,28));Place(_source.GetComponent<RectTransform>(),0,-32,1,28);_source.GetComponentInChildren<Text>().fontSize=12;
            // ★ 适配：栏宽减半后给双字标签保留完整字宽，输入框和范围按钮继续各占独立区域。
            var label=UIFactory.NewText("QuantityLabel",transform,"数量",13);Place(label.rectTransform,0,-66,.18f,28);
            var field=UIFactory.NewRect("Quantity",transform,typeof(Image),typeof(InputField));_count=field.GetComponent<InputField>();Place(field.GetComponent<RectTransform>(),.18f,-66,.43f,28);_count.contentType=InputField.ContentType.IntegerNumber;
            var value=UIFactory.NewText("Text",field.transform,defaultCount.ToString(),14,TextAnchor.MiddleCenter);UIFactory.Stretch(value.rectTransform);_count.textComponent=value;_count.text=defaultCount.ToString();
            _range=UIFactory.NewButton("Range",transform,"范围：仅陆地",()=>SetLandOnly(!_landOnly),new Vector2(160,28));Place(_range.GetComponent<RectTransform>(),.44f,-66,1,28);
            _generate=UIFactory.NewButton("Generate",transform,"随机生成",Generate,new Vector2(170,30));Place(_generate.GetComponent<RectTransform>(),0,-100,.65f,30);
            _cancel=UIFactory.NewButton("Cancel",transform,"取消本批",()=>_spawner.Cancel(),new Vector2(90,30));Place(_cancel.GetComponent<RectTransform>(),.68f,-100,1,30);
            foreach(var button in new[]{_range,_generate,_cancel})button.GetComponentInChildren<Text>().fontSize=13;
            _status=UIFactory.NewText("Status",transform,"",11);Place(_status.rectTransform,0,-134,1,26);_status.resizeTextForBestFit=true;_status.resizeTextMinSize=9;_status.resizeTextMaxSize=11;

            // ★ 适配：维持入口是随机生成右侧的同级卡片，跟随第二页和创造权限一起显示。
            var card=UIFactory.NewRect("EcologyMaintenance",transform.parent,typeof(Image));
            _maintenanceCard=card.GetComponent<RectTransform>();
            _maintenanceCard.SetSiblingIndex(transform.GetSiblingIndex()+1);
            UIVisualTheme.Paint(card.GetComponent<Image>());
            var maintenanceTitle=UIFactory.NewText("Title",_maintenanceCard,"生态维持",15);
            Place(maintenanceTitle.rectTransform,0,-6,1,24);
            _maintenanceStatus=UIFactory.NewText("MaintenanceStatus",_maintenanceCard,"",12);
            Place(_maintenanceStatus.rectTransform,0,-31,1,22);
            _maintenanceChoices=RandomSpawnWorkbench.CombinationDropdown(_maintenanceCard,"MaintenanceChoices",new List<string>{"暂无组合卡片"},
                0,0,1,0,_=>RefreshMaintenanceStatus());
            Place((RectTransform)_maintenanceChoices.transform,0,-56,1,29);
            _toggleMaintenanceCard=UIFactory.NewButton("ToggleMaintenanceCard",_maintenanceCard,"启用此卡",ToggleSelectedMaintenanceCard,new Vector2(120,30));
            Place((RectTransform)_toggleMaintenanceCard.transform,0,-92,1,28);
            _toggleMaintenanceText=_toggleMaintenanceCard.GetComponentInChildren<Text>();
            _toggleMaintenanceText.fontSize=13;
            _maintain=UIFactory.NewButton("Maintain",_maintenanceCard,"维持设置",()=>RandomSpawnWorkbench.Ensure().Open(this,true),new Vector2(120,30));
            Place(_maintain.GetComponent<RectTransform>(),0,-126,1,28);
            _maintain.GetComponentInChildren<Text>().fontSize=13;
            _populationCard=transform.parent.parent.Find("PopulationList")?.GetComponent<MapPopulationListUI>();
            _nicheCard=transform.parent.parent.Find("EcologicalNichePanel")?.GetComponent<MapEcologicalNicheUI>();
            LayoutCards();
            RefreshMaintenanceChoices();
        }

        private void RefreshMaintenanceChoices()
        {
            _nextMaintenanceRefresh=Time.unscaledTime+.5f;
            var updated=PopulationMaintenance.CombinationChoices();
            if(!_choices.SequenceEqual(updated))
            {
                int index=_maintenanceChoices.value-1;
                var id=index>=0&&index<_choices.Length?_choices[index].id:null;
                _choices=updated;
                var options=new List<string>{_choices.Length==0?"暂无组合卡片":"选择组合卡片"};
                options.AddRange(_choices.Select(item=>item.selected?"已选 · "+item.name:item.name));
                _maintenanceChoices.ClearOptions();
                _maintenanceChoices.AddOptions(options);
                _maintenanceChoices.SetValueWithoutNotify(Array.FindIndex(_choices,item=>item.id==id)+1);
                _maintenanceChoices.RefreshShownValue();
            }
            RefreshMaintenanceStatus();
        }

        private void RefreshMaintenanceStatus()
        {
            int index=_maintenanceChoices.value-1;
            bool available=index>=0&&index<_choices.Length;
            int selected=_choices.Count(item=>item.selected);
            bool running=GameplayTuning.Current.populationRatioControlEnabled&&PopulationMaintenance.CombinationMaintenanceEnabled;
            string summary=running?$"生效 {selected} 张组合":$"已选 {selected} 张 · 维持暂停";
            if(selected==0)summary="未启用组合卡片";
            _maintenanceStatus.text=summary;
            _maintenanceChoices.interactable=WorldAuthority.CanEdit&&_choices.Length>0;
            _toggleMaintenanceCard.interactable=WorldAuthority.CanEdit&&available;
            _toggleMaintenanceText.text=available&&_choices[index].selected?"停用此卡":"启用此卡";
        }

        private void ToggleSelectedMaintenanceCard()
        {
            int index=_maintenanceChoices.value-1;
            if(!WorldAuthority.CanEdit||index<0||index>=_choices.Length)return;
            string id=_choices[index].id;
            var settings=PopulationMaintenance.Combinations();
            var target=settings.targets.Find(item=>item.combinationId==id);
            if(target==null)
                settings.targets.Add(new EcologyMaintenanceTarget{combinationId=id});
            else target.disabled=!target.disabled;
            // ★ 适配：快捷启停与维持窗口走相同的房主校验和世界存档。
            if(!LanEditActions.Submit(new LanCommand{kind="ecologyCombinations",ecologyCombinations=settings,enabled=true}))
            {_maintenanceStatus.text="维持设置未应用";return;}
            if(LanSession.Instance?.IsClient==true){_maintenanceStatus.text="等待房主应用";return;}
            FindFirstObjectByType<WorldSessionManager>()?.SaveNow();
            RefreshMaintenanceChoices();
        }
        private static void Place(RectTransform rt,float left,float top,float right,float height)
        {rt.anchorMin=new Vector2(left,1);rt.anchorMax=new Vector2(right,1);rt.pivot=new Vector2(.5f,1);rt.offsetMin=new Vector2(8,top-height);rt.offsetMax=new Vector2(-8,top);}
        private void RefreshSources()
        {
            if(_source==null)return;_source.GetComponentInChildren<Text>().text="选择实体："+(Recipe?.method==RandomSpawnMethod.Genes?"基因条件随机":Recipe?.name??"默认实体");
        }
        public void SetRecipe(RandomSpawnRecipe recipe){recipe.Validate(GeneDatabase.All.Select(d=>d.Id).ToArray());Recipe=JsonUtility.FromJson<RandomSpawnRecipe>(JsonUtility.ToJson(recipe));RefreshSources();}
        internal static RandomSpawnRecipe CombinationRecipe(EcologyCombination card)=>new()
        {method=RandomSpawnMethod.Ecology,name=card.name,ecology=card.ratio,combination=card};

        internal void RefreshSavedCombination()
        {
            // ★ 适配：重新投放时读取共享卡片，第三页保存的调整也能用于下一批生成。
            var id=Recipe?.combination?.id;
            if(string.IsNullOrEmpty(id))return;
            var card=PopulationMaintenance.SavedCombination(id);
            if(card!=null)SetRecipe(CombinationRecipe(card));
        }
        // ★ 适配：来源窗口内的范围选择应用后同步到底栏，不能显示全部地表却仍按仅陆地生成。
        public void SetLandOnly(bool value){_landOnly=value;if(_range!=null)_range.GetComponentInChildren<Text>().text=value?"范围：仅陆地":"范围：全部地表";}
        public void SetSandboxVisible(bool visible)
        {
            if(gameObject.activeSelf!=visible)gameObject.SetActive(visible);
            if(_maintenanceCard!=null&&_maintenanceCard.gameObject.activeSelf!=visible)_maintenanceCard.gameObject.SetActive(visible);
        }
        public void Generate()
        {
            if(!WorldAuthority.CanSandboxEdit)return;
            RefreshSavedCombination();
            if(_spawner==null)return;int count=int.TryParse(_count.text,out var parsed)&&parsed>0?(_spawner.maxCount>0?Mathf.Min(parsed,_spawner.maxCount):parsed):defaultCount;_count.text=count.ToString();_spawner.StartRecipe(Recipe,count,_landOnly);
        }
        private static void PlaceCard(RectTransform rect,float left,float width)
        {
            var top=new Vector2(0,1);var min=new Vector2(left,0);var max=new Vector2(left+width,0);
            if(rect.anchorMin!=Vector2.zero)rect.anchorMin=Vector2.zero;
            if(rect.anchorMax!=top)rect.anchorMax=top;
            if(rect.offsetMin!=min)rect.offsetMin=min;
            if(rect.offsetMax!=max)rect.offsetMax=max;
        }

        private void LayoutCards()
        {
            float parentWidth=((RectTransform)transform.parent).rect.width;
            // ★ 修复：自由模式下统筹排布随机生成、生态维持、种群档案与生态位食物网四张卡片，彻底消除重叠。
            float available=Mathf.Max(480f,parentWidth-leftOffset-CardGap*4f);
            float basePopW=_populationCard!=null?260f:0f;
            float baseNicheW=_nicheCard!=null?260f:0f;
            float baseTotal=preferredWidth*2f+basePopW+baseNicheW;
            float scale=baseTotal>0.01f?Mathf.Min(1f,available/baseTotal):1f;
            float width=Mathf.Max(130f,Mathf.Floor(preferredWidth*scale));
            float popW=_populationCard!=null?Mathf.Max(180f,Mathf.Floor(basePopW*scale)):0f;
            float nicheW=_nicheCard!=null?Mathf.Max(180f,Mathf.Floor(baseNicheW*scale)):0f;
            PlaceCard((RectTransform)transform,leftOffset,width);
            PlaceCard(_maintenanceCard,leftOffset+width+CardGap,width);
            float popLeft=leftOffset+2f*(width+CardGap);
            if(_populationCard!=null)
            {
                _populationCard.cardWidth=popW;
                _populationCard.leftOffset=popLeft;
            }
            if(_nicheCard!=null)
            {
                _nicheCard.cardWidth=nicheW;
                _nicheCard.leftOffset=popLeft+(_populationCard!=null?popW+CardGap:0f);
            }
        }

        private void Update()
        {
            LayoutCards();
            if(_spawner==null)return;_status.text=_spawner.Status;_generate.interactable=WorldAuthority.CanEdit&&!_spawner.IsBusy;_source.interactable=_count.interactable=_range.interactable=WorldAuthority.CanEdit&&!_spawner.IsBusy;_cancel.interactable=WorldAuthority.CanEdit&&_spawner.IsBusy;
            _maintain.interactable=WorldAuthority.CanEdit;
            if(Time.unscaledTime>=_nextMaintenanceRefresh)RefreshMaintenanceChoices();
        }
    }
}
