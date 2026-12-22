using System;
using System.IO;
using System.Text;
using System.Threading;
using System.IO.Compression;
using System.Xml;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using E=WorkMemory.Evidence;

// Read cells as data only. Do not run Excel, macros, hyperlinks or formula evaluation.
internal static class SheetChanges {
    class Row {
        public string Number;
        public Dictionary<string,string> Values=new Dictionary<string,string>();
        public string Value(string col){string s;return Values.TryGetValue(col,out s)?s:"";}
    }
    class Book {
        public Dictionary<string,List<Row>> Sheets=new Dictionary<string,List<Row>>();
    }
    static XmlDocument ReadXml(ZipArchive zip,string name){
        using(var reader=CabinetPreview.Reader(zip,name)){
            if(reader==null)return null;
            var d=new XmlDocument{XmlResolver=null};d.Load(reader);return d;
        }
    }
    static string Text(XmlNode node){
        var s=new StringBuilder();
        foreach(XmlNode t in node.SelectNodes(".//*[local-name()='t']"))s.Append(t.InnerText);
        return s.ToString().Trim();
    }
    static Book Load(string path,CancellationToken token){
        var f=new FileInfo(path);
        if(!CabinetPreview.Local(path)||!f.Exists||f.Length>16*1024*1024||
            ((int)f.Attributes & (0x1000|0x400|0x40000|0x400000))!=0)return null;
        using(var stream=File.OpenRead(path))
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
            var workbook=ReadXml(zip,"xl/workbook.xml");
            var rels=ReadXml(zip,"xl/_rels/workbook.xml.rels");
            if(workbook==null||rels==null)return null;
            var dict=new Dictionary<string,string>();
            foreach(XmlElement rel in rels.DocumentElement.ChildNodes.OfType<XmlElement>()){
                string target=rel.GetAttribute("Target");
                if(Regex.IsMatch(target,@"^(?:/xl/)?worksheets/sheet\d+\.xml$"))
                    dict[rel.GetAttribute("Id")]=target.StartsWith("/")?target.TrimStart('/'):"xl/"+target;
            }
            var shared=ReadXml(zip,"xl/sharedStrings.xml");
            var pool=new List<string>();
            if(shared!=null)foreach(XmlNode n in shared.SelectNodes("//*[local-name()='si']"))pool.Add(Text(n));
            var book=new Book();
            int count=0;
            foreach(XmlElement sheet in workbook.SelectNodes("//*[local-name()='sheet']")){
                token.ThrowIfCancellationRequested();
                if(sheet.GetAttribute("state").Contains("idden"))continue;
                var id=sheet.Attributes.OfType<XmlAttribute>().FirstOrDefault(a=>a.LocalName=="id");
                if(id==null||!dict.ContainsKey(id.Value))continue;
                var data=ReadXml(zip,dict[id.Value]);if(data==null)continue;
                var rows=new List<Row>();
                foreach(XmlElement r in data.SelectNodes("//*[local-name()='sheetData']/*[local-name()='row']")){
                    var row=new Row{Number=r.GetAttribute("r")};
                    foreach(XmlElement c in r.SelectNodes("./*[local-name()='c']")){
                        if(++count>100000)return null;
                        string col=Regex.Match(c.GetAttribute("r"),@"^[A-Z]{1,3}").Value;
                        var v=c.SelectSingleNode("./*[local-name()='v']");
                        var fx=c.SelectSingleNode("./*[local-name()='f']");
                        string value=v==null?"":v.InnerText.Trim();
                        string type=c.GetAttribute("t");
                        if(type=="s"){
                            int i;if(!int.TryParse(value,out i)||i<0||i>=pool.Count)return null;
                            value=pool[i];
                        }
                        if(type=="inlineStr")value=Text(c);
                        if(fx!=null)value="="+fx.InnerText+(value==""?"":"  ["+value+"]");
                        if(value!="" && col!="")row.Values[col]=value;
                    }
                    if(row.Values.Count>0)rows.Add(row);
                }
                if(rows.Count>0)book.Sheets[sheet.GetAttribute("name")]=rows;
            }
            return book;
        }
    }
    static Dictionary<string,string> Header(Row row){
        var map=new Dictionary<string,string>();
        foreach(var p in row.Values){
            if(map.ContainsKey(p.Value))return new Dictionary<string,string>();
            map[p.Value]=p.Key;
        }
        return map;
    }
    static bool Keyed(IEnumerable<Row> rows,string key){
        var set=new HashSet<string>();
        foreach(var r in rows){
            var id=r.Value(key);
            if(id==""||id.StartsWith("=")||!set.Add(id))return false;
        }
        return true;
    }
    static string H(string s){return System.Net.WebUtility.HtmlEncode(s);}
    static string View(Row r,Dictionary<string,string> cols){
        return String.Join("　",cols.Where(c=>r.Value(c.Value)!="").Select(c=>c.Key+" "+r.Value(c.Value)));
    }
    static string Field(string value){return "<td>"+H(value)+"</td>";}
    static string Line(string name,string kind,string key,string col,string oldValue,string newValue,string where){
        return "<tr>"+Field(name)+Field(kind)+Field(key)+Field(col)+Field(oldValue)+Field(newValue)+Field(where)+"</tr>";
    }
    internal static WorkAssist.Card Check(string root,string topic,E old,E current,CancellationToken token){
        var a=Load(old.File,token);var b=Load(current.File,token);
        if(a==null||b==null)return null;
        var rows=new StringBuilder();int plus=0,minus=0,changes=0,ok=0;
        var skipped=new List<string>();
        foreach(var sheet in a.Sheets.Keys.Union(b.Sheets.Keys)){
            token.ThrowIfCancellationRequested();
            List<Row> left,right;
            if(!a.Sheets.TryGetValue(sheet,out left)||!b.Sheets.TryGetValue(sheet,out right)){
                skipped.Add(sheet+"（只有一个版本包含此表）");continue;
            }
            var first=Header(left[0]);var last=Header(right[0]);
            string key=first.Keys.Where(last.ContainsKey).FirstOrDefault(k=>Regex.IsMatch(k,@"(?i)^(?:ID|工号|学号|编号|编码|合同号|单号|项目代码|记录号|[\u3400-\u9fff]{1,10}(?:ID|编号|编码|单号))$")&&
                Keyed(left.Skip(1),first[k])&&Keyed(right.Skip(1),last[k]));
            if(key==null || first.Count<2 || !new HashSet<string>(first.Keys).SetEquals(last.Keys)){
                skipped.Add(sheet+"（缺少唯一编号、编号重复或表头不一致）");continue;
            }
            ok++;
            var oldRows=left.Skip(1).ToDictionary(r=>r.Value(first[key]));
            var newRows=right.Skip(1).ToDictionary(r=>r.Value(last[key]));
            foreach(var id in oldRows.Keys.Union(newRows.Keys)){
                token.ThrowIfCancellationRequested();
                Row x,y;
                oldRows.TryGetValue(id,out x);newRows.TryGetValue(id,out y);
                string label=key+" "+id;
                if(x==null){plus++;rows.Append(Line(sheet,"新增",label,"整行","",View(y,last),"新表 "+y.Number));}
                else if(y==null){minus++;rows.Append(Line(sheet,"缺失",label,"整行",View(x,first),"","旧表 "+x.Number));}
                else foreach(var k in first.Keys){
                    var l=x.Value(first[k]);var r=y.Value(last[k]);if(l==r)continue;
                    changes++;rows.Append(Line(sheet,"修改",label,k,l,r,"旧表 "+x.Number+" → 新表 "+y.Number));
                }
                if(rows.Length>8000000)return null;
            }
        }
        if(ok==0)return null;
        string summary="新增 "+plus+" 行　缺失 "+minus+" 行　修改 "+changes+" 个单元格";
        string scope="已核对 "+ok+" 张表"+(skipped.Count==0?"":"，另有 "+skipped.Count+" 张未核对");
        var html="<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'\"><title>表格核对清单</title>"+
            "<style>body{color:#173c32;background:#f4f7f4;font:15px/1.7 'Microsoft YaHei UI',sans-serif;padding:4vw}h1{font-size:32px}table{border-collapse:collapse;background:white;width:100%;margin:26px 0}td,th{text-align:left;padding:14px;border-bottom:1px solid #e5eee9;vertical-align:top;max-width:28vw;overflow-wrap:anywhere;white-space:pre-wrap}th{background:#205849;color:white;position:sticky;top:0}small{color:#506961}td:nth-child(6){color:#046148;font-weight:bold}p{color:#8b511e}</style>"+
            "<small>小橘　/　按编号核对　·　"+scope+"</small><h1>"+summary+"</h1><div>"+H(old.Name)+"　→　"+H(current.Name)+"</div>"+
            "<small>按收录时间区分新旧。对比可见工作表的原始值和公式文本，不计算公式或比较格式。行号从 1 开始。</small>"+
            (skipped.Count>0?"<p>未核对　"+H(String.Join("、",skipped))+"</p>":"")+
            "<table><thead><tr><th>工作表</th><th>变化</th><th>编号</th><th>字段</th><th>原值</th><th>现值</th><th>行号</th></tr></thead><tbody>"+rows+"</tbody></table></html>";
        string folder=Path.Combine(root,"工作记忆","核对清单");
        Directory.CreateDirectory(folder);
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return null;
        string report=Path.Combine(folder,old.Id+"-"+current.Id+".html");
        if(!File.Exists(report)){
            var tmp=report+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllText(tmp,html,new UTF8Encoding(false));token.ThrowIfCancellationRequested();File.Move(tmp,report);}
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        string subject=Routine.Family(current.Name);
        var facts=new[]{old,current}.Select(e=>new WorkAssist.Fact{Id=e.Id,Key=topic,Subject=subject,Text=e.Name,Ticks=e.Time.Ticks}).ToList();
        return new WorkAssist.Card{Kind="表格核对",Report=report,Title=subject+" · 核对结果",Anchor=subject,
            Body=summary+"\n"+scope,Facts=facts,Refs=facts.Select(f=>f.Id).ToArray()};
    }
}