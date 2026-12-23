using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LoopRecorder.Capture;

// 进程异常结束时由 Windows 关闭编码器，防止留下仍在采集画面的后台进程。
internal sealed class RecordingJob : IDisposable
{
    private readonly SafeFileHandle _job = CreateJobObject(IntPtr.Zero, null);

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    public void Attach(Process process)
    {
        const uint killOnJobClose = 0x2000;
        const int extendedLimitInformation = 9;
        var limits = new ExtendedLimits { Flags = killOnJobClose };
        if (_job.IsInvalid || !SetInformationJobObject(_job, extendedLimitInformation, ref limits,
                Marshal.SizeOf<ExtendedLimits>()) || !AssignProcessToJobObject(_job, process.SafeHandle))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法管理录屏进程，请检查当前 Windows 环境。");
    }

    public void Dispose() => _job.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int info, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
