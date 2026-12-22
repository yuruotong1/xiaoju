using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// In-memory previews only. Never start an associated application or unpack files to disk.
internal class CabinetPreview
{
    public BitmapSource Image;
    public string Text;
    public string Meta;

    public static CabinetPreview FromImage(BitmapSource picture)
    {
        double scale = Math.Min(1, Math.Min(620.0/picture.PixelWidth, 340.0/picture.PixelHeight));
        BitmapSource small = picture;
        if (scale < 1) small = new TransformedBitmap(picture, new ScaleTransform(scale,scale));
        var thumbnail = new WriteableBitmap(small);
        thumbnail.Freeze();
        return new CabinetPreview { Image=thumbnail, Meta=picture.PixelWidth+" × "+picture.PixelHeight };
    }

    static string Size(long bytes)
    {
        if (bytes < 1024) return bytes+" B";
        if (bytes < 1048576) return (bytes/1024.0).ToString("0.#")+" KB";
        return (bytes/1048576.0).ToString("0.##")+" MB";
    }

    public static bool Local(string path)
    {
        if (String.IsNullOrEmpty(path) || path.Length < 3 || path[1]!=':' || path[2]!='\\') return false;
        return new DriveInfo(path.Substring(0,3)).DriveType == DriveType.Fixed;
    }

    public static CabinetPreview FromFile(string path)
    {
        var result = new CabinetPreview { Meta = "文件", Text = "暂时无法预览此文件" };
        try {
            string ext = Path.GetExtension(path).ToLowerInvariant().TrimStart('.');
            if (ext.Length>0) result.Meta = ext.ToUpperInvariant();
            if (!Local(path)) { result.Text="仅自动预览本机文件"; return result; }
            var file = new FileInfo(path);
            // Skip offline items, placeholders, and links to avoid downloading a cloud file.
            if (((int)file.Attributes & (0x1000 | 0x400 | 0x40000 | 0x400000))!=0) {
                result.Text="此文件未在本地展开"; return result;
            }
            result.Meta += " · "+Size(file.Length);
            if (file.Length==0) { result.Text="空文件"; return result; }
            using (var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                switch (ext) {
                    case "png": case "jpg": case "jpeg": case "gif": case "bmp":
                    case "tif": case "tiff": case "webp": case "heic":
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.DecodePixelWidth = 520;
                        image.StreamSource = stream;
                        image.EndInit();
                        image.Freeze();
                        result.Image = image;
                        break;
                    case "txt": case "md": case "log": case "csv": case "tsv": case "json":
                    case "srt": case "vtt": case "xml": case "yaml": case "yml":
                        var chars = new char[350];
                        using (var reader=new StreamReader(stream,Encoding.UTF8,true)) {
                            result.Text=new string(chars,0,reader.ReadBlock(chars,0,chars.Length)).Trim();
                        }
                        break;
                    case "docx": case "pptx": case "xlsx":
                        if (file.Length < 64*1024*1024) {
                            using (var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                                result.Text=Office(zip,ext);
                        }
                        break;
                    default:
                        result.Image = CachedThumbnail(path);
                        break;
                }
            }
        } catch (Exception error) {
            System.Diagnostics.Debug.WriteLine(error.GetType().Name);
        }
        if (result.Image!=null) result.Text=null;
        else if (String.IsNullOrWhiteSpace(result.Text)) result.Text="没有可预览的文字";
        return result;
    }

    internal static XmlReader Reader(ZipArchive zip,string path)
    {
        var entry=zip.GetEntry(path);
        if (entry==null) return null;
        return XmlReader.Create(entry.Open(),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, CloseInput=true, MaxCharactersInDocument=2000000
        });
    }

    static string Office(ZipArchive zip,string ext)
    {
        if (ext=="xlsx") return Sheet(zip);
        var text=new StringBuilder();
        for (int i=1; i<=(ext=="docx"?1:3) && text.Length<350; i++) {
            using (var xml=Reader(zip,ext=="docx"?"word/document.xml":"ppt/slides/slide"+i+".xml")) {
                if (xml==null) break;
                bool inRun=false;
                while (text.Length<350 && xml.Read()) {
                    if (xml.NodeType==XmlNodeType.Element) inRun=xml.LocalName=="t";
                    if (xml.NodeType==XmlNodeType.Text && inRun)
                        text.Append(xml.Value,0,Math.Min(350,xml.Value.Length));
                    if (xml.NodeType==XmlNodeType.EndElement && xml.LocalName=="p" &&
                        text.Length>0 && text[text.Length-1]!='\n') text.AppendLine();
                }
            }
        }
        return text.ToString().Trim();
    }

    static string Sheet(ZipArchive zip)
    {
        var strings=new List<string>();
        using (var shared=Reader(zip,"xl/sharedStrings.xml")) {
            if (shared!=null) {
                var cell=new StringBuilder();
                while (strings.Count<512 && shared.Read()) {
                    if (shared.NodeType==XmlNodeType.Text && cell.Length<150)
                        cell.Append(shared.Value,0,Math.Min(150,shared.Value.Length));
                    if (shared.NodeType==XmlNodeType.EndElement && shared.LocalName=="si") {
                        strings.Add(cell.ToString());
                        cell.Clear();
                    }
                }
            }
        }
        var rows=new StringBuilder();
        using (var xml=Reader(zip,"xl/worksheets/sheet1.xml")) {
            if (xml==null) return null;
            string type=null;
            bool value=false;
            while (rows.Length<350 && xml.Read()) {
                if (xml.NodeType==XmlNodeType.Element) {
                    if (xml.LocalName=="c") type=xml.GetAttribute("t");
                    value=xml.LocalName=="v" || xml.LocalName=="t";
                }
                if (value && xml.NodeType==XmlNodeType.Text) {
                    string field=xml.Value;
                    int index;
                    if (type=="s") field=int.TryParse(field,out index) && index>=0 && index<strings.Count ? strings[index] : "…";
                    if (rows.Length>0 && rows[rows.Length-1]!='\n') rows.Append("  ·  ");
                    rows.Append(field,0,Math.Min(150,field.Length));
                }
                if (xml.NodeType==XmlNodeType.EndElement && xml.LocalName=="row" && rows.Length>0)
                    rows.AppendLine();
            }
        }
        return rows.ToString().Trim();
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageFactory {
        [PreserveSig] int GetImage(System.Drawing.Size size,uint flags,out IntPtr handle);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid id,out IImageFactory item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr bitmap);

    static BitmapSource CachedThumbnail(string path)
    {
        Guid id=typeof(IImageFactory).GUID;
        IImageFactory item;
        if (SHCreateItemFromParsingName(path,IntPtr.Zero,ref id,out item)<0) return null;
        IntPtr handle=IntPtr.Zero;
        try {
            // SIIGBF_THUMBNAILONLY | SIIGBF_INCACHEONLY
            if (item.GetImage(new System.Drawing.Size(256,256),0x18,out handle)<0) return null;
            var bmp=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        } finally {
            if (handle!=IntPtr.Zero) DeleteObject(handle);
            Marshal.ReleaseComObject(item);
        }
    }
}
