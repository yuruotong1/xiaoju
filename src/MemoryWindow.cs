using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using T=WorkMemory.Topic;
using E=WorkMemory.Evidence;

public partial class Cabinet {
    MemoryWindow memories;
    void ShowMemories(){
        if(memories==null){
            memories=new MemoryWindow(Root);
            memories.Closed+=(o,e)=>memories=null;
            memories.Show();
        } else {
            if(memories.WindowState==WindowState.Minimized)memories.WindowState=WindowState.Normal;
            memories.Activate();
            memories.Home();
        }
    }
}

internal partial class MemoryWindow:Window {
    readonly Grid grid;
    readonly string folder;
    WorkMemory data;
    Dictionary<string,AutoMemory.Entry> excerpts=new Dictionary<string,AutoMemory.Entry>();
    T current;
    bool loading,editing,dirty;
    string draftBefore;
    CancellationTokenSource job;
    int shown;
    TextBox search,title,progress,decision,next;
    ComboBox view,period;
    StackPanel list,sources;
    CheckBox done;
    TextBlock status;
    Button ai;
    X Find<X>(string name) where X:class { return grid.FindName(name) as X; }
    TextBlock Label(string name){return Find<TextBlock>(name);}
    Button Btn(string name){return Find<Button>(name);}
    static Brush Ink(string hex){return (Brush)new BrushConverter().ConvertFromString(hex);}
    static void ShowPart(UIElement e,bool show){e.Visibility=show?Visibility.Visible:Visibility.Collapsed;}
    public MemoryWindow(string path) {
        folder=path;
        Title="拾进 · 工作记忆";
        Width=Math.Min(885,SystemParameters.WorkArea.Width-35);
        Height=Math.Min(610,SystemParameters.WorkArea.Height-30);
        MinWidth=Math.Min(830,Width);MinHeight=Math.Min(540,Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        using(var stream=typeof(Cabinet).Assembly.GetManifestResourceStream("Memory.xaml"))
            grid=(Grid)XamlReader.Load(stream);
        Content=grid;
        search=Find<TextBox>("Search"); title=Find<TextBox>("TopicName");
        progress=Find<TextBox>("Progress");decision=Find<TextBox>("Decision");next=Find<TextBox>("Next");
        view=Find<ComboBox>("View");period=Find<ComboBox>("Period");
        list=Find<StackPanel>("List");sources=Find<StackPanel>("Sources");done=Find<CheckBox>("Done");
        status=Label("Status");ai=Btn("Ai");
        ShowPart(Find<Grid>("Detail"),false);
        search.TextChanged+=(o,e)=>{ShowPart(Label("SearchTip"),search.Text=="");Filter();};
        period.SelectionChanged+=(o,e)=>Filter();
        view.SelectionChanged+=(o,e)=>Filter();
        foreach(var input in new[]{title,progress,decision,next})input.TextChanged+=(o,e)=>Mark();
        done.Click+=(o,e)=>Mark();
        Btn("Refresh").Click+=(o,e)=>Reload();
        Btn("Save").Click+=(o,e)=>SaveChanges();
        Btn("Copy").Click+=(o,e)=>Copy();
        Btn("More").Click+=(o,e)=>Actions();
        Btn("MoreSources").Click+=(o,e)=>AppendSources();
        Btn("ModelSettings").Click+=(o,e)=>new ModelSettings{Owner=this}.ShowDialog();
        Btn("HomeSettings").Click+=(o,e)=>{new ModelSettings{Owner=this}.ShowDialog();UpdateHome();};
        Btn("AllRecords").Click+=(o,e)=>OpenArchive();
        Btn("Projects").Click+=(o,e)=>ShowProjects();
        Btn("ProjectBack").Click+=(o,e)=>ProjectBack();
        Btn("BackHome").Click+=(o,e)=>Home();
        Activated+=(o,e)=>ModelLabel();
        ai.Click+=(o,e)=>Summarize();
        Loaded+=(o,e)=>Home();
        Closing+=(o,e)=>{if(!Leave()){e.Cancel=true;return;} Cancel();};
    }

    void Mark(){ if(!editing){dirty=true; status.Text="有未保存的修改";} }
    void Error(Exception e){MessageBox.Show(this,e.Message,"工作记忆",MessageBoxButton.OK,MessageBoxImage.Warning);}
    bool Leave(){
        if(!dirty)return true;
        var r=MessageBox.Show(this,"要保存本次修改吗？","工作记忆",MessageBoxButton.YesNoCancel);
        if(r==MessageBoxResult.No){dirty=false;return true;}
        return r==MessageBoxResult.Yes && SaveChanges();
    }
    void Cancel(){
        if(job!=null)job.Cancel();
        job=null;
        ai.Content="用 AI 梳理";
    }
    public async void Reload(string preferred=null){
        if(loading || !Leave())return;
        loading=true;Cancel();grid.IsEnabled=false;
        try {
            var fresh=await Task.Run(()=>{var store=new WorkMemory(folder); store.Load();return store;});
            data=fresh;
            try{excerpts=AutoMemory.Read(folder).ToDictionary(x=>x.Key);}catch(Exception){excerpts.Clear();}
            loading=false;Filter(preferred);
        }catch(Exception e){
            Label("EmptyTitle").Text="无法读取记录";Error(e);
        }finally{loading=false;grid.IsEnabled=true;}
    }
    IEnumerable<T> InRange(){
        var now=DateTime.Today;
        int days=new[]{0,7,14,30}[Math.Max(0,period.SelectedIndex)];
        string q=search.Text.Trim();
        return data.Topics.Where(t=>t.Memo.Archived==(view.SelectedIndex==3) &&
           (days==0 || t.Last.Date>=now.AddDays(1-days)) &&
           (q==""||t.Search.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0));
    }
    IEnumerable<T> Results(){
        return InRange().Where(t=>(view.SelectedIndex!=0 || t.Important) &&
            (view.SelectedIndex!=2 || (!t.Memo.Closed && t.Memo.Next!="")) &&
            (view.SelectedIndex!=4 || t.Collected));
    }
    void Filter(string preferred=null){
        if(loading||data==null)return;
        var items=Results().ToList();
        string id=preferred??(current==null?"":current.Key);
        var candidate=items.FirstOrDefault(t=>t.Key==id)??items.FirstOrDefault();
        if(candidate!=current && !Leave())return;
        if(candidate!=current || !dirty)Select(candidate);
        DrawList(items);
    }
    static TextBlock Readable(string value,double size,string color,bool bold=false){
        return new TextBlock{Text=value,FontSize=size,Foreground=Ink(color),
            FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,
            LineHeight=size+6,MaxHeight=2*(size+6),TextTrimming=TextTrimming.CharacterEllipsis};
    }
    void Switch(int index,string id=null){
        if(!Leave())return;
        loading=true;view.SelectedIndex=index;loading=false;Filter(id);
    }
    Button LinkTo(string text,int index){
        var b=new Button{Content=text,Background=Brushes.White,Margin=new Thickness(2,4,4,3),Foreground=Ink("#254B40"),
            HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(13,11,12,11)};
        b.Click+=(o,e)=>Switch(index);
        return b;
    }
    // Only preview deliberately collected images. Screen samples stay closed until requested.
    static void Picture(StackPanel panel,E item,int size){
        if(item==null || (item.Source.Kind!="主动放入" && item.Source.Kind!="图片" && item.Source.Kind!="文件"))return;
        if(!new[]{".png",".jpg",".jpeg",".bmp"}.Contains(Path.GetExtension(item.File).ToLowerInvariant()))return;
        var image=new Image{HorizontalAlignment=HorizontalAlignment.Left,Stretch=Stretch.Uniform,
            MaxHeight=size,Margin=new Thickness(0,0,0,8),Visibility=Visibility.Collapsed};
        panel.Children.Add(image);
        panel.Loaded+=async(o,args)=>{
            if(image.Source!=null)return;
            try{
                var src=await Task.Run(()=>{
                    var info=new FileInfo(item.File);
                    if(!info.Exists || info.Length>25000000 || (info.Attributes & (FileAttributes.Offline|FileAttributes.ReparsePoint))!=0)return null;
                    using(var input=File.OpenRead(item.File)){
                        var bmp=new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();bmp.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth=360;bmp.StreamSource=input;bmp.EndInit();bmp.Freeze();
                        return bmp;
                    }
                });
                if(src!=null && panel.IsLoaded){image.Source=src;image.Visibility=Visibility.Visible;}
            }catch(Exception){/* The link to the original stays usable if decoding fails. */}
        };
    }
    void Overview(){
        var recent=Find<StackPanel>("Recent");recent.Children.Clear();
        Label("EmptyTitle").Text="没有匹配的记录";
        Label("EmptyTip").Text="试试其他时间或关键词。";
        if(view.SelectedIndex!=0 || search.Text.Trim()!="")return;
        var topics=InRange().ToList();
        var items=topics.SelectMany(x=>x.Items).ToList();
        Label("EmptyTitle").Text="暂时没有明确的工作事项";
        if(items.Count==0){Label("EmptyTip").Text="这个时段还没有可查看的材料。";return;}
        int words=items.Count(x=>x.Source.Kind=="文字"),screens=items.Count(x=>x.Source.Kind=="画面");
        int files=items.Count-words-screens;
        var stats=new List<string>();
        if(words>0)stats.Add(words+" 段文字");
        if(files>0)stats.Add(files+" 份图片或文件");
        if(screens>0)stats.Add(screens+" 张屏幕画面");
        Label("EmptyTip").Text="已保留 "+String.Join("、",stats)+"。浏览网页和打开应用不会单独算作工作。";
        var cards=topics.Where(x=>x.Collected && x.Items.Any(i=>i.Excerpt.Length>=6 || i.Source.Kind=="文件" ||
            i.Source.Kind=="主动放入" || i.Source.Kind=="图片")).GroupBy(x=>x.Headline).Select(g=>g.First()).Take(3).ToList();
        if(cards.Count==0)return;
        recent.Children.Add(new TextBlock{Text="最近收集",FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,8)});
        foreach(var t in cards){
            var content=new StackPanel();
            Picture(content,t.Items.FirstOrDefault(i=>i.Source.Kind!="画面"),96);
            content.Children.Add(Readable(t.Headline,16,"#302F2A",true));
            var caption=Readable(t.Summary+(t.Short==""?"":"   ·   "+t.Short),12,"#746D61");caption.Margin=new Thickness(0,8,0,0);
            content.Children.Add(caption);
            var b=new Button{Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Padding=new Thickness(18,16,18,16),Background=Ink("#F7F7F3"),Margin=new Thickness(0,5,0,5),ToolTip="查看原始材料"};
            b.Click+=(o,e)=>Switch(4,t.Key);
            recent.Children.Add(b);
        }
        recent.Children.Add(new TextBlock{Text="点开一条材料，就能把它记为工作事项。",Foreground=Ink("#706E64"),Margin=new Thickness(0,12,0,0),TextWrapping=TextWrapping.Wrap});
    }
    void DrawList(List<T> items){
        list.Children.Clear();
        foreach(var t in items) {
            var body=new StackPanel();
            body.Children.Add(Readable(t.Headline,15,"#302F2A",true));
            if(t.Short!=""){
                var line=Readable(t.Short,13,t.Short.StartsWith("待办")?"#216650":"#605B53");
                line.Margin=new Thickness(0,4,0,0);body.Children.Add(line);
            }
            body.Children.Add(new TextBlock {Text=t.Summary,FontSize=12,Foreground=Ink("#746D61"),Margin=new Thickness(0,6,0,0)});
            var b=new Button{Content=body,Background=Ink(current==t?"#FFE8C6":"#F7F7F3"),Padding=new Thickness(12,11,12,11),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=t.Headline,Margin=new Thickness(0,1,3,2)};
            b.Click+=(s,e)=>{if(current!=t && Leave()){Select(t);DrawList(Results().ToList());}};
            list.Children.Add(b);
        }
        if(view.SelectedIndex==0){
            var all=InRange().ToList();
            if(all.Any(t=>!t.Important)){
                list.Children.Add(new TextBlock{Text="回看原始记录",Foreground=Ink("#73695F"),Margin=new Thickness(6,18,0,6),FontSize=13});
                int clips=all.Count(t=>t.Collected);
                if(clips>0)list.Children.Add(LinkTo("摘录与文件  ·  "+clips,4));
                list.Children.Add(LinkTo("全部线索  ·  "+all.Count,1));
            }
        }
        Label("Totals").Text=items.Count+" 项  ·  本机资料"+(data.Unreadable>0?"  ·  "+data.Unreadable+" 天未能读取":"");
    }
    void Select(T t){
        Cancel();
        current=t;editing=true;
        draftBefore=null;
        ShowPart(Find<Grid>("Detail"),t!=null);
        ShowPart(Find<ScrollViewer>("Empty"),t==null);
        if(t==null)Overview();
        ModelLabel();
        sources.Children.Clear();
        if(t!=null) {
            title.Text=t.Headline;progress.Text=t.Memo.Progress;decision.Text=t.Memo.Decision;next.Text=t.Memo.Next;done.IsChecked=t.Memo.Closed;
            Label("DetailTitle").Text=t.Memo.Written?"工作事项":t.Important?"待核对的事项":"原始线索";
            AutoMemory.Entry excerpt;
            var detail=t.Explanation;
            if(excerpts.TryGetValue(t.Key,out excerpt) && excerpt.FromDocument && !String.IsNullOrWhiteSpace(excerpt.Summary) &&
                excerpt.Sources!=null && excerpt.Sources.All(id=>t.Items.Any(i=>i.Id==id)))
                detail="AI 摘录　"+excerpt.Summary;
            Label("Explanation").Text=detail;
            ShowPart(Label("Explanation"),detail!="");
            Find<Expander>("Editor").IsExpanded=progress.Text!="" || decision.Text!="" || next.Text!="";
            Btn("Save").Content=t.Memo.Written?"保存记录":"记为工作事项";
            status.Text=t.Memo.Archived?"已归档":t.Memo.Written?"已保存到本机":"";
            Label("Subtitle").Text=t.Summary+(t.Memo.Closed && t.NewEvidence?"，请核对是否需要继续跟进":"");
            Label("SourceCount").Text=t.Items.Count+" 条依据";
            ai.IsEnabled=t.Items.Count>0;
            shown=0;AppendSources();
            Find<ScrollViewer>("Scroll").ScrollToTop();
        }
        editing=false;dirty=false;
    }
    void AppendSources() {
        if(current==null)return;
        foreach(var item in current.Items.Skip(shown).Take(10)){
            var row=new DockPanel {Margin=new Thickness(0,0,0,5)};
            var edit=new Button{Content="调整",Background=Ink("#FFFFFF"),Foreground=Ink("#73695F"),Padding=new Thickness(9,5,9,5)};
            DockPanel.SetDock(edit,Dock.Right);row.Children.Add(edit);edit.Click+=(o,e)=>Adjust(item,edit);
            var lines=new StackPanel();
            Picture(lines,item,130);
            var text=WorkSignal.EvidenceLabel(item);
            lines.Children.Add(Readable(text,14,"#302F2A"));
            var origin=item.Source.Kind=="文字" && !MemoryModel.Private(item.Source.Title)?item.Source.Title:item.Reason;
            lines.Children.Add(new TextBlock{Text=item.Time.ToString("yyyy/MM/dd HH:mm")+"   ·   "+item.Source.Kind+"   ·   "+
              (data.Changes.Links.ContainsKey(item.Id)?"手动调整":origin),TextTrimming=TextTrimming.CharacterEllipsis,
              FontSize=12,Foreground=Ink("#766D60"),Margin=new Thickness(0,4,0,0)});
            var open=new Button {Content=lines,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(10,8,10,8),ToolTip="查看材料"};
            open.Click+=(o,e)=>Preview(item);
            row.Children.Add(open);sources.Children.Add(row);shown++;
        }
        ShowPart(Btn("MoreSources"),shown<current.Items.Count);
    }
    void Preview(E item) {
        if(!File.Exists(item.File)){status.Text="材料已移动或删除";return;}
        var win=new Window{Owner=this,Title=item.Name,Width=Math.Min(940,SystemParameters.WorkArea.Width-70),
            Height=Math.Min(685,SystemParameters.WorkArea.Height-75),WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new DockPanel{Margin=new Thickness(18)};
        var locate=new Button{Content="在文件夹中查看",HorizontalAlignment=HorizontalAlignment.Right,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,10,0,0)};
        locate.Click+=(o,e)=>{try{Process.Start("explorer.exe","/select,\""+item.File+"\"");}catch(Exception ex){Error(ex);}};
        DockPanel.SetDock(locate,Dock.Bottom);panel.Children.Add(locate);
        try {
            string ext=Path.GetExtension(item.File).ToLowerInvariant();
            if(new[]{".png",".jpeg",".jpg",".bmp",".gif"}.Contains(ext)){
                var bmp=new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();bmp.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth=1680;bmp.UriSource=new Uri(item.File);bmp.EndInit();bmp.Freeze();
                panel.Children.Add(new Image{Source=bmp,Stretch=Stretch.Uniform});
            } else {
                var file=CabinetPreview.FromFile(item.File);
                if(file.Image!=null)panel.Children.Add(new Image{Source=file.Image,Stretch=Stretch.Uniform});
                else panel.Children.Add(new TextBox{Text=file.Text??"暂无预览",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=16,Padding=new Thickness(14)});
            }
            win.Content=panel;
            win.ShowDialog();
        }catch(Exception ex){Error(ex);}
    }
    bool SaveChanges() {
        if(current==null)return true;
        string name=title.Text.Trim();
        if(name==""){status.Text="请填写事项名称";return false;}
        var note=new WorkMemory.Note{Name=name,Progress=progress.Text.Trim(),Decision=decision.Text.Trim(),Next=next.Text.Trim(),
           Closed=done.IsChecked==true,Archived=current.Memo.Archived,Through=current.Version};
        try{
            string id=current.Key;
            data.Edit(ed=>ed.Notes[id]=note);
            bool learned=true;
            try{
                Corrections.Learn(folder,id,current.Version,draftBefore??current.Memo.Progress,note.Progress);
                Corrections.Learn(folder,id,current.Version,current.Memo.Decision,note.Decision);
                Corrections.Learn(folder,id,current.Version,current.Memo.Next,note.Next);
            }catch(Exception){learned=false;}
            current=data.Topics.First(t=>t.Key==id);
            Select(current);
            if(!learned)status.Text="记录已保存，偏好未更新";
            DrawList(Results().ToList());
            return true;
        }catch(Exception e){Error(e);return false;}
    }
    static MenuItem Command(ItemsControl menu,string caption,Action call) {
        var item=new MenuItem {Header=caption,Padding=new Thickness(7,5,7,5)};
        item.Click+=(o,e)=>call();menu.Items.Add(item);return item;
    }
    void Change(Action<WorkMemory.Edits> edit,string destination){
        if(!Leave())return;
        try{data.Edit(edit);Filter(destination);}catch(Exception e){Error(e);}
    }
    void Adjust(E item,Button owner) {
        var menu=new ContextMenu{PlacementTarget=owner};
        var choices=new MenuItem{Header="关联到已有事项",Padding=new Thickness(7,5,7,5)};
        menu.Items.Add(choices);
        foreach(var topic in data.Topics.Where(x=>x.Key!=current.Key && !x.Memo.Archived))
            Command(choices,topic.Headline+"  ·  "+topic.Last.ToString("MM/dd HH:mm"),()=>Change(ed=>ed.Links[item.Id]=topic.Key,topic.Key));
        choices.IsEnabled=choices.Items.Count>0;
        string separate="single-"+item.Id;
        Command(menu,"单独作为一件事",()=>Change(ed=>ed.Links[item.Id]=separate,separate));
        if(data.Changes.Links.ContainsKey(item.Id))Command(menu,"恢复自动关联",()=>Change(ed=>ed.Links.Remove(item.Id),item.Auto));
        menu.IsOpen=true;
    }
    void Actions(){
        var menu=new ContextMenu{PlacementTarget=Btn("More")};
        string id=current.Key;
        Command(menu,current.Memo.Archived?"取消归档":"归档",()=>Change(ed=>{
            WorkMemory.Note note;
            if(!ed.Notes.TryGetValue(id,out note))ed.Notes[id]=note=new WorkMemory.Note{Name=current.Headline};
            note.Archived=!note.Archived;
        },null));
        Command(menu,"忘记这条记忆…",()=>{
            if(MessageBox.Show(this,"移除这条事项的笔记和关联，保留所有原始文件及工作片段。继续吗？","忘记这条记忆",MessageBoxButton.OKCancel,
                MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            try{dirty=false;data.Forget(current);Filter();}catch(Exception e){Error(e);}
        });
        menu.IsOpen=true;
    }
    void Copy() {
        try{
            var result=new StringBuilder(title.Text);
            var instructions=Instructions(current);
            if(instructions!="")result.AppendLine().Append("工作偏好　").Append(instructions);
            if(progress.Text!="")result.AppendLine().Append("进展　").Append(progress.Text);
            if(decision.Text!="")result.AppendLine().Append("决定　").Append(decision.Text);
            if(next.Text!="")result.AppendLine().Append("下一步　").Append(next.Text);
            if(!current.Memo.Written)result.AppendLine().Append("未核对的线索　").Append(current.Explanation);
            if(done.IsChecked==true)result.AppendLine().Append("已办结");
            if(current.NewEvidence)result.AppendLine().Append("有新材料待核对");
            foreach(var entry in current.Items.Take(10))result.AppendLine().Append(entry.Time.ToString("yyyy-MM-dd HH:mm ")).Append(entry.File);
            Clipboard.SetText(result.ToString());status.Text="已复制记录和最多 10 条来源路径";
        }catch(Exception e){Error(e);}
    }
    string Instructions(T topic){return InstructionsFor(folder,topic);}
    internal static string InstructionsFor(string folder,T topic) {
        var prefs=Preferences.Read(folder);
        var keys=topic.Items.Select(Routine.Identify).Concat(topic.Items.Select(i=>Routine.KeyFor(i.Source.Title)))
            .Concat(new[]{Routine.KeyFor(topic.Name)}).Where(k=>k!=null).Distinct().ToList();
        string id=keys.FirstOrDefault(k=>prefs.For(k)!="");
        if(id==null){
            var hits=prefs.Accepted.Keys.Where(k=>k.StartsWith("主题/") && keys.Any(s=>s.Contains(k.Substring(3)))).Take(2).ToList();
            if(hits.Count==1)id=hits[0];
        }
        return Corrections.Guidance(folder)+"\n"+prefs.Instructions(id);
    }
    void ModelLabel(){
        if(job!=null)return;
        try{Label("AiTip").Text=ModelService.Load().Label;}
        catch(Exception){Label("AiTip").Text="请检查大模型设置";}
    }
    void OpenArchive(string key=null){
        if(WindowState==WindowState.Normal && Width<970){
            double old=Width;
            Width=Math.Min(1060,SystemParameters.WorkArea.Width-35);
            Left=Math.Max(SystemParameters.WorkArea.Left,Left-(Width-old)/2);
        }
        ShowPart(Find<Border>("Home"),false);
        ShowPart(Find<Grid>("Archive"),true);
        loading=true;view.SelectedIndex=1;period.SelectedIndex=0;search.Clear();loading=false;
        Reload(key);
    }
    internal void UpdateHome(){
        var panel=Find<StackPanel>("Highlights");
        if(Find<Border>("Home").Visibility!=Visibility.Visible)return;
        DrawHelp();
        panel.Children.Clear();
        try{
            var service=ModelService.Load();

            var status=Label("ModelState");
            status.Text=!service.Automatic?"自动整理已关闭":AutoMemory.Message!=""?"模型暂不可用，仍可在本机核对文件":
                AutoMemory.Busy?"正在核对新材料…":ConversationHelp.Warning!=""?ConversationHelp.Warning:
                ConversationHelp.Activity==""?"等待新材料":ConversationHelp.Activity;
            status.ToolTip=service.Label;
            var learned=Corrections.Active(folder);
            if(learned.Length>0){
                panel.Children.Add(new TextBlock{Text="下次起草时会注意",FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,18,0,9)});
                foreach(var rule in learned)panel.Children.Add(Readable(Corrections.Rules[rule],14,"#27503E"));
            }
            if(panel.Children.Count==0 && Find<StackPanel>("Prepared").Children.Count==0){
                panel.Children.Add(new TextBlock{Text=service.Automatic?"有新结果时，小橘会提醒你。":"可以在大模型设置中开启自动整理。",FontSize=19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,
                    Foreground=Ink("#284B40"),Margin=new Thickness(0,30,0,12)});
                if(service.Automatic)panel.Children.Add(new TextBlock{Text=service.Conversation?"同一件事反复修改时，小橘会把需要保留的要求整理成一段可以带到新对话里的文字。":"拖入同一表格的两个版本，小橘会按编号核对差异。",FontSize=14,Foreground=Ink("#63776F"),TextWrapping=TextWrapping.Wrap});
            }
        }catch(Exception){Label("ModelState").Text="无法读取摘要，请检查设置或查看全部记录。";}
    }
    internal void Home(){
        if(!Leave())return;
        ShowPart(Find<Border>("ProjectView"),false);
        Cancel();
        ShowPart(Find<Grid>("Archive"),false);
        ShowPart(Find<Border>("Home"),true);
        UpdateHome();
    }
    async void Summarize(){
        if(job!=null){Cancel();Label("AiTip").Text="已取消";return;}
        var service=ModelSettings.ForUse(this,"当前事项标题、相关偏好和最多 6 份材料的文字摘录（含图片识别文字）");
        if(service==null)return;
        var token=job=new CancellationTokenSource();
        var topic=current;
        ai.Content="取消";Label("AiTip").Text="正在读取材料并生成草稿…";
        try {
            var result=await Task.Run(()=>MemoryModel.Draft(topic,token.Token,Instructions(topic),service));
            if(token.IsCancellationRequested||topic.Key!=current.Key)return;
            Label("AiTip").Text="已选取 "+result.Ids.Count+" 条材料。";
            DraftDialog(result);
        } catch(OperationCanceledException){}catch(Exception ex){if(!token.IsCancellationRequested)Error(ex);}
        finally{if(job==token)Cancel();token.Dispose();}
    }
    void DraftDialog(MemoryModel.Result result){
        var win=new Window {Owner=this,Title="AI · 核对工作记录",Width=Math.Min(620,ActualWidth-40),Height=Math.Min(630,ActualHeight-22),WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new DockPanel { Margin=new Thickness(22) };
        win.Content=panel;
        var header=new TextBlock{Text=result.Draft==""?"请核对原始摘录":"核对草稿后再放入进展",FontWeight=FontWeights.Bold,FontSize=20};
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        var warning=new TextBlock {Text=result.Warning+"  "+result.Ids.Count+" 条材料 · 文字识别可能有误。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
        DockPanel.SetDock(warning,Dock.Top);panel.Children.Add(warning);
        var body=new TextBox{Text=result.Draft,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,FontSize=15,Padding=new Thickness(9),Height=128,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(body,Dock.Top);panel.Children.Add(body);
        var ok=new Button {Content="追加到进展",HorizontalAlignment=HorizontalAlignment.Right,Padding=new Thickness(16,9,16,9),Margin=new Thickness(0,12,0,0),IsEnabled=body.Text.Trim()!=""};
        body.TextChanged+=(o,e)=>ok.IsEnabled=body.Text.Trim()!="";
        ok.Click+=(o,e)=>win.DialogResult=true;
        DockPanel.SetDock(ok,Dock.Bottom);panel.Children.Add(ok);
        panel.Children.Add(new TextBox{Text=result.Sources,IsReadOnly=true,FontSize=13,Background=Ink("#F7F7F3"),Padding=new Thickness(10),BorderThickness=new Thickness(0),
            Margin=new Thickness(0,15,0,0),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        if(win.ShowDialog()==true){
            if(result.Draft!="")draftBefore=(progress.Text.TrimEnd()+"\n"+result.Draft).Trim();
            progress.Text=(progress.Text.TrimEnd()+"\n"+body.Text.Trim()).Trim();
            Find<Expander>("Editor").IsExpanded=true;
        }
    }
}
