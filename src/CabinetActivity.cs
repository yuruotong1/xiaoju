using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.RegularExpressions;

public partial class Cabinet
{
    [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr handle,int flags);
    [DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr handle);
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server,int session,int info,out IntPtr data,out int length);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    struct SessionLevel {
        public uint Id;
        public int State,Flags;
        public long Alignment;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct SessionHeader { public uint Level; public SessionLevel Data; }
    static bool Interactive()
    {
        IntPtr buffer; int length;
        // WTS_CURRENT_SESSION, WTSSessionInfoEx. Only the level 1 header is read.
        if(!WTSQuerySessionInformation(IntPtr.Zero,-1,25,out buffer,out length))return false;
        try {
            if(length<Marshal.SizeOf(typeof(SessionHeader)))return false;
            var header=(SessionHeader)Marshal.PtrToStructure(buffer,typeof(SessionHeader));
            return header.Level==1 && header.Data.State==0 && header.Data.Flags==1;
        } finally { WTSFreeMemory(buffer); }
    }
    readonly DispatcherTimer sampling=new DispatcherTimer { Interval=TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer retryResume=new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
    readonly SemaphoreSlim serial=new SemaphoreSlim(1);
    WorkJournal journal;
    int jobs;
    bool samplePending,continuous,registered;

    void ToggleRecording()
    {
        if (continuous) { StopRecording("记录已停止");return; }
        BeginSession();
        if(continuous)Remember();
    }

    void ReleaseSessionEvents()
    {
        retryResume.Stop();
        if(registered) WTSUnRegisterSessionNotification(source.Handle);
        registered=false;
    }

    void PauseRecording()
    {
        EndSession();
        retryResume.Stop();
        record.Header="关闭持续记录（已暂停）";
        RenderState();
    }

    void SessionEvent(int message,int change)
    {
        bool session=message==0x02B1;
        if(session ? change==7 || change==2 || change==4 || change==6 : change==4) {
            PauseRecording();
        } else if(session ? change==8 || change==1 || change==3 : change==7 || change==18) {
            if(journal==null) BeginSession();
        }
    }

    void RetryResume(object sender,EventArgs e)
    {
        if (!continuous || journal!=null) { retryResume.Stop();return; }
        if (Interactive()) BeginSession();
    }

    void BeginSession()
    {
        if(journal!=null)return;
        if(!registered && !WTSRegisterSessionNotification(source.Handle,0)) {
            continuous=false;
            Notify("未开始记录","无法检测锁屏状态");return;
        }
        registered=continuous=true;
        if(!Interactive()) {
            PauseRecording();
            retryResume.Tick-=RetryResume;
            retryResume.Tick+=RetryResume;
            retryResume.Start();
            return;
        }
        retryResume.Stop();
        Dismiss();
        if(watch.IsChecked) SetWatching(true);
        if(watch.IsChecked && !listening) {
            continuous=false;
            ReleaseSessionEvents();
            return;
        }
        journal=new WorkJournal(Root) {Active=true};
        stopRecording.Visibility=Visibility.Visible;
        record.Header="停止持续记录";
        watch.IsEnabled=false;
        sampling.Start();
        StartMemory();
        UpdateHabits();
        RenderState();
    }

    void EndSession()
    {
        if (journal==null)return;
        sampling.Stop();
        StopMemory();
        ClearHelp();
        MatchRoutine(null);
        previousLabel=currentLabel=null;
        journal.Active=false;
        journal=null;
        if(listening)SetWatching(false);
        record.Header="开启持续记录";
        watch.IsEnabled=true;
        stopRecording.Visibility=Visibility.Collapsed;
    }

    void StopRecording(string reason)
    {
        continuous=false;
        EndSession();
        ReleaseSessionEvents();
        record.Header="开启持续记录";
        Remember();
        Notify(reason,"点菜单查看今天的工作片段");
    }

    async void Enqueue(WorkJournal owner,Action<WorkJournal> action,bool screen=false)
    {
        if(owner==null || !owner.Active)return;
        if(jobs>=32) {StopRecording("写入繁忙，记录已停止");return;}
        if(screen)samplePending=true;
        jobs++;
        await serial.WaitAsync();
        try {
            if(owner.Active)await Task.Run(()=>action(owner));
        } catch(Exception ex) {
            Debug.WriteLine(ex.GetType().Name);
            if(journal==owner) {
                StopRecording("记录已停止");
                Notify("记录已停止","无法写入或采集，请检查文件柜");
            }
        } finally {
            if(screen)samplePending=false;
            jobs--;
            serial.Release();
        }
    }

    void SampleWork()
    {
        if(journal==null || samplePending)return;
        if(!Interactive()) { PauseRecording();return; }
        if(!IsVisible || WindowState==WindowState.Minimized || !stopRecording.IsVisible) {
            StopRecording("记录已停止");return;
        }
        if(ModelSettings.EditingKey)return;
        UpdateMemory();
        var context=WorkContext.Current();
        UpdateHabits();
        MatchRoutine(context);
        Enqueue(journal,owner=>owner.Sample(context,()=>owner.Active ? WorkJournal.Primary(context) : null),true);
    }

    void LinkManual(WorkJournal owner,DateTime time,string path)
    {
        Enqueue(owner,j=>j.Manual(time,path));
    }

    void OpenToday()
    {
        string today=Day(DateTime.Now);
        string page=Path.Combine(today,"工作记录","工作片段.html");
        if(!File.Exists(page)) {Open(today);return;}
        try {Process.Start(new ProcessStartInfo(page){UseShellExecute=true});}
        catch(Exception ex) {Failed(ex.Message);}
    }

    void PreviewCurrent()
    {
        try {
            var version=GetClipboardSequenceNumber();
            var data=Clipboard.GetDataObject();
            if(data!=null)Suggest(data,version);
            if(!offered.HasValue)Notify("暂无可预览内容","支持图片、文字、本机文件");
        } catch(Exception ex){Failed(ex.Message);}
    }

    static string ClipboardText(IDataObject data)
    {
        if(data.GetDataPresent(DataFormats.UnicodeText))return data.GetData(DataFormats.UnicodeText) as string;
        if(data.GetDataPresent(DataFormats.Text))return data.GetData(DataFormats.Text) as string;
        return null;
    }

    static bool PrivateClipboard(IDataObject data)
    {
        return data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing",false) ||
               data.GetDataPresent("Clipboard Viewer Ignore",false) ||
               data.GetDataPresent("CanIncludeInClipboardHistory",false) ||
               data.GetDataPresent("application/x-keepassxc",false);
    }

    internal static bool SensitiveText(string value)
    {
        return String.IsNullOrWhiteSpace(value) ||
            Regex.IsMatch(value,@"(?i)^\s*\d{4,8}\s*$|验证码|密码|口令|password\s*[:=]|authorization:\s*bearer|-----BEGIN .{0,20}PRIVATE KEY|api[_-]?key\s*[:=]|^sk-[a-zA-Z0-9_-]{16,}");
    }

    void RecordClipboard(IDataObject data,uint version)
    {
        if(journal==null || !Interactive() || ModelSettings.EditingKey || PrivateClipboard(data))return;
        var context=WorkContext.Current();
        if(context==null)return;
        Action<WorkJournal> write;
        if(data.GetDataPresent(DataFormats.FileDrop,false)) {
            var files=data.GetData(DataFormats.FileDrop,false) as string[];
            if(files==null)return;
            write=owner=>{
                foreach(string file in files) {
                    if(!owner.Active)break;
                    try {owner.FileCopy(context,file);}
                    catch(FileNotFoundException){}
                    catch(DirectoryNotFoundException){}
                }
            };
        } else if(data.GetDataPresent(DataFormats.Bitmap) || Array.Exists(PngFormats,f=>data.GetDataPresent(f,false))) {
            var image=ReadScreenshot(data);
            if(image==null)return;
            image.Freeze();
            write=owner=>owner.Image(context,image);
        } else {
            string text=ClipboardText(data);
            if(SensitiveText(text))return;
            write=owner=>owner.Text(context,text);
        }
        if(version==GetClipboardSequenceNumber())Enqueue(journal,write);
    }
}
