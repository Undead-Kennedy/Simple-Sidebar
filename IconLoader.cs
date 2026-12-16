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
