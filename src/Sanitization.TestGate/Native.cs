using System.Runtime.InteropServices;

namespace Sanitization.TestGate;

internal static partial class Native
{
    private const int JobObjectBasicProcessIdList = 3;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;
    private const uint LimitPriorityClass = 0x20;
    private const uint BelowNormalPriority = 0x4000;
    private const int GwlExStyle = -20;
    private const long WsExNoActivate = 0x08000000;
    private const long WsExToolWindow = 0x00000080;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong A, B, C, D, E, F;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObject(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(nint job, int infoClass, void* info, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryInformationJobObject(nint job, int infoClass, void* info, uint length, out uint returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(nint job, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(nint process);

    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(nint process);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    public static unsafe nint NewJob()
    {
        var job = CreateJobObject(0, null);
        if (job == 0) return 0;
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = KillOnJobClose | LimitPriorityClass, PriorityClass = BelowNormalPriority } };
        SetInformationJobObject(job, JobObjectExtendedLimitInformation, &info, (uint)sizeof(ExtendedLimit));
        return job;
    }

    public static void Assign(nint job, nint process)
    {
        if (job != 0) AssignProcessToJobObject(job, process);
    }

    public static void Kill(nint job)
    {
        if (job != 0) TerminateJobObject(job, 1);
    }

    public static unsafe List<uint> Members(nint job)
    {
        if (job == 0) return [];
        const int max = 1024;
        var buffer = stackalloc byte[8 + max * sizeof(nuint)];
        if (!QueryInformationJobObject(job, JobObjectBasicProcessIdList, buffer, (uint)(8 + max * sizeof(nuint)), out _)) return [];
        var count = *(uint*)(buffer + 4);
        var ids = (nuint*)(buffer + 8);
        var list = new List<uint>();
        for (var i = 0; i < count && i < max; i++) list.Add((uint)ids[i]);
        return list;
    }

    public static void Freeze(nint job, bool freeze)
    {
        foreach (var pid in Members(job))
        {
            var handle = OpenProcess(0x0800, false, pid);
            if (handle == 0) continue;
            if (freeze) NtSuspendProcess(handle);
            else NtResumeProcess(handle);
            CloseHandle(handle);
        }
    }

    public static void NoActivate(nint hwnd)
    {
        if (hwnd == 0) return;
        var style = (long)GetWindowLongPtr(hwnd, GwlExStyle);
        SetWindowLongPtr(hwnd, GwlExStyle, (nint)(style | WsExNoActivate | WsExToolWindow));
    }
}
