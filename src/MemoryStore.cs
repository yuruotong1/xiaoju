using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using E=WorkJournal.Entry;

// Rebuild from source references, persisting only explicit edits and associations.
internal sealed class WorkMemory
{
    public sealed class Note {
        public string Name="", Progress="", Decision="", Next="", Through="";
        public bool Closed, Archived;
        public bool Written {get{return Name!="" || Progress!="" || Decision!="" || Next!="" || Closed || Archived;}}
    }
    public sealed class Edits {
        public Dictionary<string,Note> Notes=new Dictionary<string,Note>();
        public Dictionary<string,string> Links=new Dictionary<string,string>();
        public List<string> Hidden=new List<string>();
    }
    internal sealed class Evidence {
        public E Source;
        public string Id,Auto,Title,File,Reason;
        public bool Important,Named;
        public string Excerpt="";
        public DateTime Time {get{return Source.Time;}}
        public string Name {get{return Path.GetFileName(File);}}
    }
    internal sealed class Topic {
        public string Key,DefaultName;
        public Note Memo;
        public List<Evidence> Items=new List<Evidence>();
        public DateTime Last {get{return Items.Count==0?DateTime.MinValue:Items[0].Time;}}
        public string Name {get{return String.IsNullOrWhiteSpace(Memo.Name)?DefaultName:Memo.Name;}}
        public string Version {get{return Id(String.Join("|",Items.Select(i=>i.Id)));}}
        public bool NewEvidence {get{return Memo.Through!="" && Memo.Through!=Version;}}
        public bool Important {get{return Memo.Written || Items.Any(e=>e.Important);}}
        public bool Collected {get{return Items.Any(e=>e.Source.Kind!="画面");}}
        public string Headline,Explanation,Short,Summary;
        public string Search {get{return String.Join("\n",new[]{Name,Headline,Memo.Progress,Memo.Decision,Memo.Next}.Concat(Items.Select(i=>i.Source.Title+" "+i.Name+" "+i.Excerpt)));}}
        public override string ToString(){return Headline??Name;}
    }

