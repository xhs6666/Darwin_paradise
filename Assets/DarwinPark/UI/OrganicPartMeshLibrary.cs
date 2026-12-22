using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增（阶段 B · 写实低模生物部件库）：
    /// 为 12 种高辨识度植物/动物写实 Low-Poly 部件生成共享程序化网格（每种全局仅建 1 份，零逐实体分配），
    /// 配合阶段 A 的 OrganismParts.shader Flat Shading + 眼睛高光 + GPU 微风摇曳，呈现纪录片级生机质感。
    /// </summary>
    internal static class OrganicPartMeshLibrary
    {
        public static bool IsOrganicPrimitive(string primitive) => primitive switch
        {
            "grass_clump" or "wildflower_tuft" or "shrub_mound" or "woody_trunk_tapered"
                or "woody_canopy_cluster" or "woody_pine_tier" or "fruit_berry_pendant"
                or "eyes_glossy_pair" or "fin_dorsal_crest" or "fin_pectoral_pair"
                or "limb_stubby_quad" or "shell_carapace_dome" => true,
            _ => false
        };

        public static bool TryBuild(string primitive, out Mesh mesh)
        {
            mesh = primitive switch
            {
                "grass_clump" => BuildGrassClump(),
                "wildflower_tuft" => BuildWildflowerTuft(),
                "shrub_mound" => BuildShrubMound(),
                "woody_trunk_tapered" => BuildTaperedTrunk(),
                "woody_canopy_cluster" => BuildCanopyCluster(),
                "woody_pine_tier" => BuildPineTier(),
                "fruit_berry_pendant" => BuildFruitPendant(),
                "eyes_glossy_pair" => BuildGlossyEyePair(),
                "fin_dorsal_crest" => BuildDorsalFin(),
                "fin_pectoral_pair" => BuildPectoralFin(),
                "limb_stubby_quad" => BuildStubbyLimb(),
                "shell_carapace_dome" => BuildCarapaceDome(),
                _ => null
            };
            return mesh != null;
        }

        // 1) 7 簇放射状宽叶草丛（宽厚舒展叶刃 + 明显外扩张角，底部齐平 y=0 稳固贴地，近远景均清晰可辨）
        private static Mesh BuildGrassClump()
        {
            var verts = new List<Vector3>(160);
            var tris = new List<int>(260);
            const int bladeCount = 7;
            for (int b = 0; b < bladeCount; b++)
            {
                float ang = (b * 51.4f + (b % 2) * 14f) * Mathf.Deg2Rad;
                float dist = b == 0 ? 0f : 0.20f + (b % 3) * 0.08f;
                float height = b == 0 ? 1.42f : 1.02f + (b % 3) * 0.18f;
                float lean = b == 0 ? 0.16f : 0.44f + (b % 2) * 0.22f;
                float width = 0.19f + (b % 2) * 0.05f;

                Vector3 root = new Vector3(Mathf.Cos(ang) * dist, 0f, Mathf.Sin(ang) * dist);
                Vector3 fwd = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                Vector3 right = new Vector3(-fwd.z, 0f, fwd.x);

                int baseIdx = verts.Count;
                const int segs = 3;
                for (int s = 0; s <= segs; s++)
                {
                    float t = s / (float)segs;
                    float y = t * height;
                    float bend = t * t * lean;
                    float w = width * (1f - t * 0.92f);
                    Vector3 center = root + fwd * bend + Vector3.up * y;
                    if (s == segs)
                    {
                        verts.Add(center);
                    }
                    else
                    {
                        verts.Add(center - right * w);
                        verts.Add(center + right * w);
                    }
                }
                for (int s = 0; s < segs - 1; s++)
                {
                    int r0 = baseIdx + s * 2;
                    int r1 = r0 + 2;
                    AddDoubleSidedQuad(tris, r0, r0 + 1, r1 + 1, r1);
                }
                int lastR = baseIdx + (segs - 1) * 2;
                int tip = lastR + 2;
                AddDoubleSidedTri(tris, lastR, lastR + 1, tip);
            }
            return FinalizeMesh("BodyPart-primitive:grass_clump", verts, tris);
        }

        // 2) 野花花簇（3 支错落纤茎 + 5 瓣星形花冠）
        private static Mesh BuildWildflowerTuft()
        {
            var verts = new List<Vector3>(140);
            var tris = new List<int>(220);
            Vector3[] centers =
            {
                new Vector3(0f, 0.92f, 0f),
                new Vector3(0.24f, 0.72f, 0.16f),
                new Vector3(-0.22f, 0.78f, -0.14f)
            };
            float[] radii = { 0.22f, 0.18f, 0.19f };
            for (int f = 0; f < centers.Length; f++)
            {
                Vector3 top = centers[f];
                Vector3 bot = new Vector3(top.x * 0.25f, 0f, top.z * 0.25f);
                AddTaperedPrism(verts, tris, bot, top, 0.032f, 0.022f, 4);
                // 5 瓣星形花冠
                int cIdx = verts.Count;
                verts.Add(top + Vector3.up * 0.05f);
                float r = radii[f];
                for (int p = 0; p < 5; p++)
                {
                    float a0 = p * 72f * Mathf.Deg2Rad;
                    float a1 = (p * 72f + 28f) * Mathf.Deg2Rad;
                    float a2 = (p * 72f - 28f) * Mathf.Deg2Rad;
                    int p0 = verts.Count;
                    verts.Add(top + new Vector3(Mathf.Cos(a2) * r * 0.45f, 0.01f, Mathf.Sin(a2) * r * 0.45f));
                    verts.Add(top + new Vector3(Mathf.Cos(a0) * r, 0.07f, Mathf.Sin(a0) * r));
                    verts.Add(top + new Vector3(Mathf.Cos(a1) * r * 0.45f, 0.01f, Mathf.Sin(a1) * r * 0.45f));
                    AddDoubleSidedTri(tris, cIdx, p0, p0 + 1);
                    AddDoubleSidedTri(tris, cIdx, p0 + 1, p0 + 2);
                }
            }
            return FinalizeMesh("BodyPart-primitive:wildflower_tuft", verts, tris);
        }

        // 3) 灌木蓬松叶丘（3 团错位多面体簇，底部平坦贴合地面）
        private static Mesh BuildShrubMound()
        {
            var verts = new List<Vector3>(140);
            var tris = new List<int>(280);
            AddSculptedLobe(verts, tris, new Vector3(0f, 0.36f, 0f), new Vector3(0.56f, 0.42f, 0.56f), 0.12f, 11);
            AddSculptedLobe(verts, tris, new Vector3(0.28f, 0.24f, 0.16f), new Vector3(0.38f, 0.30f, 0.36f), 0.10f, 23);
            AddSculptedLobe(verts, tris, new Vector3(-0.26f, 0.26f, -0.14f), new Vector3(0.36f, 0.32f, 0.38f), 0.10f, 37);
            return FinalizeMesh("BodyPart-primitive:shrub_mound", verts, tris);
        }

        // 4) 根基外扩的锥形乔木树干（带轻微自然弯曲与根部喇叭口）
        private static Mesh BuildTaperedTrunk()
        {
            var verts = new List<Vector3>(64);
            var tris = new List<int>(120);
            const int sides = 7;
            float[] ys = { -0.5f, -0.32f, 0.05f, 0.5f };
            float[] rads = { 0.68f, 0.44f, 0.35f, 0.24f };
            float[] bendX = { 0f, 0.02f, -0.03f, 0.01f };
            for (int r = 0; r < ys.Length; r++)
            {
                for (int s = 0; s < sides; s++)
                {
                    float ang = (s / (float)sides) * Mathf.PI * 2f + r * 0.14f;
                    float rootFlare = r == 0 && (s % 2 == 0) ? 1.18f : 1f;
                    float rad = rads[r] * rootFlare;
                    verts.Add(new Vector3(bendX[r] + Mathf.Cos(ang) * rad, ys[r], Mathf.Sin(ang) * rad));
                }
            }
            for (int r = 0; r < ys.Length - 1; r++)
            {
                int row0 = r * sides;
                int row1 = (r + 1) * sides;
                for (int s = 0; s < sides; s++)
                {
                    int next = (s + 1) % sides;
                    int a = row0 + s, b = row0 + next, c = row1 + next, d = row1 + s;
                    tris.Add(a); tris.Add(d); tris.Add(c);
                    tris.Add(a); tris.Add(c); tris.Add(b);
                }
            }
            // 顶部封口
            int topCenter = verts.Count;
            verts.Add(new Vector3(bendX[3], ys[3] + 0.03f, 0f));
            int topRow = (ys.Length - 1) * sides;
            for (int s = 0; s < sides; s++)
            {
                int next = (s + 1) % sides;
                tris.Add(topRow + s); tris.Add(topCenter); tris.Add(topRow + next);
            }
            return FinalizeMesh("BodyPart-primitive:woody_trunk_tapered", verts, tris);
        }

        // 5) 多面体乔木云团树冠（棱面分明，Flat Shading 下光影层次极佳）
        private static Mesh BuildCanopyCluster()
        {
            var verts = new List<Vector3>(140);
            var tris = new List<int>(280);
            AddSculptedLobe(verts, tris, new Vector3(0f, 0.08f, 0f), new Vector3(0.56f, 0.44f, 0.56f), 0.14f, 7);
            AddSculptedLobe(verts, tris, new Vector3(0.24f, -0.06f, 0.14f), new Vector3(0.36f, 0.30f, 0.34f), 0.12f, 19);
            AddSculptedLobe(verts, tris, new Vector3(-0.22f, -0.04f, -0.16f), new Vector3(0.38f, 0.30f, 0.36f), 0.12f, 31);
            return FinalizeMesh("BodyPart-primitive:woody_canopy_cluster", verts, tris);
        }

        // 6) 锯齿松针塔冠（下垂枝梢切口，呈现真实冷杉/松树层次）
        private static Mesh BuildPineTier()
        {
            var verts = new List<Vector3>(48);
            var tris = new List<int>(96);
            const int spokes = 12;
            int apex = 0;
            verts.Add(new Vector3(0f, 0.58f, 0f));
            for (int s = 0; s < spokes; s++)
            {
                float ang = (s / (float)spokes) * Mathf.PI * 2f;
                bool tip = (s & 1) == 0;
                float r = tip ? 0.58f : 0.38f;
                float y = tip ? -0.44f : -0.32f;
                verts.Add(new Vector3(Mathf.Cos(ang) * r, y, Mathf.Sin(ang) * r));
            }
            int botCenter = verts.Count;
            verts.Add(new Vector3(0f, -0.30f, 0f));
            for (int s = 0; s < spokes; s++)
            {
                int cur = 1 + s;
                int next = 1 + (s + 1) % spokes;
                tris.Add(apex); tris.Add(next); tris.Add(cur);
                tris.Add(botCenter); tris.Add(cur); tris.Add(next);
            }
            return FinalizeMesh("BodyPart-primitive:woody_pine_tier", verts, tris);
        }

        // 7) 饱满挂果 + 顶部果蒂（红橙色浆果在绿冠中辨识度拉满）
        private static Mesh BuildFruitPendant()
        {
            var verts = new List<Vector3>(80);
            var tris = new List<int>(160);
            AddSculptedLobe(verts, tris, new Vector3(0f, -0.04f, 0f), new Vector3(0.46f, 0.44f, 0.46f), 0.05f, 5);
            AddTaperedPrism(verts, tris, new Vector3(0f, 0.36f, 0f), new Vector3(0.03f, 0.62f, 0f), 0.06f, 0.03f, 4);
            return FinalizeMesh("BodyPart-primitive:fruit_berry_pendant", verts, tris);
        }

        // 8) 灵动黑亮双眼（低亮度色会自动触发 OrganismParts.shader 的强高光反射）
        private static Mesh BuildGlossyEyePair()
        {
            var verts = new List<Vector3>(72);
            var tris = new List<int>(120);
            AddSculptedLobe(verts, tris, Vector3.zero, new Vector3(0.48f, 0.48f, 0.44f), 0.0f, 1);
            return FinalizeMesh("BodyPart-primitive:eyes_glossy_pair", verts, tris);
        }

        // 9) 流线后掠背鳍
        private static Mesh BuildDorsalFin()
        {
            var verts = new List<Vector3>
            {
                new Vector3(0f, 0f, 0.48f),     // 0 前基
                new Vector3(0f, 0.58f, -0.28f), // 1 鳍尖
                new Vector3(0f, 0.16f, -0.42f), // 2 后缘缺口
                new Vector3(0f, 0f, -0.48f),    // 3 后基
                new Vector3(-0.14f, 0.14f, 0.05f), // 4 左侧脊
                new Vector3(0.14f, 0.14f, 0.05f)   // 5 右侧脊
            };
            var tris = new List<int>
            {
                // 左侧
                0, 1, 4,  4, 1, 2,  4, 2, 3,  0, 4, 3,
                // 右侧
                0, 5, 1,  5, 2, 1,  5, 3, 2,  0, 3, 5
            };
            return FinalizeMesh("BodyPart-primitive:fin_dorsal_crest", verts, tris);
        }

        // 10) 流线侧胸鳍
        private static Mesh BuildPectoralFin()
        {
            var verts = new List<Vector3>
            {
                new Vector3(0f, 0f, 0.30f),
                new Vector3(0.68f, -0.06f, -0.22f),
                new Vector3(0.28f, -0.02f, -0.34f),
                new Vector3(0f, 0f, -0.28f),
                new Vector3(0.16f, 0.08f, 0f),
                new Vector3(0.16f, -0.08f, 0f)
            };
            var tris = new List<int>
            {
                0, 4, 1,  4, 2, 1,  4, 3, 2,  0, 3, 4,
                0, 1, 5,  5, 1, 2,  5, 2, 3,  0, 5, 3
            };
            return FinalizeMesh("BodyPart-primitive:fin_pectoral_pair", verts, tris);
        }

        // 11) 萌态圆润短腿足
        private static Mesh BuildStubbyLimb()
        {
            var verts = new List<Vector3>(48);
            var tris = new List<int>(84);
            AddTaperedPrism(verts, tris, new Vector3(0f, -0.46f, 0.04f), new Vector3(0f, 0.48f, 0f), 0.36f, 0.28f, 6);
            return FinalizeMesh("BodyPart-primitive:limb_stubby_quad", verts, tris);
        }

        // 12) 六角棱面甲壳背穹
        private static Mesh BuildCarapaceDome()
        {
            var verts = new List<Vector3>(64);
            var tris = new List<int>(120);
            const int sides = 6;
            int top = 0;
            verts.Add(new Vector3(0f, 0.44f, 0f));
            // 上肩环
            for (int s = 0; s < sides; s++)
            {
                float a = s * 60f * Mathf.Deg2Rad;
                verts.Add(new Vector3(Mathf.Cos(a) * 0.38f, 0.26f, Mathf.Sin(a) * 0.48f));
            }
            // 下缘裙环
            for (int s = 0; s < sides; s++)
            {
                float a = s * 60f * Mathf.Deg2Rad;
                verts.Add(new Vector3(Mathf.Cos(a) * 0.56f, -0.18f, Mathf.Sin(a) * 0.66f));
            }
            int bot = verts.Count;
            verts.Add(new Vector3(0f, -0.20f, 0f));
            for (int s = 0; s < sides; s++)
            {
                int next = (s + 1) % sides;
                int u0 = 1 + s, u1 = 1 + next;
                int d0 = 1 + sides + s, d1 = 1 + sides + next;
                tris.Add(top); tris.Add(u1); tris.Add(u0);
                tris.Add(u0); tris.Add(u1); tris.Add(d1);
                tris.Add(u0); tris.Add(d1); tris.Add(d0);
                tris.Add(bot); tris.Add(d0); tris.Add(d1);
            }
            return FinalizeMesh("BodyPart-primitive:shell_carapace_dome", verts, tris);
        }

        private static void AddSculptedLobe(List<Vector3> verts, List<int> tris, Vector3 center, Vector3 radii, float jitter, int seed)
        {
            const int sides = 7;
            const int rings = 4;
            int baseIdx = verts.Count;
            for (int y = 0; y <= rings; y++)
            {
                float lat = Mathf.PI * y / rings;
                float sinLat = Mathf.Sin(lat);
                float cosLat = Mathf.Cos(lat);
                for (int x = 0; x <= sides; x++)
                {
                    float lon = 2f * Mathf.PI * x / sides;
                    float j = jitter > 0f && y > 0 && y < rings
                        ? 1f + Mathf.Sin(seed + (x % sides) * 2.13f + y * 3.71f) * jitter
                        : 1f;
                    verts.Add(center + new Vector3(
                        sinLat * Mathf.Cos(lon) * radii.x * j,
                        cosLat * radii.y * j,
                        sinLat * Mathf.Sin(lon) * radii.z * j));
                }
            }
            for (int y = 0; y < rings; y++)
            {
                for (int x = 0; x < sides; x++)
                {
                    int a = baseIdx + y * (sides + 1) + x;
                    int b = a + sides + 1;
                    tris.Add(a); tris.Add(a + 1); tris.Add(b);
                    tris.Add(a + 1); tris.Add(b + 1); tris.Add(b);
                }
            }
        }

        private static void AddTaperedPrism(List<Vector3> verts, List<int> tris, Vector3 bottom, Vector3 top, float bottomR, float topR, int sides)
        {
            int bStart = verts.Count;
            for (int s = 0; s < sides; s++)
            {
                float a = (s / (float)sides) * Mathf.PI * 2f;
                verts.Add(bottom + new Vector3(Mathf.Cos(a) * bottomR, 0f, Mathf.Sin(a) * bottomR));
            }
            int tStart = verts.Count;
            for (int s = 0; s < sides; s++)
            {
                float a = (s / (float)sides) * Mathf.PI * 2f;
                verts.Add(top + new Vector3(Mathf.Cos(a) * topR, 0f, Mathf.Sin(a) * topR));
            }
            for (int s = 0; s < sides; s++)
            {
                int next = (s + 1) % sides;
                tris.Add(bStart + s); tris.Add(tStart + s); tris.Add(tStart + next);
                tris.Add(bStart + s); tris.Add(tStart + next); tris.Add(bStart + next);
            }
        }

        private static void AddDoubleSidedQuad(List<int> tris, int a, int b, int c, int d)
        {
            tris.Add(a); tris.Add(b); tris.Add(c);
            tris.Add(a); tris.Add(c); tris.Add(d);
            tris.Add(a); tris.Add(c); tris.Add(b);
            tris.Add(a); tris.Add(d); tris.Add(c);
        }

        private static void AddDoubleSidedTri(List<int> tris, int a, int b, int c)
        {
            tris.Add(a); tris.Add(b); tris.Add(c);
            tris.Add(a); tris.Add(c); tris.Add(b);
        }

        private static Mesh FinalizeMesh(string name, List<Vector3> verts, List<int> tris)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
