using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;

internal class WorkContext
{
    public string Label, Title;
    public DateTime Time;
    public string Key { get { return Label+"\t"+Title; } }
    public static WorkContext Describe(string app,string name,DateTime now) {
        app=app.ToLowerInvariant();
        string title=Regex.Replace(name??"", @"\s+"," ").Trim(' ','*','●');
        if (title.Length==0 || Regex.IsMatch(app+" "+title,@"密码|验证码|银行|支付|网银|口令|无痕|隐私浏览|登录|private browsing|inprivate|incognito|password|1password|keepass|bitwarden|lockapp|credentialui|logonui|windows default lock screen",RegexOptions.IgnoreCase)) return null;
        title=Regex.Replace(title,@"^[（(]\d+[)）]\s*","").Trim();
        title=Regex.Replace(title,@"\s+[-–—]\s+(Microsoft Edge|Google Chrome|Mozilla Firefox|WPS Office|Microsoft (Word|Excel|PowerPoint)|Visual Studio Code)$","",RegexOptions.IgnoreCase);
        string what=app+" "+title.ToLowerInvariant();
        string label=
            Regex.IsMatch(what,@"\b(excel|et)\b|\.xlsx?\b|表格|spreadsheets") ? "查看或编辑表格" :
            Regex.IsMatch(what,@"powerpnt|\.pptx?\b|演示文稿|\bwpp\b|幻灯片") ? "查看或制作演示" :
            Regex.IsMatch(what,@"winword|\.docx?\b|\.md\b|\.txt\b|金山文档|飞书文档|notion|\bwps\b|notepad") ? "查看或编辑文档" :
            Regex.IsMatch(app,@"^(code|cursor|devenv|idea64|pycharm64|webstorm64|codex)$") ? "查看或修改代码" :
            Regex.IsMatch(what,@"腾讯会议|zoom meeting|会议中|正在开会") ? "会议窗口" :
            Regex.IsMatch(app,@"^(weixin|wechat|wxwork|feishu|lark|dingtalk|ms-teams|outlook|qq)$") ? "沟通与协作" :
            app=="explorer" ? "查找或整理文件" :
            Regex.IsMatch(what,@"\.pdf\b|acrobat|foxit") ? "阅读材料" :
            Regex.IsMatch(app,@"^(chrome|msedge|firefox|brave|opera|arc|browser)$") ? "浏览网页" :
            "窗口活动";
        return new WorkContext { Title=title, Label=label, Time=now };
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window,out int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder title,int length);
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint size,tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Input info);
    public static WorkContext Current() {
        try {
            var window=GetForegroundWindow();
            if (window==IntPtr.Zero) return null;
            int id;
            GetWindowThreadProcessId(window,out id);
            using(var self=Process.GetCurrentProcess()) if (id==self.Id) return null;
            var title=new StringBuilder(260);
            GetWindowText(window,title,title.Capacity);
            using (var p=Process.GetProcessById(id)) {
                var context=Describe(p.ProcessName,title.ToString(),DateTime.Now);
                var idle=new Input { size=8 };
                if (context==null || !GetLastInputInfo(ref idle)) return null;
                if (unchecked((uint)Environment.TickCount-idle.tick)>90000 && context.Label!="会议窗口") return null;
                if (window!=GetForegroundWindow()) return null;
                return context;
            }
        } catch (Exception) { return null; }
    }
}

// Only used while the visible recording session is running. No network or startup service.
internal class WorkJournal
{
    internal class Entry {
        public DateTime Time;
        public string Label,Title,Kind,Relative,Hash;
        public string Key { get { return Label+"\t"+Title; } }
    }
    readonly string root;
    readonly List<Entry> entries=new List<Entry>();
    readonly Dictionary<string,Entry> known=new Dictionary<string,Entry>();
    readonly Dictionary<string,Entry> latest=new Dictionary<string,Entry>();
    readonly List<KeyValuePair<byte[],Entry>> frames=new List<KeyValuePair<byte[],Entry>>();
    string day,folder;
    string current;
    DateTime since,lastFrame,lastVisit;
    public volatile bool Active;
    public WorkJournal(string rootFolder) { root=rootFolder; }

