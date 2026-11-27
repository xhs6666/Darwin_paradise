using DarwinPark.Core;
using DarwinPark.Environment;
using DarwinPark.Planet;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ✦ 新增：独立维护Time视图；保持现有组件序列化与调用接口。
    public partial class SimulationControlPanel
    {
        private static readonly float[] SpeedSteps={1f,2f,4f,8f,16f};
        private RectTransform _speedBadge;
        private Text _speedBadgeText;
        private float _shownSpeed=float.NaN;

        // ★ 新增：快捷键与菜单使用相同倍率档位；暂停时允许预设速度。
        public static float AdjacentTimeSpeed(float current,bool faster)
        {
            if(faster)
            {
                foreach(float speed in SpeedSteps)if(speed>current)return speed;
                return SpeedSteps[SpeedSteps.Length-1];
            }
            for(int i=SpeedSteps.Length-1;i>=0;i--)if(SpeedSteps[i]<current)return SpeedSteps[i];
            return SpeedSteps[0];
        }

        private void SelectTimeSpeed(float speed,bool resume)
        {
            if(_clock==null||!WorldAuthority.CanEdit)return;
            if(speed==0){_clock.Pause();return;}
            if(WorldAuthority.InterceptTime(resume||_clock.IsRunning,speed))return;
            _clock.SetTimeScale(speed);
            if(resume&&!_clock.IsRunning)_clock.Play();
            RefreshTimeSpeedBadge();
        }

        public static int TimeWheelDirection(bool ctrl,float wheel)=>!ctrl||Mathf.Abs(wheel)<.001f?0:wheel>0?1:-1;

        private void HandleTimeSpeedWheel()=>ApplyTimeSpeedWheel(ControlBindings.CtrlHeld,Input.mouseScrollDelta);

        private void ApplyTimeSpeedWheel(bool ctrl,Vector2 wheel)
        {
            if(!WorldAuthority.CanEdit||_clock==null||OrbitCamera.IsDraggingUI)return;
            // ★ 修复（防Bug回归）：底栏与透明 HUD 都可能被 Raycaster 判为悬停；保留输入框/拖拽门控。
            int direction=TimeWheelDirection(ctrl,ControlBindings.WheelAmount(wheel));
            if(direction==0||TypingInField())return;
            SelectTimeSpeed(AdjacentTimeSpeed(_clock.ConfiguredTimeScale,direction>0),false);
        }

        private void BuildTimeSection(GameObject parent)
        {
            var btnGO = UIFactory.NewRect("PlayBtn", parent.transform, typeof(Image), typeof(Button), typeof(RightClickHandler));
            var brt = btnGO.GetComponent<RectTransform>();
            brt.anchorMin = new Vector2(0, 0.5f);
            brt.anchorMax = new Vector2(0, 0.5f);
            brt.pivot = new Vector2(0, 0.5f);
            brt.sizeDelta = new Vector2(80, 80);
            brt.anchoredPosition = new Vector2(0, 0);

            var bg = btnGO.GetComponent<Image>();
            UIVisualTheme.Paint(bg,"button");

            btnGO.GetComponent<Button>().onClick.AddListener(() => _clock?.Toggle());

            var iconGO = UIFactory.NewRect("Icon", btnGO.transform, typeof(Image));
            UIFactory.Stretch(iconGO.GetComponent<RectTransform>(), 15, 15);
            _playIcon = iconGO.GetComponent<Image>();
            _playIcon.sprite = _iconPause;
            _playIcon.preserveAspect = true;
            _playIcon.color=UIVisualTheme.Accent;_playIcon.raycastTarget=false;

            // ★ 适配：没有图标资源时用文字兜底，保证播放/暂停按钮始终可辨认。
            if (_iconPause == null && _iconPlay == null)
            {
                _playFallback = UIFactory.NewText("PlayFallback", btnGO.transform, "II", 26, TextAnchor.MiddleCenter);
                UIFactory.Stretch(_playFallback.rectTransform);
                _playFallback.raycastTarget = false;
            }

            btnGO.GetComponent<RightClickHandler>().OnRightClick += () => ToggleSpeedMenu(brt);

            // ★ 新增：倍速变化时更新可点击提示；常速隐藏，提示点击复用原档位菜单。
            var badge=UIFactory.NewButton("CurrentSpeed",btnGO.transform,"1×",()=>ToggleSpeedMenu(brt),new Vector2(80,28));
            _speedBadge=(RectTransform)badge.transform;
            _speedBadge.anchorMin=_speedBadge.anchorMax=new Vector2(.5f,1);
            _speedBadge.pivot=new Vector2(.5f,0);
            _speedBadge.anchoredPosition=new Vector2(0,4);
            _speedBadgeText=badge.GetComponentInChildren<Text>();
            _speedBadgeText.raycastTarget=false;
            _shownSpeed=float.NaN;
            RefreshTimeSpeedBadge();

            var timeTextGO = UIFactory.NewText("TimeText", parent.transform, "0-00-00\n(第 0 天) 00:00", 16, TextAnchor.MiddleLeft);
            var trt = timeTextGO.rectTransform;
            trt.anchorMin = new Vector2(0, 0.5f);
            trt.anchorMax = new Vector2(0, 0.5f);
            trt.pivot = new Vector2(0, 0.5f);
            trt.sizeDelta = new Vector2(200, 80);
            trt.anchoredPosition = new Vector2(100, 0);
            _timeText = timeTextGO;
        }
        private void RefreshTimeSpeedBadge()
        {
            if(_speedBadge==null)return;
            float speed=_clock?.ConfiguredTimeScale??1;
            if(speed==_shownSpeed)return;
            _shownSpeed=speed;
            _speedBadge.gameObject.SetActive(!Mathf.Approximately(speed,1));
            _speedBadgeText.text=$"{speed:0.##}×";
        }

        private void ToggleSpeedMenu(RectTransform targetBtn)
        {
            if(!WorldAuthority.CanEdit)return;
            if (_activeSpeedMenu != null) { Destroy(_activeSpeedMenu); _activeSpeedMenu = null; return; }
            DestroyMenus();

            var root = ServiceLocator.Get<UIRoot>("需要 UIRoot").MainCanvas.transform;
            _activeSpeedMenu = UIFactory.NewRect("SpeedMenu", root, typeof(Image));
            var mrt = _activeSpeedMenu.GetComponent<RectTransform>();
            UIVisualTheme.Paint(_activeSpeedMenu.GetComponent<Image>());

            Vector3[] corners = new Vector3[4];
            (_speedBadge!=null&&_speedBadge.gameObject.activeSelf?_speedBadge:targetBtn).GetWorldCorners(corners);
            mrt.position = corners[1] + new Vector3(0, 10, 0);
            mrt.pivot = new Vector2(0, 0);
            mrt.sizeDelta = new Vector2(120, 200);

            var vlg = _activeSpeedMenu.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(5, 5, 5, 5);
            vlg.spacing = 2;

            for (int i = 0; i <= SpeedSteps.Length; i++)
            {
                float speedValue = i==0?0:SpeedSteps[i-1];
                string label=speedValue==0?"暂停":speedValue+"x";
                var btn = UIFactory.NewButton("Speed_" + i, _activeSpeedMenu.transform, label, () => {
                    SelectTimeSpeed(speedValue,true);
                    DestroyMenus();
                }, new Vector2(100, 30));
                btn.gameObject.AddComponent<LayoutElement>().preferredHeight = 30;
            }
        }
        private void OnRunningChanged(bool running)
        {
            if (_playIcon != null) _playIcon.sprite = running ? _iconPause : _iconPlay;
            if (_playFallback != null) _playFallback.text = running ? "II" : "▶";
        }
    }
}
