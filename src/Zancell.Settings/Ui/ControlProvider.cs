using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static Zancell.Windows.Native;

namespace Zancell.Settings.Ui;

// COM contracts from UIAutomationCore.h. Native AOT generates the CCW for each exposed interface.
[GeneratedComInterface, Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c")]
internal partial interface IRawElementProviderSimple
{
    [PreserveSig] int GetProviderOptions(out int options);
    [PreserveSig] int GetPatternProvider(int pattern, out nint provider);
    [PreserveSig] int GetPropertyValue(int property, out ComVariant value);
    [PreserveSig] int GetHostRawElementProvider(out nint provider);
}

[GeneratedComInterface, Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2")]
internal partial interface IInvokeProvider
{
    [PreserveSig] int Invoke();
}

[GeneratedComInterface, Guid("56d00bd0-c4f4-433c-a836-1a52a57e0892")]
internal partial interface IToggleProvider
{
    [PreserveSig] int Toggle();
    [PreserveSig] int GetToggleState(out int state);
}

[GeneratedComInterface, Guid("c7935180-6fb3-4201-b174-7df73adbf64a")]
internal partial interface IValueProvider
{
    [PreserveSig] int SetValue(nint value);
    [PreserveSig] int GetValue(out nint value);
    [PreserveSig] int GetIsReadOnly(out int readOnly);
}

[GeneratedComClass]
internal sealed unsafe partial class ControlProvider(nint handle, string key, bool edit, bool toggle) :
    IRawElementProviderSimple, IInvokeProvider, IToggleProvider, IValueProvider
{
    private const int Unavailable = unchecked((int)0x80040201);
    private volatile bool _alive = true;
    private bool _returned;
    public volatile string Label = "";
    public volatile string? Help;
    public volatile bool Checked;
    public void Detach()
    {
        _alive = false;
        // Release UI Automation's per-HWND provider references on WM_DESTROY.
        if (_returned) UiaReturnRawElementProvider(handle, 0, 0, 0);
        _returned = false;
    }

    internal nint Return(nuint w, nint l)
    {
        _returned = true;
        void* provider = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(this);
        try { return UiaReturnRawElementProvider(handle, w, l, (nint)provider); }
        finally { ComInterfaceMarshaller<IRawElementProviderSimple>.Free(provider); }
    }

    public int GetProviderOptions(out int options)
    {
        options = 2; // ProviderOptions_ServerSideProvider
        return 0;
    }

    public int GetHostRawElementProvider(out nint provider)
    {
        provider = 0;
        return _alive ? UiaHostProviderFromHwnd(handle, out provider) : Unavailable;
    }

    public int GetPatternProvider(int pattern, out nint provider)
    {
        provider = pattern switch
        {
            10000 when !edit => (nint)ComInterfaceMarshaller<IInvokeProvider>.ConvertToUnmanaged(this),
            10015 when toggle => (nint)ComInterfaceMarshaller<IToggleProvider>.ConvertToUnmanaged(this),
            10002 when edit => (nint)ComInterfaceMarshaller<IValueProvider>.ConvertToUnmanaged(this),
            _ => 0
        };
        return 0;
    }

    public int GetPropertyValue(int property, out ComVariant value)
    {
        value = property switch
        {
            30003 => ComVariant.Create(edit ? 50004 : toggle ? 50002 : 50000),
            30005 => ComVariant.Create(Label),
            30013 when Help is { } help => ComVariant.Create(help),
            30011 => ComVariant.Create(key),
            30009 or 30010 or 30016 or 30017 => ComVariant.Create(true),
            _ => default
        };
        return 0;
    }

    public int Invoke() => !edit && _alive && PostMessageW(handle, 0xf5) != 0 ? 0 : Unavailable;
    public int Toggle() => toggle ? Invoke() : Unavailable;
    public int GetToggleState(out int state) { state = Checked ? 1 : 0; return _alive ? 0 : Unavailable; }

    public int SetValue(nint value)
    {
        if (!edit || !_alive || value == 0) return Unavailable;
        string input = Marshal.PtrToStringUni(value)!;
        if (input.Length > 64 || input.Any(char.IsControl)) return unchecked((int)0x80070057);
        return SetWindowTextW(handle, input) != 0 ? 0 : Unavailable;
    }

    public int GetValue(out nint value)
    {
        value = 0;
        if (!edit || !_alive) return Unavailable;
        char* text = stackalloc char[65];
        value = Marshal.StringToBSTR(new string(text, 0, GetWindowTextW(handle, text, 65)));
        return 0;
    }

    public int GetIsReadOnly(out int readOnly) { readOnly = 0; return 0; }

    [LibraryImport("UIAutomationCore.dll")]
    private static partial nint UiaReturnRawElementProvider(nint window, nuint w, nint l, nint provider);
    [LibraryImport("UIAutomationCore.dll")]
    private static partial int UiaHostProviderFromHwnd(nint window, out nint provider);
}
