using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace VeronicaUnlocker;

internal enum SupervisionState
{
    Unknown,
    NotSupervised,
    Supervised
}

internal enum MdmEnrollmentState
{
    Unknown,
    NotEnrolled,
    Enrolled
}

internal sealed class DeviceSession : INotifyPropertyChanged, IDisposable
{
    private readonly DeviceConnectionService connection;
    private readonly DeviceToolRunner tools;
    private readonly DispatcherQueue dispatcher;
    private readonly string libPath = Path.Combine(AppContext.BaseDirectory, "lib");

    private DispatcherQueueTimer? timer;
    private Process? iproxyProcess;
    private string iproxyUdid = "";
    private bool polling;
    private bool disposed;
    private bool isBusy;
    private bool skipSetup;
    private bool isRefreshing;
    private double progress;
    private bool progressIndeterminate;
    private string operationStatus = "";
    private string operationDetail = "";
    private InfoBarSeverity operationSeverity = InfoBarSeverity.Informational;
    private string lastOperationError = "";
    private string lastSequenceResult = "";
    private string lastLoggedConnection = "";
    private string connectionException = "";
    private string activationState = "Unknown";
    private DeviceSnapshot snapshot = new("Waiting for device...", "No device query has completed yet.");
    private DevicePresentation presentation = DevicePresentation.Unknown;
    private string connectedUdid = "";

