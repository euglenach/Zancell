using System.Diagnostics;

namespace Zancell.Windows;

// Opt-in, read-only counters. Stopwatch timestamps share the Windows QPC time base
// across both processes. No IPC, log writes or periodic ticker on the hot path.
public sealed class WindowMetrics
{
    public const uint Query = Native.App + 32;
    public const string AgentClass = "Zancell.Measure.Agent", SettingsClass = "Zancell.Measure.Settings";
    public const string PipeSuffix = ".measure";
    public static int OffscreenX => Native.GetSystemMetrics(76) - 4800; // SM_XVIRTUALSCREEN
    public long Input, Presented, Ready, Revision = -1;
    public int Frames, Paints, Layouts;

    public void Present(long revision)
    {
        Presented = Stopwatch.GetTimestamp();
        Revision = revision;
        if (Ready == 0 && revision >= 0) Ready = Presented;
    }

    public nint Read(nuint key) => key switch
    {
        0 => (nint)Ready,
        1 => (nint)Input,
        2 => (nint)Presented,
        3 => (nint)Revision,
        4 => Frames,
        5 => Paints,
        6 => Layouts,
        // 7 is the Agent's visibility flag.
        8 => (nint)GC.GetTotalMemory(false),
        9 => (nint)GC.GetTotalAllocatedBytes(false),
        10 => GC.CollectionCount(0),
        _ => -1
    };
}
