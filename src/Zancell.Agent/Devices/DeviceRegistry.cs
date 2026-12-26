using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Zancell.Agent.Devices;

internal static unsafe partial class DeviceRegistry
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Key(Guid Set, uint Index);

    public static readonly Key FriendlyName = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    public static readonly Key Container = new(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private const uint PresentEnumerator = 0x101;
    private const uint BufferSmall = 26;

    public static string StableId(string source, string token) =>
        source + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)).AsSpan(0, 12));

    public static string[] Devices(string bus)
    {
        for (int i = 0; i < 3; i++)
        {
            if (CM_Get_Device_ID_List_SizeW(out var count, bus, PresentEnumerator) != 0 || count > 4_194_304)
                throw new IOException();
            char[] ids = new char[count];
            fixed (char* p = ids)
            {
                var result = CM_Get_Device_ID_ListW(bus, p, count, PresentEnumerator);
                if (result == BufferSmall) continue;
                if (result != 0) throw new IOException();
                return new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            }
        }
        throw new IOException();
    }

    public static bool TryNode(string id, out uint node) => CM_Locate_DevNodeW(out node, id, 0) == 0;

    public static T? Read<T>(uint node, Key key, uint type) where T : unmanaged
    {
        T value = default;
        uint length = (uint)sizeof(T);
        return CM_Get_DevNode_PropertyW(node, in key, out var actual, &value, ref length, 0) == 0
            && length == sizeof(T) && type == actual ? value : null;
    }

    public static string? Name(uint node)
    {
        char* name = stackalloc char[512];
        uint size = 1024;
        return CM_Get_DevNode_PropertyW(node, in FriendlyName, out var actual, name, ref size, 0) == 0
            && actual == 18 && size > 2 ? new string(name, 0, (int)size / 2 - 1) : null;
    }

    public static string[] HidPaths(string instance)
    {
        Guid hid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
        if (CM_Get_Device_Interface_List_SizeW(out uint size, in hid, instance, 0) != 0 ||
            size is 0 or > 65536) return [];
        char[] buffer = new char[size];
        fixed (char* p = buffer)
        {
            if (CM_Get_Device_Interface_ListW(in hid, instance, p, size, 0) != 0) return [];
        }
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_ID_List_SizeW(out uint size, string enumerator, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_ID_ListW(string enumerator, char* ids, uint count, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Get_DevNode_PropertyW(uint node, in Key key, out uint type, void* data, ref uint bytes, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_Interface_List_SizeW(out uint size, in Guid guid, string id, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_Interface_ListW(in Guid guid, string id, char* path, uint size, uint flags);
}
