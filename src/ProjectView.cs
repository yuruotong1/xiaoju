using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Controls.Primitives;

internal static class ProjectIndex {
#pragma warning disable 0649
    public class Item {
        public string title,why,kind,day,key,url,detail;
        public string[] excerpts;
        public bool @fixed;
    }
    public class Direction {
        public string id,name,directory,file,summary,brief,origin,latest,focus;
        public string stamp,updated;
        public string[] changes,highlights;
        public string[] terms;
        public Item[] items;
    }
    public class Result {
        public Direction[] projects;
        public Item[] pending;
        public string selected,warning,error;
    }
#pragma warning restore 0649
    internal static string Base=AppDomain.CurrentDomain.BaseDirectory;
    internal static volatile Result Latest;
    internal static System.Collections.Generic.IEnumerable<Direction> Sorted(Result r){
        return r.projects.OrderByDescending(x=>x.changes.Length>0).ThenByDescending(x=>x.updated).ThenByDescending(x=>x.latest);
    }
    static readonly object gate=new object();
    internal static Result Read(string root, object change,CancellationToken token) {
        lock(gate) {
            token.ThrowIfCancellationRequested();
            string script=Path.Combine(Base,"project_memory.py");
            if(!File.Exists(script))throw new FileNotFoundException();
            string python=Path.GetFullPath(Path.Combine(Base,@"..\.venv\Scripts\python.exe"));
            if(!File.Exists(python))python="python.exe";
            var json=new JavaScriptSerializer{MaxJsonLength=32*1024*1024};
            var diffs=WorkAssist.Comparisons(root).Select(d=>new {title=d.Anchor,kind=d.Kind,body=d.Body,ids=d.Refs}).ToArray();
            var info=new ProcessStartInfo(python,"-I -X utf8 \""+script+"\" --root \""+root+"\" --edit"){
                WorkingDirectory=Base,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
                RedirectStandardInput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
            using(var p=Process.Start(info)){
                var output=p.StandardOutput.ReadToEndAsync();
                p.BeginErrorReadLine();
                byte[] bytes=Encoding.UTF8.GetBytes(json.Serialize(new {action=change,diffs=diffs})+"\n");
                p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
                p.StandardInput.Close();
                var timer=Stopwatch.StartNew();
                while(!p.WaitForExit(120)){
                    if(token.IsCancellationRequested || timer.Elapsed.TotalSeconds>80){
                        if(!p.HasExited)p.Kill();
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException();
                    }
                }
                if(p.ExitCode!=0)throw new IOException();
                var result=json.Deserialize<Result>(output.GetAwaiter().GetResult());
                if(result!=null && result.projects!=null)Latest=result;
                return result;
            }
        }
    }
}

public partial class Cabinet {
    DateTime projectDue;
    bool indexing;
    bool reviewAfterDrop;
    async void RefreshProjects(CancellationToken token){
        if(indexing||DateTime.Now<projectDue||token.IsCancellationRequested)return;
        indexing=true;
        try{
            var r=await Task.Run(()=>ProjectIndex.Read(Root,null,token));
            projectDue=DateTime.Now.AddMinutes(String.IsNullOrEmpty(r.error)?10:2);
        }catch(OperationCanceledException){projectDue=DateTime.MinValue;}
        catch(Exception){projectDue=DateTime.Now.AddMinutes(2);}
        finally{indexing=false;if(ProjectIndex.Latest==null)HideFocus();}
    }
}

internal partial class MemoryWindow {
    ProjectIndex.Result projectData;
    string pageId="";
    bool projectBusy;
    StackPanel PBody{ get{return Find<StackPanel>("ProjectBody");} }
    StackPanel Tools{ get{return Find<StackPanel>("ProjectTools");} }
    TextBlock Foot{ get{return Label("ProjectStatus");} }

