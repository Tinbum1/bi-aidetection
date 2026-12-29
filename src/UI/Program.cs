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

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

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
    }
}