    internal DeviceSession(DeviceConnectionService connection, DeviceToolRunner tools, DispatcherQueue dispatcher)
    {
        this.connection = connection;
        this.tools = tools;
        this.dispatcher = dispatcher;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event EventHandler? DeviceChanged;

    internal DeviceSnapshot Snapshot => snapshot;
    internal DevicePresentation Presentation => presentation;
    internal bool HasDevice => snapshot.HasInfo;
    internal string ModelName => presentation.MarketingName;
    internal string ProductType => snapshot.Value("ProductType");
    internal string IosVersion => snapshot.Value("ProductVersion");
    internal string BuildVersion => snapshot.Value("BuildVersion");
    internal string SerialNumber => snapshot.Value("SerialNumber");
    internal string Udid => string.IsNullOrWhiteSpace(snapshot.Udid) ? connectedUdid : snapshot.Udid;
    internal string Imei => snapshot.Value("InternationalMobileEquipmentIdentity");
    internal string DeviceClass => snapshot.Value("DeviceClass");
    internal string ConnectionStatus => snapshot.Status;
    internal string ConnectionDetail => BuildConnectionDetail();
    internal InfoBarSeverity ConnectionSeverity =>
        connectionException.Length > 0 && !HasDevice ? InfoBarSeverity.Error :
        HasDevice && SupportKind != DeviceSupportKind.Unsupported ? InfoBarSeverity.Success :
        HasDevice ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
    internal DeviceSupportKind SupportKind => presentation.SupportKind;
    internal string SupportLabel => presentation.SupportLabel;
    internal string SupportDetail => presentation.SupportDetail;
    internal bool CanActivate => HasDevice && SupportKind == DeviceSupportKind.Checkm8 &&
        !string.IsNullOrWhiteSpace(SerialNumber) && !string.IsNullOrWhiteSpace(Udid);
    internal bool CanA5A6 => HasDevice && SupportKind == DeviceSupportKind.A5A6 &&
        !string.IsNullOrWhiteSpace(Udid);
    internal bool CanUseSsh => CanActivate;
    internal string ActivationState
    {
        get => activationState;
        private set => SetOperationField(ref activationState, value);
    }
    internal bool IsBusy
    {
        get => isBusy;
        private set => SetOperationField(ref isBusy, value);
    }

    internal bool IsRefreshing
    {
        get => isRefreshing;
        private set
        {
            if (isRefreshing == value) return;
            isRefreshing = value;
            OnPropertyChanged();
        }
    }

    internal bool SkipSetup
    {
        get => skipSetup;
        set
        {
            if (skipSetup == value) return;
            skipSetup = value;
            OnPropertyChanged();
        }
    }

    internal double Progress
    {
        get => progress;
        private set
        {
            if (Math.Abs(progress - value) < 0.01) return;
            progress = Math.Clamp(value, 0, 100);
            OnPropertyChanged();
        }
    }

    internal bool ProgressIndeterminate
    {
        get => progressIndeterminate;
        private set
        {
            if (progressIndeterminate == value) return;
            progressIndeterminate = value;
            OnPropertyChanged();
        }
    }

    internal string OperationStatus
    {
        get => operationStatus;
        private set
        {
            if (operationStatus == value) return;
            operationStatus = value;
            OnPropertyChanged();
        }
    }

    internal string OperationDetail
    {
        get => operationDetail;
        private set
        {
            if (operationDetail == value) return;
            operationDetail = value;
            OnPropertyChanged();
        }
    }

    internal InfoBarSeverity OperationSeverity
    {
        get => operationSeverity;
        private set
        {
            if (operationSeverity == value) return;
            operationSeverity = value;
            OnPropertyChanged();
        }
    }

    internal string LastOperationError
    {
        get => lastOperationError;
        private set => SetOperationField(ref lastOperationError, value);
    }

    internal string LastSequenceResult
    {
        get => lastSequenceResult;
        private set => SetOperationField(ref lastSequenceResult, value);
    }

    internal void Start()
    {
        if (disposed || timer != null) return;
        timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = true;
        timer.Tick += (_, _) => _ = PollAsync();
        timer.Start();
        _ = PollAsync();
    }

    internal async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            connection.Refresh();
            await PollAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    internal async Task PollAsync()
    {
        if (disposed || polling || IsBusy) return;
        polling = true;
        try
        {
            DeviceSnapshot next = await connection.PollAsync();
            if (disposed) return;
            connectionException = "";
            ApplySnapshot(next);
        }
        catch (Exception error)
        {
            if (disposed) return;
            connectionException = error.ToString();
            var failed = new DeviceSnapshot("Connection error", error.Message);
            ApplySnapshot(failed);
        }
        finally
        {
            polling = false;
        }
    }

    private void ApplySnapshot(DeviceSnapshot next)
    {
        bool changedDevice = !string.Equals(connectedUdid, next.Udid, StringComparison.OrdinalIgnoreCase);
        if (changedDevice)
        {
            StopIProxy();
            DeviceSshSession.ResetPassword();
            LastOperationError = "";
            LastSequenceResult = "";
            // Clear the previous session's banner/status so a result from an old
            // device session never lingers after reconnecting to a device.
            OperationStatus = "";
            OperationDetail = "";
            OperationSeverity = InfoBarSeverity.Informational;
            connectedUdid = next.Udid;
        }

        snapshot = next;
        presentation = DeviceModelCatalog.Describe(next.HasInfo ? next : null);

        if (CanActivate && !IsBusy)
            StartIProxy(next.Udid);
        else if (!CanActivate)
            StopIProxy();

        LogConnection(next.Status + Environment.NewLine + next.Detail);
        RaiseDeviceProperties();
        DeviceChanged?.Invoke(this, EventArgs.Empty);

        if (CanActivate && changedDevice)
            _ = EnsureIProxyAsync();

        if (changedDevice)
        {
            if (!string.IsNullOrWhiteSpace(next.Udid))
                _ = RefreshActivationStateAsync();
            else
                ActivationState = "Unknown";
        }
    }

    private async Task RefreshActivationStateAsync()
    {
        try
        {
            string state = await ReadActivationStateAsync();
            ActivationState = state;
        }
        catch
        {
            // Activation state is best-effort; "Unknown" is the default.
        }
    }

    private string BuildConnectionDetail()
    {
        var parts = new List<string> { snapshot.Detail };
        if (!string.IsNullOrWhiteSpace(connectionException)) parts.Add("Connection exception:\r\n" + connectionException);
        if (!string.IsNullOrWhiteSpace(lastSequenceResult)) parts.Add("Latest sequence result:\r\n" + lastSequenceResult);
        if (!string.IsNullOrWhiteSpace(lastOperationError)) parts.Add("Latest operation error:\r\n" + lastOperationError);
        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    private void LogConnection(string text)
    {
        if (text == lastLoggedConnection) return;
        lastLoggedConnection = text;
        AppLog.Write("device-detection.log", text);
    }

    internal void BeginOperation(string status)
    {
        timer?.Stop();
        IsBusy = true;
        Progress = 0;
        ProgressIndeterminate = false;
        OperationStatus = status;
        OperationDetail = "";
        OperationSeverity = InfoBarSeverity.Informational;
    }

    internal void ReportOperation(int percent, string status)
    {
        if (!IsBusy) return;
        ProgressIndeterminate = false;
        Progress = percent;
        OperationStatus = status;
    }

    internal void ReportIndeterminate(string status)
    {
        if (!IsBusy) return;
        ProgressIndeterminate = true;
        OperationStatus = status;
    }

    internal void CompleteOperation(string status, InfoBarSeverity severity, string detail)
    {
        IsBusy = false;
        Progress = severity == InfoBarSeverity.Error ? 0 : 100;
        OperationStatus = status;
        OperationDetail = detail;
        OperationSeverity = severity;
        if (severity == InfoBarSeverity.Error) LastOperationError = detail;
        else if (severity == InfoBarSeverity.Success) LastSequenceResult = detail;
        timer?.Start();
        connection.Refresh();
        _ = PollAsync();
        RaiseOperationProperties();

        if (severity == InfoBarSeverity.Success && !string.IsNullOrWhiteSpace(Udid))
            _ = RefreshActivationStateAsync();
    }

    internal async Task<bool> EnsureIProxyAsync()
    {
        if (string.IsNullOrWhiteSpace(Udid) || !CanActivate) return false;
        StartIProxy(Udid);
        await Task.Delay(350);
        return iproxyProcess is { HasExited: false };
    }

    private void StartIProxy(string udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) return;
        if (iproxyProcess is { HasExited: false } && string.Equals(iproxyUdid, udid, StringComparison.OrdinalIgnoreCase))
            return;

        StopIProxy();
        string iproxyPath = Path.Combine(libPath, "iproxy.exe");
        if (!File.Exists(iproxyPath)) return;
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = iproxyPath,
                WorkingDirectory = libPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("2222");
            info.ArgumentList.Add("44");
            info.ArgumentList.Add("-u");
            info.ArgumentList.Add(udid);
            info.Environment["PATH"] = libPath + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            iproxyProcess = Process.Start(info);
            iproxyUdid = udid;
            AppLog.Write("device-detection.log", "Started iproxy for " + udid + ".");
        }
        catch (Exception error)
        {
            AppLog.Write("device-detection.log", "Could not start iproxy: " + error.Message);
            iproxyProcess = null;
            iproxyUdid = "";
        }
    }

