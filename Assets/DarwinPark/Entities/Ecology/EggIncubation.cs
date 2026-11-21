using UnityEngine;
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：卵生后代独立孵化；孵化时间、碰撞、生命值和外壳防御均可跨存档恢复。
    public sealed class EggIncubation : MonoBehaviour
    {
        public float Remaining {get;private set;}
        public bool Incubating=>Remaining>0;
        // ★ 适配：孵化只从出生或读档进入。登记有效孵化组件让各生命入口直接读取实时状态。
        public void Begin(float seconds)
        {
            Remaining=Mathf.Max(0,seconds);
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
                GetComponent<EntityLifeCycle>()?.InitializeBirth();
                PopulationMaintenance.EcologyIncubationChanged();
                if(TryGetComponent<PopulationBehavior>(out var population))population.RefreshGroupIndex();
            }
        }
    }
}
