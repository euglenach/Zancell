using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Zancell.Windows;

public static partial class LocalPipe
{
    public static readonly string UserId = GetUserId();
    private static readonly uint Session = GetSession();

    private static string GetUserId()
    {
        using var user = WindowsIdentity.GetCurrent();
        return user.User!.Value;
    }

    private static uint GetSession() => ProcessIdToSessionId((uint)Environment.ProcessId, out var id)
        ? id : throw new UnauthorizedAccessException();

    public static string Name(bool demo) => $"Zancell.{UserId}.{Session}.{(demo ? "demo" : "app")}";

    public static NamedPipeServerStream Server(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public static NamedPipeClientStream Client(string name) => new(".", name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);

    public static bool IsLocalClient(NamedPipeServerStream server) =>
        GetNamedPipeClientSessionId(server.SafePipeHandle, out var id) && id == Session;

    public static int ClientProcess(NamedPipeServerStream server) =>
        GetNamedPipeClientProcessId(server.SafePipeHandle, out uint pid) ? (int)pid : 0;

    public static bool IsLocalServer(NamedPipeClientStream client) =>
        GetNamedPipeServerSessionId(client.SafePipeHandle, out var id) && id == Session;

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint pid, out uint id);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientSessionId(SafePipeHandle handle, out uint id);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerSessionId(SafePipeHandle handle, out uint id);
}
