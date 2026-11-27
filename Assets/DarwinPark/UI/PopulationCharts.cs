using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    public sealed class PopulationChartValue {public string Label;public int Count;public Color Color;}
    // ★ 新增：基因按实体去重；扇形图是携带人次构成，个体携带率单独列出，避免把多基因比例误当互斥分类。
    public static class PopulationDistributions
    {
        public static List<PopulationChartValue> Genes(string id,bool expressed)
            =>Genes(PopulationArchive.Find(id),PopulationArchive.Members(id),expressed);

        internal static List<PopulationChartValue> Genes(PopulationRecord record,IReadOnlyList<DarwinEntity> members,bool expressed)
        {
            var counts=new Dictionary<string,int>();
            if(members.Count>0)foreach(var entity in members)
            {
                var ids=expressed?entity.Genes.Evaluation.Genes.Where(g=>g.IsActive).Select(g=>g.Definition.Id):entity.Genes.Genome.Genes.Select(g=>g.DefinitionId);
                foreach(string gene in ids.Distinct()){counts.TryGetValue(gene,out int count);counts[gene]=count+1;}
            }
            else if(record!=null)foreach(var gene in record.genes)counts[gene.id]=expressed?gene.expressed:gene.carried;
            return counts.Where(p=>p.Value>0).OrderByDescending(p=>p.Value).ThenBy(p=>p.Key).Select(p=>new PopulationChartValue{Label=Genetics.GeneDatabase.Get(p.Key)?.DisplayName??p.Key,Count=p.Value,Color=ColonyAppearance.DefaultColorFor(p.Key)}).ToList();
        }
        public static List<PopulationChartValue> Ages(string id)
            =>Ages(PopulationArchive.Find(id),PopulationArchive.Members(id));

        internal static List<PopulationChartValue> Ages(PopulationRecord record,IReadOnlyList<DarwinEntity> members)
        {
            int infants,adults,elders;
            if(members.Count>0){infants=members.Count(e=>e.Genes.CurrentAge==AgeState.Infant);adults=members.Count(e=>e.Genes.CurrentAge==AgeState.Adult);elders=members.Count-infants-adults;}
            else{infants=record?.infants??0;adults=record?.adults??0;elders=record?.elders??0;}
            return new List<PopulationChartValue>{new PopulationChartValue{Label="幼年",Count=infants,Color=new Color(.3f,.85f,.6f)},new PopulationChartValue{Label="成年",Count=adults,Color=new Color(.3f,.65f,1)},new PopulationChartValue{Label="老年",Count=elders,Color=new Color(1,.65f,.3f)}};
        }
    }
    // ★ 新增：图表是游戏原生UI，按数据签名更新扇形贴图；关闭窗口后不继续生成图形。
    public sealed class PopulationCharts:IDisposable
    {
        private Texture2D _pie;private string _signature;
        private Texture2D _trend;
        private Color32[] _trendPixels;
        private const int TrendWidth=640,TrendHeight=150;
        private IReadOnlyList<PopulationSample> _samples;
        private int _trendStart=-1,_trendCount=-1,_trendMaximum;
        private PopulationSample _latest;
        internal static readonly Color[] TrendColors={new Color(.91f,.95f,.99f),new Color(.30f,.85f,.60f),new Color(.35f,.68f,1f),new Color(1f,.65f,.30f)};

        // ★ 新增：趋势使用现有档案，只有采样或视窗改变才更新贴图，重绘始终一次提交。
        public void DrawTrend(Rect area,IReadOnlyList<PopulationSample> samples,int start)
        {
            if(Event.current.type!=EventType.Repaint||samples.Count==0)return;
            var latest=samples[samples.Count-1];
            PrepareTrend(samples,start);
            var plot=new Rect(area.x+48,area.y+8,Mathf.Max(1,area.width-55),area.height-38);
            GUI.DrawTexture(plot,_trend);
            GUI.Label(new Rect(area.x,plot.y-7,46,22),_trendMaximum.ToString());
            GUI.Label(new Rect(area.x,plot.yMax-14,46,22),"0");
            GUI.Label(new Rect(plot.x,plot.yMax+4,plot.width,25),
                PopulationWorkbench.Day(samples[start].time)+" — "+PopulationWorkbench.Day(latest.time));
        }

        private void PrepareTrend(IReadOnlyList<PopulationSample> samples,int start)
        {
            var latest=samples[samples.Count-1];
            if(!ReferenceEquals(_samples,samples)||_trendCount!=samples.Count||_trendStart!=start||!ReferenceEquals(_latest,latest))
            {
                BuildTrend(samples,start);
                _samples=samples;_trendCount=samples.Count;_trendStart=start;_latest=latest;
            }
        }

        private void BuildTrend(IReadOnlyList<PopulationSample> samples,int start)
        {
            _trendPixels??=new Color32[TrendWidth*TrendHeight];
            Array.Fill(_trendPixels,new Color32(15,32,42,255));
            var grid=new Color32(35,59,73,255);
            for(int i=0;i<=3;i++)Line(0,i*(TrendHeight-1)/3,TrendWidth-1,i*(TrendHeight-1)/3,grid);
            _trendMaximum=1;
            for(int i=start;i<samples.Count;i++)_trendMaximum=Mathf.Max(_trendMaximum,samples[i].members);
            float first=samples[start].time,span=samples[samples.Count-1].time-first;
            for(int series=3;series>=0;series--)
            {
                int oldX=0,oldY=0;
                for(int i=start;i<samples.Count;i++)
                {
                    var point=samples[i];
                    int x=span>0?Mathf.RoundToInt((point.time-first)/span*(TrendWidth-5))+2:TrendWidth/2;
                    int value=series switch {1=>point.infants,2=>point.adults,3=>point.elders,_=>point.members};
                    int y=Mathf.RoundToInt(value/(float)_trendMaximum*(TrendHeight-5))+2;
                    var color=(Color32)TrendColors[series];
                    if(i>start)Line(oldX,oldY,x,y,color);
                    if(i>start&&series==0)Line(oldX,oldY+1,x,y+1,color);
                    if(i==samples.Count-1)
                        for(int dy=-1;dy<=1;dy++)Line(x-1,y+dy,x+1,y+dy,color);
                    oldX=x;oldY=y;
                }
            }
            if(_trend==null)_trend=new Texture2D(TrendWidth,TrendHeight,TextureFormat.RGBA32,false){name="种群发展趋势",filterMode=FilterMode.Bilinear};
            _trend.SetPixels32(_trendPixels);_trend.Apply(false);
        }

        private void Line(int x,int y,int endX,int endY,Color32 color)
        {
            int dx=Math.Abs(endX-x),dy=-Math.Abs(endY-y),error=dx+dy;
            int sx=x<endX?1:-1,sy=y<endY?1:-1;
            while(true)
            {
                _trendPixels[y*TrendWidth+x]=color;
                if(x==endX&&y==endY)return;
                int change=2*error;
                if(change>=dy){error+=dy;x+=sx;}
                if(change<=dx){error+=dx;y+=sy;}
            }
        }
        public void Draw(Rect area,IReadOnlyList<PopulationChartValue> values,bool pie,float labelWidth=140)
        {
            if(values.Sum(v=>v.Count)==0){GUI.Label(area,"暂无可统计数据");return;}
            if(pie)
            {
                string signature=string.Join("|",values.Select(v=>v.Label+":"+v.Count+":"+v.Color));
                if(_pie==null||_signature!=signature){BuildPie(values);_signature=signature;}
                float side=Mathf.Min(area.width,area.height);GUI.DrawTexture(new Rect(area.x+(area.width-side)/2,area.y,side,side),_pie,ScaleMode.ScaleToFit,true);return;
            }
            // ★ 适配：发展历史改用年月日后需更宽的标签区域，避免日期覆盖柱形。
            labelWidth=Mathf.Min(labelWidth,Mathf.Max(0,area.width-100));
            float maximum=Mathf.Max(1,values.Max(v=>v.Count)),row=Mathf.Max(22,Mathf.Min(32,area.height/values.Count));
            for(int i=0;i<values.Count;i++)
            {
                var value=values[i];float y=area.y+i*row;GUI.Label(new Rect(area.x,y,labelWidth,row),value.Label);
                var old=GUI.color;GUI.color=value.Color;GUI.DrawTexture(new Rect(area.x+labelWidth+5,y+5,Mathf.Max(1,(area.width-labelWidth-65)*value.Count/maximum),row-10),Texture2D.whiteTexture);GUI.color=old;
                GUI.Label(new Rect(area.xMax-54,y,54,row),value.Count.ToString());
            }
        }
        private void BuildPie(IReadOnlyList<PopulationChartValue> values)
        {
            const int size=256;var pixels=new Color[size*size];float sum=values.Sum(v=>v.Count);var cumulative=new List<float>();float total=0;
            foreach(var value in values){total+=value.Count/sum;cumulative.Add(total);}
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
            {
                Vector2 p=new Vector2(x+.5f-size*.5f,y+.5f-size*.5f);float distance=p.magnitude;if(distance>size*.5f)continue;
                float angle=Mathf.Repeat(Mathf.Atan2(p.y,p.x)/(2*Mathf.PI)+.25f,1);int slice=0;while(slice<cumulative.Count-1&&angle>cumulative[slice])slice++;
                var color=values[slice].Color;color.a=Mathf.Clamp01(size*.5f-distance);pixels[y*size+x]=color;
            }
            if(_pie==null)_pie=new Texture2D(size,size,TextureFormat.RGBA32,false){name="种群分布图",filterMode=FilterMode.Bilinear};_pie.SetPixels(pixels);_pie.Apply();
        }
        public void Dispose(){if(_pie!=null)UnityEngine.Object.Destroy(_pie);if(_trend!=null)UnityEngine.Object.Destroy(_trend);_pie=null;_trend=null;_samples=null;_latest=null;}
    }
}
