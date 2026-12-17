using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    [Serializable] public sealed class PopulationSample {public float time;public int members,infants,adults,elders;}
    [Serializable] public sealed class PopulationEvent {public float time;public string text;}
    [Serializable] public sealed class PopulationGeneCount {public string id;public int carried,expressed;}
    [Serializable] public sealed class PopulationRecord
    {
        // ★ 新增：实体配色默认独立；旧存档缺少该字段时维持原本外观。
        public string id,name,givenName,mode,parentId,color;public bool originKnown,visible=true,syncEntityColor,favorite,hasExtinctionTime;
        // ★ 新增：-1表示沿用外部全局默认值，旧档不因缺少字段而变成完全透明。
        public float rangeOpacity=-1;
        public float firstSeen,lastSeen,extinctionTime;public int current,peak,lastLiving,increases,decreases;
        public float ExtinctionTime=>hasExtinctionTime?extinctionTime:lastSeen;
        public int infants,adults,elders;
        public List<PopulationSample> samples=new List<PopulationSample>();
        public List<PopulationEvent> events=new List<PopulationEvent>();
        public List<PopulationGeneCount> genes=new List<PopulationGeneCount>();
    }
    [Serializable] public sealed class PopulationNameTable
    {
        public string[] names,extensions;
        private static PopulationNameTable _current;
        public static IReadOnlyList<string> Names=>Current.names;
        internal static PopulationNameTable Current
        {
            get
            {
                if(_current!=null)return _current;
                var asset=Resources.Load<TextAsset>("Names/population_names");
                var table=asset==null?null:JsonUtility.FromJson<PopulationNameTable>(asset.text);
                if(!Valid(table?.names)||!Valid(table.extensions)||table.extensions.Length<2)
                    throw new InvalidDataException("缺少种群名表或名称无效：Names/population_names");
                return _current=table;
            }
        }

        private static bool Valid(string[] words)=>words!=null&&words.Length>0&&
            words.All(word=>!string.IsNullOrWhiteSpace(word)&&word.Trim()==word&&!word.Contains('·')&&!word.Any(char.IsDigit))&&
            words.Distinct(StringComparer.Ordinal).Count()==words.Length;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()=>_current=null;
    }
    [Serializable] public sealed class PopulationArchiveState {public int version=1;public List<PopulationRecord> groups=new List<PopulationRecord>();}
    [Serializable] public sealed class PopulationArchiveSettings
    {
        public float refreshSeconds=.5f,sampleGameSeconds=10;public int maximumSamples=512,maximumEvents=256;
        private static PopulationArchiveSettings _current;
        public static PopulationArchiveSettings Current
        {
            get
            {
                if(_current!=null)return _current;var asset=Resources.Load<TextAsset>("Entities/population_archive");if(asset==null)throw new InvalidDataException("缺少 Entities/population_archive");
                var value=JsonUtility.FromJson<PopulationArchiveSettings>(asset.text);
                if(value==null||!float.IsFinite(value.refreshSeconds)||value.refreshSeconds<=0||!float.IsFinite(value.sampleGameSeconds)||value.sampleGameSeconds<=0||value.maximumSamples<4||value.maximumEvents<4)throw new InvalidDataException("种群历史记录配置无效");return _current=value;
            }
        }
    }
    // ★ 新增：档案独立于存活实体；灭绝后保留历史，旧档从首次观察建档，不编造之前的出生或谱系。
    public static class PopulationArchive
    {
        private static readonly Dictionary<string,PopulationRecord> Records=new Dictionary<string,PopulationRecord>();
        private static readonly HashSet<string> UsedNames=new(StringComparer.Ordinal);
        public static long Revision {get;private set;}
        public static long DisplayRevision {get;private set;}
        public static IEnumerable<PopulationRecord> All=>Records.Values;
        public static float Now=>ServiceLocator.TryGet<SimulationClock>(out var clock)?clock.GameTime:0;
        public static PopulationRecord Find(string id)=>id!=null&&Records.TryGetValue(id,out var record)?record:null;
        public static PopulationRecord Register(string id,string mode,bool known=false)
        {
            if(string.IsNullOrEmpty(id))return null;if(Records.TryGetValue(id,out var record))return record;
            var givenName=AllocateName(id);
            record=new PopulationRecord{id=id,mode=mode??"",givenName=givenName,name=givenName,firstSeen=Now,lastSeen=Now,originKnown=known};Records.Add(id,record);
            Event(record,known?"种群成立":"首次观察；此前历史未记录");Revision++;return record;
        }

        // ★ 新增：用档案标识选名，避免名称抽取改变模拟随机序列；同世界先用完不重名的词条。
        private static string AllocateName(string id)
        {
            var names=PopulationNameTable.Names;
            uint hash=2166136261;
            foreach(char value in id)hash=unchecked((hash^value)*16777619);
            int start=(int)(hash%(uint)names.Count);
            for(int i=0;i<names.Count;i++)
            {
                string candidate=names[(start+i)%names.Count];
                if(UsedNames.Add(candidate))return candidate;
            }
            // ★ 修复（防Bug回归）：词条用完后用扩展字组成新单名，避免把编号显示成种群名的一部分。
            var extensions=PopulationNameTable.Current.extensions;
            for(int extension=0;;extension++)
            {
                string ending=extensions[extension%extensions.Length];
                for(int part=extension/extensions.Length;part>0;part=(part-1)/extensions.Length)
                    ending=extensions[(part-1)%extensions.Length]+ending;
                for(int i=0;i<names.Count;i++)
                {
                    string candidate=names[(start+i)%names.Count]+ending;
                    if(UsedNames.Add(candidate))return candidate;
                }
            }
        }

        private static bool IsLegacyNumberedName(string name)
        {
            if(string.IsNullOrEmpty(name)||!char.IsDigit(name[name.Length-1]))return false;
            int end=name.Length-1;
            while(end>0&&char.IsDigit(name[end-1]))end--;
            return PopulationNameTable.Names.Contains(name.Substring(0,end));
        }
        private static void Event(PopulationRecord record,string text)
        {
            record.events.Add(new PopulationEvent{time=Now,text=text});while(record.events.Count>PopulationArchiveSettings.Current.maximumEvents)record.events.RemoveAt(0);
        }
        public static void RecordFounding(string parent,string child,string mode,string reason="繁殖个体离群建立新种群")
        {
            if(WorldAuthority.IsReplica||string.IsNullOrEmpty(parent)||string.IsNullOrEmpty(child)||parent==child)return;
            var source=Register(parent,mode);var result=Register(child,mode,true);
            if(!string.IsNullOrEmpty(result.parentId))return;result.parentId=parent;result.originKnown=true;
            result.name=result.givenName+"·"+source.givenName;
            Event(source,reason+"："+result.name);Event(result,"由种群「"+source.name+"」衍生建立");Revision++;
        }
        public static List<DarwinEntity> Members(string id)=>EntityRegistry.All.Where(EcologyQueries.Alive).Where(e=>DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(e) is PopulationBehavior p&&p.Active&&p.GroupId==id).ToList();
        private static readonly Dictionary<string,List<PopulationBehavior>> ObserveGroups=new(32,StringComparer.Ordinal);
        private static readonly Stack<List<PopulationBehavior>> ObserveListPool=new();
        private static readonly HashSet<string> ObserveActiveGenes=new(StringComparer.Ordinal);
        private static readonly HashSet<string> ObserveCarriedGenes=new(StringComparer.Ordinal);
        private static readonly Dictionary<string,PopulationGeneCount> ObserveGeneCounts=new(32,StringComparer.Ordinal);

        public static void Observe()
        {
            // ★ 新增：全局档案聚合单列采样，避免归入调用它的UI或存档自身开销。
            using var measured=PerformanceTimings.Measure(PerformanceTimings.Area.PopulationArchive);
            if(WorldAuthority.IsReplica||WorldRuntimeGate.Loading)return;
            // ★ 优化：仅遍历 PopulationBehavior.RegisteredMembers（跳过 1000+ 无种群植物）并复用分组列表池，消除每 0.5s 全图 LINQ ToLookup 分配。
            foreach(var list in ObserveGroups.Values){list.Clear();ObserveListPool.Push(list);}
            ObserveGroups.Clear();
            var members=PopulationBehavior.RegisteredMembers;
            for(int i=0;i<members.Count;i++)
            {
                var p=members[i];
                if(p==null||!p.Active||string.IsNullOrEmpty(p.GroupId))continue;
                if(!ObserveGroups.TryGetValue(p.GroupId,out var list))
                {
                    list=ObserveListPool.Count>0?ObserveListPool.Pop():new List<PopulationBehavior>(8);
                    ObserveGroups.Add(p.GroupId,list);
                }
                list.Add(p);
            }
            float now=Now;
            float interval=PopulationArchiveSettings.Current.sampleGameSeconds;
            foreach(var kv in ObserveGroups)
            {
                var group=kv.Value;
                if(group.Count==0)continue;
                var first=group[0];
                var record=Register(kv.Key,first.Mode);
                for(int i=0;i<group.Count;i++)group[i].ApplyPopulationName(record);
                int count=group.Count;bool changed=count!=record.current;
                if(changed){int delta=count-record.current;if(record.samples.Count>0){record.increases+=Mathf.Max(0,delta);record.decreases+=Mathf.Max(0,-delta);Event(record,"成员数 "+record.current+" → "+count+"（含出生、死亡及迁移）");}record.current=count;Revision++;}
                record.lastSeen=now;record.peak=Mathf.Max(record.peak,count);record.mode=first.Mode;record.hasExtinctionTime=false;
                if(changed||record.samples.Count==0||now-record.samples[record.samples.Count-1].time>=interval)
                {
                    record.infants=record.adults=0;record.lastLiving=count;
                    ObserveGeneCounts.Clear();
                    for(int i=0;i<group.Count;i++)
                    {
                        var genes=group[i].Genes;
                        if(genes.CurrentAge==AgeState.Infant)record.infants++;
                        else if(genes.CurrentAge==AgeState.Adult)record.adults++;
                        ObserveActiveGenes.Clear();ObserveCarriedGenes.Clear();
                        var evalGenes=genes.Evaluation.Genes;
                        for(int g=0;g<evalGenes.Count;g++)if(evalGenes[g].IsActive)ObserveActiveGenes.Add(evalGenes[g].Definition.Id);
                        var genomeGenes=genes.Genome.Genes;
                        for(int g=0;g<genomeGenes.Count;g++)
                        {
                            string id=genomeGenes[g].DefinitionId;
                            if(!ObserveCarriedGenes.Add(id))continue;
                            if(!ObserveGeneCounts.TryGetValue(id,out var value))ObserveGeneCounts[id]=value=new PopulationGeneCount{id=id};
                            value.carried++;if(ObserveActiveGenes.Contains(id))value.expressed++;
                        }
                    }
                    record.elders=count-record.infants-record.adults;
                    record.genes.Clear();
                    foreach(var gc in ObserveGeneCounts.Values)record.genes.Add(gc);
                    record.genes.Sort((a,b)=>string.CompareOrdinal(a.id,b.id));
                    Sample(record,count);Revision++;
                }
            }
            foreach(var record in Records.Values)
            {
                if(record.current<=0||ObserveGroups.ContainsKey(record.id))continue;
                record.decreases+=record.current;record.current=0;record.hasExtinctionTime=true;record.extinctionTime=now;
                Event(record,"种群灭绝或全部成员离开");Sample(record,0);Revision++;
            }
        }
        private static void Sample(PopulationRecord record,int count)
        {
            record.samples.Add(new PopulationSample{time=Now,members=count,infants=count==0?0:record.infants,adults=count==0?0:record.adults,elders=count==0?0:record.elders});
            if(record.samples.Count>PopulationArchiveSettings.Current.maximumSamples)
            {
                // ★ 适配：保留首尾并压缩中间采样，长期世界不会无限增长；时间跨度不因容量限制消失。
                var compact=new List<PopulationSample>{record.samples[0]};for(int i=2;i<record.samples.Count-1;i+=2)compact.Add(record.samples[i]);compact.Add(record.samples[record.samples.Count-1]);record.samples=compact;
            }
        }
        public static bool SetDisplay(string id,string color,bool visible,bool? syncEntityColor=null,float? rangeOpacity=null)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||Find(id) is not PopulationRecord record||!ColorUtility.TryParseHtmlString(color,out var parsed)||rangeOpacity.HasValue&&(!float.IsFinite(rangeOpacity.Value)||rangeOpacity<0||rangeOpacity>1))return false;
            record.color="#"+ColorUtility.ToHtmlStringRGB(parsed);record.visible=visible;if(syncEntityColor.HasValue)record.syncEntityColor=syncEntityColor.Value;if(rangeOpacity.HasValue)record.rangeOpacity=rangeOpacity.Value;Revision++;DisplayRevision++;return true;
        }
        public static float OpacityFor(string id)=>Find(id) is PopulationRecord record&&record.rangeOpacity>=0?record.rangeOpacity:GameplayTuning.Current.populationFillOpacity;
        public static bool TryColor(string id,out Color color){color=default;return Find(id) is PopulationRecord record&&!string.IsNullOrEmpty(record.color)&&ColorUtility.TryParseHtmlString(record.color,out color);}
        public static bool IsVisible(string id)=>Find(id)?.visible??true;
        public static bool SetFavorite(string id,bool favorite)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||Find(id) is not PopulationRecord record)return false;
            if(record.favorite!=favorite){record.favorite=favorite;Revision++;}
            return true;
        }
        public static IOrderedEnumerable<PopulationRecord> Ordered(IEnumerable<PopulationRecord> records)=>
            records.OrderByDescending(record=>record.current>0).ThenByDescending(record=>record.favorite)
                .ThenByDescending(record=>record.current>0?record.current:record.ExtinctionTime)
                .ThenBy(record=>record.firstSeen).ThenBy(record=>record.id,StringComparer.Ordinal);
        public static PopulationArchiveState Capture(){if(WorldRuntimeGate.Ready&&!WorldAuthority.IsReplica)Observe();return JsonUtility.FromJson<PopulationArchiveState>(JsonUtility.ToJson(new PopulationArchiveState{groups=Records.Values.OrderBy(r=>r.id).ToList()}));}
        public static void Validate(PopulationArchiveState state)
        {
            if(state==null)return;if(state.version!=1||state.groups==null)throw new InvalidDataException("种群档案版本无效");var ids=new HashSet<string>();
            foreach(var r in state.groups)
            {
                if(r!=null&&(!string.IsNullOrEmpty(r.givenName)&&(string.IsNullOrWhiteSpace(r.givenName)||r.givenName.Contains('·'))||
                    r.hasExtinctionTime&&(!float.IsFinite(r.extinctionTime)||r.extinctionTime<r.lastSeen||r.current!=0)))
                    throw new InvalidDataException("种群名称或灭绝时间无效");
                if(r!=null&&(!float.IsFinite(r.rangeOpacity)||r.rangeOpacity!= -1&&(r.rangeOpacity<0||r.rangeOpacity>1)))throw new InvalidDataException("种群范围不透明度无效");
                if(r==null||!Guid.TryParseExact(r.id,"N",out _)||!ids.Add(r.id)||string.IsNullOrWhiteSpace(r.name)||r.current<0||r.lastLiving<0||r.peak<r.current||!float.IsFinite(r.firstSeen)||r.firstSeen<0||!float.IsFinite(r.lastSeen)||r.lastSeen<r.firstSeen||r.samples==null||r.events==null||r.genes==null||!string.IsNullOrEmpty(r.color)&&!ColorUtility.TryParseHtmlString(r.color,out _))throw new InvalidDataException("种群档案内容无效");
                float last=-1;foreach(var s in r.samples){if(s==null||!float.IsFinite(s.time)||s.time<last||s.time<0||s.members<0||s.infants<0||s.adults<0||s.elders<0||s.infants+s.adults+s.elders!=s.members)throw new InvalidDataException("种群历史采样无效");last=s.time;}
                if(r.events.Any(e=>e==null||!float.IsFinite(e.time)||e.time<0||string.IsNullOrWhiteSpace(e.text))||r.genes.Any(g=>g==null||string.IsNullOrWhiteSpace(g.id)||g.carried<0||g.expressed<0||g.expressed>g.carried||g.carried>r.lastLiving))throw new InvalidDataException("种群事件或基因计数无效");
            }
            var byId=state.groups.ToDictionary(r=>r.id);foreach(var record in state.groups){var path=new HashSet<string>{record.id};var current=record;while(!string.IsNullOrEmpty(current.parentId)){if(!path.Add(current.parentId)||!byId.TryGetValue(current.parentId,out current))throw new InvalidDataException("种群谱系有循环或缺失来源");}}
        }
        public static void Restore(PopulationArchiveState state)
        {
            Validate(state);Records.Clear();UsedNames.Clear();
            if(state!=null)
            {
                var saved=JsonUtility.FromJson<PopulationArchiveState>(JsonUtility.ToJson(state)).groups;
                foreach(var record in saved)
                {
                    Records.Add(record.id,record);
                    // ★ 适配：房主读档时纠正旧的自动编号，联机副本沿用房主发来的显示名。
                    if(!WorldAuthority.IsReplica&&IsLegacyNumberedName(record.givenName))record.givenName=null;
                    if(!string.IsNullOrEmpty(record.givenName))UsedNames.Add(record.givenName);
                }
                // ★ 适配：旧档按已知标识补名。先分配本名，再拼直属来源，保留档案历史和 ID。
                foreach(var record in saved.OrderBy(item=>item.id,StringComparer.Ordinal))
                    if(string.IsNullOrEmpty(record.givenName))record.givenName=AllocateName(record.id);
                foreach(var record in saved)
                {
                    var parent=Find(record.parentId);
                    record.name=parent==null?record.givenName:record.givenName+"·"+parent.givenName;
                    if(record.current==0&&!record.hasExtinctionTime&&record.samples.LastOrDefault() is PopulationSample last&&last.members==0)
                    {record.hasExtinctionTime=true;record.extinctionTime=Mathf.Max(last.time,record.lastSeen);}
                }
            }
            Revision++;DisplayRevision++;
        }
        public static void Clear(){Records.Clear();UsedNames.Clear();Revision++;DisplayRevision++;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset()=>Clear();
    }
    // ★ 新增：记录不依赖第二页或详情窗口是否打开，暂停不生成重复历史点。
    public sealed class PopulationArchiveObserver:MonoBehaviour
    {
        private float _next;
        public static void Ensure(){if(UnityEngine.Object.FindFirstObjectByType<PopulationArchiveObserver>()==null)new GameObject("种群档案记录").AddComponent<PopulationArchiveObserver>();}
        private void Update(){if(!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||Time.unscaledTime<_next)return;_next=Time.unscaledTime+PopulationArchiveSettings.Current.refreshSeconds;PopulationArchive.Observe();}
    }
}