    Button ActionButton(string name,Action run,bool accent=false) {
        var b=new Button{Content=name,VerticalAlignment=VerticalAlignment.Center,Background=Ink(accent?"#20573F":"#F0F4F1"),Foreground=Ink(accent?"#FFFFFF":"#24513D")};
        b.Click+=(o,e)=>run();
        return b;
    }
    void Head(string title,string id){
        pageId=id;
        Label("ProjectTitle").Text=title;
        Label("ProjectTitle").ToolTip=title;
        Tools.Children.Clear();PBody.Children.Clear();
        Find<ScrollViewer>("ProjectScroll").ScrollToTop();
        Foot.Text=projectData==null?"":projectData.warning;
    }
    void ProjectBack(){
        if(pageId=="")Home();
        else DrawFromCache();
    }
    async void MarkSeen(ProjectIndex.Direction p){
        try{
            var stamp=p.stamp;
            await Task.Run(()=>ProjectIndex.Read(folder,new {op="view",id=p.id,stamp=stamp},CancellationToken.None));
            if(pageId==""&&!projectBusy && Find<Border>("ProjectView").Visibility==Visibility.Visible)DrawFromCache();
        }catch{if(pageId==p.id)Foot.Text="暂时无法保存查看位置，更新提示会保留。";}
    }
    internal async void ShowProjects(object change=null,string target=""){
        if(projectBusy)return;
        projectBusy=true;
        ShowPart(Find<Border>("ProjectView"),true);
        if(change==null)Head("项目记忆","");
        Foot.Text=change==null?"正在核对本机记录…":"正在更新项目记忆…";
        PBody.IsEnabled=Tools.IsEnabled=Btn("ProjectBack").IsEnabled=false;
        try{
            var r=await Task.Run(()=>ProjectIndex.Read(folder,change,CancellationToken.None));
            if(!String.IsNullOrEmpty(r.error)){Foot.Text=r.error;return;}
            projectData=r;
            DrawProjects(target=="saved"?r.selected:target);
        }catch(Exception){
            Foot.Text="本次更新未完成。请检查资料索引和项目文件是否可用，原有笔记可在项目目录查看。";
            if(Tools.Children.Count==0)Tools.Children.Add(ActionButton("项目目录",()=>OpenProjectFile(null)));
        }finally{PBody.IsEnabled=Tools.IsEnabled=Btn("ProjectBack").IsEnabled=true;projectBusy=false;}
    }
    void OpenProjectFile(string path){
        try{
            if(path==null)Process.Start("explorer.exe","\""+Path.Combine(folder,"项目记忆")+"\"");
            else if(path.StartsWith("https://www.notion.so/",StringComparison.Ordinal))Process.Start(path);
            else {
                if(path.StartsWith("file:",StringComparison.Ordinal))path=new Uri(path).LocalPath;
                if(!File.Exists(path)){Foot.Text="原文件已经移动或删除。";return;}
                if(path.EndsWith(".md",StringComparison.OrdinalIgnoreCase)){
                    try{Process.Start(path);}catch{Process.Start("notepad.exe","\""+path+"\"");}
                }else Process.Start("explorer.exe","/select,\""+path+"\"");
            }
        }catch{Foot.Text="无法打开，请检查文件位置或默认应用。";}
    }
    TextBlock PText(string text,int size,bool strong=false){
        return new TextBlock{Text=text??"",FontSize=size,Foreground=Ink(strong?"#193D32":"#526D60"),
            FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextTrimming=TextTrimming.CharacterEllipsis,
            Margin=new Thickness(0,2,0,3),ToolTip=text};
    }
    DockPanel Row(string title,string subtitle,Button action){
        var row=new DockPanel{Margin=new Thickness(0,0,0,8)};
        DockPanel.SetDock(action,Dock.Right);row.Children.Add(action);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)};
        text.Children.Add(PText(title,16,true));
        if(!String.IsNullOrEmpty(subtitle))text.Children.Add(PText(subtitle,13));
        row.Children.Add(text);
        PBody.Children.Add(new Border{Background=Ink("#F6F8F5"),CornerRadius=new CornerRadius(12),Padding=new Thickness(16,9,10,3),Margin=new Thickness(0,0,0,7),Child=row});
        return row;
    }
    void DrawProjects(string id){
        if(projectData==null){Home();return;}
        var p=projectData.projects.FirstOrDefault(x=>x.id==id);
        if(p==null && id!="?"){
            Head("项目记忆","");
            Tools.Children.Add(ActionButton("项目目录",()=>OpenProjectFile(null)));
            Tools.Children.Add(ActionButton("＋ 新建方向",()=>NewDirection(),true));
            foreach(var x in ProjectIndex.Sorted(projectData)){
                var row=Row(x.name+(x.changes.Length>0?"    ·    "+x.changes.Length+" 条更新":""),x.changes.FirstOrDefault()??(x.summary==""?"暂无新进展":x.summary),ActionButton("查看  ›",()=>DrawProjects(x.id)));
                var remove=ActionButton("删除",()=>ShowProjects(new {op="pause",id=x.id}));
                remove.ToolTip="删除关注，保留笔记和原材料";
                DockPanel.SetDock(remove,Dock.Right);row.Children.Insert(1,remove);
                row.Cursor=System.Windows.Input.Cursors.Hand;
                row.MouseLeftButtonUp+=(o,e)=>DrawProjects(x.id);
            }
            if(projectData.pending.Length>0)PBody.Children.Add(ActionButton("查看未归属的材料",()=>DrawProjects("?")));
            if(Foot.Text=="")Foot.Text="记录期间自动更新。把鼠标停在小橘上，就能看到最近的进展。";
            return;
        }
        Head(p==null?"未归属":p.name,id);
        if(p!=null){
            Tools.Children.Add(ActionButton("关注点",()=>NewDirection(p),false));
            Tools.Children.Add(ActionButton("打开笔记",()=>OpenProjectFile(p.file),true));
            if(p.changes.Length>0){
                PBody.Children.Add(PText("上次查看后  ·  "+p.changes.Length+" 条更新",16,true));
                var news=new StackPanel{Margin=new Thickness(0,5,0,15)};
                PBody.Children.Add(news);
                foreach(var s in p.changes){
                    var text=PText(s,14);text.TextWrapping=TextWrapping.Wrap;
                    news.Children.Add(text);
                }
                MarkSeen(p);
            }
            var highlights=p.highlights.Where(v=>!p.changes.Any(n=>n.EndsWith(" · "+v))).ToArray();
            if(highlights.Length>0){
                PBody.Children.Add(PText("进展与思路",16,true));
                foreach(var h in highlights){
                    var detail=PText(h,14);detail.TextWrapping=TextWrapping.Wrap;
                    detail.Margin=new Thickness(0,5,0,10);PBody.Children.Add(detail);
                }
            }else if(p.summary!=""&&p.changes.Length==0){
                var intro=PText(p.summary,16,true);
                intro.TextWrapping=TextWrapping.Wrap;intro.Margin=new Thickness(3,4,8,19);
                PBody.Children.Add(intro);
            }
        }
        var items=p==null?projectData.pending:p.items;
        if(items.Length==0)PBody.Children.Add(PText(p==null?"暂无需要区分的内容。":"还没有匹配的材料，试着加一个专属词或项目目录。",15));
        int start=0;
        Action append=null;
        append=()=>{
            foreach(var item in items.Skip(start).Take(30)){
                var button=ActionButton(item.@fixed?(item.url==""?"查看差异":"打开主页"):"归属 ▾",()=>{});
                if(item.@fixed)button.Click+=(o,e)=>{
                    if(item.url=="")MessageBox.Show(this,item.detail,item.title);
                    else OpenProjectFile(item.url);
                };
                else button.Click+=(o,e)=>{
                    var menu=new ContextMenu{PlacementTarget=button};
                    Action<string,string> option=(text,value)=>{
                        var choice=new MenuItem{Header=text};
                        choice.Click+=(a,b)=>ShowProjects(new {op="pin",id=value,item=item.key},id);
                        menu.Items.Add(choice);
                    };
                    foreach(var x in projectData.projects)option(x.name,x.id);
                    menu.Items.Add(new Separator());
                    if(item.why=="手动指定")option("恢复自动判断","");
                    option("不纳入项目","-");
                    menu.IsOpen=true;
                };
                var row=Row(item.title,item.kind+"   "+item.day+"    ·    "+item.why,button);
                if(!String.IsNullOrEmpty(item.url) && !item.@fixed){
                    var open=ActionButton(item.kind=="Notion"?"原页":"定位",()=>OpenProjectFile(item.url));
                    DockPanel.SetDock(open,Dock.Right);row.Children.Insert(1,open);
                }
            }
            start+=30;
            if(start<items.Length){
                Button more=null;
                more=ActionButton("查看更多",()=>{PBody.Children.Remove(more);append();});
                PBody.Children.Add(more);
            }
        };
        append();
        if(p!=null)PBody.Children.Add(ActionButton("更多设置",()=>EditProject(p)));
        if(Foot.Text=="")Foot.Text=p==null?"拿不准的内容留在这里，不影响项目笔记。":"材料只作线索。自己的文字可写在 Markdown 的“我的笔记”下方。";
    }
    void EditProject(ProjectIndex.Direction p){
        Head(p==null?"关注新方向":p.name,"+");
        Func<string,string,TextBox> field=(caption,value)=>{
            var label=PText(caption,15,true);label.Margin=new Thickness(0,12,0,7);
            PBody.Children.Add(label);
            var input=new TextBox{Text=value,MaxLength=500,FontSize=15};
            PBody.Children.Add(input);
            return input;
        };
        var name=p==null?field("项目名称",""):null;
        var words=field("专属词（可选）",p==null?"":String.Join("，",p.terms));
        PBody.Children.Add(PText("用逗号分隔。优先填这个项目独有的简称、编号或文档名。",13));
        var dir=field("专用目录（可选）",p==null?"":p.directory);
        var select=ActionButton("选择文件夹",()=>{
            using(var d=new System.Windows.Forms.FolderBrowserDialog()){
                d.ShowNewFolderButton=false;
                if(d.ShowDialog()==System.Windows.Forms.DialogResult.OK)dir.Text=d.SelectedPath;
            }
        });
        select.HorizontalAlignment=HorizontalAlignment.Left;select.Margin=new Thickness(0,9,0,0);PBody.Children.Add(select);
        Tools.Children.Add(ActionButton("保存",()=>ShowProjects(new {op="save",id=p==null?"":p.id,name=p==null?name.Text:p.name,terms=words.Text,directory=dir.Text},"saved"),true));
        Foot.Text="专用目录下的文档优先归到这个项目。原文件保留在原处。";
        if(name!=null)name.Focus();
    }
}

