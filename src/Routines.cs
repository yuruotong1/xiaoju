using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using E=WorkMemory.Evidence;

internal sealed class Preferences {
    public string General="";
    public Dictionary<string,string> Accepted=new Dictionary<string,string>();
    public List<string> Muted=new List<string>();
    static string FileName(string root){return Path.Combine(root,"工作记忆","工作偏好.json");}
    public static Preferences Read(string root) {
        string name=FileName(root);
        if(!File.Exists(name))return new Preferences();
        return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(name, System.Text.Encoding.UTF8));
    }
    public void Write(string root){
        string name=FileName(root);
        Directory.CreateDirectory(Path.GetDirectoryName(name));
        string tmp=name+"."+Guid.NewGuid().ToString("N")+".partial";
        try {
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this),System.Text.Encoding.UTF8);
            if(File.Exists(name)) File.Replace(tmp,name,null);else File.Move(tmp,name);
        }finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
    public string For(string id){string val;return Accepted.TryGetValue(id??"",out val)?val:"";}
    public string Instructions(string key){return (General+"\n"+For(key)).Trim();}
}

internal sealed class Routine {
    public string Key,Name,Match,Signal,Focus;
    public List<List<E>> Visits=new List<List<E>>();
    public int Days {get{return Visits.Select(v=>v[0].Time.Date).Distinct().Count();}}
    public bool Recurring {get{return Days>=2 || Visits.Count>=3;}}
    public DateTime Last {get{return Visits.Count==0?DateTime.MinValue:Visits.Last().Last().Time;}}
    public string CountLabel {get{return Visits.Count==0?"已保存的偏好":Days+" 天 · "+Visits.Count+" 次独立记录";}}
    public string[] Choices;
    static readonly Dictionary<string,string> Recipes=new Dictionary<string,string>{
        {"复用上次结构","沿用最近一份同类成果的栏目和顺序。只列本次新增、变更和待核实项，过期数字与旧结论不得沿用。"},
        {"一次核对表格","按关键字段对齐上次和本次表格，列出新增、缺失、重复以及数值变化，标注工作表和行号。原表保持不变。"},
        {"先汇总再起草","先把分散的摘录按事实、决定、待办整理，合并重复内容，每条保留来源。再按主题起草，缺少依据的地方留空。"},
        {"减少来回查找","先列出上次用到的材料、需要更新的数据和仍未确认的问题。把能从现有材料核对的内容一次列齐，再提示还缺哪几项。"},
        {"批量对比版本","先按文件名和版本整理材料，去除内容完全相同的副本，列出最新版本相对上一版的重要变化和需要确认的地方。"},
        {"接续上次进度","从上次已确认的进展和未办事项开始，按先后列出本次最小行动清单，区分已有依据和需要补充的信息。"}
    };
    public static string Family(string name) {
        string label=WorkMemory.Subject(name);
        label=Regex.Replace(label,@"(?<!\d)(?:20\d\d年?\s*[-./_]?)?(?:0?[1-9]|1[012])[月./_-](?:[0-3]?\d日?)?(?!\d)|(?<!\d)20\d{6}(?!\d)|20\d\d年|第?\d{1,2}[周月季]"," ");
        label=Regex.Replace(label,@"(?:本周|上周|下周|本月|上月|下月)(?=工作|汇报|总结|周报|月报)","");
        label=Regex.Replace(label,@"[\s\-—_（）()]+","").Trim();
        if(label.Length>78 || label.Length<2 || Regex.IsMatch(label,@"^(?:工作|新建|无标题|未命名|个人|文档|表格|文件|图片|截图|模板|测试|桌面|微信|主页|空白|浏览器|登录|首页|搜索|新标签页|窗口|ChatGPT|Codex|Word|WPS|Microsoft|工作记忆|小橘|拾进|Sheet|Book|Untitled|Document|演示文稿|剪贴板|整理记录|手动放入文件柜|最近使用|文件资源管理器)[\d\s]*$",RegexOptions.IgnoreCase))return null;
        return label;
    }
    public static string KeyFor(string name) {
        var family=Family(name);
        return family==null?null:"主题/"+family.ToLowerInvariant();
    }
    public static Routine ForName(string name) {
        string label=Family(name);
        if(label==null)return null;
        var r=new Routine{Key=KeyFor(name),Name=label,Match=label};
        r.Describe();return r;
    }
    internal static string Identify(E e) {
        bool file=e.Source.Kind=="主动放入" || e.Source.Kind=="文件";
        var name=file?e.Name:e.Source.Title;
        if(!file && WorkSignal.Noisy(name))return null;
        if(!file && !Regex.IsMatch(e.Source.Label,"文档|表格|代码|制作演示|阅读材料|浏览网页") &&
            !Regex.IsMatch(name,"报告|评审|周报|月报|纪要|统计|清单|申报|报销|考勤|验收|评测|测试|方案"))return null;
        if(file && !Regex.IsMatch(name,@"(?i)\.(docx?|pptx?|xlsx?|pdf|md|txt|csv|wps|et|dps|xmind)$"))return null;
        if(Regex.IsMatch(name,@"搜索|工作片段|新对话|新标签|首页|文件夹|主页|^文字 \d{6}|^截图 \d{6}"))return null;
        return KeyFor(name);
    }
    void Describe(){
        int table=0,copy=0,files=0,web=0;
        foreach(var v in Visits){
            if(v.Any(e=>e.Source.Label.Contains("表格")||Regex.IsMatch(e.Name,@"(?i)\.(xlsx?|csv)$")))table++;
            if(v.Any(e=>e.Source.Kind=="文字"||e.Source.Kind=="图片"))copy++;
            if(v.Any(e=>e.Source.Kind=="文件"||e.Source.Kind=="主动放入"))files++;
            if(v.Any(e=>e.Source.Label=="浏览网页" || e.Source.Label=="查找或整理文件"))web++;
        }
        var clues=new List<string>();
        var plans=new List<string>();
        if(table>0){clues.Add(table+" 次涉及表格");plans.Add("一次核对表格");}
        if(copy>0){clues.Add(copy+" 次复制文字或图片");plans.Add("先汇总再起草");}
        if(files>0){clues.Add(files+" 次涉及文件副本");plans.Add("批量对比版本");}
        if(web>0){clues.Add(web+" 次查阅网页或目录");plans.Add("减少来回查找");}
        if(Regex.IsMatch(Name,"报告|周报|月报|总结|纪要|汇报|方案|计划|文档|演示|清单|模板") || Visits.Any(v=>v.Any(e=>e.Source.Label.Contains("文档"))))
            plans.Insert(0,"复用上次结构");
        plans.Add("接续上次进度");
        if(plans.Count==1)plans.Add("减少来回查找");
        Choices=plans.Distinct().ToArray();
        Signal=String.Join("，",clues);
        if(Signal=="")Signal=Visits.Count>1?"同一主题在不同时间出现":Visits.Count==0?"手动设置，尚无重复依据":"仅一次记录";
    }
    public string Step {get{return Focus??Choices[0];}}
    public string Recipe {get{return Recipes[Step];}}
    public string Prompt(Preferences prefs){
        string pref=prefs.Instructions(Key);
        return "我要继续处理「"+Name+"」。\n"+(pref!=""?"请遵循我确认的偏好\n"+pref+"\n":"")+
            "建议流程\n"+Recipe+"\n请先给我一份可核对的草稿。不要把打开或复制过的材料视为已完成的工作。";
    }
    public static List<Routine> Discover(WorkMemory data,Preferences prefs){
        var items=data.Topics.Where(t=>!t.Memo.Archived).SelectMany(t=>t.Items).OrderBy(e=>e.Time).ToList();
        var map=new Dictionary<string,Routine>();
        foreach(var item in items){
            string key=Identify(item);
            if(key==null)continue;
            Routine r;
            if(!map.TryGetValue(key,out r)){
                string name=Family(item.Source.Kind=="主动放入"||item.Source.Kind=="文件"?item.Name:item.Source.Title);
                map[key]=r=new Routine{Key=key,Name=name,Match=name};
            }
            var last=r.Visits.LastOrDefault();
            if(last==null || item.Time.Date!=last.Last().Time.Date || (item.Time-last.Last().Time).TotalMinutes>=45)
                r.Visits.Add(new List<E>{item});
            else last.Add(item);
        }
        // Compare action sequences without counting overlapping samples as separate runs.
        var seq=new List<E>();
        foreach(var e in items){
            if(e.Source.Label=="窗口活动" || e.Source.Label=="主动收集")continue;
            if(seq.Count==0 || seq.Last().Source.Label!=e.Source.Label || (e.Time-seq.Last().Time).TotalMinutes>12)seq.Add(e);
        }
        for(int i=2;i<seq.Count;i++){
            var trio=seq.GetRange(i-2,3);
            if(trio[0].Time.Date!=trio[2].Time.Date || (trio[2].Time-trio[0].Time).TotalMinutes>12 ||
                !trio.Any(x=>Regex.IsMatch(x.Source.Label,"表格|文档|演示|代码")) ||
                !trio.Any(x=>x.Source.Kind!="画面"))continue;
            var labels=trio.Select(x=>x.Source.Label).ToArray();
            string key="步骤/"+String.Join("/",labels);
            Routine r;
            if(!map.TryGetValue(key,out r))
                map[key]=r=new Routine { Key=key,Name=String.Join(" → ",labels),Match=null };
            if(r.Visits.Count==0 || (trio[0].Time-r.Last).TotalMinutes>=45 || r.Last.Date!=trio[0].Time.Date)
                r.Visits.Add(trio);
        }
        foreach(var key in prefs.Accepted.Keys)if(!map.ContainsKey(key))
            map[key]=new Routine{Key=key,Name=key.Substring(key.IndexOf('/')+1).Replace("/"," → "),Match=key.StartsWith("主题/")?key.Substring(3):null};
        foreach(var r in map.Values)r.Describe();
        return map.Values.Where(r=>r.Recurring || prefs.Accepted.ContainsKey(r.Key))
           .OrderByDescending(r=>!prefs.Muted.Contains(r.Key)).ThenByDescending(r=>r.Days).ThenByDescending(r=>r.Last).ToList();
    }
}

