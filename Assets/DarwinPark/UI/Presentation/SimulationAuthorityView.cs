using System;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ✦ 新增：构建时绑定权限控件，刷新时不重复沿 Transform 路径查找；重建 HUD 时重新绑定。
    internal sealed class SimulationAuthorityView
    {
        private readonly Button _play;
        private readonly EntitySpawnPanel _spawnPanel;
        private readonly Transform _parameters;
        public SimulationAuthorityView(Transform bottom,Transform page2)
        {
            _spawnPanel=page2!=null?page2.Find("EntitySpawnPanel")?.GetComponent<EntitySpawnPanel>():null;
            _play=bottom!=null?bottom.Find("ContentArea/Page1/TimeSec/PlayBtn")?.GetComponent<Button>():null;
            _parameters=bottom!=null?bottom.Find("ContentArea/Page1/ParamSec"):null;
        }
        public void Apply(bool canEdit,bool canSandboxEdit,Action closeMenus)
        {
            if(!canEdit)closeMenus();
            // ★ 适配：仅隐藏沙盒生成/模板/维持控件，保留收藏列表按钮可见。
            _spawnPanel?.SetSandboxVisible(canSandboxEdit);
            if(_play!=null)_play.interactable=canEdit;
            if(_parameters!=null)_parameters.gameObject.SetActive(canSandboxEdit);
        }
    }
}
