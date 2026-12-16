using Microsoft.UI.Dispatching;

namespace VeronicaUnlocker;

internal sealed class AppServices
{
    internal AppServices(DispatcherQueue dispatcher)
    {
        string libPath = Path.Combine(AppContext.BaseDirectory, "lib");
        Tools = new DeviceToolRunner(libPath);
        Connection = new DeviceConnectionService(Tools, new AppleUsbProbe());
        Session = new DeviceSession(Connection, Tools, dispatcher);
        Activation = new ActivationWorkflow(Tools, Session, libPath);
        Ota = new OtaBlockService();
    }

    internal DeviceToolRunner Tools { get; }
    internal DeviceConnectionService Connection { get; }
    internal DeviceSession Session { get; }
    internal ActivationWorkflow Activation { get; }
    internal OtaBlockService Ota { get; }
}
