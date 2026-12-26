using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FactorioModStudio.Desktop;

/// <summary>
/// Installs a native <c>WKUIDelegate</c> on Avalonia's macOS <c>WKWebView</c>.
/// Avalonia.Controls.WebView 12.1.x leaves <c>WKWebView.UIDelegate</c> unset on macOS, which causes
/// <c>&lt;input type="file"&gt;</c> (including <c>webkitdirectory</c>), <c>window.confirm()</c>,
/// <c>window.alert()</c>, <c>window.prompt()</c>, and <c>window.open()</c> / <c>target="_blank"</c>
/// links to silently cancel.
/// </summary>
internal sealed unsafe class MacOsWebViewBridge : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.dylib";
    private const nint NSModalResponseOK = 1;
    private const nint NSAlertFirstButtonReturn = 1000;

    private static readonly object InitLock = new();
    private static IntPtr _delegateClass;

    private static readonly IntPtr ClsNSObject = objc_getClass("NSObject");
    private static readonly IntPtr ClsNSApplication = objc_getClass("NSApplication");
    private static readonly IntPtr ClsNSOpenPanel = objc_getClass("NSOpenPanel");
    private static readonly IntPtr ClsNSAlert = objc_getClass("NSAlert");
    private static readonly IntPtr ClsNSTextField = objc_getClass("NSTextField");
    private static readonly IntPtr ClsNSString = objc_getClass("NSString");

    private static readonly IntPtr SelAlloc = sel_registerName("alloc");
    private static readonly IntPtr SelInit = sel_registerName("init");
    private static readonly IntPtr SelInitWithFrame = sel_registerName("initWithFrame:");
    private static readonly IntPtr SelRelease = sel_registerName("release");
    private static readonly IntPtr SelSharedApplication = sel_registerName("sharedApplication");
    private static readonly IntPtr SelActivateIgnoringOtherApps = sel_registerName("activateIgnoringOtherApps:");
    private static readonly IntPtr SelSetUIDelegate = sel_registerName("setUIDelegate:");
    private static readonly IntPtr SelSetInspectable = sel_registerName("setInspectable:");
    private static readonly IntPtr SelOpenPanel = sel_registerName("openPanel");
    private static readonly IntPtr SelAllowsMultipleSelection = sel_registerName("allowsMultipleSelection");
    private static readonly IntPtr SelAllowsDirectories = sel_registerName("allowsDirectories");
    private static readonly IntPtr SelSetAllowsMultipleSelection = sel_registerName("setAllowsMultipleSelection:");
    private static readonly IntPtr SelSetCanChooseDirectories = sel_registerName("setCanChooseDirectories:");
    private static readonly IntPtr SelSetCanChooseFiles = sel_registerName("setCanChooseFiles:");
    private static readonly IntPtr SelSetResolvesAliases = sel_registerName("setResolvesAliases:");
    private static readonly IntPtr SelRunModal = sel_registerName("runModal");
    private static readonly IntPtr SelURLs = sel_registerName("URLs");
    private static readonly IntPtr SelSetMessageText = sel_registerName("setMessageText:");
    private static readonly IntPtr SelAddButtonWithTitle = sel_registerName("addButtonWithTitle:");
    private static readonly IntPtr SelSetAccessoryView = sel_registerName("setAccessoryView:");
    private static readonly IntPtr SelSetStringValue = sel_registerName("setStringValue:");
    private static readonly IntPtr SelStringValue = sel_registerName("stringValue");
    private static readonly IntPtr SelStringWithUTF8String = sel_registerName("stringWithUTF8String:");
    private static readonly IntPtr SelUTF8String = sel_registerName("UTF8String");
    private static readonly IntPtr SelRequest = sel_registerName("request");
    private static readonly IntPtr SelURL = sel_registerName("URL");
    private static readonly IntPtr SelAbsoluteString = sel_registerName("absoluteString");

    private IntPtr _wkWebView;
    private IntPtr _delegateInstance;

    private MacOsWebViewBridge(IntPtr wkWebView, IntPtr delegateInstance)
    {
        _wkWebView = wkWebView;
        _delegateInstance = delegateInstance;
    }

    public static MacOsWebViewBridge? Attach(IntPtr wkWebView)
    {
        if (!OperatingSystem.IsMacOS() || wkWebView == IntPtr.Zero) return null;

        var cls = EnsureDelegateClass();
        if (cls == IntPtr.Zero) return null;

        var instance = SendIntPtr(SendIntPtr(cls, SelAlloc), SelInit);
        if (instance == IntPtr.Zero) return null;

        SendVoid(wkWebView, SelSetUIDelegate, instance);
        if (OperatingSystem.IsMacOSVersionAtLeast(13, 3))
            SendVoidBool(wkWebView, SelSetInspectable, 1);

        return new MacOsWebViewBridge(wkWebView, instance);
    }

    public void Dispose()
    {
        if (_wkWebView != IntPtr.Zero)
        {
            SendVoid(_wkWebView, SelSetUIDelegate, IntPtr.Zero);
            _wkWebView = IntPtr.Zero;
        }
        if (_delegateInstance != IntPtr.Zero)
        {
            SendVoid(_delegateInstance, SelRelease);
            _delegateInstance = IntPtr.Zero;
        }
    }

    private static IntPtr EnsureDelegateClass()
    {
        lock (InitLock)
        {
            if (_delegateClass != IntPtr.Zero) return _delegateClass;

            var existing = objc_getClass("FmsWKUIDelegate");
            if (existing != IntPtr.Zero)
            {
                _delegateClass = existing;
                return _delegateClass;
            }

            var cls = objc_allocateClassPair(ClsNSObject, "FmsWKUIDelegate", 0);
            if (cls == IntPtr.Zero) return IntPtr.Zero;

            class_addMethod(
                cls,
                sel_registerName("webView:runOpenPanelWithParameters:initiatedByFrame:completionHandler:"),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&RunOpenPanel,
                "v@:@@@@");

            class_addMethod(
                cls,
                sel_registerName("webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:"),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&RunConfirmPanel,
                "v@:@@@@");

            class_addMethod(
                cls,
                sel_registerName("webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:"),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&RunAlertPanel,
                "v@:@@@@");

            class_addMethod(
                cls,
                sel_registerName("webView:runJavaScriptTextInputPanelWithPrompt:defaultText:initiatedByFrame:completionHandler:"),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&RunPromptPanel,
                "v@:@@@@@");

            class_addMethod(
                cls,
                sel_registerName("webView:createWebViewWithConfiguration:forNavigationAction:windowFeatures:"),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)&CreateWebView,
                "@@:@@@@");

            objc_registerClassPair(cls);
            _delegateClass = cls;
            return _delegateClass;
        }
    }

    private static void ActivateApp()
    {
        var app = SendIntPtr(ClsNSApplication, SelSharedApplication);
        if (app != IntPtr.Zero)
            SendVoidBool(app, SelActivateIgnoringOtherApps, 1);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RunOpenPanel(IntPtr self, IntPtr sel, IntPtr webView, IntPtr parameters, IntPtr frame, IntPtr completionHandler)
    {
        IntPtr urls = IntPtr.Zero;
        try
        {
            var allowsMultiple = parameters != IntPtr.Zero && SendBool(parameters, SelAllowsMultipleSelection) != 0;
            var allowsDirectories = parameters != IntPtr.Zero && SendBool(parameters, SelAllowsDirectories) != 0;

            var panel = SendIntPtr(ClsNSOpenPanel, SelOpenPanel);
            if (panel != IntPtr.Zero)
            {
                SendVoidBool(panel, SelSetAllowsMultipleSelection, (byte)(allowsMultiple ? 1 : 0));
                SendVoidBool(panel, SelSetCanChooseDirectories, (byte)(allowsDirectories ? 1 : 0));
                SendVoidBool(panel, SelSetCanChooseFiles, (byte)(allowsDirectories ? 0 : 1));
                SendVoidBool(panel, SelSetResolvesAliases, 1);

                ActivateApp();
                if (SendNInt(panel, SelRunModal) == NSModalResponseOK)
                    urls = SendIntPtr(panel, SelURLs);
            }
        }
        catch
        {
            urls = IntPtr.Zero;
        }

        InvokeBlockPtr(completionHandler, urls);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RunConfirmPanel(IntPtr self, IntPtr sel, IntPtr webView, IntPtr message, IntPtr frame, IntPtr completionHandler)
    {
        byte confirmed = 0;
        try
        {
            var alert = SendIntPtr(SendIntPtr(ClsNSAlert, SelAlloc), SelInit);
            if (alert != IntPtr.Zero)
            {
                try
                {
                    if (message != IntPtr.Zero) SendVoid(alert, SelSetMessageText, message);
                    SendIntPtr(alert, SelAddButtonWithTitle, CreateNSString("OK"));
                    SendIntPtr(alert, SelAddButtonWithTitle, CreateNSString("Cancel"));
                    ActivateApp();
                    if (SendNInt(alert, SelRunModal) == NSAlertFirstButtonReturn)
                        confirmed = 1;
                }
                finally
                {
                    SendVoid(alert, SelRelease);
                }
            }
        }
        catch
        {
            confirmed = 0;
        }

        InvokeBlockBool(completionHandler, confirmed);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RunAlertPanel(IntPtr self, IntPtr sel, IntPtr webView, IntPtr message, IntPtr frame, IntPtr completionHandler)
    {
        try
        {
            var alert = SendIntPtr(SendIntPtr(ClsNSAlert, SelAlloc), SelInit);
            if (alert != IntPtr.Zero)
            {
                try
                {
                    if (message != IntPtr.Zero) SendVoid(alert, SelSetMessageText, message);
                    SendIntPtr(alert, SelAddButtonWithTitle, CreateNSString("OK"));
                    ActivateApp();
                    SendNInt(alert, SelRunModal);
                }
                finally
                {
                    SendVoid(alert, SelRelease);
                }
            }
        }
        catch
        {
            // Still invoke completionHandler so WebKit never throws an unhandled completion exception.
        }

        InvokeBlockVoid(completionHandler);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RunPromptPanel(IntPtr self, IntPtr sel, IntPtr webView, IntPtr prompt, IntPtr defaultText, IntPtr frame, IntPtr completionHandler)
    {
        IntPtr result = IntPtr.Zero;
        try
        {
            var alert = SendIntPtr(SendIntPtr(ClsNSAlert, SelAlloc), SelInit);
            if (alert != IntPtr.Zero)
            {
                IntPtr field = IntPtr.Zero;
                try
                {
                    if (prompt != IntPtr.Zero) SendVoid(alert, SelSetMessageText, prompt);
                    SendIntPtr(alert, SelAddButtonWithTitle, CreateNSString("OK"));
                    SendIntPtr(alert, SelAddButtonWithTitle, CreateNSString("Cancel"));

                    field = SendIntPtrRect(SendIntPtr(ClsNSTextField, SelAlloc), SelInitWithFrame, new CGRect(0, 0, 260, 24));
                    if (field != IntPtr.Zero)
                    {
                        if (defaultText != IntPtr.Zero) SendVoid(field, SelSetStringValue, defaultText);
                        SendVoid(alert, SelSetAccessoryView, field);
                    }

                    ActivateApp();
                    if (SendNInt(alert, SelRunModal) == NSAlertFirstButtonReturn && field != IntPtr.Zero)
                        result = SendIntPtr(field, SelStringValue);
                }
                finally
                {
                    if (field != IntPtr.Zero) SendVoid(field, SelRelease);
                    SendVoid(alert, SelRelease);
                }
            }
        }
        catch
        {
            result = IntPtr.Zero;
        }

        InvokeBlockPtr(completionHandler, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static IntPtr CreateWebView(IntPtr self, IntPtr sel, IntPtr webView, IntPtr configuration, IntPtr navigationAction, IntPtr windowFeatures)
    {
        try
        {
            if (navigationAction != IntPtr.Zero)
            {
                var request = SendIntPtr(navigationAction, SelRequest);
                var url = request != IntPtr.Zero ? SendIntPtr(request, SelURL) : IntPtr.Zero;
                var abs = url != IntPtr.Zero ? SendIntPtr(url, SelAbsoluteString) : IntPtr.Zero;
                var utf8 = abs != IntPtr.Zero ? SendIntPtr(abs, SelUTF8String) : IntPtr.Zero;
                var urlString = utf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(utf8) : null;
                if (Uri.TryCreate(urlString, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    Process.Start(new ProcessStartInfo("open", uri.AbsoluteUri) { UseShellExecute = false });
            }
        }
        catch
        {
            // Ignore launch errors.
        }

        return IntPtr.Zero;
    }

    private static IntPtr CreateNSString(string text)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try { return SendIntPtr(ClsNSString, SelStringWithUTF8String, utf8); }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    // Objective-C 64-bit Block_layout has `invoke` function pointer at byte offset 16 (isa=8, flags=4, reserved=4).
    private static void InvokeBlockPtr(IntPtr block, IntPtr arg)
    {
        if (block == IntPtr.Zero) return;
        var invoke = Marshal.ReadIntPtr(block, 16);
        if (invoke != IntPtr.Zero)
            ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)invoke)(block, arg);
    }

    private static void InvokeBlockBool(IntPtr block, byte arg)
    {
        if (block == IntPtr.Zero) return;
        var invoke = Marshal.ReadIntPtr(block, 16);
        if (invoke != IntPtr.Zero)
            ((delegate* unmanaged[Cdecl]<IntPtr, byte, void>)invoke)(block, arg);
    }

    private static void InvokeBlockVoid(IntPtr block)
    {
        if (block == IntPtr.Zero) return;
        var invoke = Marshal.ReadIntPtr(block, 16);
        if (invoke != IntPtr.Zero)
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)invoke)(block);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGRect(double x, double y, double width, double height)
    {
        public readonly double X = x;
        public readonly double Y = y;
        public readonly double Width = width;
        public readonly double Height = height;
    }

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, nuint extraBytes);

    [DllImport(ObjC)]
    private static extern void objc_registerClassPair(IntPtr cls);

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern byte class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIntPtrRect(IntPtr receiver, IntPtr selector, CGRect rect);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector, IntPtr arg1);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidBool(IntPtr receiver, IntPtr selector, byte arg1);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendNInt(IntPtr receiver, IntPtr selector);
}
