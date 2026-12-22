using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using T=WorkMemory.Topic;

internal static class AutoMemory {
    public class Entry {
        public string Key,Version,Summary,Model;
        public long LastTicks;
        public string[] Sources;
        public string Subject;
        public bool FromDocument;
        public List<Entry> Previous;
        [System.Web.Script.Serialization.ScriptIgnore]
        public DateTime Last {get{return new DateTime(LastTicks,DateTimeKind.Local);}}
    }
    internal static string Message="";
    internal static bool Busy;
    static string FileName(string root){return Path.Combine(root,"工作记忆","自动整理.json");}
    internal static List<Entry> Read(string root){
        string path=FileName(root);
        if(!File.Exists(path))return new List<Entry>();
        using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
        using(var reader=new StreamReader(fs))
            return new JavaScriptSerializer{MaxJsonLength=16777216}.Deserialize<List<Entry>>(reader.ReadToEnd())??new List<Entry>();
    }
    static readonly object editLock=new object();
    internal static void Forget(string root,string key){
        lock(editLock){
            var entries=Read(root);
            if(entries.RemoveAll(e=>e.Key==key)>0)Write(root,entries);
        }
        WorkAssist.Invalidate(root);
    }
    static void Write(string root,List<Entry> entries){
        string path=FileName(root),tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        try{
            File.WriteAllText(tmp,new JavaScriptSerializer{MaxJsonLength=16777216}.Serialize(entries),System.Text.Encoding.UTF8);
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static bool Candidate(T t){
        if(t.Memo.Archived || t.Memo.Closed || t.Items.Count==0)return false;
        return t.Items.Any(e=>e.Named && (e.Source.Kind=="主动放入"||e.Source.Kind=="文件") &&
            Regex.IsMatch(e.Name,@"(?i)\.(docx|pptx|txt|md|srt|vtt)$"));
    }
    internal static int Run(string root,ModelService service,CancellationToken token){
        if(!service.Automatic)return 0;
        var db=new WorkMemory(root);db.Load(false,7);
        WorkAssist.Compare(root,db,token);
        ConversationHelp.Process(root,db,service,token);
        var entries=Read(root);
        var model=service.Address+"/"+service.Name;
        var seen=entries.ToDictionary(x=>x.Key);
        var pending=db.Topics.Where(t=>Candidate(t) && (!seen.ContainsKey(t.Key)||!seen[t.Key].FromDocument||seen[t.Key].Version!=t.Version||seen[t.Key].Model!=model))
            .OrderByDescending(t=>t.Important).ThenByDescending(t=>t.Collected).ThenByDescending(t=>t.Last).Take(4).ToList();
        int count=0;
        foreach(var t in pending){
            token.ThrowIfCancellationRequested();
            var result=MemoryModel.Draft(t,token,MemoryWindow.InstructionsFor(root,t),service,true);
            token.ThrowIfCancellationRequested();
            if(result.Failed)throw new InvalidDataException(result.Warning);
            var row=new Entry{Key=t.Key,LastTicks=t.Last.Ticks,Sources=result.Ids.ToArray(),Version=t.Version,Model=model,Summary=result.Draft,FromDocument=true};
            if(t.Items.Any(i=>i.Named))row.Subject=Routine.Family(t.DefaultName);
            lock(editLock){
                token.ThrowIfCancellationRequested();
                var edits=new WorkMemory(root).Changes;
                if(t.Items.Any(e=>edits.Hidden.Contains(e.Id)))continue;
                entries=Read(root);
                var older=entries.FirstOrDefault(e=>e.Key==t.Key&&e.Model==model);
                if(older!=null){
                    var prior=older.Previous??new List<Entry>();
                    older.Previous=null;
                    row.Previous=new[]{older}.Concat(prior).Where(e=>e.Last.Date>=DateTime.Today.AddDays(-6) &&
                        !String.IsNullOrWhiteSpace(e.Summary)&&e.Summary!=row.Summary)
                        .GroupBy(e=>e.Summary).Select(g=>g.First()).Take(6).ToList();
                }
                entries.RemoveAll(e=>e.Key==t.Key);
                entries.Add(row);
                Write(root,entries);
            }
            count++;
        }
        return count;
    }
}

public partial class Cabinet {
    CancellationTokenSource memorySession;
    DateTime nextMemory;
    void StartMemory(){
        StopMemory();
        memorySession=new CancellationTokenSource();
        nextMemory=DateTime.MinValue;
        UpdateMemory();
    }
    void StopMemory(){
        if(memorySession!=null){memorySession.Cancel();memorySession.Dispose();memorySession=null;}
    }
    internal void ResetModel(){
        suggestions.Clear();nextCheck=DateTime.MinValue;
        ClearHelp();
        if(journal!=null)StartMemory();
        if(memories!=null)memories.UpdateHome();
    }
    async void UpdateMemory(){
        if(journal!=null && memorySession!=null)RefreshProjects(memorySession.Token);
        if(journal==null || memorySession==null || AutoMemory.Busy || DateTime.Now<nextMemory || ModelSettings.EditingKey)return;
        var token=memorySession.Token;
        AutoMemory.Busy=true;
        nextMemory=DateTime.Now.AddMinutes(3);
        try{
            var settings=ModelService.Load();
            AutoMemory.Message="";
            if(!settings.Automatic)return;
            var count=await Task.Run(()=>AutoMemory.Run(Root,settings,token));
            if((reviewAfterDrop||count>0)&&!token.IsCancellationRequested){
                projectDue=DateTime.MinValue;
                reviewAfterDrop=false;
                RefreshProjects(token);
            }
            if(count==4)nextMemory=DateTime.Now.AddSeconds(25);
            else await Task.Run(()=>WorkAssist.Prepare(Root,settings,token));
        }catch(Exception ex){
            if(!token.IsCancellationRequested)AutoMemory.Message=ModelService.Error(ex);
        }finally{
            AutoMemory.Busy=false;
            if(!token.IsCancellationRequested)RefreshHelp();
            if(memories!=null && !token.IsCancellationRequested)memories.UpdateHome();
        }
    }
}