public partial class Cabinet {
    List<Routine> routines=new List<Routine>();
    MenuItem routineMenu;
    Routine matched;
    RoutineWindow habits;
    bool findingHabits;
    DateTime nextCheck;
    string previousLabel,currentLabel;
    DateTime labelChanged,lastSeen;
    readonly Dictionary<string,string> suggestions=new Dictionary<string,string>();
    void OpenHabits(){
        if(habits!=null){habits.Activate();return;}
        habits=new RoutineWindow(Root,matched==null?null:matched.Key,suggestions);
        habits.Closed+=(s,e)=>{habits=null;nextCheck=DateTime.MinValue;if(journal!=null)UpdateHabits();};
        habits.Show();
    }
    async void UpdateHabits(){
        if(findingHabits||journal==null||DateTime.Now<nextCheck)return;
        findingHabits=true;
        nextCheck=DateTime.Now.AddMinutes(15);
        try{
            var prefs=Preferences.Read(Root);
            var found=await Task.Run(()=>{var store=new WorkMemory(Root);store.Load(true);return Routine.Discover(store,prefs);});
            routines=found.Where(r=>!prefs.Muted.Contains(r.Key)).ToList();
            var service=ModelService.Load();
            if(!service.Automatic||memorySession==null)return;
            var session=memorySession.Token;
            foreach(var r in routines.Take(3)){
                if(journal==null || session.IsCancellationRequested)break;
                string cacheKey=r.Key+"|"+r.Signal;
                if(!suggestions.ContainsKey(cacheKey)){
                    // Only activity types/counts and fixed choices, never window text, paths or screenshots.
                    try {
                        string step=await Task.Run(()=>MemoryModel.ChooseStep(r.CountLabel+" "+r.Signal,r.Choices,session,service));
                        suggestions[cacheKey]=step;
                    } catch(Exception){break;}
                }
                r.Focus=suggestions[cacheKey];
            }
        } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        finally{findingHabits=false;}
    }
    void MatchRoutine(WorkContext ctx){
        Routine hit=null;
        if(ctx!=null) {
            if((ctx.Time-lastSeen).TotalMinutes>12)previousLabel=currentLabel=null;
            lastSeen=ctx.Time;
            if(ctx.Label!=currentLabel) {previousLabel=currentLabel; currentLabel=ctx.Label;labelChanged=ctx.Time;}
            string key=Routine.KeyFor(ctx.Title);
            hit=routines.FirstOrDefault(r=>r.Key==key);
            if(hit==null && key!=null){
                var matches=routines.Where(r=>r.Match!=null && r.Match.Length>=2 &&
                    key.IndexOf(r.Match,StringComparison.OrdinalIgnoreCase)>=0).Take(2).ToList();
                if(matches.Count==1)hit=matches[0];
            }
            if(hit==null && previousLabel!=null && ctx.Time-labelChanged<TimeSpan.FromMinutes(3))
                hit=routines.FirstOrDefault(r=>r.Key.StartsWith("步骤/"+previousLabel+"/"+currentLabel+"/",StringComparison.Ordinal));
        }
        matched=hit;
        MatchHelp(ctx);
        routineMenu.Header=hit==null?"重复工作与偏好":"✦  有可复用的做法";
        var spark=(Button)((Grid)Content).FindName("Suggestion");
        spark.Visibility=hit==null||!expanded?Visibility.Collapsed:Visibility.Visible;
        spark.ToolTip=hit==null?null:"查看建议 · "+hit.Step;
    }
}
