using System.Diagnostics;
using System.Runtime.InteropServices;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public sealed record MemoryOptimizeResult(
    ulong FreeBeforeBytes,
    ulong FreeAfterBytes,
    ulong FreedBytes,
    int TrimmedProcesses,
    bool StandbyPurged);

public sealed class MemoryOptimizerService
{
    public ulong GetAvailablePhysicalBytes()
    {
        var mem = new Win32Api.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<Win32Api.MEMORYSTATUSEX>()
        };
        return Win32Api.GlobalMemoryStatusEx(ref mem) ? mem.ullAvailPhys : 0;
    }

    /// <summary>
    /// Windows has no "purge VRAM" call. Briefly claiming most of the dedicated VRAM makes the video memory
    /// manager move idle apps' data to system RAM; releasing it leaves that space free. Returns bytes claimed.
    /// ponytail: first adapter only, loop EnumAdapters if multi-GPU matters.
    /// </summary>
    public static ulong ClearVram(ulong limitBytes = ulong.MaxValue)
    {
        static T Method<T>(IntPtr com, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size));

        var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        var deviceId = new Guid("189819f1-1db6-4b57-be54-1821339b85f7");
        var heapId = new Guid("6b3b2502-6e51-45b3-90ee-9884265e8df3");
        const int featureLevel11 = 0xB000, defaultHeap = 1, buffersOnly = 0xC0;
        const int descSize = 304, dedicatedVramOffset = 272;

        var owned = new List<IntPtr>();
        IntPtr desc = Marshal.AllocHGlobal(descSize);
        try
        {
            Marshal.ThrowExceptionForHR(Win32Api.CreateDXGIFactory1(ref factoryId, out IntPtr factory));
            owned.Add(factory);
            Marshal.ThrowExceptionForHR(Method<Win32Api.DxgiEnumAdapters>(factory, 7)(factory, 0, out IntPtr adapter));
            owned.Add(adapter);
            Marshal.ThrowExceptionForHR(Method<Win32Api.DxgiGetDesc>(adapter, 8)(adapter, desc));
            ulong target = Math.Min((ulong)Marshal.ReadInt64(desc, dedicatedVramOffset) / 10 * 9, limitBytes);
            Marshal.ThrowExceptionForHR(Win32Api.D3D12CreateDevice(adapter, featureLevel11, ref deviceId, out IntPtr device));
            owned.Add(device);

            var createHeap = Method<Win32Api.D3D12CreateHeap>(device, 28);
            var heap = new Win32Api.D3D12_HEAP_DESC
            {
                SizeInBytes = Math.Min(256UL << 20, limitBytes),
                Type = defaultHeap,
                Flags = buffersOnly
            };
            ulong claimed = 0;
            while (claimed + heap.SizeInBytes <= target && createHeap(device, ref heap, ref heapId, out IntPtr block) >= 0)
            {
                owned.Add(block);
                claimed += heap.SizeInBytes;
            }
            return claimed;
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
            Marshal.FreeHGlobal(desc);
        }
    }

    public MemoryOptimizeResult OptimizeMemory(bool purgeStandbyList = true)
    {
        ulong before = GetAvailablePhysicalBytes();

        PrivilegeHelper.EnablePrivilege("SeIncreaseQuotaPrivilege");
        PrivilegeHelper.EnablePrivilege("SeProfileSingleProcessPrivilege");
        PrivilegeHelper.EnablePrivilege("SeDebugPrivilege");

        int trimmed = 0;
        int selfPid = Environment.ProcessId;

        foreach (Process proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == selfPid)
                {
                    continue;
                }

                if (ProcessControlService.ProtectedProcessNames.Contains(proc.ProcessName))
                {
                    continue;
                }

                IntPtr hProc = Win32Api.OpenProcess(
                    Win32Api.PROCESS_SET_QUOTA | Win32Api.PROCESS_QUERY_INFORMATION,
                    false,
                    (uint)proc.Id);

                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        if (Win32Api.EmptyWorkingSet(hProc))
                        {
                            trimmed++;
                        }
                    }
                    finally
                    {
                        Win32Api.CloseHandle(hProc);
                    }
                }
            }
            catch
            {
                // Protected or exited process
            }
            finally
            {
                proc.Dispose();
            }
        }

        bool standbyPurged = false;
        if (purgeStandbyList)
        {
            int cmdEmpty = Win32Api.MemoryEmptyWorkingSets;
            _ = Win32Api.NtSetSystemInformation(Win32Api.SystemMemoryListInformation, ref cmdEmpty, sizeof(int));

            int cmdFlush = Win32Api.MemoryFlushModifiedList;
            _ = Win32Api.NtSetSystemInformation(Win32Api.SystemMemoryListInformation, ref cmdFlush, sizeof(int));

            int cmdPurge = Win32Api.MemoryPurgeStandbyList;
            int status = Win32Api.NtSetSystemInformation(Win32Api.SystemMemoryListInformation, ref cmdPurge, sizeof(int));
            standbyPurged = status == 0;
        }

        ulong after = GetAvailablePhysicalBytes();
        ulong freed = after > before ? after - before : 0;

        return new MemoryOptimizeResult(before, after, freed, trimmed, standbyPurged);
    }
}
