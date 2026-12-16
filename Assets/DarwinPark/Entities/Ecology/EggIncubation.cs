using UnityEngine;
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：卵生后代作为独立物理卵实体存在；携带外壳防御（EggDefense）与卵黄营养（EggNutrient），孵化前不进入普通生命周期。
    public sealed class EggIncubation : MonoBehaviour
    {
        public float Remaining {get;private set;}
        public float EggDefense {get;private set;}=18f;
        public float EggNutrient {get;private set;}=16f;
        public bool Incubating=>Remaining>0;
        private Vector3 _savedScale=Vector3.one;
        private bool _hasSavedScale;

        // ★ 适配：孵化只从出生或读档进入。登记有效孵化组件并初始化卵壳防御与营养属性。
        public void Begin(float seconds,float defense=18f,float nutrient=16f)
        {
            Remaining=Mathf.Max(0,seconds);
            EggDefense=Mathf.Max(0,defense);
            EggNutrient=Mathf.Max(1,nutrient);
            if(Remaining>0)
            {
                if(!_hasSavedScale){_savedScale=transform.localScale;_hasSavedScale=true;}
                // 卵期表现为紧凑椭球蛋形态，孵化后恢复正常体型
                transform.localScale=new Vector3(_savedScale.x*0.55f,_savedScale.y*0.72f,_savedScale.z*0.55f);
            }
            if(TryGetComponent<EntityGeneController>(out var genes))genes.Incubation=this;
            PopulationMaintenance.EcologyIncubationChanged();
            if(TryGetComponent<PopulationBehavior>(out var population))population.RefreshGroupIndex();
        }
        public void Advance(float dt)
        {
            if(dt<=0||!Incubating)return;
            Remaining=Mathf.Max(0,Remaining-dt);
            var body=GetComponent<Rigidbody>();if(body!=null&&!body.isKinematic){body.linearVelocity=Vector3.zero;body.angularVelocity=Vector3.zero;}
            if(!Incubating)
            {
                if(_hasSavedScale){transform.localScale=_savedScale;_hasSavedScale=false;}
                GetComponent<EntityLifeCycle>()?.InitializeBirth();
                PopulationMaintenance.EcologyIncubationChanged();
                if(TryGetComponent<PopulationBehavior>(out var population))population.RefreshGroupIndex();
            }
        }
    }
}
