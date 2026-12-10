using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using QuantumUpdater.Services;

namespace QuantumUpdater;

public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool startHidden = StartWithWindowsService.HasBackgroundSwitch(args);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App(startHidden);
        });
    }
}
