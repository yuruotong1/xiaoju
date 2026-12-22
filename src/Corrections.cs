using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Only deliberate edits saved in this app count. Never infer authorship from a screenshot.
internal static class Corrections {
    public class Record {
        public Dictionary<string,List<string>> Votes=new Dictionary<string,List<string>>();
        public List<string> Blocked=new List<string>();
    }
    internal static readonly Dictionary<string,string> Rules=new Dictionary<string,string>{
        {"brief","删去铺垫和重复说明，先给结论，保留关键事实。"},
        {"plain","直接写正文，去掉 Markdown 标记和装饰。"},
        {"list","多个事项分行列出，每行只写一件事。"},
        {"uncertain","严格区分进展和结果。未经证实的完成状态改为待核实。"},
        {"neutral","去掉宣传性评价，只写具体动作和可核对的数据。"},
        {"no_intro","省略问候和“以下是”等开场语，直接进入正文。"}
    };
    const string Baseline="日常浏览、复制、模型回答和示例不能作为个人成果。不要把截断的句子写进汇报。";
    static string FileName(string root){return Path.Combine(root,"工作记忆","纠正偏好.json");}
    static readonly object gate=new object();
    static Record Read(string root){
        var file=FileName(root);
        if(!File.Exists(file))return new Record();
        using(var fs=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
        using(var reader=new StreamReader(fs))return new JavaScriptSerializer().Deserialize<Record>(reader.ReadToEnd());
    }
    static void Change(string root,Action<Record> edit){
        lock(gate){
            var r=Read(root);edit(r);
            string path=FileName(root),tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try{
                File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(r),System.Text.Encoding.UTF8);
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal static void Reject(string root,string rule){
        Change(root,r=>{r.Votes.Remove(rule);if(!r.Blocked.Contains(rule))r.Blocked.Add(rule);});
    }
    internal static void Forget(string root,string key){
        if(File.Exists(FileName(root)))Change(root,r=>{foreach(var ids in r.Votes.Values)ids.RemoveAll(s=>s.StartsWith(key+"|",StringComparison.Ordinal));});
    }
    internal static string[] Active(string root){
        try{
            var r=Read(root);
            return Rules.Keys.Where(k=>!r.Blocked.Contains(k)&&r.Votes.ContainsKey(k)&&r.Votes[k].Distinct().Count()>=2).ToArray();
        }catch(Exception){return new string[0];}
    }
    internal static string Guidance(string root){
        return String.Join("\n",new[]{Baseline}.Concat(Active(root).Select(id=>Rules[id])));
    }
    static IEnumerable<string> Detect(string before,string after){
        before=before.Trim();after=after.Trim();
        if(before.Length<6 || after.Length<4 || before==after || before.Length>8000 || after.Length>8000)yield break;
        var pairs=Enumerable.Range(0,Math.Max(0,after.Length-1)).Select(i=>after.Substring(i,2)).Distinct().ToList();
        if(pairs.Count(p=>before.Contains(p))*2<pairs.Count)yield break;
        if(before.Length>=36 && after.Length*3<before.Length*2 && after.Length>=10)yield return "brief";
        if(Regex.IsMatch(before,@"\*\*|(?m)^#{1,5} |__")&&!Regex.IsMatch(after,@"\*\*|(?m)^#{1,5} |__"))yield return "plain";
        if(!before.Contains("\n")&&after.Split('\n').Count(l=>!String.IsNullOrWhiteSpace(l))>=2)yield return "list";
        if(Regex.IsMatch(before,"已完成|已确认|已交付|已通过|已提交|已验收")&&
            !Regex.IsMatch(after,"已完成|已确认|已交付|已通过|已提交|已验收")&&Regex.IsMatch(after,"待核实|待确认|正在|拟|计划|待验证|待提交|尚未"))yield return "uncertain";
        foreach(var pair in new[]{new[]{"neutral","全面赋能|显著提升|圆满完成|大幅提升|强力推动|成效显著|行业领先|突破性|高质量完成"},
            new[]{"no_intro","^(?:你好|您好|好的|当然可以|以下是|下面是|根据你的要求|根据您的要求)"}})
            if(Regex.IsMatch(before,pair[1])&&!Regex.IsMatch(after,pair[1]))yield return pair[0];
    }
    internal static void Learn(string root,string key,string version,string before,string after){
        if(String.IsNullOrWhiteSpace(before)||String.IsNullOrWhiteSpace(after))return;
        var ids=Detect(before,after).ToArray();
        if(ids.Length==0)return;
        Change(root,r=>{
            foreach(string id in ids){
                if(r.Blocked.Contains(id))continue;
                List<string> examples;
                if(!r.Votes.TryGetValue(id,out examples))r.Votes[id]=examples=new List<string>();
                string sample=key+"|"+version;
                if(!examples.Contains(sample))examples.Add(sample);
                if(examples.Count>24)examples.RemoveAt(0);
            }
        });
    }
}