using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using static AITool.AITOOL;

namespace AITool
{
    //---------------- Run AITool as a Windows service (patch 44) ----------------
    //The same AITool.exe runs as the service, started with "--service". It runs exactly as usual, but with no one
    //to see its window (services have no desktop), so it doesn't ask anything: see History and cameras on the
    //phone page, and the Log. To use the window, open AITool normally: it offers to stop the service first, and to
    //start it again when you close it.
    //
    //This talks to Windows' Service Control Manager directly (advapi32), so no extra package is needed.
    public static class WindowsService
    {
        //The service's name: normally "AITool", but an AITool service someone made another way (e.g. with NSSM) may
        //have any name, so the first service found that runs AITool.exe is used (see FindExisting)
        public const string DefaultName = "AITool";
        private static string _name = null;
        public static string Name
        {
            get
            {
                if (_name == null)
                    _name = FindExisting() ?? DefaultName;
                return _name;
            }
        }

        //Looks again (after installing or removing)
        public static void Refresh() => _name = null;

        //A service that runs AITool.exe: directly (ImagePath), or through a helper such as NSSM or srvany (which keep
        //the program they run in the service's Parameters\Application). "AITool" itself is preferred if it's one.
        private static string FindExisting()
        {
            try
            {
                string exe = System.IO.Path.GetFileName(Environment.ProcessPath ?? "AITool.exe");
                if (string.IsNullOrEmpty(exe))
                    exe = "AITool.exe";
                using Microsoft.Win32.RegistryKey services = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", false);
                if (services == null)
                    return null;
                string found = null;
                foreach (string svc in services.GetSubKeyNames())
                {
                    try
                    {
                        using Microsoft.Win32.RegistryKey k = services.OpenSubKey(svc, false);
                        string image = k?.GetValue("ImagePath", "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                        if (image.Length == 0)
                            continue;
                        bool runsAITool = image.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!runsAITool)
                        {
                            using Microsoft.Win32.RegistryKey prm = k.OpenSubKey("Parameters", false);
                            string app = prm?.GetValue("Application", "")?.ToString() ?? "";
                            runsAITool = app.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                        if (!runsAITool)
                            continue;
                        if (svc.Equals(DefaultName, StringComparison.OrdinalIgnoreCase))
                            return svc;
                        if (found == null)
                            found = svc;
                    }
                    catch { }
                }
                return found;
            }
            catch
            {
                return null;
            }
        }
        public const string DisplayName = "AITool";
        public const string Description = "AITool (AI detection for Blue Iris). Runs in the background; open AITool to see its window.";

        //service states (SERVICE_STATUS.dwCurrentState)
        public const int NotInstalled = 0, Stopped = 1, StartPending = 2, StopPending = 3, Running = 4, ContinuePending = 5, PausePending = 6, Paused = 7;

        //Set by the desktop copy when it stopped the service to open its window
        public static bool StoppedByUs = false;

        //Set when the window is closed with "Yes: keep running as a service": the service is started once this AITool
        //has closed (see Program.Main)
        public static bool StartOnExit = false;

        //Set (in service mode) when AITool closes to restart (e.g. Telegram "restart"): the service reports a failure,
        //so Windows restarts it (the recovery settings made when it was installed)
        public static bool RestartAfterExit = false;

        //Set by Shell: asks AITool to close when Windows stops the service
        public static Action StopRequested = null;

        //==================== running as the service ====================

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_TABLE_ENTRY
        {
            public string lpServiceName;
            public ServiceMainDelegate lpServiceProc;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public int dwServiceType;
            public int dwCurrentState;
            public int dwControlsAccepted;
            public int dwWin32ExitCode;
            public int dwServiceSpecificExitCode;
            public int dwCheckPoint;
            public int dwWaitHint;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void ServiceMainDelegate(int argc, IntPtr argv);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int HandlerExDelegate(int control, int eventType, IntPtr eventData, IntPtr context);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool StartServiceCtrlDispatcherW(SERVICE_TABLE_ENTRY[] table);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterServiceCtrlHandlerExW(string serviceName, HandlerExDelegate handler, IntPtr context);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetServiceStatus(IntPtr statusHandle, ref SERVICE_STATUS status);

        private const int SERVICE_WIN32_OWN_PROCESS = 0x10;
        private const int SERVICE_ACCEPT_STOP = 0x1, SERVICE_ACCEPT_SHUTDOWN = 0x4;
        private const int SERVICE_CONTROL_STOP = 1, SERVICE_CONTROL_INTERROGATE = 4, SERVICE_CONTROL_SHUTDOWN = 5;
        private const int NO_ERROR = 0, ERROR_CALL_NOT_IMPLEMENTED = 120, ERROR_SERVICE_SPECIFIC_ERROR = 1066;

        //kept in fields so they aren't garbage collected while Windows still holds them
        private static ServiceMainDelegate _serviceMain;
        private static HandlerExDelegate _handler;
        private static IntPtr _statusHandle = IntPtr.Zero;
        private static SERVICE_STATUS _status;
        private static int _checkPoint = 0;
        private static readonly object _statusLock = new object();
        private static Action _runApp;
        private static Thread _appThread;
        private static volatile bool _stopRequested = false;

        //Runs 'runApp' (the normal AITool start, on its own window thread) as the service.
        //Returns false straight away if AITool wasn't started by Windows as a service (e.g. "--service" typed by hand).
        public static bool Run(Action runApp)
        {
            _runApp = runApp;
            _serviceMain = ServiceMain;
            SERVICE_TABLE_ENTRY[] table = new SERVICE_TABLE_ENTRY[]
            {
                new SERVICE_TABLE_ENTRY { lpServiceName = Name, lpServiceProc = _serviceMain },
                new SERVICE_TABLE_ENTRY { lpServiceName = null, lpServiceProc = null }
            };
            //blocks until the service has stopped
            return StartServiceCtrlDispatcherW(table);
        }

        private static void ServiceMain(int argc, IntPtr argv)
        {
            _handler = Handler;
            _statusHandle = RegisterServiceCtrlHandlerExW(Name, _handler, IntPtr.Zero);
            if (_statusHandle == IntPtr.Zero)
                return;

            SetState(StartPending, 30000);

            _appThread = new Thread(() =>
            {
                int exitCode = NO_ERROR;
                try
                {
                    _runApp();
                }
                catch (Exception ex)
                {
                    try { Log("Error: The AITool service stopped because of an error: " + ex.Msg()); } catch { }
                    exitCode = ERROR_SERVICE_SPECIFIC_ERROR;
                }
                //AITool closed without being asked to (a restart, or a problem): report a failure so Windows
                //restarts it. When the service was stopped on purpose, report a normal stop.
                if (!_stopRequested && exitCode == NO_ERROR)
                    exitCode = ERROR_SERVICE_SPECIFIC_ERROR;
                SetState(Stopped, 0, exitCode);
            });
            _appThread.Name = "AITool service";
            _appThread.IsBackground = false;
            _appThread.SetApartmentState(ApartmentState.STA);   //a window thread, like the normal start
            _appThread.Start();

            //AITool takes a while to load, but it's working: say so now, so Windows doesn't time the start out
            SetState(Running, 0);
        }

        private static int Handler(int control, int eventType, IntPtr eventData, IntPtr context)
        {
            switch (control)
            {
                case SERVICE_CONTROL_STOP:
                case SERVICE_CONTROL_SHUTDOWN:
                    if (_stopRequested)
                        return NO_ERROR;
                    _stopRequested = true;
                    SetState(StopPending, 30000);
                    try { Log($"The AITool service is being stopped by Windows ({(control == SERVICE_CONTROL_SHUTDOWN ? "shutting down" : "stop")})."); } catch { }
                    try { StopRequested?.Invoke(); } catch { }

                    //while AITool closes, keep telling Windows it's still stopping; give up after a minute
                    new Thread(() =>
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        while (_appThread != null && _appThread.IsAlive && sw.ElapsedMilliseconds < 60000)
                        {
                            if (_appThread.Join(2000))
                                break;
                            SetState(StopPending, 10000);
                        }
                        if (_appThread != null && _appThread.IsAlive)
                        {
                            try { Log("Error: AITool didn't close within a minute of the service being stopped, so it was ended."); } catch { }
                            SetState(Stopped, 0);
                            Environment.Exit(0);
                        }
                    }) { IsBackground = true, Name = "AITool service stop" }.Start();
                    return NO_ERROR;

                case SERVICE_CONTROL_INTERROGATE:
                    lock (_statusLock)
                        SetServiceStatus(_statusHandle, ref _status);
                    return NO_ERROR;

                default:
                    return ERROR_CALL_NOT_IMPLEMENTED;
            }
        }

        private static void SetState(int state, int waitHintMS, int exitCode = NO_ERROR)
        {
            if (_statusHandle == IntPtr.Zero)
                return;
            lock (_statusLock)
            {
                bool pending = state == StartPending || state == StopPending;
                _status.dwServiceType = SERVICE_WIN32_OWN_PROCESS;
                _status.dwCurrentState = state;
                _status.dwControlsAccepted = state == Running ? (SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN) : 0;
                _status.dwWin32ExitCode = exitCode;
                _status.dwServiceSpecificExitCode = exitCode == ERROR_SERVICE_SPECIFIC_ERROR ? 1 : 0;
                _status.dwCheckPoint = pending ? ++_checkPoint : 0;
                _status.dwWaitHint = waitHintMS;
                SetServiceStatus(_statusHandle, ref _status);
            }
        }

        //==================== seeing and controlling the service from the desktop ====================

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManagerW(string machineName, string databaseName, int access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, int access);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr service, ref SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        private const int SC_MANAGER_CONNECT = 0x1, SERVICE_QUERY_STATUS = 0x4;

        //The service's state (Running, Stopped...), or NotInstalled. Needs no admin rights.
        public static int GetState()
        {
            IntPtr scm = IntPtr.Zero, svc = IntPtr.Zero;
            try
            {
                scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
                if (scm == IntPtr.Zero)
                    return NotInstalled;
                svc = OpenServiceW(scm, Name, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                    return NotInstalled;
                SERVICE_STATUS st = new SERVICE_STATUS();
                return QueryServiceStatus(svc, ref st) ? st.dwCurrentState : NotInstalled;
            }
            catch
            {
                return NotInstalled;
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                if (scm != IntPtr.Zero) CloseServiceHandle(scm);
            }
        }

        //The service's settings in the registry (readable without admin rights)
        private static string ServiceKey => @"SYSTEM\CurrentControlSet\Services\" + Name;

        private static string ReadServiceValue(string value)
        {
            try
            {
                using Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ServiceKey, false);
                return k?.GetValue(value, "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        //What the service runs (e.g. "C:\AI Tool\AITool.exe" --service, or nssm.exe for a service made with NSSM)
        public static string ProgramPath => ReadServiceValue("ImagePath");

        //The account it logs on as (LocalSystem, or e.g. .\Nick Kay)
        public static string Account => ReadServiceValue("ObjectName");

        //How it starts (the service's "Start" value): 2 = Automatic (with Windows), 3 = Manual, 4 = Disabled
        public static int StartType
        {
            get
            {
                int.TryParse(ReadServiceValue("Start"), out int v);
                return v;
            }
        }

        //True when it starts with Windows by itself (Automatic, or Automatic (Delayed Start))
        public static bool StartsWithWindows => StartType == 2;

        public static string StartTypeText
        {
            get
            {
                switch (StartType)
                {
                    case 2: return "it starts with Windows";
                    case 3: return "set to Manual: it only starts when started";
                    case 4: return "Disabled";
                    default: return "";
                }
            }
        }

        //True when the service is AITool's own (this AITool.exe with --service), not e.g. one made with NSSM
        public static bool IsOurs
        {
            get
            {
                string p = ProgramPath;
                string me = Environment.ProcessPath ?? "";
                return p.IndexOf("--service", StringComparison.OrdinalIgnoreCase) >= 0 &&
                       (me.Length == 0 || p.IndexOf(me, StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }

        //The program file the service runs, for messages ("nssm.exe", "AITool.exe")
        public static string ProgramName
        {
            get
            {
                string p = ProgramPath.Trim();
                string exe = p.StartsWith("\"") ? p.Substring(1).Split('"')[0] : p.Split(' ')[0];
                try { return System.IO.Path.GetFileName(exe); } catch { return exe; }
            }
        }

        public static bool IsInstalled => GetState() != NotInstalled;
        public static bool IsRunning { get { int s = GetState(); return s == Running || s == StartPending || s == ContinuePending; } }

        public static string StateText()
        {
            string s;
            switch (GetState())
            {
                case NotInstalled: return "not installed";
                case Stopped: s = $"installed, stopped ({StartTypeText})"; break;
                case Running: s = "running"; break;
                case StartPending: s = "starting"; break;
                case StopPending: s = "stopping"; break;
                default: s = "installed"; break;
            }
            //an AITool service made another way (e.g. with NSSM), maybe with another name
            if (!IsOurs)
                s += $", set up with {ProgramName}";
            if (!Name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase))
                s += $" (called '{Name}')";
            return s;
        }

        //Waits up to 'ms' for the service to reach 'state'
        public static bool WaitFor(int state, int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (GetState() == state)
                    return true;
                Thread.Sleep(500);
            }
            return GetState() == state;
        }

        //Installing, removing, starting and stopping a service need admin rights, so they run in a PowerShell that
        //Windows asks permission for. Returns false if it couldn't be started (e.g. No on the permission question).
        private static bool RunElevated(string script, bool wait, int waitMS = 60000)
        {
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Continue'\r\n" + script));
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using Process p = Process.Start(psi);
                if (p == null)
                    return false;
                if (wait)
                    p.WaitForExit(waitMS);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Log("The Windows permission question was answered No, so the AITool service wasn't changed.");
                return false;
            }
            catch (Exception ex)
            {
                Log("Error: Couldn't change the AITool service: " + ex.Msg());
                return false;
            }
        }

        private static string Q(string s) => "'" + (s ?? "").Replace("'", "''") + "'";   //a PowerShell 'quoted' string

        //Installs the service (starts automatically with Windows, a little after it boots; restarts if AITool stops
        //unexpectedly). If startAfterPid is given, the service starts once that process (this AITool) has closed.
        //An existing service called AITool (e.g. one made with NSSM) is switched over to AITool's own: it keeps the
        //account it logs on as (and that account's saved password), and NSSM's settings for it are removed.
        public static bool Install(string exePath, int startAfterPid = 0)
        {
            string bin = "\"" + exePath + "\" --service";
            string key = "HKLM:\\" + ServiceKey;
            string script =
                $"if (Get-Service -Name {Q(Name)} -ErrorAction SilentlyContinue) {{\r\n" +
                $"  Stop-Service -Name {Q(Name)} -Force -ErrorAction SilentlyContinue\r\n" +
                $"  Set-ItemProperty -Path {Q(key)} -Name ImagePath -Value {Q(bin)}\r\n" +
                $"  Set-ItemProperty -Path {Q(key)} -Name DisplayName -Value {Q(DisplayName)}\r\n" +
                $"  Set-ItemProperty -Path {Q(key)} -Name Description -Value {Q(Description)}\r\n" +
                $"  Remove-Item -Path {Q(key + "\\Parameters")} -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                $"}} else {{\r\n" +
                $"  New-Service -Name {Q(Name)} -BinaryPathName {Q(bin)} -DisplayName {Q(DisplayName)} -Description {Q(Description)} -StartupType Automatic | Out-Null\r\n" +
                $"}}\r\n" +
                $"sc.exe config {Q(Name)} start= delayed-auto | Out-Null\r\n" +
                $"sc.exe failure {Q(Name)} reset= 86400 actions= restart/10000/restart/10000/restart/60000 | Out-Null\r\n" +
                $"sc.exe failureflag {Q(Name)} 1 | Out-Null\r\n" +
                (startAfterPid > 0 ? $"Wait-Process -Id {startAfterPid} -Timeout 120 -ErrorAction SilentlyContinue\r\nStart-Sleep -Seconds 2\r\n" : "") +
                (startAfterPid > 0 ? $"Start-Service -Name {Q(Name)}\r\n" : "");
            Log($"Installing AITool as a Windows service ('{bin}')...");
            return RunElevated(script, startAfterPid <= 0);
        }

        public static bool Remove()
        {
            string script =
                $"Stop-Service -Name {Q(Name)} -Force -ErrorAction SilentlyContinue\r\n" +
                $"sc.exe delete {Q(Name)} | Out-Null\r\n";
            Log("Removing the AITool Windows service...");
            return RunElevated(script, true);
        }

        //Stops the service and waits (up to a minute) for it to stop
        public static bool Stop()
        {
            Log("Stopping the AITool Windows service...");
            if (!RunElevated($"Stop-Service -Name {Q(Name)} -Force\r\n", true))
                return false;
            bool ok = WaitFor(Stopped, 60000);
            if (ok)
                StoppedByUs = true;
            return ok;
        }

        //Starts the service once process 'afterPid' (this AITool) has closed
        public static bool StartAfterExit(int afterPid)
        {
            Log("Starting the AITool Windows service again once this AITool has closed...");
            return RunElevated($"Wait-Process -Id {afterPid} -Timeout 120 -ErrorAction SilentlyContinue\r\nStart-Sleep -Seconds 2\r\nStart-Service -Name {Q(Name)}\r\n", false);
        }
    }
}
