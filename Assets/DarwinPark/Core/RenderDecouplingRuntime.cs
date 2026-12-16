using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace DarwinPark.Core
{
    // ★ 新增：解耦画面渲染与模拟计算控制器；开启后模拟与固定物理按每帧推进，3D渲染及外观队列可按可配置间隔抽帧提交，交互或菜单开启时自动恢复满帧响应。
    public static class RenderDecouplingRuntime
    {
        public const string EnabledPrefKey = "RenderSimulationDecoupled";
        public const string IntervalPrefKey = "RenderDecoupleInterval";
        private static readonly int[] IntervalChoices = { 2, 3, 4 };

        private static bool _loaded;
        private static bool _enabled;
        private static int _interval = 2;
        private static float _interactiveUntil;
        private static bool _menuBlocked;

        public static bool Enabled
        {
            get { Ensure(); return _enabled; }
        }

        public static int RenderInterval
        {
            get { Ensure(); return _interval; }
        }

        public static bool WillRenderFrame
        {
            get
            {
                Ensure();
                return !_enabled || OnDemandRendering.willCurrentFrameRender;
            }
        }

        private static void Ensure()
        {
            if (_loaded) return;
            _loaded = true;
            _enabled = PlayerPrefs.GetInt(EnabledPrefKey, 0) != 0;
            int savedInterval = PlayerPrefs.GetInt(IntervalPrefKey, 2);
            _interval = Array.IndexOf(IntervalChoices, savedInterval) >= 0 ? savedInterval : 2;
        }

        public static void SetEnabled(bool enabled)
        {
            Ensure();
            if (_enabled == enabled) return;
            _enabled = enabled;
            Apply(true);
        }

        public static void CycleInterval(int direction)
        {
            Ensure();
            int idx = Array.IndexOf(IntervalChoices, _interval);
            if (idx < 0) idx = 0;
            _interval = IntervalChoices[(idx + IntervalChoices.Length + (direction < 0 ? -1 : 1)) % IntervalChoices.Length];
            Apply(true);
        }

        public static void Save()
        {
            Ensure();
            PlayerPrefs.SetInt(EnabledPrefKey, _enabled ? 1 : 0);
            PlayerPrefs.SetInt(IntervalPrefKey, _interval);
            PlayerPrefs.Save();
        }

        public static void NotifyInteraction(float holdSeconds = 0.35f)
        {
            _interactiveUntil = Mathf.Max(_interactiveUntil, Time.unscaledTime + holdSeconds);
            if (_enabled) OnDemandRendering.renderFrameInterval = 1;
        }

        public static void SetMenuBlocked(bool blocked)
        {
            _menuBlocked = blocked;
            if (blocked && _enabled) OnDemandRendering.renderFrameInterval = 1;
        }

        public static void Apply(bool running)
        {
            Ensure();
            if (!_enabled || !running || _menuBlocked || Time.unscaledTime < _interactiveUntil)
            {
                OnDemandRendering.renderFrameInterval = 1;
            }
            else
            {
                OnDemandRendering.renderFrameInterval = _interval;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _loaded = false;
            _enabled = false;
            _interval = 2;
            _interactiveUntil = 0f;
            _menuBlocked = false;
            OnDemandRendering.renderFrameInterval = 1;
        }
    }
}