    internal void StopIProxy()
    {
        try
        {
            if (iproxyProcess is { HasExited: false })
            {
                iproxyProcess.Kill(entireProcessTree: true);
                iproxyProcess.WaitForExit(1000);
            }
        }
        catch
        {
        }
        finally
        {
            try { iproxyProcess?.Dispose(); } catch { }
            iproxyProcess = null;
            iproxyUdid = "";
        }
    }

    internal async Task<string> ReadActivationStateAsync()
    {
        if (string.IsNullOrWhiteSpace(Udid)) return "Unknown";
        ToolResult state = await tools.RunAsync("ideviceinfo.exe",
            new[] { "-u", Udid, "-k", "ActivationState" }, TimeSpan.FromSeconds(3));
        string value = state.Output.Trim();
        if (!state.Succeeded || string.IsNullOrWhiteSpace(value) || value.Contains('\n') || value.Contains(':'))
        {
            SequenceDiagnostics.Write("ActivationState query unavailable: " + state.Error);
            return "Unknown";
        }
        return value;
    }

    internal async Task<SupervisionState> ReadSupervisionStateAsync()
    {
        if (string.IsNullOrWhiteSpace(Udid)) return SupervisionState.Unknown;
        ToolResult result = await tools.RunAsync("ideviceinfo.exe",
            new[] { "-u", Udid, "-k", "IsSupervised" }, TimeSpan.FromSeconds(5));
        string value = result.Output.Trim();
        if (!result.Succeeded || string.IsNullOrWhiteSpace(value)) return SupervisionState.Unknown;
        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1") return SupervisionState.Supervised;
        if (value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0") return SupervisionState.NotSupervised;
        return SupervisionState.Unknown;
    }

    internal async Task<MdmEnrollmentState> ReadMdmEnrollmentStateAsync()
    {
        if (string.IsNullOrWhiteSpace(Udid)) return MdmEnrollmentState.Unknown;
        foreach (string key in new[] { "MDMProtocolVersion", "IsMDMUnremovable", "MDMEnrollmentID" })
        {
            ToolResult result = await tools.RunAsync("ideviceinfo.exe",
                new[] { "-u", Udid, "-k", key }, TimeSpan.FromSeconds(5));
            string value = result.Output.Trim();
            if (result.Succeeded && !string.IsNullOrWhiteSpace(value)) return MdmEnrollmentState.Enrolled;
        }

        ToolResult domain = await tools.RunAsync("ideviceinfo.exe",
            new[] { "-u", Udid, "-q", "com.apple.mdm" }, TimeSpan.FromSeconds(5));
        if (domain.Succeeded && domain.Output.Contains("MDMProtocolVersion", StringComparison.OrdinalIgnoreCase))
            return MdmEnrollmentState.Enrolled;
        return MdmEnrollmentState.Unknown;
    }

    internal void SetLastSequenceResult(string detail) => LastSequenceResult = detail;

    internal void SetLastOperationError(string detail) => LastOperationError = detail;

    internal void ClearOperationMessages()
    {
        LastOperationError = "";
        LastSequenceResult = "";
        OperationStatus = "";
        OperationDetail = "";
        OperationSeverity = InfoBarSeverity.Informational;
    }

    private void RaiseDeviceProperties()
    {
        foreach (string name in new[]
        {
            nameof(HasDevice), nameof(ModelName), nameof(ProductType), nameof(IosVersion),
            nameof(BuildVersion), nameof(SerialNumber), nameof(Udid), nameof(Imei),
            nameof(DeviceClass), nameof(ConnectionStatus), nameof(ConnectionDetail),
            nameof(ConnectionSeverity), nameof(SupportKind), nameof(SupportLabel),
            nameof(SupportDetail), nameof(CanActivate), nameof(CanA5A6), nameof(CanUseSsh),
            nameof(ActivationState)
        })
            OnPropertyChanged(name);
        RaisedPresentationChanged();
    }

    private void RaisedPresentationChanged()
    {
        OnPropertyChanged(nameof(Presentation));
        OnPropertyChanged(nameof(Snapshot));
    }

    private void RaiseOperationProperties()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressIndeterminate));
        OnPropertyChanged(nameof(OperationStatus));
        OnPropertyChanged(nameof(OperationDetail));
        OnPropertyChanged(nameof(OperationSeverity));
        OnPropertyChanged(nameof(LastOperationError));
        OnPropertyChanged(nameof(LastSequenceResult));
        OnPropertyChanged(nameof(ConnectionDetail));
    }

    private void SetOperationField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { timer?.Stop(); } catch { }
        timer = null;
        StopIProxy();
        DeviceSshSession.ResetPassword();
    }
}