    void OpenDay(DateTime time) {
        var date=time.ToString("yyyy-MM-dd");
        if (day==date) return;
        folder=Path.Combine(root,date,"工作记录");
        Directory.CreateDirectory(folder);
        entries.Clear();known.Clear();frames.Clear();latest.Clear();
        current=null;
        foreach (var item in ReadEntries(folder)) Track(item);
        day=date;
    }
    internal static IEnumerable<Entry> ReadEntries(string folder) {
        string index=Path.Combine(folder,"时间线.tsv");
        if (File.Exists(index)) {
            using(var stream=new StreamReader(new FileStream(index,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete),Encoding.UTF8)) {
              string line;
              while((line=stream.ReadLine())!=null) {
                var parts=line.Split('\t');
                DateTime stamp;
                if (parts.Length!=6 || !DateTime.TryParse(parts[0],out stamp) ||
                    parts[4].Contains(":") || parts[4].StartsWith("\\") || parts[4].StartsWith("/") ||
                    parts[4].Split('\\','/').Any(x=>x=="..") && !Regex.IsMatch(parts[4],@"^\.\.\\[^\\/]+$")) continue;
                yield return new Entry { Time=stamp,Label=parts[1],Title=parts[2],Kind=parts[3],Relative=parts[4],Hash=parts[5] };
              }
            }
        }
    }
    void Track(Entry entry) {
        entries.Add(entry);
        if (!String.IsNullOrEmpty(entry.Hash)) known[entry.Hash]=entry;
        latest[entry.Kind]=entry;
    }
    static string Clean(string text) { return text.Replace('\t',' ').Replace('\r',' ').Replace('\n',' '); }
    Entry Add(WorkContext ctx,string kind,string relative,string hash) {
        Entry old;
        if (latest.TryGetValue(kind,out old) && old.Relative==relative && old.Key==ctx.Key &&
            entries[entries.Count-1].Key==ctx.Key &&
            (ctx.Time-old.Time).TotalMinutes<10) return old;
        var e=new Entry { Time=ctx.Time,Label=Clean(ctx.Label),Title=Clean(ctx.Title),Kind=kind,Relative=relative,Hash=hash };
        string line=String.Join("\t",e.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),e.Label,e.Title,kind,relative,hash);
        File.AppendAllText(Path.Combine(folder,"时间线.tsv"),line+Environment.NewLine,Encoding.UTF8);
        Track(e);
        JournalPage.Write(folder,day,entries);
        return e;
    }
    static string Digest(Stream data) {
        using (var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
    }
    static void Space(string directory,long length) {
        if (new DriveInfo(Path.GetPathRoot(directory)).AvailableFreeSpace < length + 1024L*1024*1024)
            throw new IOException("文件柜剩余空间不足");
    }
    Entry Put(WorkContext ctx,string kind,string name,Stream bytes) {
        if(!Active)return null;
        OpenDay(ctx.Time);
        bytes.Position=0;
        string key=kind+"-"+Digest(bytes);
        Entry same;
        if (known.TryGetValue(key,out same)) {
            string original=Path.Combine(folder,same.Relative);
            if (File.Exists(original) && new FileInfo(original).Length==bytes.Length) {
                using (var check=File.OpenRead(original))
                    if (kind+"-"+Digest(check)==key) return Add(ctx,kind,same.Relative,key);
            }
        }
        if(!Active)return null;
        bytes.Position=0;
        Space(folder,bytes.Length);
        string path=Cabinet.Save(Path.Combine(folder,kind),name,output=>bytes.CopyTo(output));
        return Add(ctx,kind,kind+"\\"+Path.GetFileName(path),key);
    }

    public void Text(WorkContext ctx,string value) {
        if(String.IsNullOrWhiteSpace(value))return;
        var data=Encoding.UTF8.GetBytes(value.Replace("\r\n","\n"));
        using (var bytes=new MemoryStream(data)) Put(ctx,"文字",ctx.Time.ToString("HHmmss-fff")+".txt",bytes);
    }
    public void Image(WorkContext ctx,BitmapSource image) {
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream=new MemoryStream()) {
            encoder.Save(stream);
            Put(ctx,"图片",ctx.Time.ToString("HHmmss-fff")+".png",stream);
        }
    }
    public void FileCopy(WorkContext ctx,string file) {
        if(!Active || !CabinetPreview.Local(file) || Path.GetFullPath(file).StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)) return;
        var info=new FileInfo(file);
        if (!info.Exists || ((int)info.Attributes & (0x1000|0x400|0x40000|0x400000))!=0) return;
        using (var input=File.OpenRead(file)) Put(ctx,"文件",info.Name,input);
    }
    public void Manual(DateTime time,string file) {
        if(!Active)return;
        OpenDay(time);
        Add(new WorkContext { Time=time,Label="主动收集",Title="手动放入文件柜" },"主动放入","..\\"+Path.GetFileName(file),"");
    }

    // Compare against the last retained view, so small incremental edits accumulate.
    internal static bool Similar(byte[] a,byte[] b) {
        if(a.Length!=b.Length)return false;
        int changed=0,limit=a.Length/3/240;
        for(int i=0;i<a.Length;i+=3)
            if ((Math.Abs(a[i]-b[i])>18 || Math.Abs(a[i+1]-b[i+1])>18 || Math.Abs(a[i+2]-b[i+2])>18)
                && ++changed>limit) return false;
        return true;
    }
    static byte[] Signature(Bitmap picture) {
        using (var small=new Bitmap(256,144,PixelFormat.Format24bppRgb)) {
            using (var graphics=Graphics.FromImage(small)) {
                graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                graphics.DrawImage(picture,0,0,256,144);
            }
            var bits=small.LockBits(new Rectangle(0,0,256,144),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            var bytes=new byte[bits.Stride*144];
            try { Marshal.Copy(bits.Scan0,bytes,0,bytes.Length); }
            finally { small.UnlockBits(bits); }
            return bytes;
        }
    }
    public void Sample(WorkContext ctx,Func<Bitmap> take) {
        if (!Active || ctx==null) { current=null;return; }
        if (ctx.Key!=current || (ctx.Time-lastVisit).TotalSeconds>15 || ctx.Time.Date!=lastVisit.Date) {
            current=ctx.Key;since=ctx.Time;lastFrame=DateTime.MinValue;
        }
        lastVisit=ctx.Time;
        if ((ctx.Time-since).TotalSeconds<9) return;
        using (var bitmap=take()) {
            if(!Active || bitmap==null) return;
            var signature=Signature(bitmap);
            if ((ctx.Time-lastFrame).TotalSeconds<30) return;
            OpenDay(ctx.Time);
            current=ctx.Key;
            foreach (var pair in frames) {
                if (Similar(signature,pair.Key) && File.Exists(Path.Combine(folder,pair.Value.Relative))) {
                    Add(ctx,"画面",pair.Value.Relative,pair.Value.Hash);
                    lastFrame=ctx.Time;
                    return;
                }
            }
            using (var stream=new MemoryStream()) {
                var codec=ImageCodecInfo.GetImageEncoders().First(c=>c.MimeType=="image/jpeg");
                using(var args=new EncoderParameters(1)) {
                    args.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,80L);
                    bitmap.Save(stream,codec,args);
                }
                var saved=Put(ctx,"画面",ctx.Time.ToString("HHmmss-fff")+".jpg",stream);
                if(saved==null)return;
                frames.Insert(0,new KeyValuePair<byte[],Entry>(signature,saved));
                if(frames.Count>60)frames.RemoveAt(frames.Count-1);
                lastFrame=ctx.Time;
            }
        }
    }
    public static Bitmap Primary(WorkContext context) {
        var check=WorkContext.Current();
        if(check==null || check.Key!=context.Key)return null;
        var rect=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        var bitmap=new Bitmap(rect.Width,rect.Height,PixelFormat.Format24bppRgb);
        try {
            using(var g=Graphics.FromImage(bitmap))
                g.CopyFromScreen(rect.Left,rect.Top,0,0,rect.Size,CopyPixelOperation.SourceCopy);
            check=WorkContext.Current();
            if(check==null || check.Key!=context.Key){bitmap.Dispose();return null;}
            return bitmap;
        } catch { bitmap.Dispose();throw; }
    }
}