    readonly string root,state;
    public Edits Changes=new Edits();
    readonly List<Evidence> evidence=new List<Evidence>();
    public List<Topic> Topics=new List<Topic>();
    public int Unreadable;
    static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=16777216};}
    internal WorkMemory(string directory) {
        root=Path.GetFullPath(directory);
        state=Path.Combine(root,"工作记忆","整理记录.json");
        if(File.Exists(state)) Changes=Json().Deserialize<Edits>(File.ReadAllText(state));
        if(Changes==null || Changes.Notes==null || Changes.Links==null || Changes.Hidden==null)
            throw new InvalidDataException("整理记录无法读取，未覆盖原文件。");
    }
    static string Id(string text) {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text)),0,16).Replace("-","");
    }
    static readonly Regex Doc=new Regex(@"\.(docx?|pptx?|xlsx?|pdf|md|txt|csv|wps|et|dps|vsdx|xmind|rtf)$",RegexOptions.IgnoreCase);
    internal static string Subject(string raw) {
        var s=Regex.Replace(raw.Trim(' ','*','●'),@"\s+[-–—]\s+(?:WPS.*|Word|Excel|PowerPoint|Microsoft Word|Microsoft Excel|Microsoft PowerPoint|记事本|Visual Studio Code)$","",RegexOptions.IgnoreCase);
        s=Doc.Replace(s,"");
        s=Regex.Replace(s,@"(?:[ _\-]*(?:[（(]\d+[)）]|[（(]?(?:修订稿|修订版|初稿|定稿|终稿|最终版|草稿|送审稿|讨论稿|副本|v\d+(?:\.\d+)*)[)）]?))+$","",RegexOptions.IgnoreCase);
        return s.Trim();
    }
    static bool Specific(string name) {
        string n=Regex.Replace(name,@"[\s\d\W_]+","");
        if(Regex.IsMatch(n,@"^(?:未命名|无标题|新建|周报|日报|月报|拷贝|副本|会议记录|评审记录模板|工作计划|Book|Untitled|Document|Sheet|工作簿)",RegexOptions.IgnoreCase))return false;
        return n.Length>=4 && !Regex.IsMatch(n,@"^(?:文档|工作|项目|会议|本周|个人|新建|默认|无标题|每周|本月|部门|测试|untitled|document|sheet|book|microsoft|wps|微信|小橘|拾进|Windows|GoogleChrome|ChatGPT|Codex|飞书|资源管理器|工作记忆|新标签页|桌面|画面|截图|手动放入文件柜|剪贴板|工作片段)(?:文档|工作|记录|周报|日报|月报|纪要|报告|表格|方案|文件夹|演示文稿|计划|总结|会议|演示|样例|窗口|资料|整理|文件|图片|office|word|excel|powerpoint)*$",RegexOptions.IgnoreCase);
    }
    static bool LocalEntry(string folder,E item,out string file) {
        file=null;
        try {
            var daily=Directory.GetParent(folder).FullName;
            string path=Path.GetFullPath(Path.Combine(folder,item.Relative));
            if(!path.StartsWith(daily+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return false;
            if(!File.Exists(path))return false;
            for(string p=path;p!=null && p.Length>=daily.Length;p=Path.GetDirectoryName(p))
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return false;
            file=path;return true;
        }catch(Exception){return false;}
    }
    void ReadDay(string directory,DateTime day) {
        string folder=Path.Combine(directory,"工作记录");
        var paths=new Dictionary<E,string>();
        foreach(var e in WorkJournal.ReadEntries(folder)) {
            string file;
            if(e.Time.Date==day && LocalEntry(folder,e,out file))paths[e]=file;
        }
        var existing=new HashSet<string>(paths.Values,StringComparer.OrdinalIgnoreCase);
        foreach(var f in Directory.EnumerateFiles(directory)) {
            if(existing.Contains(f)||f.EndsWith(".partial") || (File.GetAttributes(f)&(FileAttributes.Hidden|FileAttributes.ReparsePoint|FileAttributes.System))!=0)continue;
            var e=new E{Label="主动收集",Title="手动放入文件柜",Time=day.Add(File.GetLastWriteTime(f).TimeOfDay),
                Kind="主动放入",Relative="..\\"+Path.GetFileName(f),Hash=""};
            paths[e]=f;
        }
        foreach(var g in JournalPage.GroupByContext(paths.Keys)) {
            var a=g.Anchor;
            var anchor=Subject(a.Title);
            bool named=Specific(anchor) && (Doc.IsMatch(a.Title) || a.Label.Contains("文档") || a.Label.Contains("表格") || a.Label.Contains("演示"));
            string context=Id("visit:"+a.Time.Ticks+"|"+a.Key+"|"+a.Relative);
            bool page=a.Label=="浏览网页" && Specific(anchor) && anchor.Length>=6 &&
                !Regex.IsMatch(anchor,@"搜索|首页|主页|登录|新标签|新建标签|新建窗口|工作片段|工作记忆|收件箱|工作台|个人中心|控制台|新对话|New Tab|Google Search",RegexOptions.IgnoreCase);
            if(page)context=Id("page:"+anchor.ToLowerInvariant());
            foreach(var e in g.Items) {
                bool file=e.Kind=="文件"||e.Kind=="主动放入";
                string title=file?Path.GetFileName(paths[e]):a.Title;
                string doc=file?Subject(title):anchor;
                bool match=file ? Specific(doc) && Doc.IsMatch(title) : named;
                string id=Id(e.Time.Ticks+"|"+e.Relative+"|"+e.Hash);
                string key=match ? Id("doc:"+Regex.Replace(doc,@"\s+","").ToLowerInvariant()) :
                    file && (a.Label=="主动收集" || Doc.IsMatch(title)) ? id : context;
                if(!file && !named && a.Label=="主动收集") key=id;
                var item=new Evidence{Id=id,Auto=key,Source=e,File=paths[e],Title=match?doc:(file?title:a.Title),
                    Reason=match?"按文档名关联":a.Key!=e.Key?"同一时段内切换，关联待核对":page?"按网页标题关联":"同一窗口片段",
                    Named=match};
                item.Important=WorkSignal.Document(item);
                evidence.Add(item);
            }
        }
    }
    public void Load(bool signalsOnly=false,int days=0) {
        evidence.Clear(); Unreadable=0;
        foreach(var d in Directory.EnumerateDirectories(root)) {
            DateTime day;
            if(!DateTime.TryParseExact(Path.GetFileName(d),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day))continue;
            if(signalsOnly && day<DateTime.Today.AddDays(-59))continue;
            if(days>0 && day<DateTime.Today.AddDays(1-days))continue;
            try {
                if((File.GetAttributes(d)&FileAttributes.ReparsePoint)==0)ReadDay(d,day);
            }catch(IOException){Unreadable++;}catch(UnauthorizedAccessException){Unreadable++;}
        }
        if(!signalsOnly)Related();
        Group();
    }
    void Related() {
        // Link across apps only when a single distinct document stem occurs verbatim.
        // Manual adjustments always override this suggestion in Group().
        var hidden=new HashSet<string>(Changes.Hidden);
        var docs=evidence.Where(x=>x.Named && !hidden.Contains(x.Id)).GroupBy(e=>e.Auto).Select(g=>g.First())
            .Where(e=>e.Title.Length>=4 && e.Title.Length<=80).ToList();
        foreach(var item in evidence.Where(i=>!hidden.Contains(i.Id) && i.Source.Kind=="文字")){
            item.Excerpt=WorkSignal.Extract(item.File);
            if(WorkSignal.IsTask(item))item.Important=true;
        }
        if(docs.Count==0)return;
        foreach(var e in evidence.Where(x=>!x.Named && x.Source.Kind!="文件" && x.Source.Kind!="主动放入")) {
            if(hidden.Contains(e.Id) || Changes.Notes.ContainsKey(e.Auto) || Changes.Links.ContainsKey(e.Id))continue;
            string content=e.Source.Title;
            if(e.Source.Kind=="文字") content+="\n"+e.Excerpt;
            var match=docs.Where(d=>content.IndexOf(d.Title,StringComparison.OrdinalIgnoreCase)>=0).Take(2).ToList();
            if(match.Count!=1)continue;
            e.Auto=match[0].Auto;e.Title=match[0].Title;
            e.Reason="材料明确提到此文档名";
        }
    }
    public void Group() {
        var map=new Dictionary<string,Topic>();
        var hidden=new HashSet<string>(Changes.Hidden);
        foreach(var e in evidence.OrderByDescending(i=>i.Time)) {
            if(hidden.Contains(e.Id))continue;
            string key;
            if(!Changes.Links.TryGetValue(e.Id,out key))key=e.Auto;
            Topic t;
            if(!map.TryGetValue(key,out t)){
                Note note;
                if(!Changes.Notes.TryGetValue(key,out note))note=new Note();
                map[key]=t=new Topic {Key=key,DefaultName=e.Title,Memo=note};
            }
            if(e.Named)t.DefaultName=e.Title;
            t.Items.Add(e);
        }
        foreach(var pair in Changes.Notes)
            if(!map.ContainsKey(pair.Key) && pair.Value.Written)
                map[pair.Key]=new Topic{Key=pair.Key,DefaultName="来源已移除",Memo=pair.Value};
        Topics=map.Values.OrderByDescending(t=>t.Last).ToList();
        foreach(var topic in Topics)WorkSignal.Describe(topic);
    }
    public void Edit(Action<Edits> apply) {
        var json=Json();
        var copy=json.Deserialize<Edits>(json.Serialize(Changes));
        apply(copy);
        Directory.CreateDirectory(Path.GetDirectoryName(state));
        string tmp=state+"."+Guid.NewGuid().ToString("N")+".partial";
        try {
            File.WriteAllText(tmp,json.Serialize(copy),Encoding.UTF8);
            if(File.Exists(state))File.Replace(tmp,state,null);else File.Move(tmp,state);
        }finally {if(File.Exists(tmp))File.Delete(tmp);}
        Changes=copy;
        Group();
    }
    public void Forget(Topic topic) {
        Edit(ed=>{
            ed.Notes.Remove(topic.Key);
            foreach(var e in topic.Items){ed.Hidden.Add(e.Id);ed.Links.Remove(e.Id);}
        });
        AutoMemory.Forget(root,topic.Key);
        Corrections.Forget(root,topic.Key);
    }
}


// These labels are derived for display only. They never write inferred progress back to notes.
internal static class WorkSignal {
    static string Cut(string s,int n){
        if(s.Length<=n)return s;
        return s.Substring(0,Char.IsHighSurrogate(s[n-1])?n-1:n).TrimEnd()+"…";
    }
    static string Line(string s){return Regex.Replace(s??"",@"\s+"," ").Trim();}
    internal static bool Noisy(string s){
        return Regex.IsMatch(s??"", @"(?i)\bon (?:X|Twitter)\s*[:：]|(?:^|[/|｜·\-]\s*)(?:X|Twitter|微博|抖音|小红书|微信|图片和视频|ChatGPT|新标签页|主页|首页|工作记忆|拾进|Codex)\s*$|^(?:Home|新对话|工作片段|小橘)$");
    }
    static bool FileItem(WorkMemory.Evidence e){return e.Source.Kind=="主动放入"||e.Source.Kind=="文件";}
    internal static bool Document(WorkMemory.Evidence e){
        if(!e.Named || MemoryModel.Private(e.Title) || Noisy(e.Title))return false;
        if(Regex.IsMatch(e.Title,@"(?i)^(?:截图|屏幕截图|微信图片|图片和视频|image|screenshot|clipboard|文字 \d{6}|工作片段|工作记忆|拾进 · )"))return false;
        return FileItem(e) || (!Noisy(e.Source.Title) && e.Source.Label!="浏览网页" &&
            (Regex.IsMatch(e.Source.Label,"文档|表格|演示|阅读材料") || WorkMemory.Subject(e.Source.Title)==e.Title));
    }
    internal static string Extract(string path){
        if(!String.Equals(Path.GetExtension(path),".txt",StringComparison.OrdinalIgnoreCase))return "";
        try {
            using(var stream=File.OpenText(path)){
                var buffer=new char[1200];
                string s=new string(buffer,0,stream.ReadBlock(buffer,0,buffer.Length));
                if(MemoryModel.Private(s) || Regex.IsMatch(s,@"(?i)https?://|www\.|[{}<>]|[A-Z]:\\|[A-Za-z0-9_+/=-]{24,}|密码|验证码|密钥|密令|口令|password|passwd|api[_ -]?key|授权码|\d{8,}"))return "";
                return Line(s);
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return "";
    }
    static string TaskLine(WorkMemory.Evidence e){
        if(e.Excerpt=="" || NoisySocial(e.Source.Title) || e.Excerpt.Length>450)return "";
        foreach(var s in Regex.Split(e.Excerpt,@"[。；！？!?;]")){
            if(s.Length<6 || s.Length>100 || Regex.IsMatch(s,"无需|不用|不必|不再|已完成|已提交|已确认|取消|假设|例如|举例"))continue;
            if(Regex.IsMatch(s,@"(?:请|需要|待办|记得|务必|下班前|今天|明天|本周|下周|周[一二三四五六日天]|[0-9]+[号日点]前).{0,24}(?:确认|核对|提交|安排|补充|收集|整理|汇总|修订|修改|对接|跟进|发送|报送|反馈|更新|完成|审核|复核|准备|汇报)") &&
               Regex.IsMatch(s,"材料|方案|清单|报价|合同|报告|纪要|日期|时间|会议|演示|评审|数据|测试|评测|预算|报销|发票|需求|接口|文档|表格|周报|月报|标准|样例|排期|验收|附件|名单|申请"))
                return s.Trim();
        }
        return "";
    }
    static bool NoisySocial(string title){return Regex.IsMatch(title??"", @"(?i)\bon (X|Twitter)\s*[:：]|[/|｜·\-]\s*(X|Twitter|微博|抖音|小红书)\s*$");}
    internal static bool IsTask(WorkMemory.Evidence e){return TaskLine(e)!="";}
    static string Context(WorkMemory.Evidence e){
        string s=Line(e.Source.Title);
        if(MemoryModel.Private(s))return "";
        if(Regex.IsMatch(s,@"(?i)^Home\s*/\s*X$"))return "X 首页";
        if(NoisySocial(s))return "社交网页";
        if(Regex.IsMatch(s,@"^(?:手动放入文件柜|工作片段|桌面|未知窗口)$"))return "";
        return Cut(s,46);
    }
    internal static string EvidenceLabel(WorkMemory.Evidence e){
        string context=Context(e);
        string from=context==""?"":" · "+context;
        if(FileItem(e)){
            if(MemoryModel.Private(e.Name))return "已收集文件";
            if(Regex.IsMatch(e.Name,@"^(?:截图|屏幕截图|微信图片|图片)\s*[\d-]+"))return "收进文件柜的截图";
            return e.Name;
        }
        if(e.Source.Kind=="文字")return e.Excerpt==""?"复制的文字"+from:Cut(e.Excerpt,100);
        if(e.Source.Kind=="图片")return "复制的图片"+(context=="图片和视频"?"":from);
        if(context=="社交网页"){
            var m=Regex.Match(Line(e.Source.Title),@"(?i)\bon (X|Twitter)\s*[:：]\s*(.+)");
            if(m.Success)return "浏览帖子 · "+Cut(m.Groups[2].Value.Trim('“','”','"',' '),54);
        }
        if(context=="微信"||context=="ChatGPT")return "打开了 "+context;
        return context==""?"屏幕记录":(e.Source.Label=="浏览网页"?"浏览了 ":"查看了 ")+context;
    }
    static string When(DateTime d){
        return d==DateTime.MinValue?"":(d.Date==DateTime.Today?"今天":d.Date==DateTime.Today.AddDays(-1)?"昨天":d.ToString("yyyy/MM/dd"))+d.ToString(" HH:mm");
    }
    internal static void Describe(WorkMemory.Topic t){
        var m=t.Memo;
        var doc=t.Items.FirstOrDefault(i=>i.Named && Document(i));
        var task=t.Items.FirstOrDefault(IsTask);
        var clip=task??t.Items.FirstOrDefault(i=>i.Excerpt!="");
        var first=t.Items.FirstOrDefault(i=>i.Source.Kind!="画面")??t.Items.FirstOrDefault();
        string tag="",detail="",hint="";
        string title=t.Name;
        if(doc!=null){
            title=doc.Title;
            var file=t.Items.FirstOrDefault(i=>i.Named && FileItem(i));
            tag=file==null?"文档窗口":file.Source.Kind=="主动放入"?"主动收藏":"复制文件";
            hint=file==null?"查看过文档，修改情况未知":file.Name;
            detail=file==null?"屏幕上出现过《"+doc.Title+"》，无法判断是否修改。":
                (file.Source.Kind=="主动放入"?"收进文件柜":"复制了文件")+"《"+file.Name+"》。";
        }else if(clip!=null){
            title=Cut(task!=null?TaskLine(task):clip.Excerpt,50);
            tag="文字摘录";
            hint=Context(clip);
            if(hint!="")hint="来自 "+hint;
            detail=Line(clip.Excerpt).TrimEnd('。','；','！','？')==title?"":"复制的原文  “"+Cut(clip.Excerpt,230)+"”";
        }else if(first!=null){
            title=EvidenceLabel(first);
            tag=first.Source.Kind=="画面"?"浏览记录":first.Source.Kind;
            detail=FileItem(first)?"原文件保存在文件柜里。":first.Source.Kind=="图片"?"点击下方图片查看原图。":
                first.Source.Kind=="文字"?"这段文字不自动展示，点击下方材料查看。":"只记录了窗口画面，无法判断具体工作。";
        }
        if(task!=null && !m.Written){
            tag="摘录 · 待核对";
            if(doc!=null){hint=TaskLine(task);detail+="\n摘录  “"+Cut(task.Excerpt,180)+"”";}
            detail+=(detail==""?"":"\n")+"这是摘录中的要求，尚未确认由谁跟进。";
        }else if(doc!=null && clip!=null && !m.Written){
            if(clip.Excerpt.Length>=6)hint="摘录 · "+Cut(clip.Excerpt,72);
            detail+="\n摘录  “"+Cut(clip.Excerpt,180)+"”";
        }
        if(m.Written){
            if(!String.IsNullOrWhiteSpace(m.Name))title=m.Name;
            tag=m.Archived?"已归档":m.Closed?"已办结":"已记录";
            hint=!m.Closed && m.Next!=""?"待办 · "+m.Next:m.Progress!=""?m.Progress:m.Decision!=""?"决定 · "+m.Decision:"";
            detail="";
        }
        t.Headline=title;
        t.Short=Cut(Line(hint),78);
        t.Explanation=detail;
        var stamp=When(m.Written?t.Last:task!=null?task.Time:doc!=null?doc.Time:first!=null?first.Time:t.Last);
        t.Summary=(stamp==""?"":stamp+"   ·   ")+tag+(t.NewEvidence?"   ·   有新材料":"");
    }
}
