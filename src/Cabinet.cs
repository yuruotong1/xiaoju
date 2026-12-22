using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;

public partial class Cabinet : Window
{
    static readonly string Root = Path.GetFullPath(Environment.GetEnvironmentVariable("SHIJIN_CABINET")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Xiaoju"));
    readonly DispatcherTimer reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
    readonly SemaphoreSlim queue = new SemaphoreSlim(1);
    readonly TextBlock title, hint;
    readonly Border bubble;
    readonly Border offer;
    readonly TextBlock offerTitle, offerDetail, previewText, meta;
    readonly Image previewImage;
    readonly Button back, next, collect;
    readonly System.Windows.Controls.Primitives.Popup popup;
    string[] previewFiles;
    int previewIndex, previewGeneration;
    readonly MenuItem watch, record;
    readonly Button stopRecording;
    readonly DispatcherTimer settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
    readonly DispatcherTimer expire = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
    HwndSource source;
    uint? offered;
    uint lastChange;
    int attempts;
    bool listening;
    readonly ProgressBar progress;
    readonly Grid pet;
    readonly ScaleTransform petScale=new ScaleTransform(.82,.82);
    readonly Grid character;
    readonly Canvas restIcon;
    double hoverAt=Double.PositiveInfinity,lingerUntil;
    bool expanded;
    readonly string positionFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shijin", "cabinet-position.txt");
    readonly DispatcherTimer animation = new DispatcherTimer();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly MenuItem locate;
    readonly Mascot mascot;
    int pending;
    bool receiving, pointing;
    Point? press;
    string savedPath, message, detail;
    double started = -100, finished = -100;

    public Cabinet()
    {
        Title = "拾进文件柜";
        Width = 216;
        Height = 218;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        AllowDrop = true;
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width / 2 - Math.Max(85, area.Width * .11);
        Top = area.Bottom - Height - 4;
        Grid grid;
        using (var stream = typeof(Cabinet).Assembly.GetManifestResourceStream("Cabinet.xaml"))
            grid = (Grid)XamlReader.Load(stream);
        Content = grid;
        pet = (Grid)grid.FindName("Pet");
        character=(Grid)grid.FindName("Character");restIcon=(Canvas)grid.FindName("RestIcon");
        character.RenderTransformOrigin=new Point(.37,.48);
        character.RenderTransform=petScale;
        bubble = (Border)grid.FindName("Bubble");
        stopRecording = (Button)grid.FindName("StopRecording");
        ((Button)grid.FindName("Suggestion")).Click+=(o,e)=>OpenHabits();

        stopRecording.Click += (o,e) => StopRecording("记录已停止");
        sampling.Tick += (o,e) => SampleWork();
        offer = (Border)grid.FindName("Offer");
        popup = (System.Windows.Controls.Primitives.Popup)grid.FindName("PreviewPopup");
        popup.PlacementTarget = pet;
        offerTitle = (TextBlock)grid.FindName("OfferTitle");
        offerDetail = (TextBlock)grid.FindName("OfferDetail");
        previewImage = (Image)grid.FindName("PreviewImage");
        previewText = (TextBlock)grid.FindName("PreviewText");
        meta = (TextBlock)grid.FindName("Meta");
        back = (Button)grid.FindName("Back");
        next = (Button)grid.FindName("Next");
        collect = (Button)grid.FindName("Collect");
        collect.Click += (o,e) => Collect();
        back.Click += (o,e) => PreviewFile(previewIndex-1);
        next.Click += (o,e) => PreviewFile(previewIndex+1);
        ((Button)grid.FindName("Ignore")).Click += (o,e) => Dismiss();
        expire.Tick += (o,e) => { if (!offer.IsMouseOver) Dismiss(); };
        offer.MouseLeave += (o,e) => { if (offered.HasValue) { expire.Stop(); expire.Start(); } };
        settle.Tick += (o,e) => CheckClipboard();
        title = (TextBlock)grid.FindName("MainText");
        hint = (TextBlock)grid.FindName("HintText");
        progress = (ProgressBar)grid.FindName("Bar");
        mascot = new Mascot(grid);
        bubble.MouseLeftButtonUp += (o,e) => { if (HasReceipt) Locate(); else ShowActions(); };
        pet.MouseEnter += (o,e) => { pointing = true;hoverAt=clock.Elapsed.TotalSeconds+.48; };
        pet.MouseLeave += (o,e) => { pointing = false;hoverAt=Double.PositiveInfinity;if(expanded)lingerUntil=clock.Elapsed.TotalSeconds+1.25; };
        pet.MouseLeftButtonDown += (o,e) => {
            press = e.GetPosition(this);
            pet.CaptureMouse();
            e.Handled = true;
        };
        pet.LostMouseCapture += (o,e) => press = null;
        pet.MouseMove += (o,e) => {
            if (!press.HasValue || e.LeftButton != MouseButtonState.Pressed) return;
            var offset = e.GetPosition(this) - press.Value;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pet.ReleaseMouseCapture();
            Dismiss();
            DragMove();
            KeepOnScreen();
            Remember();
        };
        pet.MouseLeftButtonUp += (o,e) => {
            if (!press.HasValue) return;
            pet.ReleaseMouseCapture();
            e.Handled = true;
            OpenChat("");
        };
        SourceInitialized += (o,e) => {
            bool enabled = true;
            try {
                var fields = File.ReadAllLines(positionFile);
                int x,y;
                enabled = fields.Length < 4 || fields[3] != "off";
                continuous = fields.Length >= 5 && fields[4]=="continuous";
                if (fields.Length >= 3 && fields[2] == "orange" &&
                    int.TryParse(fields[0],out x) && int.TryParse(fields[1],out y)) {
                    Left = x;
                    Top = y;
                }
            } catch (IOException) { }
              catch (UnauthorizedAccessException) { }
            KeepOnScreen();
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ClipboardEvent);
            watch.IsChecked = enabled;
        };
        Loaded += (o,e) => {
            if (continuous) BeginSession();
            if (Array.IndexOf(Environment.GetCommandLineArgs(),"--chat")>=0) OpenChat("");
        };
        PreviewKeyDown += (o,e) => {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) {
                e.Handled = true;
                PasteClipboard();
            }
            if (e.Key == Key.Escape) { Dismiss(); }
        };
        ContextMenu = new ContextMenu {
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 14,
            Background = Brushes.White, Padding = new Thickness(5), MinWidth = 156
        };
        Menu("和小橘聊聊",()=>OpenChat("")).FontWeight=FontWeights.SemiBold;
        Menu("管理关注项目",OpenProjectList);
        Menu("打开文件柜", () => Open(Root));
        var more=Menu("更多与设置",null);
        Menu("工作记忆与草稿",()=>{if(offerHelp!=null)OpenHelp();else ShowMemories();},more);
        Menu("大模型设置",()=>new ModelSettings{Owner=this}.ShowDialog(),more);
        routineMenu=Menu("重复工作与偏好",OpenHabits,more);
        ContextMenu.Items.Add(new Separator());
        record = Menu("开启持续记录", ToggleRecording);
        record.ToolTip = "每 5 秒检查主屏幕，按天保存到本机。锁屏暂停，解锁或重开小橘时继续。点 REC 关闭。";
        watch = Menu("记录时包含剪贴板", () => { if (journal != null) SetWatching(watch.IsChecked); Remember(); },more);
        watch.IsCheckable = true;
        more.Items.Add(new Separator());
        Menu("选择文件…", PickFiles,more);
        Menu("预览剪贴板", PreviewCurrent,more);
        Menu("粘贴到文件柜", PasteClipboard,more);
        locate = Menu("查看刚存的文件", Locate,more);
        Menu("今天的文件夹", () => Open(Day(DateTime.Now)),more);
        Menu("今天的工作片段", OpenToday,more);
        more.Items.Add(new Separator());
        Menu("退出小橘", Close,more);
        ContextMenu.Opened += (o,e) => {
            locate.Visibility = HasReceipt ? Visibility.Visible : Visibility.Collapsed;
            RenderState();
        };
        ContextMenu.Closed += (o,e) => RenderState();
        Closing += (o,e) => {
            if(habits!=null){habits.Close();if(habits!=null){e.Cancel=true;return;}}
            if(memories!=null){ memories.Close(); if(memories!=null){e.Cancel=true;return;} }
            if (pending != 0 || jobs > 0) {
                StopRecording("记录已停止");
                e.Cancel = true;
                if (pending == 0) Notify("记录已停止","正在结束写入，请稍后退出");
                return;
            }
            if(chat!=null)chat.Close();
            Remember();
            EndSession();
            ReleaseSessionEvents();
            source.RemoveHook(ClipboardEvent);
            settle.Stop();
            expire.Stop();
            popup.IsOpen = false;
        };
        Closed += (o,e) => { HideFocus(); animation.Stop(); reset.Stop(); };
        PreviewDragOver += Drag;
        PreviewDragEnter += Drag;
        PreviewDragLeave += (o,e) => Highlight(false);
        PreviewDrop += (o,e) => {
            e.Handled = true;
            Highlight(false);
            e.Effects = DragDropEffects.None;
            if ((e.AllowedEffects & DragDropEffects.Copy) == 0) return;
            try {
                if (Receive(e.Data)) e.Effects = DragDropEffects.Copy;
            } catch (Exception error) { Failed(error.Message); }
        };
        reset.Tick += (o,e) => Idle();
        reset.Start();
        animation.Tick += (o,e) => Animate();
        RenderState();
        animation.Start();
    }

    void ShowActions()
    {
        ContextMenu.PlacementTarget = pet;
        ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        ContextMenu.IsOpen = true;
    }

    bool HasReceipt { get { return savedPath != null && pending == 0; } }

    void Locate()
    {
        if (!HasReceipt || !File.Exists(savedPath)) { Open(Root); return; }
        try { Process.Start("explorer.exe", "/select,\"" + savedPath + "\""); }
        catch (Exception error) { Failed(error.Message); }
    }

    void KeepOnScreen()
    {
        var scale = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
            (int)((Left + Width / 2) * scale.M11), (int)((Top + Height / 2) * scale.M22)));
        var area = screen.WorkingArea;
        Left = Math.Max(area.Left / scale.M11, Math.Min(Left, area.Right / scale.M11 - Width));
        Top = Math.Max(area.Top / scale.M22, Math.Min(Top, area.Bottom / scale.M22 - Height));
    }

    void Remember()
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(positionFile));
            File.WriteAllLines(positionFile, new[]{Math.Round(Left).ToString(),Math.Round(Top).ToString(),"orange",
                watch.IsChecked?"on":"off",continuous?"continuous":"stopped"});
        } catch (IOException) { }
          catch (UnauthorizedAccessException) { }
    }

    void PickFiles()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "选择要存入文件柜的文件" };
        if (picker.ShowDialog(this) == true) Store(picker.FileNames, null);
    }

    static string Day(DateTime time) { return Path.Combine(Root,time.ToString("yyyy-MM-dd")); }

    MenuItem Menu(string name, Action action,MenuItem parent=null)
    {
        var item = new MenuItem { Header = name, Padding = new Thickness(7,6,10,6) };
        if(action!=null)item.Click += (o,e) => action();
        if(parent==null)ContextMenu.Items.Add(item);else parent.Items.Add(item);
        return item;
    }

    static readonly string[] PngFormats = { "PNG", "image/png" };

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

    void SetWatching(bool enabled)
    {
        if (listening && !enabled) RemoveClipboardFormatListener(source.Handle);
        if (!listening && enabled) {
            lastChange = GetClipboardSequenceNumber(); // Never offer pre-existing clipboard contents.
            enabled = AddClipboardFormatListener(source.Handle);
            if (!enabled) Notify("剪贴板未开启", "可在菜单里重试");
        }
        listening = enabled;
        if (!enabled) { settle.Stop(); Dismiss(); }
    }

    IntPtr ClipboardEvent(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_CLIPBOARDUPDATE = 0x031D;
        if (continuous && (msg == 0x02B1 || msg == 0x0218)) SessionEvent(msg,wParam.ToInt32());
        if (listening && msg == WM_CLIPBOARDUPDATE) {
            uint current = GetClipboardSequenceNumber();
            if (current != lastChange) {
                lastChange = current;
                attempts = 0;
                Dismiss();
                settle.Stop();
                if(!ModelSettings.EditingKey)settle.Start();
            }
        }
        return IntPtr.Zero;
    }

    void CheckClipboard()
    {
        settle.Stop();
        uint version = lastChange;
        if (!listening || version != GetClipboardSequenceNumber()) return;
        try {
            var data = Clipboard.GetDataObject();
            if (data != null) RecordClipboard(data,version);
        } catch (Exception error) {
            // Clipboard producers sometimes still hold the clipboard while notifying listeners.
            Debug.WriteLine(error.GetType().Name);
            if (listening && ++attempts < 4 && version == lastChange) settle.Start();
        }
    }

    void Suggest(IDataObject data, uint version)
    {
        string[] files = null;
        BitmapSource picture = null;
        if (data.GetDataPresent(DataFormats.FileDrop,false)) {
            files = data.GetData(DataFormats.FileDrop,false) as string[];
            if (files == null || files.Length == 0 || Array.Exists(files,f=>CabinetPreview.Local(f) && Directory.Exists(f))) return;
        } else {
            bool bitmap = data.GetDataPresent(DataFormats.Bitmap);
            if (!bitmap && !Array.Exists(PngFormats, f => data.GetDataPresent(f,false))) {
                string value=ClipboardText(data);
                if (String.IsNullOrWhiteSpace(value)) return;
                offered=version;
                next.Visibility=back.Visibility=Visibility.Hidden;
                collect.Content="收藏";
                offerTitle.Text="剪贴板文字";
                offerDetail.Text="当前复制的内容";
                SetPreview(new CabinetPreview { Text=value.Substring(0,Math.Min(350,value.Length)),Meta=value.Length+" 字符" },"");
                expire.Start();RenderState();return;
            }
            picture = ReadScreenshot(data);
            if (picture == null) return;
            picture.Freeze();
        }
        if (version != GetClipboardSequenceNumber()) return;
        offered = version;
        previewFiles = files;
        bool multiple = files != null && files.Length > 1;
        next.Visibility = back.Visibility = multiple ? Visibility.Visible : Visibility.Hidden;
        collect.Content = multiple ? "全部收藏 ("+files.Length+")" : "收藏";
        offerTitle.Text = picture != null ? "主人，收藏这张图吗？" :
            multiple ? "主人，发现 " + files.Length + " 个文件" : "主人，收藏这份文件吗？";
        if (picture != null) {
            offerDetail.Text = "剪贴板图片";
            SetPreview(CabinetPreview.FromImage(picture),"");
        } else PreviewFile(0);
        expire.Stop();
        expire.Start();
        RenderState();
    }

    void SetPreview(CabinetPreview preview,string prefix)
    {
        previewText.Text = preview.Text ?? "";
        previewImage.Source = preview.Image;
        meta.Text = prefix + preview.Meta;
    }

    async void PreviewFile(int index)
    {
        if (previewFiles==null || !offered.HasValue) return;
        int generation = ++previewGeneration;
        int count = previewFiles.Length;
        previewIndex = (index+count)%count;
        string file = previewFiles[previewIndex];
        string prefix = count==1 ? "" : (previewIndex+1)+" / "+count+"  ·  ";
        offerDetail.Text = Path.GetFileName(file);
        offerDetail.ToolTip = offerDetail.Text;
        SetPreview(new CabinetPreview { Text="正在预览…" },prefix);
        var preview = await Task.Run(() => CabinetPreview.FromFile(file));
        if (generation==previewGeneration && offered.HasValue) SetPreview(preview,prefix);
    }

    void Dismiss()
    {
        expire.Stop();
        offered = null;
        previewGeneration++;
        previewFiles = null;
        previewImage.Source = null;
        previewText.Text = meta.Text = "";
        offerTitle.Text = offerDetail.Text = "";
        offerDetail.ToolTip = null;
        RenderState();
    }

    void Collect()
    {
        if (!offered.HasValue) return;
        uint version = offered.Value;
        if (version != GetClipboardSequenceNumber()) { Dismiss(); return; }
        try {
            var data = Clipboard.GetDataObject();
            if (data != null && Receive(data,version)) return;
            if (version != GetClipboardSequenceNumber()) Dismiss();
            else NotifyUnavailable();
        } catch (Exception error) {
            Dismiss();
            Failed(error.Message);
        }
    }

    void NotifyUnavailable()
    {
        Dismiss();
        Notify("暂时无法读取", "请重新复制后收藏");
    }

    void Drag(object sender, DragEventArgs e)
    {
        bool supported = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap)
            || Array.Exists(PngFormats, format => e.Data.GetDataPresent(format, false));
        e.Effects = supported ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        Highlight(e.Effects == DragDropEffects.Copy);
    }

    void Open(string folder)
    {
        try {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        } catch (Exception error) { Failed(error.Message); }
    }

    void PasteClipboard()
    {
        try {
            var data = Clipboard.GetDataObject();
            if ((data == null || !Receive(data)) && pending == 0) {
                savedPath = null;
                Notify("没找到可收藏的内容", "请先复制，再粘贴");
            }
        } catch (Exception error) { Failed(error.Message); }
    }

    public bool Receive(IDataObject data) { return Receive(data,null); }

    bool Receive(IDataObject data, uint? expected)
    {
        if (data.GetDataPresent(DataFormats.FileDrop)) {
            var paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length > 0) {
                if (expected.HasValue && expected.Value != GetClipboardSequenceNumber()) return false;
                Store(paths, null);
                return true;
            }
        }
        var snapshot = ReadScreenshot(data);
        if (snapshot == null) {
            string value=ClipboardText(data);
            if (String.IsNullOrWhiteSpace(value) || (expected.HasValue && expected.Value!=GetClipboardSequenceNumber()))return false;
            Store(new string[0],null,value);
            return true;
        }
        snapshot.Freeze();
        if (expected.HasValue && expected.Value != GetClipboardSequenceNumber()) return false;
        Store(new string[0],snapshot);
        return true;
    }

    static BitmapSource ReadScreenshot(IDataObject data)
    {
        // Prefer the original PNG: unlike CF_BITMAP, its alpha channel is intentional.
        foreach (string format in PngFormats) {
            if (!data.GetDataPresent(format, false)) continue;
            try {
                object raw = data.GetData(format, false);
                var stream = raw as Stream;
                if (raw is byte[]) stream = new MemoryStream((byte[])raw, false);
                if (stream == null) continue;
                long position = stream.CanSeek ? stream.Position : 0;
                try {
                    if (stream.CanSeek) stream.Position = 0;
                    var png = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat,
                                                   BitmapCacheOption.OnLoad);
                    return new WriteableBitmap(png.Frames[0]);
                } finally {
                    if (stream.CanSeek) stream.Position = position;
                }
            } catch (Exception error) {
                // Some clipboard providers advertise PNG but supply only a usable bitmap.
                if (!(error is IOException || error is NotSupportedException || error is FormatException ||
                      error is ArgumentException || error is System.Runtime.InteropServices.COMException)) throw;
            }
        }

        var image = data.GetData(DataFormats.Bitmap) as BitmapSource;
        if (image == null) return null;
        if (image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32) {
            // Some screenshot tools leave the unused fourth byte of BGRX at zero.
            // Reinterpret the raw bytes before any premultiplication can erase RGB.
            int stride = checked(image.PixelWidth * 4);
            var pixels = new byte[checked(stride * image.PixelHeight)];
            image.CopyPixels(pixels, stride, 0);
            var format = PixelFormats.Bgr32;
            for (int i = 3; i < pixels.Length; i += 4) {
                if (pixels[i] != 0) { format = image.Format; break; }
            }
            return BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY,
                                       format, null, pixels, stride);
        }
        return new WriteableBitmap(image);
    }

    public static string Save(string folder, string name, Action<Stream> write)
    {
        Directory.CreateDirectory(folder);
        string staging = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
                output.Flush(true);
            }
            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            for (int i = 1; ; i++)
            {
                var target = Path.Combine(folder, i == 1 ? name : stem + " (" + i + ")" + ext);
                try
                {
                    File.Move(staging, target);
                    return target;
                }
                catch (IOException)
                {
                    if (!File.Exists(target) && !Directory.Exists(target)) throw;
                }
            }
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    static string Copy(string folder, string path, IProgress<int> report)
    {
        if (Directory.Exists(path)) throw new IOException("请拖入文件，暂不支持文件夹");
        return Save(folder, Path.GetFileName(path), output => {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan)) {
                var buffer = new byte[131072];
                int length, last = 0;
                while ((length = input.Read(buffer,0,buffer.Length)) != 0) {
                    output.Write(buffer,0,length);
                    if (input.Length < 4*1024*1024) continue;
                    int percent = (int)(input.Position*100.0/input.Length);
                    if (percent > last) { last = percent; report.Report(percent); }
                }
            }
        });
    }

    static string SaveImage(string folder, BitmapSource source, DateTime time)
    {
        return Save(folder, "截图 " + time.ToString("HHmmss-fff") + ".png", output => {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(source));
            png.Save(output);
        });
    }

    async void Store(string[] paths, BitmapSource image,string text=null)
    {
        Dismiss();
        var time = DateTime.Now;
        var folder = Day(time);
        var startedIn = journal;
        var errors = new List<string>();
        int count = 0;
        pending++;
        await queue.WaitAsync();
        started = clock.Elapsed.TotalSeconds;
        finished = -100;
        savedPath = null;
        Status("正在保存", "请稍候…");
        progress.Visibility = Visibility.Visible;
        progress.Value = 0;
        try {
            if (text!=null) {
                savedPath=await Task.Run(()=>Save(folder,"文字 "+time.ToString("HHmmss-fff")+".txt",stream=>{
                    var bytes=System.Text.Encoding.UTF8.GetBytes(text);
                    stream.Write(bytes,0,bytes.Length);
                }));
                LinkManual(startedIn,time,savedPath);
                count++;
            }
            if (image != null) {
                savedPath = await Task.Run(() => SaveImage(folder,image,time));
                LinkManual(startedIn,time,savedPath);
                count++;
            }
            for (int i=0;i<paths.Length;i++) {
                var path = paths[i];
                int index = i;
                string label = "正在保存 " + (i+1) + " / " + paths.Length;
                Status(label,Path.GetFileName(path));
                progress.Value = 100.0*i/paths.Length;
                var report = new Progress<int>(percent => {
                    if (index != i || pending == 0) return;
                    progress.Value = (100.0*index+percent)/paths.Length;
                    Status(label + "  ·  " + percent + "%",Path.GetFileName(path));
                });
                try {
                    savedPath = await Task.Run(() => Copy(folder,path,report));
                    LinkManual(startedIn,time.AddMilliseconds(i),savedPath);
                    count++;
                } catch (Exception error) { errors.Add(Path.GetFileName(path)+" · "+error.Message); }
            }
        } catch (Exception error) { errors.Add(error.Message); }
        finally {
            pending--;
            queue.Release();
            progress.Visibility = Visibility.Collapsed;
        }
        if (errors.Count > 0) Failed("已存入 "+count+" 份，"+errors.Count+" 份失败。\n"+string.Join("\n",errors.GetRange(0,Math.Min(5,errors.Count))));
        else if (pending == 0) {
            finished = clock.Elapsed.TotalSeconds;
            Notify("已存好 "+count+" 份 · 查看位置 ↗", Path.GetFileName(savedPath));
            if(journal!=null && paths.Length>0){
                nextMemory=DateTime.Now.AddSeconds(3);
                projectDue=DateTime.Now.AddSeconds(2);
                reviewAfterDrop=true;
            }
        }
    }

    void Failed(string reason)
    {
        Idle();
        MessageBox.Show(this,reason,"拾进文件柜",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    void Highlight(bool active)
    {
        if (receiving == active) return;
        receiving = active;
        RenderState();
    }

    void Status(string main,string sub)
    {
        reset.Stop();
        message = main;
        detail = sub;
        RenderState();
    }

    void Animate()
    {
        double now = clock.Elapsed.TotalSeconds;
        HoverFocus(now);
        bool active=receiving||pending>0||message!=null||offered.HasValue||ContextMenu.IsOpen||
            now<lingerUntil||now>=hoverAt||press.HasValue||
            (expanded&&(IsMouseOver||bubble.IsMouseOver));
        if(active!=expanded){
            expanded=active;
            restIcon.Visibility=active?Visibility.Hidden:Visibility.Visible;
            character.Visibility=active?Visibility.Visible:Visibility.Hidden;
            RenderState();
            return;
        }
        double goal=expanded?1:.82;
        double scale=petScale.ScaleX+(goal-petScale.ScaleX)*.38;
        if(Math.Abs(goal-scale)<.012)scale=goal;
        petScale.ScaleX=petScale.ScaleY=scale;
        double elapsed = now - finished;
        bool lively = scale!=goal || receiving || pending > 0 || elapsed < 1.65 || now % 4.6 > 4.25 || mascot.Greeting(now);
        int delay = !expanded?110:lively ? 30 : journal!=null ? 55 : 110;
        if (animation.Interval.TotalMilliseconds != delay)
            animation.Interval = TimeSpan.FromMilliseconds(delay);
        if(expanded)mascot.Pose(now, pointing && !ContextMenu.IsOpen, receiving, pending > 0, now - started, elapsed, journal!=null);
    }

    void RenderState()
    {

        bubble.Margin = new Thickness(6,38,6,0);
        bool visible = receiving || message != null;
        bool asking = offered.HasValue && !receiving && pending == 0 && !ContextMenu.IsOpen;
        popup.IsOpen = asking;
        bubble.Visibility = !asking && visible ? Visibility.Visible : Visibility.Hidden;
        RenderHelp();
        title.Text = receiving ? "啊——松手喂我！" : message ?? "把文件拖给我";
        hint.Text = receiving ? "我会保留原件" : detail ?? "点击提问 · 右键打开菜单";
        bubble.Cursor = Cursors.Hand;
        bubble.ToolTip = HasReceipt ? savedPath : null;
        Animate();
    }

    void Idle()
    {
        reset.Stop();
        if (pending != 0) return;
        savedPath = null;
        Status(null,null);
    }

    void Notify(string main,string sub) { Status(main,sub); reset.Start(); }

    // Coordinates correspond to the 132 x 140 drawing in Cabinet.xaml.
    // Only the drawing moves. The drop surface stays still during the jump.
    class Mascot
    {
        readonly FrameworkElement body, shadow, sprout, left, right, eyes, happy, smile,
                                  mouth, belly, face, paper, shine, desk, typingLeft, typingRight,
                                  glasses, wink, rightEye, heart;
        double greeted = -10;
        bool over;
        public bool Greeting(double time) { return over && time-greeted<1.2; }

        public Mascot(Grid root)
        {
            Func<string,FrameworkElement> get = n => (FrameworkElement)root.FindName(n);
            body=get("Body"); shadow=get("Shadow"); sprout=get("Sprout");
            left=get("LeftArm"); right=get("RightArm"); face=get("Face");
            eyes=get("Eyes"); happy=get("Happy"); smile=get("Smile"); mouth=get("Mouth");
            belly=get("Belly"); paper=get("Paper"); shine=get("Shine");
            desk=get("Desk"); typingLeft=get("TypingLeft"); typingRight=get("TypingRight");
            glasses=get("Glasses"); wink=get("Wink"); rightEye=get("RightEye"); heart=get("Heart");
        }

        static double Unit(double value) { return Math.Max(0,Math.Min(1,value)); }
        static double Pulse(double t,double start,double duration)
        {
            return Math.Sin(Math.PI * Unit((t-start)/duration));
        }
        static void Visible(FrameworkElement part, bool active)
        {
            part.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        }
        static void Move(FrameworkElement part, double x, double y, double sx, double sy,
                         double angle = 0, double dx = 0, double dy = 0)
        {
            var transform = part.RenderTransform as MatrixTransform;
            if (transform == null || transform.IsFrozen) {
                transform = new MatrixTransform();
                part.RenderTransform = transform;
            }
            var matrix = Matrix.Identity;
            matrix.ScaleAt(sx,sy,x,y);
            matrix.RotateAt(angle,x,y);
            matrix.Translate(dx,dy);
            transform.Matrix = matrix;
        }

        public void Pose(double now, bool hover, bool hungry, bool busy, double age, double elapsed, bool working)
        {
            bool eating = !hungry && !busy && elapsed < 1.65;
            bool typing = working && !hungry && !busy && !eating;
            bool greet = hover && !hungry && !busy && !eating;
            if (greet && !over) greeted = now;
            over = greet;
            double hello = over ? now-greeted : 4;
            double bounce = Pulse(hello,0,.54);
            bool winking = hello>.10 && hello<.58;
            Visible(rightEye,!winking);
            Visible(wink,winking);
            Visible(glasses,typing);
            double love = Pulse(hello,.04,1.06);
            Visible(heart,love>.01);
            if(love>.01) {
                double size = .65+.45*love;
                heart.Opacity=Unit(love*2);
                Move(heart,0,0,size,size,11*love,111+6*love,50-32*hello);
            }
            Visible(desk,working);
            Visible(typingLeft,typing);
            Visible(typingRight,typing);
            Visible(left,!typing);
            Visible(right,!typing);
            Visible(belly,!working);
            // A few alternating key presses, then a short pause to look up.
            double phase = now % 4.8;
            double rhythm = typing && hello>.95 ? Unit((4.0-phase)*3)*Unit(phase*5) : 0;
            double stroke = Math.Sin(phase*13.1+.55*Math.Sin(phase*5));
            double reach = Math.Sin(phase*3.6)*rhythm;
            if (typing) {
                double liftLeft = (1+stroke)*.5*rhythm;
                double liftRight = (1-stroke)*.5*rhythm;
                Move(typingLeft,19,85,1,1,-17*liftLeft,reach*3,-2*liftLeft);
                Move(typingRight,113,85,1,1,17*liftRight,reach*3,-2*liftRight);
            }
            double t = eating ? elapsed : 5;
            // Slow transfers hold the page at the lips. Fast transfers still get a full bite.
            double arrive = Unit((busy ? age : Math.Min(age-t,.35)+t)/.35);
            double gulp = Unit((t-.35)/.22);
            double chew = Pulse(t,.54,.22) + .62*Pulse(t,.78,.19);
            double jump = Pulse(t,.93,.51);
            double land = Pulse(t,1.44,.19);
            bool joyful = eating && t > .54 && t < 1.46;
            bool ready = hungry || busy || (eating && t < .56);
            double anticipation = hungry ? Math.Sin(11*now) : 0;
            double breath = Math.Sin(now * 2.3);
            double squash = .105*chew + .08*land - .055*jump;
            double stretch = ready ? .05+.02*anticipation : hover && !eating ? .035 : 0;
            double tilt = typing ? reach*1.25-4*bounce : hover && !ready && !eating ? -5 : jump*6 - 3*chew;
            Move(body,66,126,1+squash-.3*stretch,1+.012*breath-squash+stretch,tilt,0,-17*jump-4*bounce);
            Move(shadow,53,7,1-.32*jump,1-.25*jump);
            shadow.Opacity = 1-.48*jump;
            Move(sprout,66,30,1,1,4*breath + 9*anticipation + 18*chew - 14*jump + 15*bounce);
            double wave = ready ? 76 + 9*anticipation : 94*jump + 14*chew;
            Move(left,23,84,1,1,wave);
            Move(right,109,84,1,1,hover && !eating && !ready ? -97-10*Math.Sin(now*7) : -wave);
            Move(face,66,65,1,1,0,0,ready ? -5 : rhythm*1.5);
            double blink = ready || winking ? 0 : Pulse(now%4.6,4.32,.20);
            Visible(eyes,!joyful);
            Move(eyes,66,62,1,Math.Max(.08,1-blink),0,reach*1.4,ready ? -2 : rhythm*2.2);
            Visible(happy,joyful);
            Visible(smile,!ready && jump < .1);
            Visible(mouth,ready || jump >= .1);
            double opening = ready ? (eating ? 1-.94*gulp : 1) : .55;
            Move(mouth,66,75,opening,opening);
            Move(belly,66,105,1+.25*chew,1+.27*chew,0,0,ready ? 2 : 0);

            Visible(paper,!hungry && (busy || t < .57));
            if (paper.Visibility == Visibility.Visible) {
                double fall = arrive*arrive;
                double scale = (1.22-.46*arrive)*(1-.98*gulp);
                Move(paper,0,0,scale,scale,-26+32*arrive-10*gulp,
                     42+24*arrive, -5+62*fall+10*gulp+(busy ? 2*Math.Sin(9*now) : 0));
            }
            double glow = Pulse(t,.88,.67);
            Visible(shine,glow>.01);
            if (glow>.01) {
                shine.Opacity = Unit(glow*2);
                Move(shine,66,60,.75+.3*glow,.75+.3*glow,0,0,-9*glow);
            }
        }
    }

    [STAThread]
    public static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true,@"Local\ShijinCabinet.1",out first))
        {
            if (!first) return;
            try {
                Directory.CreateDirectory(Root);
                new Application().Run(new Cabinet());
            } catch (Exception error) {
                MessageBox.Show(error.Message,"拾进文件柜",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
    }
}
