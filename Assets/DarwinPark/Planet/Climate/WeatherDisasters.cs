using System;
using System.Collections.Generic;
using System.IO;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Planet
{
    public enum DisasterWeather { Rain, Snow }
    public enum DisasterShape { Circle, Ellipse, Path }

    [Serializable]
    public sealed class WeatherDisaster
    {
        public DisasterWeather weather;
        public DisasterShape shape;
        public float radius, durationDays, endsAt;
        public Vector3[] points;
        public bool closedPath;
        [NonSerialized] internal Vector3 projectionCenter;
        [NonSerialized] internal float projectionBound;

        internal bool Contains(Vector3 direction)
        {
            if(closedPath)return Vector3.Dot(projectionCenter,direction)>=projectionBound&&
                WeatherDisasters.InPolygon(projectionCenter,points,direction);
            if(shape==DisasterShape.Ellipse)
            {
                var center=points[0];
                var east=Vector3.Cross(Mathf.Abs(center.y)>.98f?Vector3.right:Vector3.up,center).normalized;
                var north=Vector3.Cross(center,east);
                float x=Vector3.Dot(direction,east),y=Vector3.Dot(direction,north)*2;
                return Vector3.Dot(center,direction)>0 && x*x+y*y<=Mathf.Sin(radius)*Mathf.Sin(radius);
            }

            float boundary=Mathf.Cos(radius);
            if(shape==DisasterShape.Circle)return Vector3.Dot(points[0],direction)>=boundary;
            for(int i=1;i<points.Length;i++)
            {
                var start=points[i-1];
                var delta=points[i]-start;
                float t=Mathf.Clamp01(Vector3.Dot(direction-start,delta)/Mathf.Max(.000001f,delta.sqrMagnitude));
                if(Vector3.Dot((start+t*delta).normalized,direction)>=boundary)return true;
            }
            return false;
        }
    }

    [Serializable]
    public sealed class WeatherDisasterSettings
    {
        public float[] areaPercent, durationDays;
        public float maximumCustomDays;
        public float rainHumidity, snowHumidity, snowCooling, precipitation;
    }

    // ★ 新增：范围和有效期按世界保存。灾害只在命中区域覆盖临时天气，不重算气候贴图或地形。
    public static class WeatherDisasters
    {
        public const int Capacity=4, MaxPoints=8;
        public const float GameSecondsPerDay=10f;
        private const float MaximumAreaPercent=5f;
        private static readonly List<WeatherDisaster> Active=new();
        private static WeatherDisasterSettings _settings;
        private static readonly Vector4[] Regions=new Vector4[Capacity];
        private static readonly Vector4[] Points=new Vector4[Capacity*MaxPoints];
        private static readonly Vector4[] Centers=new Vector4[Capacity];
        private static readonly int RegionCount=Shader.PropertyToID("_DisasterRegionCount");
        public static IReadOnlyList<WeatherDisaster> Current=>Active;
        public static WeatherDisasterSettings Settings=>_settings??=LoadSettings();

        private static WeatherDisasterSettings LoadSettings()
        {
            var file=Resources.Load<TextAsset>("weather_disasters");
            var value=file==null?null:JsonUtility.FromJson<WeatherDisasterSettings>(file.text);
            if(value?.areaPercent==null||value.durationDays==null||value.areaPercent.Length==0||value.durationDays.Length==0||
                Array.Exists(value.areaPercent,n=>!float.IsFinite(n)||n<=0||n>MaximumAreaPercent)||
                Array.Exists(value.durationDays,n=>!float.IsFinite(n)||n<=0||n>365)||
                !float.IsFinite(value.maximumCustomDays)||value.maximumCustomDays<1||value.maximumCustomDays>365||
                !ValidIntensity(value.rainHumidity)||!ValidIntensity(value.snowHumidity)||
                !ValidIntensity(value.snowCooling)||!ValidIntensity(value.precipitation))
                throw new InvalidDataException("气象灾害配置缺失或无效");
            return value;
        }

        private static bool ValidIntensity(float value)=>float.IsFinite(value)&&value>=0&&value<=100;

        public static float RadiusForArea(DisasterShape shape,float percent)
        {
            float target=Mathf.Clamp(percent,0,MaximumAreaPercent)*.01f;
            if(shape!=DisasterShape.Ellipse)return Mathf.Acos(1-2*target);
            // ★ 适配：对椭圆边界积分球面扇区面积，再反求长轴角度。
            float low=0,high=Mathf.PI*.25f;
            for(int step=0;step<19;step++)
            {
                float angle=(low+high)*.5f,sine=Mathf.Sin(angle);
                float sum=0;
                for(int i=0;i<48;i++)
                {
                    float t=(i+.5f)*(Mathf.PI*2/48);
                    float s=Mathf.Sin(t);
                    sum+=1-Mathf.Sqrt(1-sine*sine/(1+3*s*s));
                }
                if(sum/96<target)low=angle;else high=angle;
            }
            return (low+high)*.5f;
        }

        public static bool TryStart(DisasterWeather weather,DisasterShape shape,float areaPercent,float days,Vector3[] points,bool fromEventSystem=false)
        {
            if(!WorldRuntimeGate.Ready||!ServiceLocator.TryGet<SimulationClock>(out var clock))return false;
            if(!fromEventSystem&&(WorldAuthority.Online||!WorldAuthority.CanSandboxEdit))return false;
            Expire(clock.GameTime);
            if(Active.Count>=Capacity)return false;
            if(!float.IsFinite(days)||days>Settings.maximumCustomDays||
                (shape!=DisasterShape.Path&&(!float.IsFinite(areaPercent)||areaPercent<=0||areaPercent>MaximumAreaPercent)))return false;
            var entry=new WeatherDisaster{weather=weather,shape=shape,
                radius=shape==DisasterShape.Path?0:RadiusForArea(shape,areaPercent),
                durationDays=days,endsAt=clock.GameTime+days*GameSecondsPerDay,points=points,closedPath=shape==DisasterShape.Path};
            if(!Valid(entry))return false;
            Active.Add(Clone(entry));
            Upload();
            return true;
        }

        public static void Expire(float time)
        {
            int previous=Active.Count;
            for(int i=Active.Count-1;i>=0;i--)
            {
                if(Active[i].endsAt>time)continue;
                Active.RemoveAt(i);
            }
            if(Active.Count!=previous)Upload();
        }

        public static void Apply(Vector3 localDirection,ref ClimateData climate)
        {
            if(Active.Count==0)return;
            DisasterWeather? weather=null;
            for(int i=Active.Count-1;i>=0;i--)
            {
                if(!Active[i].Contains(localDirection))continue;
                weather=Active[i].weather;
                break;
            }
            if(!weather.HasValue)return;
            var settings=Settings;
            bool snow=weather==DisasterWeather.Snow;
            climate.Humidity=Mathf.Clamp(climate.Humidity+(snow?settings.snowHumidity:settings.rainHumidity),0,100);
            climate.Precipitation=Mathf.Max(climate.Precipitation,settings.precipitation);
            if(snow)climate.Temperature=Mathf.Min(climate.Temperature,0)-settings.snowCooling;
        }

        private static bool Valid(WeatherDisaster value)
        {
            if(value==null||!Enum.IsDefined(typeof(DisasterWeather),value.weather)||!Enum.IsDefined(typeof(DisasterShape),value.shape)||
                !float.IsFinite(value.radius)||(!value.closedPath&&value.radius<=0)||value.radius>Mathf.PI*.25f||
                !float.IsFinite(value.durationDays)||value.durationDays<=0||value.durationDays>365||
                !float.IsFinite(value.endsAt)||value.endsAt<=0||value.points==null)return false;
            if(value.closedPath&&value.shape!=DisasterShape.Path)return false;
            if(value.shape==DisasterShape.Path?value.points.Length<(value.closedPath?3:2)||value.points.Length>MaxPoints:value.points.Length!=1)return false;
            for(int i=0;i<value.points.Length;i++)
            {
                float magnitude=value.points[i].sqrMagnitude;
                if(!float.IsFinite(magnitude)||Mathf.Abs(magnitude-1)>.005f)return false;
                if(i>0&&Vector3.Dot(value.points[i-1],value.points[i])<-.95f)return false;
            }
            return !value.closedPath||TryPolygon(value.points,out _);
        }

        public static bool CanClosePath(Vector3[] points)=>points!=null&&points.Length>=3&&points.Length<=MaxPoints&&TryPolygon(points,out _);

        private static Vector3 PolygonCenter(Vector3[] points)
        {
            var center=Vector3.zero;
            foreach(var point in points)center+=point;
            return center.normalized;
        }

        private static Vector3 ProjectionEast(Vector3 center)=>
            Vector3.Cross(Mathf.Abs(center.y)>.98f?Vector3.right:Vector3.up,center).normalized;

        private static Vector2 Project(Vector3 direction,Vector3 center,Vector3 east,Vector3 north)=>
            new Vector2(Vector3.Dot(direction,east),Vector3.Dot(direction,north))/Vector3.Dot(direction,center);

        // ★ 新增：在同一半球作球心投影，球面最短弧映为直线，凹多边形也按真实内外结算。
        private static bool TryPolygon(Vector3[] points,out Vector3 center)
        {
            center=PolygonCenter(points);
            var east=ProjectionEast(center);
            var north=Vector3.Cross(center,east);
            var flat=new Vector2[points.Length];
            for(int i=0;i<points.Length;i++)
            {
                if(Vector3.Dot(center,points[i])<=.035f)return false;
                for(int j=0;j<i;j++)
                    if((points[i]-points[j]).sqrMagnitude<.0000001f)return false;
                flat[i]=Project(points[i],center,east,north);
            }
            float area=0;
            for(int i=0;i<flat.Length;i++)
            {
                int ni=(i+1)%flat.Length;
                area+=Cross(flat[i],flat[ni]);
                for(int j=i+2;j<flat.Length;j++)
                {
                    int nj=(j+1)%flat.Length;
                    if(nj==i)continue;
                    var a=flat[ni]-flat[i];
                    var b=flat[nj]-flat[j];
                    var delta=flat[j]-flat[i];
                    float denominator=Cross(a,b);
                    if(Mathf.Abs(denominator)<.00000001f)
                    {
                        if(Mathf.Abs(Cross(delta,a))>.00000001f)continue;
                        float t0=Vector2.Dot(delta,a)/a.sqrMagnitude;
                        float t1=Vector2.Dot(flat[nj]-flat[i],a)/a.sqrMagnitude;
                        if(Mathf.Max(t0,t1)>=0&&Mathf.Min(t0,t1)<=1)return false;
                        continue;
                    }
                    float u=Cross(delta,b)/denominator,v=Cross(delta,a)/denominator;
                    if(u>=0&&u<=1&&v>=0&&v<=1)return false;
                }
            }
            return Mathf.Abs(area)>.0000001f;
        }

        private static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;

        internal static bool InPolygon(Vector3 center,Vector3[] vertices,Vector3 direction)
        {
            if(Vector3.Dot(center,direction)<=.035f)return false;
            var east=ProjectionEast(center);
            var north=Vector3.Cross(center,east);
            var sample=Project(direction,center,east,north);
            bool inside=false;
            var previous=Project(vertices[^1],center,east,north);
            foreach(var vertex in vertices)
            {
                var next=Project(vertex,center,east,north);
                if((next.y>sample.y)!=(previous.y>sample.y)&&
                    sample.x<(previous.x-next.x)*(sample.y-next.y)/(previous.y-next.y)+next.x)inside=!inside;
                previous=next;
            }
            return inside;
        }

        public static void Validate(WeatherDisaster[] entries)
        {
            if(entries==null)return;
            if(entries.Length>Capacity||Array.Exists(entries,entry=>!Valid(entry)))throw new InvalidDataException("气象灾害状态无效");
        }

        public static WeatherDisaster[] Capture()
        {
            if(ServiceLocator.TryGet<SimulationClock>(out var clock))Expire(clock.GameTime);
            return Active.ConvertAll(Clone).ToArray();
        }

        public static void Restore(WeatherDisaster[] entries,float time)
        {
            Validate(entries);
            Active.Clear();
            if(entries!=null)
                foreach(var entry in entries)
                    if(entry.endsAt>time)Active.Add(Clone(entry));
            Upload();
        }

        private static WeatherDisaster Clone(WeatherDisaster entry)
        {
            var copy=new WeatherDisaster
            {
                weather=entry.weather,shape=entry.shape,radius=entry.radius,durationDays=entry.durationDays,
                endsAt=entry.endsAt,points=(Vector3[])entry.points.Clone(),closedPath=entry.closedPath
            };
            if(!copy.closedPath)return copy;
            copy.projectionCenter=PolygonCenter(copy.points);
            float bound=1;
            foreach(var point in copy.points)bound=Mathf.Min(bound,Vector3.Dot(copy.projectionCenter,point));
            // ★ 适配：小于半球的球帽包含整条边和内部，多数像素可在计算多边形之前排除。
            copy.projectionBound=bound-.0001f;
            return copy;
        }

        // ★ 适配：只在放置、到期或读档时上传最多四个区域，避免按雨滴或地图格创建运行对象。
        private static void Upload()
        {
            if(!DedicatedServerMode.Enabled)
            {
                Shader.SetGlobalInt(RegionCount,Active.Count);
                if(Active.Count==0)return;
                for(int i=0;i<Active.Count;i++)
                {
                    var entry=Active[i];
                    Regions[i]=new Vector4(entry.closedPath?3:(int)entry.shape,
                        entry.closedPath?entry.projectionBound:Mathf.Cos(entry.radius),(int)entry.weather,entry.points.Length);
                    Centers[i]=entry.projectionCenter;
                    for(int p=0;p<entry.points.Length;p++)Points[i*MaxPoints+p]=entry.points[p];
                }
                Shader.SetGlobalVectorArray("_DisasterRegions",Regions);
                Shader.SetGlobalVectorArray("_DisasterPoints",Points);
                Shader.SetGlobalVectorArray("_DisasterCenters",Centers);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()=>Restore(null,0);
    }
}