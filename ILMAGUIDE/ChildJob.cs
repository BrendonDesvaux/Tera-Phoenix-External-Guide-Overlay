using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class ChildJob
{
    private static readonly SafeFileHandle Handle = Create();

    internal static bool Attach(Process process) => !Handle.IsInvalid && AssignProcessToJobObject(Handle, process.Handle);

    private static SafeFileHandle Create()
    {
        var job = CreateJobObject(0, null);
        var limits = new Extended { Basic = new Basic { Flags = 0x2000 } };
        if (!job.IsInvalid && !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Extended>()))
            job.Dispose();
        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Basic
    {
        internal long PerProcess, PerJob;
        internal uint Flags;
        internal nuint MinWorkingSet, MaxWorkingSet;
        internal uint ActiveProcessLimit;
        internal nuint Affinity;
        internal uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Extended
    {
        internal Basic Basic;
        internal ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        internal nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Extended data, int length);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, nint process);
}
