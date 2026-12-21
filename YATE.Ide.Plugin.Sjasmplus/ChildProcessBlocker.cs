using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>A Windows job object that keeps a process from starting others.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ChildProcessBlocker : IDisposable
{
    private const int BasicLimitInformation = 2;
    private const uint LimitActiveProcess = 0x0008;

    private readonly nint _job;

    /// <exception cref="InvalidOperationException">Windows refused. The process has been stopped.</exception>
    public ChildProcessBlocker(Process process)
    {
        _job = CreateJobObject(0, 0);
        var limits = new JobLimits { LimitFlags = LimitActiveProcess, ActiveProcessLimit = 1 };
        if (_job == 0 ||
            !SetInformationJobObject(_job, BasicLimitInformation, ref limits, Marshal.SizeOf<JobLimits>()) ||
            !AssignProcessToJobObject(_job, process.Handle))
        {
            string reason = new Win32Exception().Message;
            Dispose();
            process.Kill();
            throw new InvalidOperationException($"The assembler cannot be kept from starting programs: {reason}");
        }
    }

    public void Dispose()
    {
        if (_job != 0)
        {
            CloseHandle(_job);
        }
    }

    /// <summary>JOBOBJECT_BASIC_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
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

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern nint CreateJobObject(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JobLimits info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
