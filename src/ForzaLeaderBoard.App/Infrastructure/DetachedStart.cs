using System.IO;
using System.Runtime.InteropServices;

namespace ForzaLeaderBoard.App.Infrastructure;

/// <summary>
/// Starts a program through the running Windows Explorer (its desktop's ShellExecute), so the new
/// process is Explorer's child instead of ours. Steam treats a game as running while the process it
/// launched, or anything that process started, is alive; a copy started this way is outside that tree.
/// </summary>
public static class DetachedStart
{
    private static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private const int CsidlDesktop = 0, SwcDesktop = 8, SwfoNeedDispatch = 1, SvgioBackground = 0, SwShowNormal = 1;

    /// <summary>Returns false (and starts nothing) if Explorer isn't available.</summary>
    public static bool TryStart(string file, string arguments)
    {
        try
        {
            dynamic shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindowsClsid, throwOnError: true)!)!;
            object location = CsidlDesktop, root = new();
            int hwnd;
            object desktop = shellWindows.FindWindowSW(ref location, ref root, SwcDesktop, out hwnd, SwfoNeedDispatch);

            var sidBrowser = SidTopLevelBrowser;
            var iidBrowser = typeof(IShellBrowser).GUID;
            Marshal.ThrowExceptionForHR(((IServiceProvider)desktop).QueryService(ref sidBrowser, ref iidBrowser, out var browser));
            var view = ((IShellBrowser)browser).QueryActiveShellView();

            var iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
            view.GetItemObject(SvgioBackground, ref iidDispatch, out var folderView);
            dynamic shell = ((dynamic)folderView).Application;
            shell.ShellExecute(file, arguments, Path.GetDirectoryName(file) ?? "", "open", SwShowNormal);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException
                                   or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            return false;
        }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    // Only QueryActiveShellView is called; the other slots just keep the vtable order.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp();                                   // IOleWindow
        void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB();
        void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream();
        void GetControlWindow(); void SendControlMsg();
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(); void ContextSensitiveHelp();                                   // IOleWindow
        void TranslateAccelerator(); void EnableModeless(); void UIActivate(); void Refresh();
        void CreateViewWindow(); void DestroyViewWindow(); void GetCurrentInfo(); void AddPropertySheetPages();
        void SaveViewState(); void SelectItem();
        void GetItemObject(uint item, ref Guid riid, [MarshalAs(UnmanagedType.IDispatch)] out object obj);
    }
}
