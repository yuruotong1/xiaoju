using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using E=WorkJournal.Entry;

internal static class JournalPage
{
    internal class Group {
        public E Anchor;
        public List<E> Items=new List<E>();
        public E Last {get{return Items[Items.Count-1];}}
        public bool Strong {get{
            return Items.Any(e=>e.Kind=="文件" || e.Kind=="主动放入") ||
                (!WorkSignal.Noisy(Anchor.Title) && (Anchor.Label.Contains("文档") ||
                Anchor.Label.Contains("表格") || Anchor.Label.Contains("演示") || Anchor.Label=="阅读材料"));
        }}
    }
    static bool Support(E e) {
        return e.Label=="浏览网页" || e.Label=="沟通与协作" || e.Label=="阅读材料" ||
               e.Label=="查找或整理文件" || e.Label=="主动收集";
    }
    internal static List<Group> GroupByContext(IEnumerable<E> source) {
        var groups=new List<Group>();
        foreach(var e in source.OrderBy(x=>x.Time)) {
            var last=groups.LastOrDefault();
            if(last!=null && e.Time-last.Last.Time<=TimeSpan.FromMinutes(10)) {
                if(e.Key==last.Anchor.Key || (e.Kind=="主动放入" && (e.Time-last.Last.Time).TotalSeconds<=60)) {
                    last.Items.Add(e); continue;
                }
                // Treat a brief detour as context only after the person returns to the same work.
                int index=groups.Count-1;
                while(index>=0 && groups[index].Anchor.Key!=e.Key && Support(groups[index].Anchor)) index--;
                if(index>=0 && groups[index].Anchor.Key==e.Key && !Support(e) &&
                    e.Time-groups[index].Last.Time<=TimeSpan.FromMinutes(3)) {
                    for(int j=index+1;j<groups.Count;j++)groups[index].Items.AddRange(groups[j].Items);
                    groups.RemoveRange(index+1,groups.Count-index-1);
                    groups[index].Items.Add(e);continue;
                }
            }
            groups.Add(new Group { Anchor=e,Items=new List<E>{e} });
        }
        return groups;
    }
    static string H(string s) {return System.Net.WebUtility.HtmlEncode(s);}
    static string Link(string path) {
        return string.Join("/",path.Split('\\','/').Select(p=>Uri.EscapeDataString(p)));
    }
    static string Thumb(E item) {
        string url=Link(item.Relative);
        return "<a href='"+url+"'><img loading='lazy' alt='"+H(item.Time.ToString("HH:mm")+" "+item.Kind)+"' src='"+url+"'></a>";
    }
    public static void Write(string folder,string day,List<E> entries) {
        var groups=GroupByContext(entries);
        var html=new StringBuilder(@"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'><title>拾进 · 工作片段</title>
<style>
*{box-sizing:border-box}body{max-width:850px;margin:0 auto;padding:44px 20px 90px;color:#29251e;background:#f8f7f2;font:15px/1.65 'Microsoft YaHei UI',sans-serif}
h1{font-size:34px;letter-spacing:-1px;line-height:1.35;margin:10px 0}h2{font-size:20px;line-height:1.5;margin:6px 0 13px;overflow-wrap:anywhere}
header{padding-bottom:10px}small,summary,time{color:#786d60}time{font-variant-numeric:tabular-nums}b{color:#a74c0b;margin-left:14px}
section{border:1px solid #ebe5da;border-radius:18px;background:white;padding:22px 25px;margin-top:16px}
aside{display:flex;gap:10px;margin:10px 0}aside a{display:block;flex:1;min-width:0;max-width:360px}img{display:block;width:100%;height:142px;object-fit:contain;background:#f6f4f0;border-radius:9px}
summary{cursor:pointer;padding:5px 0}a{color:#17674f;text-underline-offset:3px;overflow-wrap:anywhere}
p{margin:4px 0}li{padding:4px 0}ul{list-style:none;padding:0;margin:0}span{margin-right:8px;color:#82766c}
</style><header><small>拾进　/　");
        html.Append(day).Append("</small><h1>今天留下了哪些工作线索？</h1><p>")
            .Append(groups.Count).Append(" 个片段　·　").Append(entries.Select(e=>e.Relative).Distinct().Count())
            .Append(" 份材料</p><small>根据窗口标题和操作时间推测。时间表示采样点，完成情况需核实。</small></header>");
        groups.Reverse();
        int primary=groups.Count(g=>g.Strong);
        if(primary>0)html.Append("<h3>文件与文档 · ").Append(primary).Append("</h3>");
        bool secondary=false;
        foreach(var group in groups.OrderByDescending(g=>g.Strong)) {
            if(!group.Strong && !secondary) {
                secondary=true;
                html.Append("<details><summary>浏览、沟通和其他线索 · ").Append(groups.Count-primary).Append("　展开查看</summary>");
            }
            var a=group.Anchor;
            html.Append("<section><time>").Append(a.Time.ToString("HH:mm"));
            if(a.Time.ToString("HH:mm")!=group.Last.Time.ToString("HH:mm"))html.Append(" – ").Append(group.Last.Time.ToString("HH:mm"));
            html.Append("</time><b>").Append(H(a.Label)).Append("</b><h2>").Append(H(a.Title)).Append("</h2>");
            var uniq=group.Items.GroupBy(x=>x.Relative).Select(g=>g.Last()).ToList();
            int revisits=group.Items.Skip(1).Where((e,i)=>e.Key==a.Key && group.Items[i].Key!=a.Key).Count();
            var clues=new List<string>();
            if(revisits>0)clues.Add("切回此窗口 "+revisits+" 次");
            int copies=uniq.Count(e=>e.Kind=="文字" || e.Kind=="图片" || e.Kind=="文件");
            if(copies>0)clues.Add("复制 "+copies+" 份材料");
            if(uniq.Any(e=>e.Kind=="主动放入"))clues.Add("主动放入文件");
            if(uniq.Count(e=>e.Kind=="画面" && e.Key==a.Key)>1)clues.Add("画面有变化");
            if(clues.Count>0)html.Append("<p>").Append(string.Join("　·　",clues)).Append("</p>");
            var related=group.Items.Where(x=>x.Key!=a.Key && x.Kind!="主动放入").Select(x=>x.Title).Distinct().Take(3).ToList();
            if(related.Count>0) html.Append("<small>期间还看过　").Append(H(string.Join(" · ",related))).Append("</small>");
            var shots=uniq.Where(x=>x.Kind=="画面" || x.Kind=="图片").ToList();
            if(shots.Count>0) {
                html.Append("<aside>").Append(Thumb(shots[0]));
                if(shots.Count>1)html.Append(Thumb(shots.Last()));
                html.Append("</aside>");
            }
            foreach(var file in uniq.Where(x=>x.Kind=="文件" || x.Kind=="主动放入").Take(3))
                html.Append("<p><span>").Append(H(file.Kind)).Append("</span><a href='").Append(Link(file.Relative)).Append("'>").Append(H(Path.GetFileName(file.Relative))).Append("</a></p>");
            html.Append("<details><summary>查看材料　").Append(string.Join(" · ",uniq.GroupBy(x=>x.Kind).Select(g=>H(g.Key)+" "+g.Count()))).Append("</summary><ul>");
            foreach(var x in uniq) {
                html.Append("<li><span>").Append(x.Time.ToString("HH:mm:ss")).Append("　").Append(H(x.Kind)).Append("</span><a href='")
                    .Append(Link(x.Relative)).Append("'>").Append(H(Path.GetFileName(x.Relative))).Append("</a></li>");
            }
            html.Append("</ul></details></section>");
        }
        if(secondary)html.Append("</details>");
        string output=Path.Combine(folder,"工作片段.html");
        string pending=output+".partial";
        File.WriteAllText(pending,html.Append("</html>").ToString(),Encoding.UTF8);
        if(File.Exists(output))File.Replace(pending,output,null);
        else File.Move(pending,output);
    }
}
