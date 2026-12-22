using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Markup;

internal class RoutineWindow:Window {
    readonly string root,initial;
    readonly Dictionary<string,string> suggestions;
    readonly Grid grid;
    Preferences prefs;
    List<Routine> rows;
    Routine active;
    readonly TextBox general,specific;
    readonly ComboBox chooser;
    readonly CheckBox mute;
    readonly Button optimize,save,copy;
    CancellationTokenSource cancel;
    bool setting=true,dirty;
    X Get<X>(string id) where X:class{return grid.FindName(id) as X;}
    TextBlock L(string id){return Get<TextBlock>(id);}
    public RoutineWindow(string folder,string selected,Dictionary<string,string> cache) {
        root=folder;initial=selected;suggestions=cache;
        Title="小橘 · 重复工作与偏好";
        Width=Math.Min(700,SystemParameters.WorkArea.Width-30);
        Height=Math.Min(796,SystemParameters.WorkArea.Height-28);
        MinWidth=Math.Min(530,Width);MinHeight=Math.Min(510,Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        using(var file=typeof(Cabinet).Assembly.GetManifestResourceStream("Routines.xaml"))
            grid=(Grid)XamlReader.Load(file);
        Content=grid;
        chooser=Get<ComboBox>("Choose");general=Get<TextBox>("General");specific=Get<TextBox>("Specific");
        mute=Get<CheckBox>("Mute");
        optimize=Get<Button>("Optimize");save=Get<Button>("Save");copy=Get<Button>("Copy");
        save.Click+=(o,e)=>Save();
        Get<Button>("Add").Click+=(o,e)=>AddRoutine();
        Get<TextBox>("NewName").TextChanged+=(o,e)=>L("NewTip").Visibility=Get<TextBox>("NewName").Text.Length==0?Visibility.Visible:Visibility.Hidden;
        copy.Click+=(o,e)=>{
            try{
                string prompt=active==null?"请遵循我的工作偏好":active.Prompt(new Preferences());
                prompt+="\n起草前请注意\n"+Corrections.Guidance(root)+"\n我的要求优先\n"+(general.Text+"\n"+specific.Text).Trim();
                Clipboard.SetText(prompt.Trim());
                L("Status").Text="已复制给 AI 的工作要求，不含原始材料";
            }catch(Exception){L("Status").Text="剪贴板正忙，请重试";}
        };
        Get<Button>("ModelSettings").Click+=(o,e)=>new ModelSettings{Owner=this}.ShowDialog();
        optimize.Click+=(o,e)=>Optimize();
        Get<Button>("Adopt").Click+=(o,e)=>{
            if(active!=null && !specific.Text.Contains(active.Recipe))
                specific.Text=(specific.Text.Trim()+"\n"+active.Recipe).Trim();
            L("Status").Text="已放入偏好，保存后才生效";
        };
        general.TextChanged+=(o,e)=>Dirty();specific.TextChanged+=(o,e)=>Dirty();mute.Click+=(o,e)=>Dirty();
        chooser.SelectionChanged+=(o,e)=>{
            if(setting || chooser.SelectedIndex<0)return;
            if(!Leave()){
                setting=true;chooser.SelectedIndex=rows.IndexOf(active);setting=false;return;
            }
            Select(rows[chooser.SelectedIndex]);
        };
        Loaded+=(o,e)=>LoadRows();
        Closing+=(o,e)=>{if(!Leave()){e.Cancel=true;return;}Cancel();};
    }
    void Dirty(){if(!setting){dirty=true;L("Status").Text="有未保存的偏好";}}
    bool Leave(){
        if(!dirty)return true;
        var r=MessageBox.Show(this,"保存刚修改的偏好吗？","工作偏好",MessageBoxButton.YesNoCancel);
        if(r==MessageBoxResult.No){dirty=false;general.Text=prefs.General;dirty=false;return true;}
        return r==MessageBoxResult.Yes && Save();
    }
    void Cancel(){if(cancel!=null)cancel.Cancel();cancel=null;optimize.IsEnabled=true;}
    void ShowLearned(){
        var list=Get<StackPanel>("Learned");list.Children.Clear();
        foreach(var id in Corrections.Active(root)){
            var line=new DockPanel{Margin=new Thickness(0,3,0,4)};
            var remove=new Button{Content="不再使用",Padding=new Thickness(9,6,9,6)};
            DockPanel.SetDock(remove,Dock.Right);
            remove.Click+=(o,e)=>{
                try{Corrections.Reject(root,id);ShowLearned();}
                catch(Exception){L("Status").Text="暂时无法更新偏好";}
            };
            line.Children.Add(remove);
            line.Children.Add(new TextBlock{Text="已学会  ·  "+Corrections.Rules[id],TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            list.Children.Add(line);
        }
    }
    async void LoadRows(){
        grid.IsEnabled=false;
        try{
            prefs=Preferences.Read(root);
            ShowLearned();
            rows=await Task.Run(()=>{var d=new WorkMemory(root);d.Load(true);return Routine.Discover(d,prefs);});
            general.Text=prefs.General;
            foreach(var row in rows)chooser.Items.Add(row.Name+"  ·  "+row.CountLabel);
            int n=rows.FindIndex(x=>x.Key==initial);
            if(n<0 && rows.Count>0)n=0;
            chooser.SelectedIndex=n;
            if(n>=0)Select(rows[n]);
            else {
                chooser.Visibility=Visibility.Collapsed;
                Get<StackPanel>("Details").Visibility=Visibility.Collapsed;
                L("Overview").Text="暂时没有足够的重复证据。可以先写下希望小橘记住的通用偏好。";
                Get<Expander>("NewItem").IsExpanded=true;
            }
            setting=false;grid.IsEnabled=true;
        } catch(Exception ex) {L("Overview").Text="读取失败，原文件未改动。"+ex.Message;}
    }
    void AddRoutine(){
        var name=Get<TextBox>("NewName");
        var routine=Routine.ForName(name.Text.Trim());
        if(routine==null){L("Status").Text="请填写更具体的工作名称";return;}
        if(!Leave())return;
        var i=rows.FindIndex(x=>x.Key==routine.Key);
        if(i<0){i=rows.Count;rows.Add(routine);chooser.Items.Add(routine.Name+"  ·  手动设置");}
        setting=true;
        chooser.Visibility=Visibility.Visible;
        Get<StackPanel>("Details").Visibility=Visibility.Visible;
        chooser.SelectedIndex=i;
        name.Clear();
        Get<Expander>("NewItem").IsExpanded=false;
        Select(rows[i]);specific.Focus();
        L("Status").Text="写好偏好后点击保存";
    }
    void Select(Routine row){
        setting=true; Cancel(); active=row;
        L("Overview").Text="近 60 天发现 "+rows.Count(x=>x.Recurring)+" 种重复线索。连续操作合为一次，重复出现不等于你喜欢这样做。";
        L("Signal").Text=row.CountLabel+"　"+row.Signal;
        L("Evidence").Text=String.Join("\n",row.Visits.AsEnumerable().Reverse().Take(4).Select(v=>v[0].Time.ToString("MM/dd HH:mm")+
            (v.Count>1?" – "+v.Last().Time.ToString("HH:mm"):"")+"　"+String.Join(" → ",v.Select(e=>e.Source.Label).Distinct())+"　·　"+v.Count+" 条依据"));
        L("Evidence").ToolTip=String.Join("\n",row.Visits.AsEnumerable().Reverse().Take(6).Select(v=>v[0].Time.ToString("yyyy/MM/dd HH:mm")+"　"+v[0].Source.Title));
        string step;
        if(suggestions.TryGetValue(row.Key+"|"+row.Signal,out step) && row.Choices.Contains(step))row.Focus=step;
        specific.Text=prefs.For(row.Key);
        mute.IsChecked=prefs.Muted.Contains(row.Key);
        dirty=setting=false;
        L("Status").Text=mute.IsChecked==true?"此类工作不再提示":"";
        Display();
    }
    void Display(){
        L("Step").Text=(active.Focus!=null?"AI 建议　":"可尝试　")+active.Step;
        L("Recipe").Text=active.Recipe;
        optimize.Content=active.Focus==null?"用 AI 优化":"重新建议";
    }
    async void Optimize(){
        var service=ModelSettings.ForUse(this,"操作类型、重复频次和候选做法");
        if(service==null)return;
        Cancel();var token=cancel=new CancellationTokenSource();
        optimize.IsEnabled=false;optimize.Content="正在分析…";
        Routine which=active;
        try {
            var selected=await Task.Run(()=>MemoryModel.ChooseStep(which.CountLabel+" "+which.Signal,which.Choices,token.Token,service));
            if(!token.IsCancellationRequested){
                suggestions[which.Key+"|"+which.Signal]=which.Focus=selected;
                L("Status").Text="仅使用操作类型与频次，未读取原文";
            }
        }catch(Exception ex){if(!token.IsCancellationRequested)L("Status").Text=ModelService.Error(ex)+" 仍可使用本地建议。";}
        finally{if(cancel==token){Cancel();Display();}token.Dispose();}
    }
    bool Save(){
        try{
            if(active!=null && active.Visits.Count==0 && specific.Text.Trim()=="" && prefs.For(active.Key)==""){
                L("Status").Text="请输入这类工作的偏好";return false;
            }
            var p=Preferences.Read(root);
            p.General=general.Text.Trim();
            if(active!=null){
                if(specific.Text.Trim()=="")p.Accepted.Remove(active.Key);else p.Accepted[active.Key]=specific.Text.Trim();
                p.Muted.Remove(active.Key);
                if(mute.IsChecked==true)p.Muted.Add(active.Key);
            }
            p.Write(root);prefs=p;dirty=false;L("Status").Text="已保存在本机";return true;
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"保存失败");return false;}
    }
}
