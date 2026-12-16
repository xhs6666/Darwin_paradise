using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    // ★ 新增：编辑布局与运行关系一起保存；默认写入游戏目录 mods/Default，不覆盖内置资源。
    [Serializable] public class GeneTreeNode { public string id; public Vector2 position; public bool error; }
    [Serializable] public class GeneTreeEdge { public string from, to, kind="evolution"; public float value=100; }
    [Serializable] public class GeneTreeDocument
    {
        public int version=1;
        public int contentEpoch=2;
        // ★ 适配：记录营养分支迁移，既补齐旧树，也保留迁移后用户主动编辑的连线。
        public int nutritionVersion;
        // ★ 适配：孤雌生殖分支增量迁移一次，之后尊重用户自己的树编辑。
        public int parthenogenesisVersion;
        // ★ 适配：多胎分支只迁移一次，后续尊重用户编辑。
        public int multipleBirthVersion;
        public int observationVersion;
        public List<GeneTreeNode> nodes=new List<GeneTreeNode>();
        public List<GeneTreeEdge> edges=new List<GeneTreeEdge>();
    }
    public static class GeneTreeStorage
    {
        // ★ 新增：新内容使用独立模组目录，旧文件原样保留但不加载、不自动改写。
        public static string Folder => Path.Combine(DarwinPark.Core.GamePaths.Mods,"BodyPartsV2");
        public static string GenesFolder => Path.Combine(Folder,"Genes");
        public const float MaximumNodeCoordinate=100000;
        public static GeneTreeDocument Active {get;private set;} = new GeneTreeDocument();
        public static Dictionary<string,string> ReadCatalog(string directory=null)
        {
            var result=new Dictionary<string,string>();
            if(string.IsNullOrWhiteSpace(directory))
            {
                foreach(var asset in Resources.LoadAll<TextAsset>("Genes")) Add(result,asset.text,asset.name);
                directory=GenesFolder;
            }
            if(Directory.Exists(directory)) foreach(var file in Directory.GetFiles(directory,"*.json",SearchOption.AllDirectories))
                Add(result,File.ReadAllText(file),Path.GetFileNameWithoutExtension(file));
            else if(directory!=GenesFolder) throw new IOException("文件夹不存在："+directory);
            NutritionEvolutionUpgrade.RestoreNutritionStates(result);
            return result;
        }
        private static void Add(Dictionary<string,string> map,string text,string name)
        {
            // ★ 适配：旧 mods 补状态标签及已知默认生态矩阵；显式空标签、自定义抑制和属性曲线仍保留。
            var def=JsonUtility.FromJson<GeneDefinitionJson>(text);
            MorphologyRegistry.ValidateGene(def);
            if(def==null || def.id!=name || !System.Text.RegularExpressions.Regex.IsMatch(def.id??"","^[A-Za-z0-9_-]+$"))
                throw new InvalidDataException("文件名与基因 id 必须一致："+name);
            if(!Enum.TryParse<GeneCategory>(def.category,true,out _)) throw new InvalidDataException("无效 category："+name);
            if(def.attributeCurves==null||def.states==null||def.suppressionRules==null||def.attributeLinkages==null)throw new InvalidDataException("基因列表字段不能为 null："+name);
            foreach(var curve in def.attributeCurves)if(float.IsNaN(curve.minValue)||float.IsNaN(curve.maxValue)||float.IsInfinity(curve.minValue)||float.IsInfinity(curve.maxValue))throw new InvalidDataException("基因数值必须有限："+name);
            GeneEntityStateTags.Validate(def,EntityStateRegistry.Current);
            map[def.id]=text;
        }
        public static GeneTreeDocument Load() => Active=LoadFrom(Folder);
        public static GeneTreeDocument LoadFrom(string folder)
        {
            string file=Path.Combine(folder,"tree.json");
            // ★ 适配：未创建自定义树时显示并使用内置演化树；已有存档/自定义树保持原快照。
            if(!File.Exists(file))
            {
                if(Path.GetFullPath(folder)!=Path.GetFullPath(Folder))return new GeneTreeDocument();
                var builtin=Resources.Load<TextAsset>("Genetics/default_tree");
                if(builtin==null){Debug.LogWarning("[GeneTree] 缺少 Genetics/default_tree");return new GeneTreeDocument();}
                return JsonUtility.FromJson<GeneTreeDocument>(builtin.text);
            }
            string raw=File.ReadAllText(file);if(!raw.Contains("\"contentEpoch\""))throw new InvalidDataException("不支持旧版本基因树，原文件保留");return JsonUtility.FromJson<GeneTreeDocument>(raw) ?? throw new InvalidDataException("基因树为空");
        }
        public static void Validate(GeneTreeDocument doc,Dictionary<string,string> catalog)
        {
            // ★ 适配：已知旧默认关系先迁移再校验，避免新出错限制让已保存世界无法打开。
            // ★ 新增：按用户要求直接拒绝旧内容，不执行旧树或旧定义迁移。
            if(doc?.contentEpoch!=2)throw new InvalidDataException("基因树内容版本不兼容，需要BodyPartsV2配置");
            if(doc==null || doc.nodes==null || doc.edges==null) throw new InvalidDataException("无效基因树");
            foreach(var entry in catalog)
            {
                var gene=JsonUtility.FromJson<GeneDefinitionJson>(entry.Value);MorphologyRegistry.ValidateGene(gene);
                // ★ 修复（防Bug回归）：组合条件也必须指向已注册基因，拼错ID不能悄悄令形体规则永久失效。
                var references=gene.requiresGenes.Concat(gene.partBindings.SelectMany(b=>new[]{b.requireGene,b.forbidGene})).Concat(gene.partModifiers.SelectMany(m=>new[]{m.requireGene,m.forbidGene}));
                if(gene.id!=entry.Key||references.Any(id=>!string.IsNullOrEmpty(id)&&!catalog.ContainsKey(id)))throw new InvalidDataException("基因ID或组合引用无效："+entry.Key);
            }
            var ids=new HashSet<string>();
            foreach(var n in doc.nodes)
            {
                if(n==null||string.IsNullOrWhiteSpace(n.id)||!catalog.ContainsKey(n.id)||!ids.Add(n.id))
                    throw new InvalidDataException("缺失或重复节点："+n?.id);
                if(!float.IsFinite(n.position.x)||!float.IsFinite(n.position.y)||
                    Mathf.Abs(n.position.x)>MaximumNodeCoordinate||Mathf.Abs(n.position.y)>MaximumNodeCoordinate)
                    throw new InvalidDataException("节点坐标超出画布范围："+n.id);
            }
            foreach(var e in doc.edges)
            {
                if(e==null||!ids.Contains(e.from)||!ids.Contains(e.to)||e.from==e.to) throw new InvalidDataException("连线端点无效");
                if(!new[]{"evolution","error","suppress","promote"}.Contains(e.kind)||float.IsNaN(e.value)||float.IsInfinity(e.value)||e.value<0) throw new InvalidDataException("关系类型或数值无效");
                if((e.kind=="evolution"||e.kind=="error")&&!GeneEvolutionRules.Allows(e.from,e.to,e.kind,float.NaN))throw new InvalidDataException("受限演化路径无效："+e.from+" → "+e.to);
            }
            // ★ 修复（防Bug回归）：拓扑校验避免深层进化链耗尽调用栈。
            var incoming=ids.ToDictionary(id=>id,_=>0);
            var outgoing=doc.edges.Where(edge=>edge.kind=="evolution").ToLookup(edge=>edge.from);
            foreach(var edge in outgoing.SelectMany(group=>group))incoming[edge.to]++;
            var pending=new Queue<string>(ids.Where(id=>incoming[id]==0));
            int visited=0;
            while(pending.Count>0)
            {
                string id=pending.Dequeue();
                visited++;
                foreach(var edge in outgoing[id])if(--incoming[edge.to]==0)pending.Enqueue(edge.to);
            }
            if(visited!=ids.Count)throw new InvalidDataException("进化关系不能成环");
        }
        public static void Save(GeneTreeDocument doc,Dictionary<string,string> catalog)
        {
            SaveTo(Folder,doc,catalog); Active=doc;
        }
        public static void SaveTo(string folder,GeneTreeDocument doc,Dictionary<string,string> catalog)
        {
            Validate(doc,catalog);
            // 先校验整批配置，失败时不写盘；临时文件替换避免单文件写到一半。
            foreach(var item in catalog) Add(new Dictionary<string,string>(),item.Value,item.Key);
            string genes=Path.Combine(folder,"Genes");
            Directory.CreateDirectory(genes);
            foreach(var item in catalog) Write(Path.Combine(genes,item.Key+".json"),item.Value);
            Write(Path.Combine(folder,"tree.json"),JsonUtility.ToJson(doc,true));
            // ★ 适配：基因标签与其引用的状态注册表一起导出，避免换机器后标签失联。
            Write(Path.Combine(folder,"entity_states.json"),EntityStateRegistry.CurrentJson);
        }
        private static void Write(string path,string text)
        { File.WriteAllText(path+".tmp",text,new System.Text.UTF8Encoding(false)); if(File.Exists(path))File.Delete(path);File.Move(path+".tmp",path); }
        public static IEnumerable<TextAsset> RuntimeAssets()
        {
            Dictionary<string,string> catalog;
            try { if(GeneRuntimeProfile.Catalog!=null){catalog=GeneRuntimeProfile.Catalog;Active=GeneRuntimeProfile.Tree;NutritionEvolutionUpgrade.RestoreNutritionStates(catalog);}else{catalog=ReadCatalog();Load();}Validate(Active,catalog); }
            catch(Exception ex){throw new InvalidDataException("新内容配置加载失败，未使用旧版本兜底："+ex.Message,ex); }
            return catalog.Select(k=>new TextAsset(k.Value){name=k.Key}).ToArray();
        }
        public static void ApplyInfluences(GeneDefinition definition)
        {
            foreach(var edge in Active.edges.Where(e=>e.from==definition.Id&&(e.kind=="suppress"||e.kind=="promote")))
            {
                float coefficient=(edge.kind=="promote"?-1:1)*edge.value;
                // ★ 适配：若 JSON 与基因树同有对同一目标的抑制/促进边，以基因树配置覆盖而不重复累加。
                int existing=definition.SuppressionRules.FindIndex(r=>r.TargetGeneId==edge.to);
                if(existing>=0)definition.SuppressionRules[existing]=new GeneSuppressionRule{TargetGeneId=edge.to,Coefficient=coefficient};
                else definition.SuppressionRules.Add(new GeneSuppressionRule{TargetGeneId=edge.to,Coefficient=coefficient});
            }
        }
        // ★ 适配：按基因优先级决定冲突时的变异顺序。
        public static string Successor(string id,string kind,float sourceValue=float.NaN,Genome genome=null)
            => PriorityMutationResolver.SelectByPriority(Active.edges, id, kind, sourceValue, genome);

        // ★ 新增：多线程确定性后继边采样重载，不调用 UnityEngine.Random 且消除数组/LINQ 分配。
        // ★ 适配：按基因优先级决定冲突时的变异顺序。
        public static string Successor(string id, string kind, ref DeterministicRng rng, float sourceValue = float.NaN, Genome genome = null)
            => PriorityMutationResolver.SelectByPriority(Active.edges, id, kind, sourceValue, genome, ref rng);

        // ★ 适配：复制变异出更多基因时，同时按优先级判定共同下级出错分支与正常进化分支。
        public static string DuplicateSuccessor(string id, float sourceValue = float.NaN, Genome genome = null)
            => PriorityMutationResolver.SelectDuplicateTarget(Active.edges, id, sourceValue, genome);

        public static string DuplicateSuccessor(string id, ref DeterministicRng rng, float sourceValue = float.NaN, Genome genome = null)
            => PriorityMutationResolver.SelectDuplicateTarget(Active.edges, id, sourceValue, genome, ref rng);
    }
}
