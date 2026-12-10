using System.Runtime.InteropServices;

namespace QuantumUpdater.Tray;

/// <summary>
/// Thin Win32 COM wrapper over ITaskbarList3 to show live install/update progress on the Windows taskbar button (49.3).
/// Fails silently if the shell taskbar interface is not ready yet (e.g. hidden tray launch).
/// </summary>
public sealed class TaskbarProgress : IDisposable
{
    private readonly IntPtr _hwnd;
    private ITaskbarList3? _taskbar;
    private bool _initAttempted;
    private bool _disposed;

    public TaskbarProgress(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    public void Apply(TaskbarProgressState state)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var list = EnsureTaskbarList();
            if (list is null)
            {
                return;
            }

            if (state.Mode is TaskbarProgressMode.Normal or TaskbarProgressMode.Paused or TaskbarProgressMode.Error)
            {
                list.SetProgressValue(_hwnd, state.Completed, state.Total);
            }

            list.SetProgressState(_hwnd, (uint)state.Mode);
        }
        catch
        {
            // Ignore shell taskbar errors (e.g., Explorer restart or hidden window).
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_taskbar is not null && Marshal.IsComObject(_taskbar))
        {
            try
            {
                Marshal.FinalReleaseComObject(_taskbar);
            }
            catch
            {
                // Ignore COM cleanup errors on exit.
            }
        }
        _taskbar = null;
    }

    private ITaskbarList3? EnsureTaskbarList()
    {
        if (_taskbar is not null)
        {
            return _taskbar;
        }

        if (_initAttempted)
        {
            return null;
        }

        _initAttempted = true;
        var clsid = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090");
        var type = Type.GetTypeFromCLSID(clsid);
        if (type is null)
        {
            return null;
        }

        var obj = Activator.CreateInstance(type) as ITaskbarList3;
        if (obj is null)
        {
            return null;
        }

        obj.HrInit();
        _taskbar = obj;
        return _taskbar;
    }

    [ComImport]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        [PreserveSig] void HrInit();
        [PreserveSig] void AddTab(IntPtr hwnd);
        [PreserveSig] void DeleteTab(IntPtr hwnd);
        [PreserveSig] void ActivateTab(IntPtr hwnd);
        [PreserveSig] void SetActiveAlt(IntPtr hwnd);

        // ITaskbarList2
        [PreserveSig] void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);

        // ITaskbarList3
        [PreserveSig] void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        [PreserveSig] void SetProgressState(IntPtr hwnd, uint tbpFlags);
    }
}
