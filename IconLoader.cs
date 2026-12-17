using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SimpleSidebar;

internal static class IconLoader
{
    const uint SHGFI_ICON = 0x100;
    const uint SHGFI_SYSICONINDEX = 0x4000;
    const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;

    // Listas de imagens do shell: 2 = extra grande (48 px), 4 = enorme (256 px).
    const int SHIL_EXTRALARGE = 2, SHIL_JUMBO = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    // Só os métodos até GetIcon, na ordem real da vtable do IImageList.
    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO fi, uint cb, uint flags);

    [DllImport("shell32.dll")]
    static extern int SHGetImageList(int list, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IImageList ppv);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    static ImageSource? _folder, _bigFolder;
    public static ImageSource? Folder => _folder ??= Load("folder", FILE_ATTRIBUTE_DIRECTORY, SHGFI_USEFILEATTRIBUTES, SHIL_EXTRALARGE);
    public static ImageSource? BigFolder => _bigFolder ??= Load("folder", FILE_ATTRIBUTE_DIRECTORY, SHGFI_USEFILEATTRIBUTES, SHIL_JUMBO);

    /// <summary>Ícone para a lista (48 px).</summary>
    public static ImageSource? Get(string path) => Load(path, 0, 0, SHIL_EXTRALARGE);

    /// <summary>Ícone para a grade de ícones grandes (até 256 px).</summary>
    public static ImageSource? GetBig(string path) => Load(path, 0, 0, SHIL_JUMBO);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);

    // ---------- Ícone personalizado de pasta (desktop.ini → IconResource) ----------

    /// <summary>Arquivo e índice do IconResource do desktop.ini da pasta, ou null se não houver ícone próprio.</summary>
    public static (string File, int Index)? FolderIconSpec(string dir)
    {
        try
        {
            var ini = Path.Combine(dir, "desktop.ini");
            if (!File.Exists(ini)) return null;

            const string key = "IconResource=";
            var spec = File.ReadLines(ini).Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith(key, StringComparison.OrdinalIgnoreCase));
            if (spec == null) return null;
            spec = spec[key.Length..];

            int index = 0, comma = spec.LastIndexOf(',');
            if (comma > 0 && int.TryParse(spec[(comma + 1)..].Trim(), out var n)) { index = n; spec = spec[..comma]; }

            spec = Environment.ExpandEnvironmentVariables(spec.Trim().Trim('"'));
            var file = Path.IsPathRooted(spec) ? spec : Path.Combine(dir, spec);
            return File.Exists(file) ? (file, index) : null;
        }
        catch { return null; }
    }

    /// <summary>Ícone próprio da pasta no tamanho pedido, ou null para usar o padrão.</summary>
    public static ImageSource? CustomFolder(string dir, int size)
    {
        if (FolderIconSpec(dir) is not var (file, index)) return null;
        try
        {
            if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                var dec = new IconBitmapDecoder(new Uri(file, UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var frame = dec.Frames.Where(f => f.PixelWidth >= size).OrderBy(f => f.PixelWidth).FirstOrDefault()
                            ?? dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                if (frame.CanFreeze) frame.Freeze();
                BitmapSource result = frame;
                if (frame.PixelWidth > size)
                {
                    double s = (double)size / frame.PixelWidth;
                    result = new TransformedBitmap(frame, new ScaleTransform(s, s));
                }
                result.Freeze();
                return result;
            }
            return FromResource(file, index, size);
        }
        catch { return null; }
    }

    static ImageSource? FromResource(string file, int index, int size)
    {
        var h = new IntPtr[1];
        return PrivateExtractIcons(file, index, size, size, h, null, 1, 0) >= 1 ? ToImage(h[0]) : null;
    }

    /// <summary>
    /// Monta o conteúdo de um .ico a partir de um .ico, de uma imagem, de um exe/dll ou do ícone que o shell
    /// mostra para qualquer outro arquivo. Imagens e ícones extraídos viram um quadrado de 256 px (PNG dentro do .ico).
    /// </summary>
    public static byte[]? BuildIco(string file)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".ico")
        {
            var raw = File.ReadAllBytes(file);
            return raw.Length > 6 && raw[2] == 1 && raw[3] == 0 ? raw : null;
        }

        BitmapSource? bmp = null;
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff")
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(file, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            bmp = bi;
        }
        else if (ext is ".exe" or ".dll") bmp = FromResource(file, 0, 256) as BitmapSource;
        bmp ??= Load(file, 0, 0, SHIL_JUMBO) as BitmapSource;
        if (bmp == null) return null;

        const int S = 256;
        double scale = Math.Min((double)S / bmp.PixelWidth, (double)S / bmp.PixelHeight);
        double w = bmp.PixelWidth * scale, h = bmp.PixelHeight * scale;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(bmp, new Rect((S - w) / 2, (S - h) / 2, w, h));
        var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rtb));
        using var pngStream = new MemoryStream();
        png.Save(pngStream);

        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);   // cabeçalho: ICO, 1 imagem
            bw.Write((byte)0); bw.Write((byte)0);                         // 256 x 256
            bw.Write((byte)0); bw.Write((byte)0);                         // sem paleta
            bw.Write((short)1); bw.Write((short)32);                      // planos, bits por pixel
            bw.Write((int)pngStream.Length); bw.Write(22);                // tamanho e posição dos dados
            bw.Write(pngStream.ToArray());
        }
        return ms.ToArray();
    }

    static ImageSource? Load(string path, uint attrs, uint extraFlags, int list)
    {
        var fi = new SHFILEINFO();
        var size = (uint)Marshal.SizeOf<SHFILEINFO>();

        if (SHGetFileInfo(path, attrs, ref fi, size, SHGFI_SYSICONINDEX | extraFlags) != IntPtr.Zero)
        {
            var fromList = FromImageList(list, fi.iIcon);
            if (fromList != null) return fromList;
        }

        // Plano B: ícone grande comum (32 px).
        fi = new SHFILEINFO();
        SHGetFileInfo(path, attrs, ref fi, size, SHGFI_ICON | extraFlags);
        return ToImage(fi.hIcon);
    }

    static ImageSource? FromImageList(int list, int index)
    {
        try
        {
            var iid = typeof(IImageList).GUID;
            if (SHGetImageList(list, ref iid, out var il) != 0 || il == null) return null;
            il.GetIcon(index, 1 /* ILD_TRANSPARENT */, out var hIcon);
            return ToImage(hIcon);
        }
        catch { return null; }
    }

    static ImageSource? ToImage(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally { DestroyIcon(hIcon); }
    }
}