internal static class FocusInput {
    internal static bool Ask(Window owner,string root,ProjectIndex.Direction existing){
        var w=new Window{Title=existing==null?"新建方向":"关注点",Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Width=460,SizeToContent=SizeToContent.Height,
            Background=Brushes.White,Topmost=owner.Topmost,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=14};
        var stack=new StackPanel{Margin=new Thickness(24,20,24,22)};
        using(var stream=typeof(Cabinet).Assembly.GetManifestResourceStream("Memory.xaml"))
            stack.Resources=((Grid)System.Windows.Markup.XamlReader.Load(stream)).Resources;
        w.Content=stack;
        stack.Children.Add(new TextBlock{Text="想持续关注什么？",FontWeight=FontWeights.SemiBold,FontSize=21,Foreground=Brushes.DarkSlateGray});
        var input=new TextBox{Text=existing==null?"":existing.focus??existing.name,Margin=new Thickness(0,16,0,7),FontSize=16,MaxLength=120,MinHeight=44};
        stack.Children.Add(input);
        var help=new TextBlock{Text=existing==null?"比如，春季发布会的场地安排":"保留开头的方向名称，后面写你想关注的内容。",Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap};
        stack.Children.Add(help);
        var buttons=new DockPanel{Margin=new Thickness(0,20,0,0),LastChildFill=false};
        var ok=new Button{Content=existing==null?"开始关注":"保存",Background=new SolidColorBrush(Color.FromRgb(32,87,63)),Foreground=Brushes.White,IsDefault=true};
        DockPanel.SetDock(ok,Dock.Right);buttons.Children.Add(ok);
        bool busy=false;
        Action<bool> save=async pause=>{
            if(busy)return;
            busy=true;
            buttons.IsEnabled=input.IsEnabled=false;help.Text="正在更新…";
            try{
                var req=new {op=pause?"pause":"focus",id=existing==null?"":existing.id,text=input.Text};
                var r=await Task.Run(()=>ProjectIndex.Read(root,req,CancellationToken.None));
                if(!String.IsNullOrEmpty(r.error)){help.Text=r.error;return;}
                busy=false;w.DialogResult=true;
            }catch(Exception){help.Text="未能保存，请检查项目目录后重试。";}
            finally{busy=false;buttons.IsEnabled=input.IsEnabled=true;}
        };
        ok.Click+=(o,e)=>save(false);
        if(existing!=null){
            var pause=new Button{Content="取消关注",Foreground=Brushes.DimGray,Background=Brushes.White,ToolTip="保留原笔记，再输入名称可恢复关注"};
            pause.Click+=(o,e)=>save(true);buttons.Children.Add(pause);
        }
        w.Closing+=(o,e)=>e.Cancel=busy;
        w.KeyDown+=(o,e)=>{if(e.Key==System.Windows.Input.Key.Escape&&!busy)w.Close();};
        w.Loaded+=(o,e)=>{input.Focus();input.CaretIndex=input.Text.Length;};
        stack.Children.Add(buttons);
        return w.ShowDialog()==true;
    }
}

