using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ModelSettings:Window {
    readonly Grid grid;
    readonly ComboBox model;
    readonly PasswordBox key;
    readonly TextBox address;
    readonly string path;
    readonly string[] names={ModelService.DefaultName,""},urls={ModelService.DefaultUrl,""};
    readonly bool[] automatic={true,false};
    string secret="",bound="";
    int mode=-1;
    bool filling;
    CancellationTokenSource job;
    internal static bool EditingKey {get;private set;}
    X Find<X>(string id) where X:class{return grid.FindName(id) as X;}
    TextBlock Label(string id){return Find<TextBlock>(id);}
    Button ButtonFor(string id){return Find<Button>(id);}
    internal static ModelService ForUse(Window owner,string scope){
        ModelService service;
        try{service=ModelService.Load();}
        catch(InvalidDataException e){MessageBox.Show(owner,e.Message,"大模型设置");return null;}
        if(service.Compatible){
            string notice="服务地址　"+service.Address+"\n模型　"+service.Name+"\n\n本次会发送"+scope+"。不会发送原图和文件原件。请确认你信任这个服务。";
            if(MessageBox.Show(owner,notice,"确认本次发送",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return null;
        }
        return service;
    }
    internal ModelSettings(string config=null){
        path=config;
        Title="小橘 · 大模型设置";
        Width=Math.Min(548,SystemParameters.WorkArea.Width-34);
        Height=Math.Min(550,SystemParameters.WorkArea.Height-30);
        MinHeight=Math.Min(460,Height);MinWidth=Math.Min(450,Width);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        using(var file=typeof(Cabinet).Assembly.GetManifestResourceStream("ModelSettings.xaml"))grid=(Grid)XamlReader.Load(file);
        Content=grid;
        address=Find<TextBox>("Address");key=Find<PasswordBox>("Key");model=Find<ComboBox>("Model");
        ModelService saved;
        string problem="";
        try{saved=ModelService.Load(path);}catch(InvalidDataException ex){saved=ModelService.Default();problem=ex.Message;}
        int index=saved.Compatible?1:0;
        names[index]=saved.Name;urls[index]=saved.Address;
        automatic[index]=saved.Automatic;
        secret=saved.Key;bound=saved.Address;
        Find<RadioButton>("Local").Checked+=(o,e)=>Switch(0);
        Find<RadioButton>("Custom").Checked+=(o,e)=>Switch(1);
        address.TextChanged+=(o,e)=>{
            if(filling)return;
            if(mode==1){Find<CheckBox>("Auto").IsChecked=false;Find<CheckBox>("Conversation").IsChecked=false;}
            model.Items.Clear();
            if(mode==1 && key.Password.Length>0 && address.Text.Trim()!=bound){
                key.Clear();secret="";Status("服务地址已更改，请重新填写密钥。");return;
            }
            Status("");
        };
        key.PasswordChanged+=(o,e)=>{if(!filling){bound=address.Text.Trim();Status("");}};
        model.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((o,e)=>{if(!filling){Find<CheckBox>("Conversation").IsChecked=false;Status("");}}));
        ButtonFor("Fetch").Click+=(o,e)=>Run(false);
        ButtonFor("Test").Click+=(o,e)=>Run(true);
        ButtonFor("Save").Click+=(o,e)=>{
            try{
                var service=Current();
                if(service.Compatible && service.Automatic && MessageBox.Show(this,
                    "开启后，记录期间会自动向 "+service.Address+" 发送近期工作标题、文件和剪贴板文字摘录、画面识别文字、偏好及重复操作统计，并汇集最近 7 天的摘录生成草稿。可能包含私人内容并产生接口费用。确认开启？",
                    "允许后台发送给此接口？",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                service.Save(path);
                if(path==null && Application.Current!=null)
                    foreach(var cabinet in Application.Current.Windows.OfType<Cabinet>().ToList())cabinet.ResetModel();
                DialogResult=true;
            }
            catch(Exception ex){Status(ex is InvalidDataException?ex.Message:"无法保存，请检查当前账户的本地设置目录。",true);}
        };
        Closed+=(o,e)=>{EditingKey=false;if(job!=null)job.Cancel();};
        Find<RadioButton>(index==0?"Local":"Custom").IsChecked=true;
        Find<CheckBox>("Conversation").IsChecked=saved.Conversation;
        if(problem!="")Status(problem,true);
        Loaded+=(o,e)=>{if(problem=="" && mode==0)Run(false);};
    }
    void Switch(int next){
        filling=true;
        if(mode>=0){names[mode]=model.Text;urls[mode]=address.Text;automatic[mode]=Find<CheckBox>("Auto").IsChecked==true;if(mode==1)secret=key.Password;}
        mode=next;EditingKey=mode==1;
        if(WindowState==WindowState.Normal){
            var area=SystemParameters.WorkArea;
            Height=Math.Min(mode==0?604:755,area.Height-30);
            if(IsLoaded)Top=area.Top+(area.Height-Height)/2;
        }
        Find<CheckBox>("Auto").IsChecked=automatic[mode];
        Find<CheckBox>("Conversation").Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        Find<CheckBox>("Conversation").IsChecked=false;
        Find<StackPanel>("KeyArea").Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        address.Text=urls[mode];key.Password=mode==1?secret:"";model.Items.Clear();model.Text=names[mode];
        Label("Example").Text=mode==0?"填写本机地址，通常无需修改。":"填写服务的基础地址，例如 https://example.com/v1";
        Label("Privacy").Text=mode==0?"材料仅在本机处理。获取列表只查看已安装的模型，不会下载。":
            "自动整理会向此接口发送工作摘录，并结合最近 7 天的摘录备好草稿。对话接续每次最多发送 600 字，可能含私人内容。设置期间暂停采集。";
        filling=false;Status("测试只发送一句问候，不读取工作资料。");
    }
    ModelService Current(){return new ModelService(mode==1,address.Text,model.Text,key.Password,Find<CheckBox>("Auto").IsChecked==true){Conversation=mode==1&&Find<CheckBox>("Conversation").IsChecked==true&&Find<CheckBox>("Auto").IsChecked==true};}
    void Status(string text,bool error=false){
        var status=Label("Status");status.Text=text;status.Foreground=error?Brushes.Firebrick:Brushes.DarkSlateGray;
    }
    async void Run(bool test){
        if(job!=null){job.Cancel();return;}
        var ticket=job=new CancellationTokenSource();
        Find<StackPanel>("Fields").IsEnabled=false;
        ButtonFor("Save").IsEnabled=false;ButtonFor("Test").Content="停止";
        try{
            var service=Current();
            Status(test?"正在等待模型回答…":"正在获取模型列表…");
            if(test){
                await Task.Run(()=>service.Test(ticket.Token));
                ticket.Token.ThrowIfCancellationRequested();
                Status("连接成功，"+service.Name+" 已返回回答。");
            }else{
                var list=await Task.Run(()=>service.Models(ticket.Token));
                ticket.Token.ThrowIfCancellationRequested();
                filling=true;model.Items.Clear();
                foreach(string name in list)model.Items.Add(name);
                model.Text=service.Name==""&&list.Length==1?list[0]:service.Name;
                filling=false;
                Status(list.Length==0?"没有找到模型，可以直接填写模型名。":"找到 "+list.Length+" 个模型。"+(list.Contains(model.Text)?"可测试连接。":"请从下拉列表选择或直接输入模型名。"));
            }
        }catch(Exception ex){Status(ticket.IsCancellationRequested?"已取消。":ModelService.Error(ex),!ticket.IsCancellationRequested);}
        finally{
            filling=false;job=null;ticket.Dispose();
            Find<StackPanel>("Fields").IsEnabled=true;ButtonFor("Save").IsEnabled=true;ButtonFor("Test").Content="测试连接";
        }
    }
}
