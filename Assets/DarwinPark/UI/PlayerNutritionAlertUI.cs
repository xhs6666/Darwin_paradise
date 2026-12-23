using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：
    /// 1) 屏幕最左侧中间区域的单行半透明毛玻璃「觅食建议」提示（不显示饱食度数值，每次停留 5 秒）；
    /// 2) 按 E 键快捷切换当前控制实体的状态/基因检视面板。
    /// </summary>
    public sealed class PlayerNutritionAlertUI : MonoBehaviour
    {
        public static PlayerNutritionAlertUI Instance { get; private set; }

        private const float DisplayDuration = 5.0f;
        // ★ 调优：拉长预警冷却（16s→35s / 9s→15s），消除玩家饱食度焦虑。
        private const float NormalCooldown = 35.0f;
        private const float UrgentCooldown = 15.0f;
        private const float GrazingHintCooldown = 0.35f;

        private DarwinEntity _lastTracked;
        private int _lastSeverity; // 0=normal, 1=warn, 2=critical
        private bool _wasFull;
        private float _showUntil;
        private float _nextAllowedTrigger;
        private float _nextGrazingHintTime;
        private float _nextSampleTime;

        private string _message = "";
        private Color _accent = new(0.31f, 0.88f, 0.68f);

        private static Texture2D _solidTex;
        private static GUIStyle _singleLineStyle;

        private void Awake() => Instance = this;
        private void OnEnable() => EntityCombat.PlayerGrazingFeedback += HandleGrazingFeedback;
        private void OnDisable() => EntityCombat.PlayerGrazingFeedback -= HandleGrazingFeedback;
        private void OnDestroy() { if (Instance == this) Instance = null; }

        private void HandleGrazingFeedback(string text, bool isWarning)
        {
            float now = Time.unscaledTime;
            if (now < _nextGrazingHintTime || string.IsNullOrEmpty(text)) return;
            _nextGrazingHintTime = now + GrazingHintCooldown;
            _message = text;
            _accent = isWarning ? new Color(0.96f, 0.76f, 0.28f) : new Color(0.35f, 0.90f, 0.72f);
            _showUntil = now + DisplayDuration;
        }

        private void Update()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;

            HandleInspectorHotkey();

            if (Time.unscaledTime < _nextSampleTime) return;
            _nextSampleTime = Time.unscaledTime + 0.5f;

            var target = ResolveTrackedEntity();
            if (target == null || !EcologyQueries.Alive(target))
            {
                _lastTracked = null;
                return;
            }

            var stats = target.GetComponent<EntityStats>();
            if (stats == null) return;
            stats.TryGet("nutrient", out float nutrient);
            stats.TryGet("storedNutrient", out float stored);
            float maxNut = stats.TryGetMaximum("nutrient", out float mn) && mn > 0f ? mn : 10f;

            // ★ 调优：提高预警门槛（仅饱食度 <=2.5 或低于 30% 且缺储粮时温和提醒），正常健康状态保持静默，吃饱时给一次正向安心提示。
            int severity = 0;
            if (nutrient <= 1.5f) severity = 2;
            else if (nutrient <= 2.5f || (nutrient < maxNut * 0.30f && stored < 2.0f)) severity = 1;

            bool switched = target != _lastTracked;
            _lastTracked = target;
            if (switched) _wasFull = nutrient >= maxNut * 0.85f;

            float now = Time.unscaledTime;
            if (severity == 0)
            {
                _lastSeverity = 0;
                if (nutrient >= maxNut * 0.85f && !_wasFull)
                {
                    _wasFull = true;
                    _accent = new Color(0.35f, 0.90f, 0.72f);
                    _message = "✓ 已吃饱，可安心探索或求偶";
                    _showUntil = now + DisplayDuration;
                }
                else if (nutrient < maxNut * 0.72f)
                {
                    _wasFull = false;
                }
                return;
            }

            _wasFull = false;
            bool escalated = severity > _lastSeverity;
            bool shouldShow = escalated || now >= _nextAllowedTrigger;

            if (shouldShow)
            {
                _lastSeverity = severity;
                _showUntil = now + DisplayDuration;
                _nextAllowedTrigger = now + (severity >= 2 ? UrgentCooldown : NormalCooldown);

                string prey = EntityInfoText.BestPreyLabel(target);
                if (severity >= 2)
                {
                    _accent = new Color(0.96f, 0.36f, 0.32f);
                    _message = $"⚠ 建议立即觅食：{prey}";
                }
                else
                {
                    _accent = new Color(0.96f, 0.76f, 0.28f);
                    _message = $"🍽 建议适时觅食：{prey}";
                }
            }
        }

        private static void HandleInspectorHotkey()
        {
            if (GameInputGate.Blocked || !Input.GetKeyDown(KeyCode.E)) return;
            var sel = EventSystem.current?.currentSelectedGameObject;
            if (sel != null && sel.GetComponentInParent<InputField>()?.isFocused == true) return;

            var target = ResolveTrackedEntity();
            if (target == null || !EcologyQueries.Alive(target)) return;

            var inspector = FindFirstObjectByType<GeneInspectorUI>();
            if (inspector == null) return;

            if (inspector.CurrentEntity == target && inspector.gameObject.activeInHierarchy)
            {
                inspector.HideEntityInfo();
                if (EntityPossessionInput.Instance != null && EntityPossessionInput.Instance.IsPossessing)
                    EntityPossessionInput.Instance.SetCursorReleased(false);
            }
            else
            {
                inspector.ShowEntityInfo(target);
                if (EntityPossessionInput.Instance != null && EntityPossessionInput.Instance.IsPossessing)
                    EntityPossessionInput.Instance.SetCursorReleased(true);
            }
        }

        private static DarwinEntity ResolveTrackedEntity()
        {
            if (EntityPossessionInput.Instance != null && EntityPossessionInput.Instance.IsPossessing && EntityPossessionInput.Instance.ControlledEntity != null)
                return EntityPossessionInput.Instance.ControlledEntity;
            if (WorldAuthority.IsSurvival)
                return PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PrimaryEntityHexId);
            return null;
        }

        private void OnGUI()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || Time.unscaledTime > _showUntil || string.IsNullOrEmpty(_message))
                return;

            EnsureStyles();
            GUI.depth = -210;

            float textW = _singleLineStyle.CalcSize(new GUIContent(_message)).x;
            float w = Mathf.Clamp(textW + 30f, 220f, Mathf.Min(520f, Screen.width - 24f));
            float h = 34f;
            float x = 12f;
            float y = (Screen.height - h) * 0.45f;
            var r = new Rect(x, y, w, h);

            // ★ 半透明毛玻璃多层叠加（柔和通透底色 + 顶部玻璃高光反射 + 细霜白描边 + 左侧状态色条）
            DrawSolid(r, new Color(0.08f, 0.15f, 0.20f, 0.48f));
            DrawSolid(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height * 0.48f), new Color(1f, 1f, 1f, 0.09f));
            Color glassBorder = new Color(0.76f, 0.92f, 0.98f, 0.34f);
            DrawSolid(new Rect(r.x, r.y, r.width, 1f), glassBorder);
            DrawSolid(new Rect(r.x, r.yMax - 1f, r.width, 1f), glassBorder);
            DrawSolid(new Rect(r.xMax - 1f, r.y, 1f, r.height), glassBorder);
            DrawSolid(new Rect(r.x, r.y, 3f, r.height), new Color(_accent.r, _accent.g, _accent.b, 0.90f));

            _singleLineStyle.normal.textColor = new Color(0.94f, 0.98f, 1f, 0.96f);
            GUI.Label(new Rect(r.x + 12f, r.y, r.width - 18f, r.height), _message, _singleLineStyle);
        }

        private static void EnsureStyles()
        {
            if (_solidTex == null)
            {
                _solidTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _solidTex.SetPixel(0, 0, Color.white);
                _solidTex.Apply();
            }
            if (_singleLineStyle != null) return;
            _singleLineStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft
            };
        }

        private static void DrawSolid(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _solidTex);
            GUI.color = prev;
        }
    }
}
