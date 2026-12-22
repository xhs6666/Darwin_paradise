using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：
    /// 1) 屏幕上方居中「简略实体信息面板」：摄像头射线（控制模式取准星中心，自由视角取鼠标射线）打中活实体时显示，
    ///    仅展示：实体血量条、所含营养值（基础营养 + 储粮）以及 4 类特殊营养占比（果糖/蛋白/矿质/植化）；
    /// 2) 玩家攻击命中确认反馈：命中任意部位时在准星处显示清晰命中标记与分部位伤害标签（解决无法分辨是否命中问题）。
    /// </summary>
    public sealed class TargetCrosshairInfoHUD : MonoBehaviour
    {
        private const float PossessRayRange = 55f;
        private const float OrbitRayRange = 180f;
        private const float RayInterval = 0.08f;

        private DarwinEntity _hoveredEntity;
        private float _nextRayTime;

        // 玩家攻击命中确认状态
        private float _hitMarkerUntil;
        private string _hitFeedbackText = "";
        private Color _hitFeedbackColor = Color.white;
        private bool _hitWasCritical;

        private static Texture2D _solidTex;
        private static GUIStyle _titleStyle;
        private static GUIStyle _valueStyle;
        private static GUIStyle _smallStyle;
        private static GUIStyle _hitStyle;

        private static readonly Color ColBg = new(0.06f, 0.12f, 0.16f, 0.66f);
        private static readonly Color ColBorder = new(0.68f, 0.90f, 0.96f, 0.36f);
        private static readonly Color ColHp = new(0.24f, 0.86f, 0.56f, 0.95f);
        private static readonly Color ColHpLow = new(0.95f, 0.34f, 0.28f, 0.95f);
        private static readonly Color ColFruit = new(0.96f, 0.62f, 0.18f, 0.95f);   // 橙：生殖果糖
        private static readonly Color ColProtein = new(0.94f, 0.32f, 0.34f, 0.95f); // 红：动物蛋白
        private static readonly Color ColMineral = new(0.32f, 0.72f, 0.96f, 0.95f); // 蓝：矿质钙磷
        private static readonly Color ColPhyto = new(0.30f, 0.84f, 0.44f, 0.95f);   // 绿：植化免疫素

        private void OnEnable() => EntityCombat.OnHitResolved += HandleHitResolved;
        private void OnDisable() => EntityCombat.OnHitResolved -= HandleHitResolved;

        private void HandleHitResolved(DarwinEntity attacker, DarwinEntity victim, HitPartResult part, float actualDamage)
        {
            var view = EntityViewController.Instance;
            if (view == null || view.Target == null || attacker == null || attacker != view.Target) return;

            _hitMarkerUntil = Time.unscaledTime + (part.IsCritical ? 0.95f : 0.75f);
            _hitWasCritical = part.IsCritical;
            if (actualDamage > 0.05f)
            {
                string tag = part.IsCritical ? $"暴击 {part.ZoneLabel}" : part.ZoneLabel;
                _hitFeedbackText = $"命中[{tag}]  -{actualDamage:F1}";
            }
            else
            {
                _hitFeedbackText = $"命中[{part.ZoneLabel}]  采食/无损";
            }
            _hitFeedbackColor = part.Zone switch
            {
                HitZone.Head => new Color(1f, 0.72f, 0.22f, 1f),
                HitZone.Armor => new Color(0.62f, 0.86f, 1f, 1f),
                HitZone.FoliageOrFruit => new Color(0.54f, 0.96f, 0.48f, 1f),
                _ => new Color(1f, 0.46f, 0.42f, 1f)
            };
        }

        private void Update()
        {
            EntityBodyView.TickHitFlashes();
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading)
            {
                _hoveredEntity = null;
                return;
            }
            if (Time.unscaledTime < _nextRayTime) return;
            _nextRayTime = Time.unscaledTime + RayInterval;

            var cam = Camera.main;
            if (cam == null) { _hoveredEntity = null; return; }

            var view = EntityViewController.Instance;
            bool possessing = view != null && view.Target != null;
            if (!possessing && EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
            {
                _hoveredEntity = null;
                return;
            }

            Ray ray = possessing
                ? cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f))
                : cam.ScreenPointToRay(Input.mousePosition);
            float maxDist = possessing ? PossessRayRange : OrbitRayRange;
            DarwinEntity self = possessing ? view.Target : null;

            DarwinEntity found = null;
            if (Physics.Raycast(ray, out var hit, maxDist, ~0, QueryTriggerInteraction.Ignore))
            {
                var ent = hit.collider != null ? hit.collider.GetComponentInParent<DarwinEntity>() : null;
                if (ent != null && ent != self && EcologyQueries.Alive(ent) && ent.Genes != null && !ent.Genes.Capabilities.IsMicrobe)
                    found = ent;
            }
            // ★ Phase III 兼容：远景实体卸载 PhysX Collider 后，无缝回退至非托管 SoA 球面解析射线-球体求交，保证任意距离均可查看信息卡。
            if (found == null)
            {
                int ignoreSlot = (self != null && DarwinPark.Entities.CoreSim.EntitySimStore.TryGetDenseSlot(self.SimHandle, out int selfSlot)) ? selfSlot : -1;
                if (DarwinPark.Entities.CoreSim.SimSpatialAndEventPipeline.RaycastClosestEntity(ray, maxDist, ignoreSlot, out int hitSlot, out _))
                {
                    var ent = DarwinPark.Entities.CoreSim.EntitySimStore.GetManagedByDenseSlot(hitSlot);
                    if (ent != null && ent != self && EcologyQueries.Alive(ent) && ent.Genes != null && !ent.Genes.Capabilities.IsMicrobe)
                        found = ent;
                }
            }
            _hoveredEntity = found;
        }

        private void OnGUI()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            EnsureStyles();
            GUI.depth = -220;

            if (_hoveredEntity != null && EcologyQueries.Alive(_hoveredEntity))
                DrawTopTargetCard(_hoveredEntity);

            if (Time.unscaledTime < _hitMarkerUntil && !string.IsNullOrEmpty(_hitFeedbackText))
                DrawCrosshairHitFeedback();
        }

        private void DrawTopTargetCard(DarwinEntity entity)
        {
            var stats = entity.CachedStats;
            if (stats == null || entity.Genes == null) return;

            stats.TryGet("health", out float hp);
            float maxHp = stats.TryGetMaximum("health", out float mh) && mh > 0.01f ? mh : 100f;
            stats.TryGet("nutrient", out float nut);
            stats.TryGet("storedNutrient", out float stored);
            float hpRatio = Mathf.Clamp01(hp / maxHp);

            // 按目标实体 OrganProfile.SpecialYield 归一化 4 类营养占比
            Vector4 y = entity.Genes.OrganProfile.SpecialYield;
            float sum = Mathf.Max(0.001f, y.x + y.y + y.z + y.w);
            float pFruit = y.x / sum;
            float pProtein = y.y / sum;
            float pMineral = y.z / sum;
            float pPhyto = y.w / sum;

            float w = 316f;
            float h = 76f;
            float x = (Screen.width - w) * 0.5f;
            float yTop = 44f; // 自动避让顶部生存保护期/灾害胶囊
            var r = new Rect(x, yTop, w, h);

            // 毛玻璃底板 + 细边
            DrawSolid(r, ColBg);
            DrawSolid(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height * 0.42f), new Color(1f, 1f, 1f, 0.06f));
            DrawSolid(new Rect(r.x, r.y, r.width, 1f), ColBorder);
            DrawSolid(new Rect(r.x, r.yMax - 1f, r.width, 1f), ColBorder);
            DrawSolid(new Rect(r.x, r.y, 1f, r.height), ColBorder);
            DrawSolid(new Rect(r.xMax - 1f, r.y, 1f, r.height), ColBorder);

            // 第 1 行：名称 + 血量数值
            string name = string.IsNullOrWhiteSpace(entity.DisplayName) ? "未知实体" : entity.DisplayName;
            GUI.Label(new Rect(r.x + 10f, r.y + 5f, 175f, 18f), name, _titleStyle);
            GUI.Label(new Rect(r.x + 185f, r.y + 5f, w - 195f, 18f), $"血量 {hp:F0}/{maxHp:F0}", _valueStyle);

            // 血量进度条
            var hpTrack = new Rect(r.x + 10f, r.y + 24f, w - 20f, 6f);
            DrawSolid(hpTrack, new Color(0.14f, 0.22f, 0.26f, 0.85f));
            DrawSolid(new Rect(hpTrack.x, hpTrack.y, hpTrack.width * hpRatio, hpTrack.height), hpRatio > 0.35f ? ColHp : ColHpLow);

            // 第 2 行：所含营养总值
            GUI.Label(new Rect(r.x + 10f, r.y + 33f, w - 20f, 16f),
                $"所含营养  基础 {nut:F1}  ·  储粮 {stored:F1}  ·  合计 {(nut + stored):F1}", _smallStyle);

            // 第 3 行：4 类特殊营养分段占比条 + 百分比
            var nTrack = new Rect(r.x + 10f, r.y + 51f, w - 20f, 5f);
            float curX = nTrack.x;
            float wf = nTrack.width * pFruit;
            float wp = nTrack.width * pProtein;
            float wm = nTrack.width * pMineral;
            float wy = Mathf.Max(0f, nTrack.xMax - (curX + wf + wp + wm));
            DrawSolid(new Rect(curX, nTrack.y, wf, nTrack.height), ColFruit); curX += wf;
            DrawSolid(new Rect(curX, nTrack.y, wp, nTrack.height), ColProtein); curX += wp;
            DrawSolid(new Rect(curX, nTrack.y, wm, nTrack.height), ColMineral); curX += wm;
            DrawSolid(new Rect(curX, nTrack.y, wy, nTrack.height), ColPhyto);

            GUI.Label(new Rect(r.x + 10f, r.y + 58f, w - 20f, 15f),
                $"<color=#F59E2E>果糖 {pFruit * 100f:F0}%</color>  <color=#F05256>蛋白 {pProtein * 100f:F0}%</color>  <color=#52B8F5>矿质 {pMineral * 100f:F0}%</color>  <color=#4CD670>植化 {pPhyto * 100f:F0}%</color>",
                _smallStyle);
        }

        private void DrawCrosshairHitFeedback()
        {
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float remain = _hitMarkerUntil - Time.unscaledTime;
            float alpha = Mathf.Clamp01(remain / 0.25f);
            Color c = new Color(_hitFeedbackColor.r, _hitFeedbackColor.g, _hitFeedbackColor.b, alpha);

            // 准星四角短闪烁命中线（前 0.30 秒，加粗更醒目）
            if (remain > 0.42f)
            {
                float d = _hitWasCritical ? 14f : 10f;
                float len = _hitWasCritical ? 9f : 6f;
                float thick = _hitWasCritical ? 3f : 2.5f;
                DrawSolid(new Rect(cx - d - len, cy - thick * 0.5f, len, thick), c);
                DrawSolid(new Rect(cx + d, cy - thick * 0.5f, len, thick), c);
                DrawSolid(new Rect(cx - thick * 0.5f, cy - d - len, thick, len), c);
                DrawSolid(new Rect(cx - thick * 0.5f, cy + d, thick, len), c);
            }

            // ★ 调大攻击命中提示字体（普通 20pt / 暴击 24pt）+ 深色描边投影，确保任何光照草地背景下一眼清晰可见
            _hitStyle.fontSize = _hitWasCritical ? 24 : 20;
            var labelRect = new Rect(cx - 210f, cy + 24f, 420f, 36f);
            _hitStyle.normal.textColor = new Color(0f, 0f, 0f, alpha * 0.85f);
            GUI.Label(new Rect(labelRect.x + 1.5f, labelRect.y + 1.5f, labelRect.width, labelRect.height), _hitFeedbackText, _hitStyle);
            _hitStyle.normal.textColor = c;
            GUI.Label(labelRect, _hitFeedbackText, _hitStyle);
        }

        private static void EnsureStyles()
        {
            if (_solidTex == null)
            {
                _solidTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _solidTex.SetPixel(0, 0, Color.white);
                _solidTex.Apply();
            }
            if (_titleStyle != null) return;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            _titleStyle.normal.textColor = new Color(0.94f, 0.98f, 1f, 0.98f);

            _valueStyle = new GUIStyle(_titleStyle) { alignment = TextAnchor.MiddleRight };
            _smallStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                richText = true,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            _smallStyle.normal.textColor = new Color(0.82f, 0.92f, 0.96f, 0.94f);

            _hitStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 20,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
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