public partial class Cabinet {
    Popup focusBubble;
    ProjectIndex.Result painted;
    double lastInside,skipUntil;
    bool focusEditing;
    bool pendingFocusChange;
    string undoFocus,focusError;
    double untilUndo;
    async void ToggleFocus(string id,bool resume){
        if(pendingFocusChange)return;
        pendingFocusChange=true;
        try{
            var r=await Task.Run(()=>ProjectIndex.Read(Root,new{op=resume?"resume":"pause",id=id},CancellationToken.None));
            if(r.error!=null)throw new IOException();
            focusError=null;undoFocus=resume?null:id;
            if(memories!=null)memories.RefreshDirectionList();
        }catch{focusError="暂时无法更改，请重试";}
        finally{untilUndo=clock.Elapsed.TotalSeconds+7;lastInside=clock.Elapsed.TotalSeconds;pendingFocusChange=false;painted=null;}
    }
    void HideFocus(){
        if(focusBubble!=null)focusBubble.IsOpen=false;
        painted=null;
    }
    void FocusClick(string id){
        if(id=="retry"){projectDue=DateTime.MinValue;RefreshProjects(CancellationToken.None);return;}
        if(id.StartsWith("-")){ToggleFocus(id.Substring(1),false);return;}
        if(id=="undo"){ToggleFocus(undoFocus,true);return;}
        HideFocus();skipUntil=clock.Elapsed.TotalSeconds+1;
        if(id=="+"){
            focusEditing=true;
            try{if(FocusInput.Ask(this,Root,null) && memories!=null)memories.RefreshDirectionList();}
            finally{focusEditing=false;}
        }else{
            OpenChat(id);
        }
    }
    internal static Border FocusPanel(ProjectIndex.Result state,Action<string> onSelect,string undo=null,string error=null){
        var ink=new SolidColorBrush(Color.FromRgb(25,61,50));
        var subtle=new SolidColorBrush(Color.FromRgb(86,110,101));
        var light=new SolidColorBrush(Color.FromRgb(236,244,237));
        var stack=new StackPanel{Width=308};
        var heading=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var add=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(9,4,9,4),Background=light,
            Child=new TextBlock{Text="＋ 新建",Foreground=ink,FontSize=12,FontWeight=FontWeights.SemiBold},Cursor=System.Windows.Input.Cursors.Hand};
        DockPanel.SetDock(add,Dock.Right);
        add.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;onSelect("+");};
        heading.Children.Add(add);
        var count=new TextBlock{Text=state==null?(error??"正在读取项目…"):"关注中  ·  "+state.projects.Length+" 个项目",
            FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Foreground=ink,Cursor=System.Windows.Input.Cursors.Hand};
        count.MouseLeftButtonUp+=(o,e)=>onSelect(state==null?"retry":"");
        heading.Children.Add(count);stack.Children.Add(heading);
        if(state!=null){
            if(error!=null||undo!=null){
                var msg=new TextBlock{Text=error??"已删除关注，笔记保留      撤销",FontSize=13,Foreground=ink,Margin=new Thickness(0,3,0,9),Cursor=System.Windows.Input.Cursors.Hand};
                if(error==null)msg.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;onSelect("undo");};
                stack.Children.Add(msg);
            }
            var list=new StackPanel{Margin=new Thickness(0,0,5,0)};
            var scroller=new ScrollViewer{Name="Directions",Content=list,MaxHeight=Math.Min(312,SystemParameters.WorkArea.Height*.57),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false};
            scroller.PreviewMouseWheel+=(o,e)=>{scroller.ScrollToVerticalOffset(scroller.VerticalOffset-e.Delta*.67);e.Handled=true;};
            stack.Children.Add(scroller);
            var top=ProjectIndex.Sorted(state);
            foreach(var x in top){
                var body=new StackPanel{Margin=new Thickness(0,7,0,5)};
                var line=new DockPanel();
                var remove=new Border{Background=Brushes.Transparent,CornerRadius=new CornerRadius(8),Margin=new Thickness(6,0,0,0),Width=22,Height=21,ToolTip="删除关注，保留笔记",Cursor=System.Windows.Input.Cursors.Hand,
                    Child=new TextBlock{Text="−",FontSize=17,Foreground=subtle,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
                remove.MouseEnter+=(o,e)=>remove.Background=Brushes.MistyRose;
                remove.MouseLeave+=(o,e)=>remove.Background=Brushes.Transparent;
                remove.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;onSelect("-"+x.id);};
                DockPanel.SetDock(remove,Dock.Right);line.Children.Add(remove);
                var date=new TextBlock{Text=x.changes.Length>0?x.changes.Length+" 条更新":x.latest.Length==10?x.latest.Substring(5).Replace("-","/"):"",FontSize=11,
                    Foreground=subtle,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
                if(x.changes.Length>0){date.Foreground=new SolidColorBrush(Color.FromRgb(182,79,8));date.FontWeight=FontWeights.Bold;}
                DockPanel.SetDock(date,Dock.Right);line.Children.Add(date);
                line.Children.Add(new TextBlock{Text=x.name,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=ink,TextTrimming=TextTrimming.CharacterEllipsis});
                body.Children.Add(line);
                var s=x.brief==""?"暂无新进展":((x.origin=="工作记录"||x.origin=="Notion")?"":x.origin+" · ")+x.brief;
                if(x.origin=="本地文件")s="文件 · "+x.brief;
                if(x.changes.Length>0)s=x.changes[0];
                else if(x.highlights!=null && x.highlights.Length>0 && s=="暂无新进展")s=x.highlights[0];
                body.Children.Add(new TextBlock{Text=s,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=13,Foreground=subtle,
                    TextWrapping=TextWrapping.Wrap,LineHeight=18,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,
                    MaxHeight=36,Margin=new Thickness(0,3,0,0)});
                var hit=new Border{ToolTip="点击提问 · "+x.name,Child=body,BorderThickness=new Thickness(0,1,0,0),BorderBrush=light,Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.Hand};
                hit.MouseEnter+=(o,e)=>hit.Background=light;
                hit.MouseLeave+=(o,e)=>hit.Background=Brushes.Transparent;
                hit.MouseLeftButtonUp+=(o,e)=>onSelect(x.id);
                list.Children.Add(hit);
            }
            if(!top.Any())stack.Children.Add(new TextBlock{Text="点「新建」，写下想关注的事。",Foreground=subtle,Margin=new Thickness(0,12,0,6)});
        }
        return new Border{Child=stack,Padding=new Thickness(16,13,16,10),Margin=new Thickness(8),CornerRadius=new CornerRadius(17),
            Background=Brushes.White,BorderBrush=new SolidColorBrush(Color.FromRgb(216,228,220)),BorderThickness=new Thickness(1),
            Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=12,ShadowDepth=2,Opacity=.13,Color=Colors.DarkSlateGray}};
    }
    void HoverFocus(double now){
        if(!IsVisible||focusEditing||now<skipUntil||press.HasValue||receiving||pending>0||offered.HasValue||message!=null||ContextMenu.IsOpen){
            HideFocus();return;
        }
        bool open=focusBubble!=null && focusBubble.IsOpen;
        if((pointing && now>=hoverAt+.12)||(open && focusBubble.Child.IsMouseOver))lastInside=now;
        else if(!open || (!pendingFocusChange && now-lastInside>.52)){HideFocus();return;}
        if(ProjectIndex.Latest==null && !indexing)RefreshProjects(CancellationToken.None);
        if(focusBubble==null)focusBubble=new Popup{AllowsTransparency=true,StaysOpen=true,Focusable=false,PlacementTarget=pet};
        if(now>=untilUndo&&(undoFocus!=null||focusError!=null)){undoFocus=null;focusError=null;painted=null;}
        if(open && painted==ProjectIndex.Latest)return;
        var old=open?FocusScroller(focusBubble.Child):null;
        painted=ProjectIndex.Latest;
        focusBubble.Child=FocusPanel(painted,FocusClick,undoFocus,painted==null&&!indexing?"未能读取项目，点击重试":focusError);
        var next=FocusScroller(focusBubble.Child);
        if(old!=null&&next!=null)next.ScrollToVerticalOffset(old.VerticalOffset);
        focusBubble.Placement=PlacementMode.Left;
        focusBubble.VerticalOffset=-80;
        focusBubble.IsOpen=true;
    }
    internal static ScrollViewer FocusScroller(UIElement panel){
        return ((StackPanel)((Border)panel).Child).Children.OfType<ScrollViewer>().FirstOrDefault();
    }
}

internal partial class MemoryWindow {
    internal bool CanOpenDirections(){return !dirty && !projectBusy;}
    internal void RefreshDirectionList(){
        if(!projectBusy && Find<Border>("ProjectView").Visibility==Visibility.Visible && pageId!="+")DrawFromCache();
    }
    void DrawFromCache(){
        projectData=ProjectIndex.Latest;
        DrawProjects("");
    }
    internal void NewDirection(ProjectIndex.Direction p=null){
        if(FocusInput.Ask(this,folder,p))DrawFromCache();
    }
}
