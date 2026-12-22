using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Planet
{
    // ★ 新增：在三维单位球面取样三档柏林噪声，跨立方球面卷积后按陆地比例求海平面。
    internal static class ConvolvedTerrain
    {
        public static void Build(PlanetTerrainData data,PlanetTerrainConfig config,float landFraction)
        {
            var settings=config.landforms;
            var continent=new ImprovedNoise(config.seed);
            var relief=new ImprovedNoise(unchecked(config.seed+1337));
            var detail=new ImprovedNoise(unchecked(config.seed+2663));
            // ★ 适配：造山与底图一起卷积，后续海平面、降水和汇流均使用造山后的高度。
            var tectonics=settings.version>=10?new PlanetTectonics(config.seed,settings):null;
            int sub=data.Subdivisions,stride=sub+1;
            for(int face=0;face<6;face++)
            {
                var heights=data.FaceHeights[face]=new float[stride*stride];
                for(int y=0;y<=sub;y++)
                for(int x=0;x<=sub;x++)
                {
                    var direction=PlanetSeamContinuity.Direction(face,x,y,sub);
                    float low=continent.Noise(direction*settings.continentFrequency);
                    float mid=relief.Noise(direction*settings.reliefFrequency);
                    float high=detail.Noise(direction*settings.detailFrequency);
                    heights[y*stride+x]=.5f+low*settings.continentAmplitude+
                        mid*settings.reliefAmplitude+high*settings.detailAmplitude;
                    if(tectonics!=null)heights[y*stride+x]+=tectonics.Relief(direction);
                }
            }
            for(int pass=0;pass<settings.baseConvolutionPasses;pass++)
                data.FaceHeights=Filter(data,settings.baseConvolutionStrength);
            var samples=new List<float>(6*stride*stride);
            foreach(var face in data.FaceHeights)samples.AddRange(face);
            samples.Sort();
            int seaIndex=Mathf.Clamp(Mathf.FloorToInt((1-Mathf.Clamp01(landFraction))*samples.Count),0,samples.Count-1);
            data.SeaLevel=Mathf.Clamp01(samples[seaIndex]);
            // ★ 修复（水生生态水深）：v9+ 卷积地形原先未应用 oceanDepthMultiplier，且旧存档可能固化了较浅的 1.65；
            // 现保底 3.0× 按“浅海大陆架 -> 大陆坡 -> 深海盆地”平滑加深水下地形，严格保持原海岸线与海平面不变。
            float sea=data.SeaLevel;
            float oceanMult=Mathf.Max(3.0f,settings.oceanDepthMultiplier);
            foreach(var heights in data.FaceHeights)
            for(int i=0;i<heights.Length;i++)
            {
                float h=Mathf.Clamp01(heights[i]);
                if(h<sea && oceanMult>1.001f)
                {
                    float rawDepth=sea-h;
                    float offshore=Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(0.012f,0.14f,rawDepth));
                    float scale=Mathf.Lerp(1.35f,oceanMult,offshore);
                    h=Mathf.Clamp(sea-rawDepth*scale,0.015f,sea-0.0001f);
                }
                heights[i]=h;
            }
        }

        // ★ 适配：近岸和河道使用同一卷积核。仅平滑下切量的边缘，保留已有河底、海陆分界与节点水位。
        public static void SmoothDrainage(PlanetTerrainData data,float[][] before)
        {
            var cut=new float[6][];
            var carved=data.FaceHeights;
            for(int f=0;f<6;f++)
            {
                cut[f]=new float[carved[f].Length];
                for(int i=0;i<cut[f].Length;i++)cut[f][i]=Mathf.Max(0,before[f][i]-carved[f][i]);
            }
            data.FaceHeights=cut;
            var smoothed=Filter(data,data.Hydrology.Settings.drainageConvolutionStrength);
            data.FaceHeights=carved;
            for(int f=0;f<6;f++)
            for(int i=0;i<carved[f].Length;i++)
            {
                float candidate=before[f][i]-smoothed[f][i];
                if(carved[f][i]>=data.SeaLevel)candidate=Mathf.Max(data.SeaLevel, candidate);
                carved[f][i]=Mathf.Max(0,Mathf.Min(carved[f][i],candidate));
            }
        }

        private static float[][] Filter(PlanetTerrainData data,float strength)
        {
            int sub=data.Subdivisions,stride=sub+1;
            var output=new float[6][];
            for(int face=0;face<6;face++)
            {
                var input=data.FaceHeights[face];
                var filtered=output[face]=new float[input.Length];
                for(int y=0;y<=sub;y++)
                for(int x=0;x<=sub;x++)
                {
                    int i=y*stride+x;
                    if(x>0&&x<sub&&y>0&&y<sub)
                    {
                        float orthogonal=input[i-1]+input[i+1]+input[i-stride]+input[i+stride];
                        float diagonal=input[i-stride-1]+input[i-stride+1]+input[i+stride-1]+input[i+stride+1];
                        filtered[i]=Mathf.Lerp(input[i],(4*input[i]+2*orthogonal+diagonal)/16,strength);
                        continue;
                    }
                    // 接缝顶点使用共同的球面切平面卷积，不随所属立方体面改变方向。
                    var direction=PlanetSeamContinuity.Direction(face,x,y,sub);
                    var a=Vector3.Cross(direction,Mathf.Abs(direction.y)>.95f?Vector3.right:Vector3.up).normalized*(2f/sub);
                    var b=Vector3.Cross(direction,a);
                    float sum=0;
                    for(int dy=-1;dy<=1;dy++)
                    for(int dx=-1;dx<=1;dx++)
                        sum+=PlanetTerrainSampler.SampleHeight(data,direction+a*dx+b*dy)*(2-Mathf.Abs(dx))*(2-Mathf.Abs(dy));
                    filtered[i]=Mathf.Lerp(input[i],sum/16,strength);
                }
            }
            return output;
        }
    }
}
