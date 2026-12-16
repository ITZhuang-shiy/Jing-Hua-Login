using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

internal sealed class ChildProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private IntPtr handle;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public IntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static readonly ChildProcessJob Shared = new ChildProcessJob();

    private ChildProcessJob()
    {
        try
        {
            IntPtr h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            uint len = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            if (SetInformationJobObject(h, JobObjectExtendedLimitInformation, ref info, len))
            {
                handle = h;
            }
            else
            {
                CloseHandle(h);
            }
        }
        catch { }
    }

    internal bool IsActive { get { return handle != IntPtr.Zero; } }

    internal bool TryAssign(Process process)
    {
        if (handle == IntPtr.Zero || process == null) return false;
        try
        {
            if (process.HasExited) return false;
            return AssignProcessToJobObject(handle, process.Handle);
        }
        catch
        {
            return false;
        }
    }

    internal static int CleanupOrphanClients(string baseDir)
    {
        int cleaned = 0;
        string expectedExe;
        try
        {
            expectedExe = Path.GetFullPath(Path.Combine(baseDir, "MinecraftClient-Movement.exe"));
        }
        catch
        {
            return 0;
        }

        Process[] procs;
        try { procs = Process.GetProcessesByName("MinecraftClient-Movement"); }
        catch { return 0; }

        foreach (var proc in procs)
        {
            try
            {
                string fileName = null;
                try { fileName = proc.MainModule != null ? proc.MainModule.FileName : null; }
                catch { }
                if (!string.IsNullOrEmpty(fileName) &&
                    string.Equals(Path.GetFullPath(fileName), expectedExe, StringComparison.OrdinalIgnoreCase))
                {
                    proc.Kill();
                    proc.WaitForExit(1000);
                    cleaned++;
                }
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }
        return cleaned;
    }

    public void Dispose()
    {
        IntPtr h = handle;
        handle = IntPtr.Zero;
        if (h != IntPtr.Zero)
        {
            try { CloseHandle(h); } catch { }
        }
    }
}
