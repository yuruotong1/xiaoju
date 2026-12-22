using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Collections.Generic;
class ChatCheck {
 static void Snap(FrameworkElement g,string n){
    g.UpdateLayout();
    var bmp=new RenderTargetBitmap((int)g.ActualWidth,(int)g.ActualHeight,96,96,PixelFormats.Pbgra32);
    bmp.Render(g);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
    using(var f=File.Create("tests/"+n+".png"))png.Save(f);
 }
 static void Must(bool ok,string why){if(!ok)throw new Exception(why);}
 static ProjectIndex.Direction P(string id,string name,string result){
   return new ProjectIndex.Direction{id=id,name=name,terms=new string[0],brief=result,origin="工作记录",latest=DateTime.Today.ToString("yyyy-MM-dd"),highlights=new[]{result},changes=new[]{result},
    items=new[]{new ProjectIndex.Item{kind="工作记录",day=DateTime.Today.ToString("yyyy-MM-dd"),title=name,excerpts=new[]{result,@"密码 abc123",@"私人路径 X:\不可发送"}}}};
 }
 [STAThread]static int Main(string[] args){
  var app=new Application();
  string root=Path.GetFullPath("tests/fixture");
  var project=P("a","青山计划","移动端支付测试未通过，上线日期从6月5日推迟到6月12日。小林负责6月10日复测。");
  var state=new ProjectIndex.Result{projects=new[]{project,P("b","南山展会","赵明负责场地预订。")}};
  ProjectIndex.Latest=state;
  var m=new ProjectChat(root,()=>{}){ShowInTaskbar=false,Opacity=0};
  int exit=1;
  app.Startup+=async(o,e)=>{
   try{
    var empty=P("c","示例项目","示例项目.pptx");
    empty.items=new[]{new ProjectIndex.Item{day=DateTime.Today.ToString("yyyy-MM-dd"),kind="打开文档",title="示例项目.pptx"},new ProjectIndex.Item{kind="收集文件",title="示例项目.pdf"}};
    var filtered=ProjectQuestions.Retrieve(new ProjectIndex.Result{projects=new[]{empty}},"c","有什么进展？",new List<ProjectQuestions.Turn>(),root);
    Must(filtered.Count==0,"no title fallback");
    string noise="12月21日打开过示例项目.pptx [13]，但记录里没有说明这次做了什么。";
    Must(ProjectQuestions.Substance(noise)=="" && ProjectQuestions.Substance(noise+"评审改为周二。")=="评审改为周二。","noise");
    Console.WriteLine("PASS: no open-only updates or filler");
    var data=ProjectQuestions.Retrieve(state,"","青山计划为什么延期？",new List<ProjectQuestions.Turn>(),root);
    Must(data.Count==1&&!data[0].Contains("赵明"),"scope");
    var first=new ProjectQuestions.Turn{question="为什么延期？",answer="支付测试",sources=data};
    Must(ProjectQuestions.Retrieve(state,"","谁负责？",new[]{first},root).Count==1,"followup scope");
    Must(ProjectQuestions.Retrieve(state,"a","昨天有什么进展？",new[]{first},root).Count==0,"time");
    string prompt=new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(ProjectQuestions.Prompt("谁负责？",data,new[]{first}));
    Must(!prompt.Contains("密码")&&!prompt.Contains("私人路径")&&prompt.Contains("小林")&&prompt.Contains("assistant"),"safety");
    Console.WriteLine("PASS: scoped retrieval, followup, date, privacy");
    m.Open("a");await Task.Delay(260);
    var g=(Grid)m.Content;
    Func<string,Button> B=n=>(Button)g.FindName(n);
    var ask=(TextBox)g.FindName("Input");var messages=(StackPanel)g.FindName("Messages");
    var error=(TextBlock)g.FindName("Notice");
    Snap(g,"ChatWelcome");
    ask.Text="待发送草稿";m.Open("b");Must(ask.Text=="","switch draft");
    m.Open("a");Must(ask.Text=="待发送草稿","restore draft");
    if(args.Contains("--live-model")){
      foreach(var q in new[]{"为什么延期？","那谁负责复测，什么时候做？"}){
        ask.Text=q;B("Send").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<960&&B("Send").Content.ToString()=="■";i++)await Task.Delay(100);
        Must(error.Text=="",error.Text);
        string text=messages.Children.OfType<TextBox>().Last().Text;
        Console.WriteLine("Answer: "+text.Substring(0,Math.Min(170,text.Length)));
        Must(text.Contains(q.StartsWith("那")?"小林":"支付"),"model reply");
      }
      Snap(g,"ChatAnswer");
      m.Open("b");Must(messages.Children.Count==0,"no cross talk");
      m.Open("a");Must(messages.Children.OfType<TextBox>().Count()==2,"recover rounds");
      B("Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Must(messages.Children.Count==0,"clear chat");
    }
    m.Open("");Snap(g,"ChatAll");
    Console.WriteLine("PASS: project chat UI");exit=0;
   }catch(Exception ex){Console.WriteLine(ex.ToString());}
   finally{app.Shutdown();}
  };
  app.Run();return exit;
 }
}