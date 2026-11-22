using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace OpenControlCenter.App.Startup;

public sealed class SingleInstance : IDisposable
{
    private const string WinUiSimMutex = "OpenControlCenter_WinUI_Sim_Mutex";
    private const string WinUiSimWake = "OpenControlCenter_WinUI_Sim_WakeEvent";
    private const string GlobalMutex = @"Global\OpenControlCenter_SingleInstance_Mutex";
    private const string LocalMutex = "OpenControlCenter_SingleInstance_Mutex";
    private const string LegacyWpfMutex = "BSCustomClevoController_SingleInstance_Mutex";
    private const string GlobalWake = @"Global\OpenControlCenter_WakeEvent";
    private const string LocalWake = "OpenControlCenter_WakeEvent";
    private const string LegacyWpfWake = "BSCustomClevoController_WakeEvent";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _wakeEvent;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _wakeThread;

    private volatile bool _disposed;

    public event Action? Activated;

    private SingleInstance(Mutex mutex, EventWaitHandle wakeEvent)
    {
        _mutex = mutex;
        _wakeEvent = wakeEvent;
        _wakeThread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "SingleInstanceWakeListener"
        };
        _wakeThread.Start();
    }

    public static bool IsAlreadyRunning(bool simulate)
    {
        if (simulate)
        {
            try
            {
                if (Mutex.TryOpenExisting(WinUiSimMutex, out Mutex? simMutex))
                {
                    simMutex.Dispose();
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            return false;
        }

        string[] mutexNames = { GlobalMutex, LocalMutex, LegacyWpfMutex };
        foreach (string name in mutexNames)
        {
            try
            {
                if (Mutex.TryOpenExisting(name, out Mutex? m))
                {
                    m.Dispose();
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception ex)
            {
                OpenControlCenter.Utility.AppLogger.Log("SingleInstance.IsAlreadyRunning", ex);
            }
        }

        return false;
    }

    public static void WakeExisting(bool simulate)
    {
        string[] eventNames = simulate
            ? new[] { WinUiSimWake }
            : new[] { GlobalWake, LocalWake, LegacyWpfWake };

        foreach (string name in eventNames)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? wakeHandle))
                {
                    using (wakeHandle)
                    {
                        wakeHandle.Set();
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                OpenControlCenter.Utility.AppLogger.Log("SingleInstance.WakeExisting", ex);
            }
        }
    }

    private static Mutex CreateSecuredMutex(bool initiallyOwned, string name, out bool createdNew)
    {
        try
        {
            var security = new MutexSecurity();
            security.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                MutexRights.FullControl,
                AccessControlType.Allow));
            return MutexAcl.Create(initiallyOwned, name, out createdNew, security);
        }
        catch
        {
            return new Mutex(initiallyOwned, name, out createdNew);
        }
    }

    private static EventWaitHandle CreateSecuredEvent(bool initialState, EventResetMode mode, string name, out bool createdNew)
    {
        try
        {
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));
            return EventWaitHandleAcl.Create(initialState, mode, name, out createdNew, security);
        }
        catch
        {
            return new EventWaitHandle(initialState, mode, name, out createdNew);
        }
    }

    public static SingleInstance? TryClaim(bool simulate, out bool alreadyRunning)
    {
        if (IsAlreadyRunning(simulate))
        {
            alreadyRunning = true;
            WakeExisting(simulate);
            return null;
        }

        bool useGlobal = !simulate && Program.IsAdministrator();
        string defaultMutexName = useGlobal ? GlobalMutex : LocalMutex;
        string mutexName = simulate ? WinUiSimMutex : defaultMutexName;
        string defaultEventName = useGlobal ? GlobalWake : LocalWake;
        string eventName = simulate ? WinUiSimWake : defaultEventName;

        var mutex = CreateSecuredMutex(true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            alreadyRunning = true;
            WakeExisting(simulate);
            return null;
        }

        alreadyRunning = false;
        var wakeEvent = CreateSecuredEvent(false, EventResetMode.AutoReset, eventName, out bool eventCreated);
        if (!eventCreated && !useGlobal)
        {
            OpenControlCenter.Utility.AppLogger.Log("SingleInstance.TryClaim", new InvalidOperationException("Attached to pre-existing local wake event."));
        }
        return new SingleInstance(mutex, wakeEvent);
    }

    private void ListenLoop()
    {
        WaitHandle[] handles = { _wakeEvent, _cts.Token.WaitHandle };
        while (!_cts.IsCancellationRequested)
        {
            int idx;
            try
            {
                idx = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            if (idx == 0 && !_disposed && !_cts.IsCancellationRequested)
            {
                try
                {
                    Activated?.Invoke();
                }
                catch (Exception ex)
                {
                    OpenControlCenter.Utility.AppLogger.Log("SingleInstance.Activated", ex);
                }
            }
            else
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        _cts.Cancel();
        try
        {
            _wakeThread.Join(1000);
        }
        catch (ThreadStateException)
        {
            // Thread was never started or already terminated.
        }
        _wakeEvent.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Calling thread may not own the mutex during shutdown teardown.
        }
        _mutex.Dispose();
        _cts.Dispose();
    }
}
