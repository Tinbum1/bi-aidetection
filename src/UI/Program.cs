using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AITool
{
    static class Program
    {

        /// <summary>
        /// Der Haupteinstiegspunkt für die Anwendung.
        /// </summary>
        [STAThread]


        static void Main()
        {
            //(done first: the questions below are windows too)
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            //---- Windows service (patch 44) ----
            //Started by Windows as the service ("--service"): no window and no questions (see WindowsService.cs).
            bool serviceMode = Array.Exists(Environment.GetCommandLineArgs(), a => a.Equals("--service", StringComparison.OrdinalIgnoreCase));
            //Started by a service some other way (e.g. NSSM runs AITool.exe itself): services run in Windows'
            //"session 0", with no desktop. AITool must not ask anything there (no one can answer), but NSSM does
            //the service's work, so it runs as usual otherwise.
            bool inServiceSession = false;
            try { inServiceSession = Process.GetCurrentProcess().SessionId == 0; } catch { }

            if (serviceMode || inServiceSession)
            {
                Global.IsService = true;
                //services start in C:\Windows\System32: work from AITool's own folder, as when it's opened normally
                try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
            }
            else if (!AskAboutRunningService())
            {
                return;
            }

            //To prevent more than one copy running in memory, all trying to access same log and settings files
            List<Global.ClsProcess> prcs = Global.GetProcessesByPath(Assembly.GetEntryAssembly().Location, true);

            if (prcs.Count > 0)
            {
                //wait for just a bit to see if it closes by itself - for example if we had just reset/restarted:
                if (!Global.WaitForProcessToClose(prcs[0].process, 500, Assembly.GetEntryAssembly().Location))
                {
                    AppSettings.AlreadyRunning = true;
                }

            }

            //An AITool started from a DIFFERENT folder (e.g. an old copy) isn't found above, but it can still use the
            //same settings, History and Telegram bot (through the folder AITool last ran from). Warn about that too.
            if (!AppSettings.AlreadyRunning)
            {
                try
                {
                    int me = Environment.ProcessId;
                    string myName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "AITool");
                    foreach (Process other in Process.GetProcessesByName(myName))
                    {
                        if (other.Id == me)
                            continue;
                        //it may be closing by itself (e.g. after a restart)
                        if (!other.WaitForExit(500))
                        {
                            AppSettings.AlreadyRunning = true;
                            break;
                        }
                    }
                }
                catch (Exception)
                {
                    //can't tell: carry on as before
                }
            }

            AppSettings.LastShutdownState = Global.GetRegSetting("LastShutdownState", "not set");
            AppSettings.LastLogEntry = Global.GetRegSetting("LastLogEntry", "not set");

            if (serviceMode)
            {
                //A copy with its window is open: this service doesn't start alongside it. Windows tries again
                //(every minute, from the recovery settings), so the service starts once that copy is closed.
                if (AppSettings.AlreadyRunning)
                    WindowsService.Run(() => { });
                else
                    WindowsService.Run(RunWindow);
                Environment.Exit(0);
                return;
            }

            RunWindow();

            //This copy stopped the service to open its window: offer to start it again now the window is closed
            //(not when closing to restart, or if the service was removed meanwhile)
            try
            {
                if (WindowsService.StoppedByUs && !AITOOL.Restart && WindowsService.GetState() == WindowsService.Stopped)
                {
                    if (MessageBox.Show("AITool stopped its Windows service to open this window.\r\n\r\nStart the service again now?\r\n(Windows will ask for permission.)",
                        "AITool service", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        WindowsService.StartAfterExit(Environment.ProcessId);
                }
            }
            catch { }
        }

        //The normal start: AITool's window, on this thread (the service runs this on its own thread)
        private static void RunWindow()
        {
            //Make sure the window's thread has its WindowsFormsSynchronizationContext from the very start, before the
            //window is created: code that awaits something uses it to get back to the window's thread. AITool was
            //starting without it, so the History list and Save carried on on background threads (crashes, and
            //History pictures that stopped updating). Shell also checks for it while running (EnsureUIContext).
            if (!(System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

            try
            {
                Application.Run(new Shell());
            }
            catch (Exception ex)
            {
                Debug.Print("Error: " + ex.ToString());
            }
            //Shell frmshell = new Shell();
            //frmshell.WindowState = FormWindowState.Minimized;
            //frmshell.ShowInTaskbar = false;
            //pplication.Run(frmshell);

        }

        //Opened normally while the service is running: only one AITool can run, so offer to stop the service.
        //Returns false if this copy shouldn't open.
        private static bool AskAboutRunningService()
        {
            try
            {
                int st = WindowsService.GetState();
                if (st != WindowsService.Running && st != WindowsService.StartPending)
                    return true;

                //started at log in ("Start with Windows"): the service is already doing the job, so just don't open
                if (Environment.CommandLine.IndexOf("/min", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;

                DialogResult r = MessageBox.Show("AITool is already running as a Windows service (in the background).\r\n\r\n" +
                    "Yes: Stop the service and open AITool here\r\n(Windows will ask for permission. When you close AITool, it offers to start the service again.)\r\n\r\n" +
                    "No: Leave the service running\r\n(you can still see History and cameras on the phone page)",
                    "AITool is running as a service", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes)
                    return false;

                if (!WindowsService.Stop())
                {
                    MessageBox.Show("The AITool service couldn't be stopped, so this copy won't open.\r\n\r\nYou can stop it yourself in Services (press Windows+R, type services.msc, find AITool, click Stop), then open AITool again.",
                        "AITool service", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                //wait (up to 20 seconds) for the service's AITool to finish closing
                int me = Environment.ProcessId;
                string myName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "AITool");
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 20000)
                {
                    bool other = false;
                    foreach (Process p in Process.GetProcessesByName(myName))
                    {
                        if (p.Id != me)
                            other = true;
                        p.Dispose();
                    }
                    if (!other)
                        break;
                    System.Threading.Thread.Sleep(500);
                }
                return true;
            }
            catch
            {
                return true;
            }
        }
    }
}
