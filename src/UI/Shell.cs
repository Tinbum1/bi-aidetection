using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

using BrightIdeasSoftware;

using Microsoft.WindowsAPICodePack.Dialogs;

using Newtonsoft.Json; //deserialize DeepquestAI response

using NLog;

using static AITool.AITOOL;
using static AITool.Global;

namespace AITool
{

    public partial class Shell:Form
    {
        private ThreadSafe.DateTime LastListUpdate = new ThreadSafe.DateTime(DateTime.MinValue, AppSettings.Settings.DateFormat);

        private ThreadSafe.Boolean DatabaseInitialized = new ThreadSafe.Boolean(false);

        private ThreadSafe.Boolean IsHistoryListUpdating = new ThreadSafe.Boolean(false);
        private volatile bool HistoryReloadPending = false;   //a filter change arrived while the list was updating
        private ThreadSafe.Boolean IsLogListUpdating = new ThreadSafe.Boolean(false);
        private ThreadSafe.Boolean IsStatsUpdating = new ThreadSafe.Boolean(false);

        //Dictionary<string, History> HistoryDic = new Dictionary<string, History>();
        //private ThreadSafe.Boolean FilterChanged = new ThreadSafe.Boolean(true);

        //Instantiate a Singleton of the Semaphore with a value of 1. This means that only 1 thread can be granted access at a time.
        public static SemaphoreSlim Semaphore_List_Updating = new SemaphoreSlim(1, 1);

        //public static ConcurrentQueue<History> AddedHistoryItems = new ConcurrentQueue<History>();
        //public static ConcurrentQueue<History> DeletedHistoryItems = new ConcurrentQueue<History>();

        //for searching log tab:
        System.Timers.Timer tmr;
        DateTime TimeSinceType = DateTime.MinValue;

        FrmSplash SplashScreen = null;

        Stopwatch StartupSW = null;




        public Shell()
        {


            this.StartupSW = Stopwatch.StartNew();

            this.InitializeComponent();

            //History tab: make the caption sit at the top and the picture fill exactly the space
            //below it, so the whole image is always scaled to fit when the window is made smaller.
            //(Anchored on all four sides, it could end up wider than its panel and get cut off.)
            this.lbl_objects.Dock = DockStyle.Top;
            this.pictureBox1.Dock = DockStyle.Fill;
            this.pictureBox1.BringToFront();
            this.pictureBox1.Resize += (resizeSender, resizeArgs) => this.pictureBox1.Invalidate();   //redraw the boxes at the new size

            //Stats tab graphs: describe both axes, all in the same font
            Font axisFont = new Font("Segoe UI", 9F);
            this.timeline.ChartAreas[0].AxisX.Title = "Time of day (hours): images processed in each half hour, added up over the last 14 days or since Reset Stats";
            this.timeline.ChartAreas[0].AxisY.Title = "Images";
            this.chart_confidence.ChartAreas[0].AxisX.Title = "Detection confidence (%): how sure the AI was of each object (orange = irrelevant, green = relevant), over the same period";
            this.chart_confidence.ChartAreas[0].AxisY.Title = "Detections";
            foreach (System.Windows.Forms.DataVisualization.Charting.Chart chart in new[] { this.timeline, this.chart_confidence })
            {
                chart.ChartAreas[0].AxisX.TitleFont = axisFont;
                chart.ChartAreas[0].AxisY.TitleFont = axisFont;
            }

            //History: "Mark as Wrongly Relevant" in the right-click menu, and two filters for marked images
            this.menuMarkFalse = new ToolStripMenuItem("Mark as Wrongly Relevant");
            this.menuMarkFalse.Click += this.menuMarkFalse_Click;
            this.contextMenuStripHistory.Items.Insert(0, this.menuMarkFalse);
            this.contextMenuStripHistory.Items.Insert(1, new ToolStripSeparator());
            this.contextMenuStripHistory.Opening += (menuSender, menuArgs) =>
            {
                List<History> sel = this.SelectedHistoryItems();
                this.menuMarkFalse.Enabled = sel.Count > 0;
                this.menuMarkFalse.Text = sel.Count > 0 && sel.All(h => h.MarkedFalse) ? "Unmark (not wrongly relevant)" : "Mark as Wrongly Relevant";
                this.BuildMarkObjectsMenu(sel);
            };

            this.cb_filter_hidemarked = new ToolStripMenuItem("Hide Marked Wrongly Relevant") { CheckOnClick = true };
            this.cb_filter_onlymarked = new ToolStripMenuItem("Only Marked Wrongly Relevant") { CheckOnClick = true };
            this.cb_filter_hidemarked.Click += this.cb_filter_masked_Click;   //same as the other filters: save and reload
            this.cb_filter_onlymarked.Click += this.cb_filter_masked_Click;
            this.toolStripDropDownButtonFilters.DropDownItems.Add(new ToolStripSeparator());
            this.toolStripDropDownButtonFilters.DropDownItems.Add(this.cb_filter_hidemarked);
            this.toolStripDropDownButtonFilters.DropDownItems.Add(this.cb_filter_onlymarked);

            //"Day and Time" button on the History toolbar, between History Filters and History Settings
            this.menuFilterDayTime = new ToolStripButton("Day and Time") { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, TextImageRelation = TextImageRelation.ImageBeforeText, Image = CalendarIcon(this.toolStrip1.ImageScalingSize), ImageScaling = ToolStripItemImageScaling.None };
            this.menuFilterDayTime.Click += (o, a) => this.ShowDayTimeFilter();
            int dtAt = this.toolStrip1.Items.IndexOf(this.toolStripDropDownButtonOptions);
            this.toolStrip1.Items.Insert(dtAt >= 0 ? dtAt : this.toolStrip1.Items.Count, this.menuFilterDayTime);
            this.toolStrip1.VisibleChanged += (o, a) => this.UpdateDayTimeFilterMenu();
            this.UpdateDayTimeFilterMenu();

            //People / Animals / Vehicles > Off / Any / one type, in place of the Only People / Only Animals / Only Vehicles ticks
            //(those stay, hidden, holding whether the filter is on)
            this.TypeFilters = new List<TypeFilter>
            {
                new TypeFilter("People", this.cb_filter_person, new[] { "Any", "Person", "Face" },
                    () => AppSettings.Settings.HistoryFilterPersonType, v => AppSettings.Settings.HistoryFilterPersonType = v),
                new TypeFilter("Animals", this.cb_filter_animal, new[] { "Any", "Dog", "Cat", "Bird", "Fox", "Deer", "Rabbit", "Squirrel", "Hedgehog", "Badger", "Horse", "Sheep", "Cow", "Pig" },
                    () => AppSettings.Settings.HistoryFilterAnimalType, v => AppSettings.Settings.HistoryFilterAnimalType = v),
                new TypeFilter("Vehicles", this.cb_filter_vehicle, new[] { "Any", "Vehicle", "Car", "Truck", "Bus", "Van", "Motorcycle", "Bicycle", "Boat", "Train", "Airplane" },
                    () => AppSettings.Settings.HistoryFilterVehicleType, v => AppSettings.Settings.HistoryFilterVehicleType = v),
            };
            foreach (TypeFilter tf in this.TypeFilters)
            {
                ToolStripMenuItem off = new ToolStripMenuItem("Off (don't filter)") { Tag = null };
                off.Click += async (o, a) => await this.TypeFilter_Click(tf, null);
                tf.Menu.DropDownItems.Add(off);
                tf.Menu.DropDownItems.Add(new ToolStripSeparator());
                foreach (string t in tf.Types)
                {
                    ToolStripMenuItem it = new ToolStripMenuItem(t) { Tag = t == "Any" ? "" : t };
                    it.Click += async (o, a) => await this.TypeFilter_Click(tf, (string)((ToolStripMenuItem)o).Tag);
                    tf.Menu.DropDownItems.Add(it);
                }
                this.toolStripDropDownButtonFilters.DropDownItems.Insert(this.toolStripDropDownButtonFilters.DropDownItems.IndexOf(tf.Parent), tf.Menu);
                tf.Parent.Visible = false;
            }

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            //this is to log and status messages from other classes...
            Global.progress = new Progress<ClsMessage>(this.EventMessage);

            this.SplashScreen = new FrmSplash();

            if (Debugger.IsAttached)
                this.SplashScreen.Hide();
            else
                this.SplashScreen.Show();

            HideForm();

            Application.DoEvents();

            //That Application.DoEvents() runs before Application.Run. When its short message loop ends, Windows Forms
            //takes its WindowsFormsSynchronizationContext off this thread again (as if the program were ending) and
            //puts back a plain one, so everything that awaited something afterwards carried on on a background thread:
            //History list crashes, History pictures that stopped updating, and a crash after Settings > Save.
            //Put it back. (EnsureUIContext also checks for this while AITool is running.)
            if (!(System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            Debug.Print("Init tid=" + Thread.CurrentThread.ManagedThreadId);

        }


        //---------------- Scripts (installed in the program's Scripts folder, patch 38) ----------------
        //"Scripts" in the tray icon's menu (shown when minimised to the tray), in History's right-click menu, and as a
        //button next to "Updates": each script opens in its own PowerShell window.
        private void AddScriptMenus()
        {
            this.StartSettingsBackupTimer();
            try
            {
                foreach (ContextMenuStrip cms in new[] { this.TraycontextMenuStrip, this.contextMenuStripHistory })
                {
                    if (cms == null)
                        continue;
                    ToolStripMenuItem scripts = new ToolStripMenuItem("Scripts");
                    scripts.DropDownItems.AddRange(this.ScriptMenuItems());
                    //in the tray menu, above Exit
                    int at = cms == this.TraycontextMenuStrip ? Math.Max(0, cms.Items.Count - 1) : cms.Items.Count;
                    cms.Items.Insert(at, scripts);
                }

                //and a "Scripts" button next to "Updates" (bottom of the Settings tab)
                System.Windows.Forms.Button btScripts = new System.Windows.Forms.Button
                {
                    Text = "Scripts",
                    Size = this.bt_CheckUpdates.Size,
                    Margin = this.bt_CheckUpdates.Margin,
                    UseVisualStyleBackColor = true
                };
                ContextMenuStrip scriptsMenu = new ContextMenuStrip();
                scriptsMenu.Items.AddRange(this.ScriptMenuItems());
                btScripts.Click += (o, a) => scriptsMenu.Show(btScripts, new System.Drawing.Point(0, btScripts.Height));
                this.toolTip1.SetToolTip(btScripts, "Size report, alert confidence and alert report scripts");
                //and an "Other settings" button (settings that had no place on any screen)
                System.Windows.Forms.Button btOther = new System.Windows.Forms.Button
                {
                    Text = "Other settings",
                    AutoSize = true,
                    MinimumSize = this.bt_CheckUpdates.Size,
                    Height = this.bt_CheckUpdates.Height,
                    UseVisualStyleBackColor = true
                };
                btOther.Click += (o, a) => this.ShowOtherSettings();
                this.toolTip1.SetToolTip(btOther, "History days, location for dusk and dawn, tick sound, text size");
                //and "Help" (patch 45): AITool's Help, also from the tray menu and with F1
                System.Windows.Forms.Button btHelp = new System.Windows.Forms.Button
                {
                    Text = "Help",
                    Size = this.bt_CheckUpdates.Size,
                    Margin = this.bt_CheckUpdates.Margin,
                    UseVisualStyleBackColor = true
                };
                btHelp.Click += (o, a) => this.ShowHelp();
                this.toolTip1.SetToolTip(btHelp, "AITool's Help: how it works, setting it up, and every setting (F1)");
                if (this.TraycontextMenuStrip != null)
                    this.TraycontextMenuStrip.Items.Insert(Math.Max(0, this.TraycontextMenuStrip.Items.Count - 1), new ToolStripMenuItem("Help", null, (o, a) => this.ShowHelp()));
                this.KeyPreview = true;
                this.KeyDown += (o, a) =>
                {
                    if (a.KeyCode == Keys.F1 && a.Modifiers == Keys.None)
                    {
                        a.Handled = true;
                        this.ShowHelp();
                    }
                };

                //The buttons along the bottom of the Settings tab each get a column of the same width, so
                //they're evenly spaced: Reset, Updates, Scripts, Other settings, Save
                if (this.bt_CheckUpdates.Parent is TableLayoutPanel tlp)
                {
                    List<System.Windows.Forms.Control> buttons = new List<System.Windows.Forms.Control> { this.button3, this.bt_CheckUpdates, btScripts, btOther, btHelp, this.BtnSettingsSave };
                    tlp.SuspendLayout();
                    foreach (System.Windows.Forms.Control b in buttons)
                        if (b.Parent == tlp)
                            tlp.Controls.Remove(b);
                    tlp.ColumnStyles.Clear();
                    tlp.ColumnCount = buttons.Count;
                    for (int i = 0; i < buttons.Count; i++)
                    {
                        tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / buttons.Count));
                        buttons[i].Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom;
                        tlp.Controls.Add(buttons[i], i, 0);
                    }
                    tlp.ResumeLayout(true);
                }
            }
            catch (Exception ex)
            {
                Log($"Error: Adding the Scripts menus: {ex.Msg()}");
            }
        }

        private ToolStripItem[] ScriptMenuItems()
        {
            return new ToolStripItem[]
            {
                new ToolStripMenuItem("Size Learning (learn Min / Max % per camera)...", null, (o, a) => this.ShowSizeLearning(null)),
                new ToolStripSeparator(),
                new ToolStripMenuItem("Size Report (object sizes and Min / Max %)...", null, (o, a) => this.RunScript("AITool-size-limits.ps1")),
                new ToolStripMenuItem("Alert Confidence (Telegram, MQTT, Pushover minimums)...", null, (o, a) => this.RunScript("AITool-set-alert-confidence.ps1")),
                new ToolStripMenuItem("Alert Report (which alert settings restrict alerts)...", null, (o, a) => this.RunScript("AITool-alert-restrictions.ps1")),
                new ToolStripSeparator(),
                new ToolStripMenuItem("Open Scripts Folder", null, (o, a) => Global.OpenWithWindows(ScriptsFolder))
            };
        }

        private static string ScriptsFolder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripts");

        //AITool's Help (patch 45): Help\AITool-Help.html in the program's folder, opened in the web browser
        private static string HelpFile => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Help", "AITool-Help.html");

        public void ShowHelp()
        {
            if (!File.Exists(HelpFile))
            {
                MessageBox.Show(this, $"The Help isn't in {Path.GetDirectoryName(HelpFile)}.\r\n\r\nIt comes with AITool from version 3.19: reinstall AITool to get it.", "AITool Help", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Global.OpenWithWindows(HelpFile);
        }

        private void RunScript(string fileName)
        {
            string path = Path.Combine(ScriptsFolder, fileName);
            if (!File.Exists(path))
            {
                MessageBox.Show(this, $"{fileName} isn't in {ScriptsFolder}.\r\n\r\nIt comes with AITool from version 3.0: reinstall AITool to get it.", "Scripts", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                //-NoExit keeps the window open at the end, so the report can still be read
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", $"-NoExit -ExecutionPolicy Bypass -File \"{path}\"")
                {
                    UseShellExecute = true,
                    WorkingDirectory = ScriptsFolder
                };
                Process.Start(psi);
                Log($"Started {fileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Couldn't start {fileName}:\r\n{ex.Message}", "Scripts", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        //"Other settings" (button at the bottom of the Settings tab): settings that were only in the settings file
        private void ShowOtherSettings()
        {
            try
            {
                System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
                using System.Windows.Forms.Form f = new System.Windows.Forms.Form
                {
                    Text = "Other settings",
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    ShowInTaskbar = false,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterParent,
                    AutoSize = true,
                    AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink,
                    Font = this.Font,
                    Padding = new System.Windows.Forms.Padding(12)
                };
                TableLayoutPanel t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
                System.Windows.Forms.Label L(string text, bool bold = false) => new System.Windows.Forms.Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new System.Windows.Forms.Padding(3, 8, 12, 3), Font = bold ? new System.Drawing.Font(f.Font, System.Drawing.FontStyle.Bold) : f.Font };
                System.Windows.Forms.Label Note(string text, System.Drawing.Color colour) => new System.Windows.Forms.Label { Text = text, AutoSize = true, MaximumSize = new System.Drawing.Size(420, 0), ForeColor = colour, Margin = new System.Windows.Forms.Padding(3, 0, 3, 6) };
                FlowLayoutPanel Row(params System.Windows.Forms.Control[] c) { FlowLayoutPanel r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new System.Windows.Forms.Padding(0, 4, 0, 0) }; r.Controls.AddRange(c); return r; }

                //History
                NumericUpDown nudDays = new NumericUpDown { Minimum = 1, Maximum = 3650, Width = 70, Value = Math.Max(1, Math.Min(3650, AppSettings.Settings.MaxHistoryAgeDays)) };
                t.Controls.Add(L("Keep History for:", true), 0, 0);
                t.Controls.Add(Row(nudDays, L("days")), 1, 0);
                t.Controls.Add(Note("Older pictures are removed from History (checked once a day). Size Learning works from History, so keep at least as many days as it learns for.", System.Drawing.Color.DimGray), 1, 1);

                //Location
                TextBox tbLat = new TextBox { Width = 100, Text = AppSettings.Settings.LocalLatitude.ToString(inv) };
                TextBox tbLong = new TextBox { Width = 100, Text = AppSettings.Settings.LocalLongitude.ToString(inv) };
                t.Controls.Add(L("Location for dusk and dawn:", true), 0, 2);
                t.Controls.Add(Row(L("Latitude"), tbLat, L("Longitude"), tbLong), 1, 2);
                bool locOK = Global.IsLatLongValid(AppSettings.Settings.LocalLatitude, AppSettings.Settings.LocalLongitude);
                t.Controls.Add(Note(locOK ? "Used to work out sunrise and sunset for cameras with day and night times."
                    : "This is still the default (the middle of the USA), so sunrise and sunset times are wrong. Enter your location, or set it in Blue Iris (Settings > Schedule) and AITool will use that.",
                    locOK ? System.Drawing.Color.DimGray : System.Drawing.Color.DarkOrange), 1, 3);

                //Tick
                CheckBox cbTick = new CheckBox { Text = "Play a tick sound when a new picture arrives", AutoSize = true, Checked = AppSettings.Settings.Tick, Margin = new System.Windows.Forms.Padding(3, 8, 3, 3) };
                t.Controls.Add(L("Tick sound:", true), 0, 4);
                t.Controls.Add(cbTick, 1, 4);

                //Export / Import the settings file
                System.Windows.Forms.Button btExport = new System.Windows.Forms.Button { Text = "Export...", Width = 90, Height = 26 };
                System.Windows.Forms.Button btImport = new System.Windows.Forms.Button { Text = "Import...", Width = 90, Height = 26 };
                t.Controls.Add(L("Settings file:", true), 0, 9);
                t.Controls.Add(Row(btExport, btImport), 1, 9);

                //Backup folder for the weekly backups (remembered; "Default" = _Settings\Backups)
                System.Windows.Forms.Label lbBackup = new System.Windows.Forms.Label { AutoSize = false, AutoEllipsis = true, Width = 230, Height = 22, TextAlign = System.Drawing.ContentAlignment.MiddleLeft, Margin = new System.Windows.Forms.Padding(3, 5, 3, 3) };
                System.Windows.Forms.Button btBkChange = new System.Windows.Forms.Button { Text = "Change...", AutoSize = true, Height = 26 };
                System.Windows.Forms.Button btBkOpen = new System.Windows.Forms.Button { Text = "Open", AutoSize = true, Height = 26 };
                System.Windows.Forms.Button btBkNow = new System.Windows.Forms.Button { Text = "Back up now", AutoSize = true, Height = 26 };
                System.Windows.Forms.Button btBkDefault = new System.Windows.Forms.Button { Text = "Default", AutoSize = true, Height = 26 };
                void BackupText()
                {
                    string bf = SettingsBackupFolder;
                    lbBackup.Text = bf;
                    this.toolTip1.SetToolTip(lbBackup, bf);
                }
                BackupText();
                t.Controls.Add(L("Backup folder:", true), 0, 8);
                t.Controls.Add(Row(lbBackup, btBkChange, btBkOpen, btBkNow, btBkDefault), 1, 8);
                btBkOpen.Click += (o, a) => { System.IO.Directory.CreateDirectory(SettingsBackupFolder); Global.OpenWithWindows(SettingsBackupFolder); };
                btBkChange.Click += async (o, a) =>
                {
                    using FolderBrowserDialog fbd = new FolderBrowserDialog { Description = "Where should AITool keep its weekly settings backups?", UseDescriptionForTitle = true, SelectedPath = SettingsBackupFolder, ShowNewFolderButton = true };
                    if (fbd.ShowDialog(f) != DialogResult.OK || fbd.SelectedPath.IsEmpty())
                        return;
                    AppSettings.Settings.SettingsBackupFolder = fbd.SelectedPath;
                    await AppSettings.SaveAsync(true);
                    BackupText();
                    Log($"Settings backup folder set to {fbd.SelectedPath}");
                    string made = await this.WeeklySettingsBackupAsync(true);   //a backup there straight away
                    if (made != null)
                        MessageBox.Show(f, $"Weekly settings backups will go to:\r\n{SettingsBackupFolder}\r\n\r\nOne was made there now.", "Backup folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                };
                btBkDefault.Click += async (o, a) =>
                {
                    AppSettings.Settings.SettingsBackupFolder = "";
                    await AppSettings.SaveAsync(true);
                    BackupText();
                    Log($"Settings backup folder set back to {SettingsBackupFolder}");
                };
                btBkNow.Click += async (o, a) =>
                {
                    string made = await this.WeeklySettingsBackupAsync(true);
                    MessageBox.Show(f, made != null ? $"AITool's settings were backed up to:\r\n{made}" : "The backup couldn't be made: see the Log.", "Back up now", MessageBoxButtons.OK, made != null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                };
                t.Controls.Add(Note("Export saves a copy of all AITool's settings (cameras, AI servers, masks...) to a file you choose. Import replaces all settings with such a file and restarts AITool; your current settings are kept as a backup first. AITool also keeps a copy of its settings each week (the last 8) in the Backup folder above (Change... picks another, e.g. on another drive; Default puts it back to _Settings\\Backups). These files hold your passwords and keys, so keep them somewhere safe.", System.Drawing.Color.DimGray), 1, 10);
                btExport.Click += async (o, a) => await this.ExportSettingsAsync(f);
                btImport.Click += (o, a) =>
                {
                    if (this.ImportSettings(f))
                        f.Close();
                };

                //Log
                CheckBox cbLogPic = new CheckBox { Text = "Log one line per picture with its result (even at the Info logging level)", AutoSize = true, Checked = AppSettings.Settings.LogEachPicture, Margin = new System.Windows.Forms.Padding(3, 8, 3, 3) };
                t.Controls.Add(L("Log:", true), 0, 7);
                t.Controls.Add(cbLogPic, 1, 7);

                //Text size
                string fnt = AppSettings.Settings.DefaultFont.IsNotEmpty() ? AppSettings.Settings.DefaultFont.Trim() : "Segoe UI, 8.25pt";
                string family = fnt.Split(',')[0].Trim();
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(fnt, @"(\d+(\.\d+)?)\s*pt", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                string curSize = m.Success ? m.Groups[1].Value : "8.25";
                ComboBox cmbSize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
                string[] sizes = { "8.25", "9", "10", "11", "12" };
                foreach (string sz in sizes)
                    cmbSize.Items.Add(sz == "8.25" ? "8.25 (normal)" : sz);
                int sel = Array.IndexOf(sizes, curSize);
                if (sel < 0) { cmbSize.Items.Add(curSize); sel = cmbSize.Items.Count - 1; }
                cmbSize.SelectedIndex = sel;
                t.Controls.Add(L("Text size:", true), 0, 5);
                t.Controls.Add(Row(cmbSize, L("(after restarting AITool)")), 1, 5);

                //OK / Cancel
                System.Windows.Forms.Button ok = new System.Windows.Forms.Button { Text = "OK", Width = 80, Height = 28 };
                System.Windows.Forms.Button cancel = new System.Windows.Forms.Button { Text = "Cancel", Width = 80, Height = 28, DialogResult = DialogResult.Cancel };
                FlowLayoutPanel btns = Row(ok, cancel);
                btns.Anchor = AnchorStyles.Right;
                btns.Margin = new System.Windows.Forms.Padding(0, 12, 0, 0);
                //Phone page (optional extra)
                CheckBox cbPhone = new CheckBox { Text = "On", AutoSize = true, Checked = AppSettings.Settings.PhonePageEnabled, Margin = new System.Windows.Forms.Padding(3, 8, 3, 3) };
                NumericUpDown nudPort = new NumericUpDown { Minimum = 1024, Maximum = 65535, Width = 70, Value = Math.Max(1024, Math.Min(65535, AppSettings.Settings.PhonePagePort)) };
                //The first test version had one password: it becomes the user "admin" (full rights)
                if ((AppSettings.Settings.PhonePageUsers == null || AppSettings.Settings.PhonePageUsers.Count == 0) && AppSettings.Settings.PhonePagePasswordEncrypted.Decrypt().IsNotEmpty())
                {
                    PhoneUser admin = new PhoneUser { Name = "admin", CanChange = true };
                    admin.SetPassword(AppSettings.Settings.PhonePagePasswordEncrypted.Decrypt());
                    AppSettings.Settings.PhonePageUsers = new List<PhoneUser> { admin };
                    AppSettings.Settings.PhonePagePasswordEncrypted = "";
                }
                System.Windows.Forms.Button btUsers = new System.Windows.Forms.Button { AutoSize = true, Height = 26 };
                void UsersText() => btUsers.Text = $"Users... ({AppSettings.Settings.PhonePageUsers?.Count ?? 0})";
                UsersText();
                btUsers.Click += (o, a) => { this.ShowPhoneUsers(f); UsersText(); };
                t.Controls.Add(L("Phone page:", true), 0, 12);
                t.Controls.Add(Row(cbPhone, L("Port"), nudPort, btUsers), 1, 12);
                t.Controls.Add(Note("Look through History (with the boxes drawn) and pause or resume cameras from a phone or any browser on your home network. " +
                    "On the phone, open " + string.Join(" or ", PhoneServer.Addresses((int)nudPort.Value)) + " and log in with a user name and password from Users... (Full users can also pause cameras and change settings; View only users can only look). " +
                    "Windows may ask whether to allow AITool on the network: allow it for private networks. Away from home, use a VPN (e.g. Tailscale) rather than opening a port on your router. " +
                    "Now: " + PhoneServer.Status, System.Drawing.Color.DimGray), 1, 13);
                //Windows service (patch 44)
                System.Windows.Forms.Label lbService = new System.Windows.Forms.Label { AutoSize = true, Margin = new System.Windows.Forms.Padding(3, 8, 12, 3) };
                System.Windows.Forms.Button btSvcInstall = new System.Windows.Forms.Button { Text = "Install...", AutoSize = true, Height = 26 };
                System.Windows.Forms.Button btSvcRemove = new System.Windows.Forms.Button { Text = "Remove...", AutoSize = true, Height = 26 };
                void ServiceText()
                {
                    WindowsService.Refresh();
                    bool installed = WindowsService.IsInstalled;
                    bool ours = installed && WindowsService.IsOurs;
                    lbService.Text = "Now: " + WindowsService.StateText();
                    //a service made another way (e.g. NSSM) can be switched over to AITool's own
                    btSvcInstall.Text = installed && !ours ? "Switch..." : "Install...";
                    btSvcInstall.Enabled = !ours;
                    btSvcRemove.Enabled = installed;
                }
                ServiceText();
                t.Controls.Add(L("Windows service:", true), 0, 15);
                t.Controls.Add(Row(btSvcInstall, btSvcRemove, lbService), 1, 15);
                t.Controls.Add(Note("Runs AITool in the background as a Windows service (like Blue Iris's), so it starts with Windows before anyone logs in and carries on when you log off. " +
                    "A service has no window: see History and cameras on the phone page, and the Log. To use the window, open AITool as usual: it offers to stop the service, and to start it again when you close it. " +
                    "A new service runs as Windows' own System account, so it can't see mapped network drives (use \\\\computer\\share paths instead, or set your own account in Services > AITool > Log On). " +
                    "If you already have an AITool service made another way (e.g. with NSSM), Switch... changes it to AITool's own, keeping the account it logs on as. Windows asks for permission to install, switch or remove it.", System.Drawing.Color.DimGray), 1, 16);
                btSvcInstall.Click += (o, a) =>
                {
                    string question = WindowsService.IsInstalled
                        ? $"You already have a Windows service for AITool ('{WindowsService.Name}'), set up with {WindowsService.ProgramName}.\r\n\r\n" +
                          "Switch it to AITool's own service? It keeps the account it logs on as" + (WindowsService.Account.IsNotEmpty() ? $" ({WindowsService.Account})" : "") + " and still starts with Windows. " +
                          $"{WindowsService.ProgramName} itself isn't deleted.\r\n\r\n" +
                          "Windows will ask for permission. This AITool then closes, and the service starts in its place."
                        : "Install AITool as a Windows service?\r\n\r\n" +
                          "It will start with Windows (before anyone logs in) and run in the background with no window.\r\n\r\n" +
                          "Windows will ask for permission. This AITool then closes, and the service starts in its place.";
                    if (MessageBox.Show(f, question, "Windows service", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    if (!WindowsService.Install(Environment.ProcessPath ?? Application.ExecutablePath, Environment.ProcessId))
                        return;
                    //"Start with Windows" would open a second copy at log in: the service does that job now
                    if (AppSettings.Settings.startwithwindows)
                    {
                        AppSettings.Settings.startwithwindows = false;
                        Global.Startup(false);
                        try { this.cbStartWithWindows.Checked = false; } catch { }
                    }
                    f.Close();
                    //close this copy (the service starts once it has)
                    this.BeginInvoke(new System.Windows.Forms.MethodInvoker(() => { CloseImmediately = true; this.Close(); }));
                };
                btSvcRemove.Click += (o, a) =>
                {
                    if (MessageBox.Show(f, "Remove the AITool Windows service?\r\n\r\nAITool will then only run when you open it (or at log in, with Start with Windows on the Settings tab). Windows will ask for permission.",
                        "Windows service", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    using (new Global_GUI.CursorWait(true))
                        WindowsService.Remove();
                    WindowsService.StoppedByUs = false;
                    ServiceText();
                };

                t.Controls.Add(btns, 1, 17);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.Controls.Add(t);

                ok.Click += (o, a) =>
                {
                    string latText = tbLat.Text.Trim().Replace(',', '.');
                    string longText = tbLong.Text.Trim().Replace(',', '.');
                    if (!double.TryParse(latText, System.Globalization.NumberStyles.Float, inv, out double lat) || lat < -90 || lat > 90 ||
                        !double.TryParse(longText, System.Globalization.NumberStyles.Float, inv, out double lng) || lng < -180 || lng > 180)
                    {
                        MessageBox.Show(f, "The location should be two numbers, for example Latitude 53.84 and Longitude -0.43 (west of Greenwich is minus).", "Other settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    AppSettings.Settings.MaxHistoryAgeDays = (int)nudDays.Value;
                    AppSettings.Settings.LocalLatitude = lat;
                    AppSettings.Settings.LocalLongitude = lng;

                    if (cbPhone.Checked && (AppSettings.Settings.PhonePageUsers == null || AppSettings.Settings.PhonePageUsers.Count == 0))
                    {
                        MessageBox.Show(f, "Add at least one user for the phone page first (Users...).", "Other settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    bool phoneChanged = AppSettings.Settings.PhonePageEnabled != cbPhone.Checked || AppSettings.Settings.PhonePagePort != (int)nudPort.Value;
                    AppSettings.Settings.PhonePageEnabled = cbPhone.Checked;
                    AppSettings.Settings.PhonePagePort = (int)nudPort.Value;
                    if (phoneChanged)
                        PhoneServer.Restart();

                    AppSettings.Settings.LogEachPicture = cbLogPic.Checked;
                    AppSettings.Settings.Tick = cbTick.Checked;
                    if (cbTick.Checked && AITOOL.TickImageAddedPlayer == null && AppSettings.Settings.TickImageAddedSoundFile.IsNotEmpty())
                    {
                        string soundfile = Global.FindSoundFile(AppSettings.Settings.TickImageAddedSoundFile);
                        if (System.IO.File.Exists(soundfile))
                        {
                            AITOOL.TickImageAddedPlayer = new System.Media.SoundPlayer(soundfile);
                            AITOOL.TickImageAddedPlayer.Load();
                        }
                        else
                            Log($"Warn: Could not find the tick sound file {AppSettings.Settings.TickImageAddedSoundFile}.");
                    }

                    string newSize = sizes.Length > cmbSize.SelectedIndex ? sizes[cmbSize.SelectedIndex] : curSize;
                    AppSettings.Settings.DefaultFont = $"{family}, {newSize}pt";

                    Log($"Other settings saved: History kept {AppSettings.Settings.MaxHistoryAgeDays} days, location {lat.ToString(inv)}, {lng.ToString(inv)}, tick sound {(cbTick.Checked ? "on" : "off")}, text size {newSize}pt, log each picture {(cbLogPic.Checked ? "on" : "off")}.");
                    AppSettings.SaveAsync(true);
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };

                f.ShowDialog(this);
            }
            catch (Exception ex)
            {
                Log($"Error: Other settings: {ex.Msg()}");
            }
        }

        //Other settings > Phone page > Users...: who can log in to the phone page. Full users can also pause
        //cameras and change settings; View only users can only look at History and the cameras.
        private void ShowPhoneUsers(System.Windows.Forms.IWin32Window owner)
        {
            try
            {
                if (AppSettings.Settings.PhonePageUsers == null)
                    AppSettings.Settings.PhonePageUsers = new List<PhoneUser>();
                List<PhoneUser> users = AppSettings.Settings.PhonePageUsers;

                using System.Windows.Forms.Form f = new System.Windows.Forms.Form
                {
                    Text = "Phone page users",
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    ShowInTaskbar = false,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterParent,
                    AutoSize = true,
                    AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink,
                    Font = this.Font,
                    Padding = new System.Windows.Forms.Padding(12)
                };
                TableLayoutPanel t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
                ListBox lb = new ListBox { Width = 220, Height = 160 };
                TextBox tbName = new TextBox { Width = 180 };
                TextBox tbPw = new TextBox { Width = 180, UseSystemPasswordChar = true };
                CheckBox cbFull = new CheckBox { Text = "Full: can pause cameras and change settings", AutoSize = true, Checked = true };
                System.Windows.Forms.Label note = new System.Windows.Forms.Label { AutoSize = true, MaximumSize = new System.Drawing.Size(260, 0), ForeColor = System.Drawing.Color.DimGray,
                    Text = "Pick a user to change them; leave Password empty to keep theirs. Passwords are stored as a one-way hash, so they can't be shown again." };
                System.Windows.Forms.Button btSave = new System.Windows.Forms.Button { Text = "Add / Update", AutoSize = true };
                System.Windows.Forms.Button btNew = new System.Windows.Forms.Button { Text = "New", AutoSize = true };
                System.Windows.Forms.Button btDel = new System.Windows.Forms.Button { Text = "Remove", AutoSize = true };
                System.Windows.Forms.Button btClose = new System.Windows.Forms.Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };

                FlowLayoutPanel right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new System.Windows.Forms.Padding(12, 0, 0, 0) };
                right.Controls.Add(new System.Windows.Forms.Label { Text = "User name", AutoSize = true });
                right.Controls.Add(tbName);
                right.Controls.Add(new System.Windows.Forms.Label { Text = "Password (at least 6 characters)", AutoSize = true, Margin = new System.Windows.Forms.Padding(3, 8, 3, 0) });
                right.Controls.Add(tbPw);
                right.Controls.Add(cbFull);
                FlowLayoutPanel rb = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                rb.Controls.Add(btSave);
                rb.Controls.Add(btNew);
                rb.Controls.Add(btDel);
                right.Controls.Add(rb);
                right.Controls.Add(note);
                t.Controls.Add(lb, 0, 0);
                t.Controls.Add(right, 1, 0);
                FlowLayoutPanel bottom = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new System.Windows.Forms.Padding(0, 10, 0, 0) };
                bottom.Controls.Add(btClose);
                t.Controls.Add(bottom, 1, 1);
                f.Controls.Add(t);
                f.CancelButton = btClose;

                void Fill(string select = null)
                {
                    lb.Items.Clear();
                    foreach (PhoneUser u in users.OrderBy(u => u.Name))
                        lb.Items.Add(u.Name + (u.CanChange ? "" : "  (view only)"));
                    if (select != null)
                        for (int i = 0; i < lb.Items.Count; i++)
                            if (((string)lb.Items[i]).Split(' ')[0] == select)
                                lb.SelectedIndex = i;
                }
                PhoneUser Selected() => lb.SelectedIndex < 0 ? null : users.OrderBy(u => u.Name).ElementAt(lb.SelectedIndex);
                lb.SelectedIndexChanged += (o, a) =>
                {
                    PhoneUser u = Selected();
                    if (u == null)
                        return;
                    tbName.Text = u.Name;
                    tbPw.Text = "";
                    cbFull.Checked = u.CanChange;
                };
                btNew.Click += (o, a) => { lb.ClearSelected(); tbName.Text = ""; tbPw.Text = ""; cbFull.Checked = true; tbName.Focus(); };
                btSave.Click += (o, a) =>
                {
                    string name = tbName.Text.Trim();
                    if (name.Length == 0 || name.Contains(':') || name.Contains(' '))
                    {
                        MessageBox.Show(f, "Enter a user name, without spaces or colons.", "Phone page users", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    PhoneUser u = users.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                    PhoneUser sel = Selected();
                    if (sel != null && u == null)
                        u = sel;   //renaming the selected user
                    bool isNew = u == null;
                    if (isNew && tbPw.Text.Length < 6)
                    {
                        MessageBox.Show(f, "A new user needs a password of at least 6 characters.", "Phone page users", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (!isNew && tbPw.Text.Length > 0 && tbPw.Text.Length < 6)
                    {
                        MessageBox.Show(f, "The password needs at least 6 characters (or leave it empty to keep the old one).", "Phone page users", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (isNew)
                    {
                        u = new PhoneUser();
                        users.Add(u);
                    }
                    u.Name = name;
                    u.CanChange = cbFull.Checked;
                    if (tbPw.Text.Length > 0)
                        u.SetPassword(tbPw.Text);
                    tbPw.Text = "";
                    PhoneServer.UsersChanged();
                    AppSettings.SaveAsync(true);
                    Log($"Phone page: user '{name}' {(isNew ? "added" : "updated")} ({(u.CanChange ? "full" : "view only")}).");
                    Fill(name);
                };
                btDel.Click += (o, a) =>
                {
                    PhoneUser u = Selected();
                    if (u == null)
                        return;
                    if (MessageBox.Show(f, $"Remove the user '{u.Name}'?", "Phone page users", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    users.Remove(u);
                    PhoneServer.UsersChanged();
                    AppSettings.SaveAsync(true);
                    Log($"Phone page: user '{u.Name}' removed.");
                    tbName.Text = ""; tbPw.Text = "";
                    Fill();
                };
                Fill();
                f.ShowDialog(owner);
            }
            catch (Exception ex)
            {
                Log($"Error: Phone page users: {ex.Msg()}");
            }
        }
        //Other settings > Export...: saves the settings now, then copies the settings file to where you choose
        private async Task ExportSettingsAsync(System.Windows.Forms.IWin32Window owner)
        {
            try
            {
                using SaveFileDialog sfd = new SaveFileDialog
                {
                    Title = "Export AITool settings",
                    Filter = "AITool settings (*.json)|*.json|All files (*.*)|*.*",
                    FileName = $"AITool settings {DateTime.Now:yyyy-MM-dd HHmm}.json",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };
                if (sfd.ShowDialog(owner) != DialogResult.OK)
                    return;
                await AppSettings.SaveAsync(true);
                System.IO.File.Copy(AppSettings.Settings.SettingsFileName, sfd.FileName, true);
                Log($"Settings exported to {sfd.FileName}");
                MessageBox.Show(owner, $"AITool's settings were exported to:\r\n{sfd.FileName}\r\n\r\nThe file holds your passwords and keys, so keep it somewhere safe.", "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "The settings couldn't be exported: " + ex.Message, "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        //Other settings > Import
        //Other settings > Import...: checks the file is AITool settings, then AITool restarts and, while closing,
        //backs up the current settings file and puts the imported one in its place (see ImportSettingsFile)
        private string ImportSettingsFile = null;

        private bool ImportSettings(System.Windows.Forms.IWin32Window owner)
        {
            try
            {
                using OpenFileDialog ofd = new OpenFileDialog
                {
                    Title = "Import AITool settings",
                    Filter = "AITool settings (*.json)|*.json|All files (*.*)|*.*",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };
                if (ofd.ShowDialog(owner) != DialogResult.OK)
                    return false;
                if (string.Equals(System.IO.Path.GetFullPath(ofd.FileName), System.IO.Path.GetFullPath(AppSettings.Settings.SettingsFileName), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(owner, "That's the settings file AITool is using now. Pick an exported copy instead.", "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }

                AppSettings.ClsSettings test = null;
                try { test = Global.ReadFromJsonFile<AppSettings.ClsSettings>(ofd.FileName); } catch { }
                if (test == null || test.CameraList == null)
                {
                    MessageBox.Show(owner, "That file isn't an AITool settings file (or it's damaged), so nothing was changed.", "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                if (MessageBox.Show(owner, $"Replace ALL of AITool's settings with this file?\r\n\r\n{ofd.FileName}\r\n({test.CameraList.Count} cameras)\r\n\r\n" +
                    "AITool will close and start again with the imported settings. Your current settings are kept as a backup (AITool.Settings.JSON.before-import-...) in the _Settings folder.\r\n\r\n" +
                    "If the file came from another PC, check its folders (e.g. the input folder) afterwards.", "Import settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return false;

                this.ImportSettingsFile = ofd.FileName;
                Log($"Importing settings from {ofd.FileName}: restarting AITool.");
                Restart = true;
                this.BeginInvoke(new System.Windows.Forms.MethodInvoker(() => this.Close()));
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "The settings couldn't be imported: " + ex.Message, "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        //Weekly backup of the settings: once a week (checked at start and every 6 hours) the settings file is copied
        //to the backup folder as "AITool.Settings yyyy-MM-dd.json", and only the newest 8 are kept. The folder is the
        //one chosen in Other settings > Backup folder, or _Settings\Backups; if the chosen one can't be used (e.g. a
        //drive that isn't connected) the default is used and the Log says so.
        private static string DefaultBackupFolder => Path.Combine(Path.GetDirectoryName(AppSettings.Settings.SettingsFileName), "Backups");

        private static string SettingsBackupFolder
        {
            get
            {
                string chosen = AppSettings.Settings.SettingsBackupFolder;
                if (chosen.IsNotEmpty())
                {
                    try
                    {
                        System.IO.Directory.CreateDirectory(chosen);
                        return chosen;
                    }
                    catch (Exception ex)
                    {
                        Log($"Warn: The settings backup folder {chosen} can't be used ({ex.Message}), so {DefaultBackupFolder} is used instead.");
                    }
                }
                return DefaultBackupFolder;
            }
        }
        private System.Windows.Forms.Timer SettingsBackupTimer = null;

        private void StartSettingsBackupTimer()
        {
            if (this.SettingsBackupTimer != null)
                return;
            this.SettingsBackupTimer = new System.Windows.Forms.Timer { Interval = 60 * 1000 };   //first check a minute after start
            this.SettingsBackupTimer.Tick += async (o, a) =>
            {
                this.SettingsBackupTimer.Interval = 6 * 60 * 60 * 1000;
                await this.WeeklySettingsBackupAsync();
            };
            this.SettingsBackupTimer.Start();
        }

        //force: make one now (Back up now, or a new folder), even if the last is less than a week old. Returns the file made, or null.
        private async Task<string> WeeklySettingsBackupAsync(bool force = false)
        {
            try
            {
                if (IsClosing || AppSettings.Settings.SettingsFileName.IsEmpty() || !System.IO.File.Exists(AppSettings.Settings.SettingsFileName))
                    return null;
                string folder = SettingsBackupFolder;
                System.IO.Directory.CreateDirectory(folder);
                List<FileInfo> backups = new DirectoryInfo(folder).GetFiles("AITool.Settings *.json").OrderByDescending(fi => fi.LastWriteTime).ToList();
                if (!force && backups.Count > 0 && (DateTime.Now - backups[0].LastWriteTime).TotalDays < 7)
                    return null;

                await AppSettings.SaveAsync(true);
                string dest = Path.Combine(folder, $"AITool.Settings {DateTime.Now:yyyy-MM-dd}.json");
                System.IO.File.Copy(AppSettings.Settings.SettingsFileName, dest, true);
                Log($"Weekly settings backup saved to {dest}");

                backups = new DirectoryInfo(folder).GetFiles("AITool.Settings *.json").OrderByDescending(fi => fi.LastWriteTime).ToList();
                foreach (FileInfo old in backups.Skip(8))
                {
                    try { old.Delete(); } catch { }
                }
                return dest;
            }
            catch (Exception ex)
            {
                Log($"Error: Weekly settings backup: {ex.Msg()}");
                return null;
            }
        }

        //---------------- Size Learning (patch 40) ----------------
        private Frm_SizeLearning SizeLearningForm = null;
        private System.Windows.Forms.Timer SizeLearningTimer = null;
        private bool SizeLearningBusy = false;

        public void ShowSizeLearning(string cameraName)
        {
            try
            {
                if (this.SizeLearningForm == null || this.SizeLearningForm.IsDisposed)
                {
                    this.SizeLearningForm = new Frm_SizeLearning(this, cameraName);
                    this.SizeLearningForm.Show(this);
                }
                else
                {
                    if (cameraName.IsNotEmpty())
                        this.SizeLearningForm.SelectCamera(cameraName);
                    if (this.SizeLearningForm.WindowState == FormWindowState.Minimized)
                        this.SizeLearningForm.WindowState = FormWindowState.Normal;
                    this.SizeLearningForm.Activate();
                }
            }
            catch (Exception ex)
            {
                Log($"Error: Opening Size Learning: {ex.Msg()}");
            }
        }

        //from the Size Learning window: mark one object in a History picture as wrongly relevant (as History's menu does)
        public void MarkObjectAsWrong(History hist, int index)
        {
            if (hist != null && !hist.IsObjectMarkedFalse(index))
                this.ToggleObjectMark(hist, index);
        }

        //Every minute: cameras that are learning get their limits worked out again every 10 minutes, and when their
        //days are up the limits are set one last time, learning stops, and the Size Learning window opens.
        private void StartSizeLearningTimer()
        {
            this.SizeLearningTimer = new System.Windows.Forms.Timer { Interval = 60000 };
            this.SizeLearningTimer.Tick += async (o, a) => await this.SizeLearningTickAsync();
            this.SizeLearningTimer.Start();
        }

        private async Task SizeLearningTickAsync()
        {
            if (this.SizeLearningBusy || IsClosing || HistoryDB.IsNull())
                return;
            this.SizeLearningBusy = true;
            try
            {
                bool save = false;
                foreach (Camera cam in AppSettings.Settings.CameraList.Where(c => c.LearnSizes).ToList())
                {
                    bool finished = DateTime.Now >= SizeLearner.EndTime(cam);
                    if (!finished && (DateTime.Now - cam.LearnSizesLastRun).TotalMinutes < 10)
                        continue;
                    cam.LearnSizesLastRun = DateTime.Now;
                    List<LearnedObject> learned = await Task.Run(() => SizeLearner.Analyse(cam));
                    if (SizeLearner.Apply(learned).Count > 0)
                        save = true;
                    if (finished)
                    {
                        SizeLearner.Stop(cam, $"finished after {cam.LearnSizesDays} day(s)");
                        save = true;
                        this.ShowSizeLearning(cam.Name);
                    }
                }
                if (save)
                    await AppSettings.SaveAsync(true);
                if (this.SizeLearningForm != null && !this.SizeLearningForm.IsDisposed && this.SizeLearningForm.Visible)
                    await this.SizeLearningForm.RefreshAsync();
            }
            catch (Exception ex)
            {
                Log($"Error: Size learning: {ex.Msg()}");
            }
            finally
            {
                this.SizeLearningBusy = false;
            }
        }

        //---------------- Automatic update check (patch 36) ----------------
        //A couple of minutes after starting, then every half hour: if a check is due (Check for updates > Check
        //automatically), look up the newest release, and say so if it's newer than this AITool.
        private System.Windows.Forms.Timer UpdateCheckTimer = null;
        private bool UpdateCheckBusy = false;
        private string UpdateAvailableText = "";

        private void StartUpdateCheckTimer()
        {
            this.UpdateCheckTimer = new System.Windows.Forms.Timer { Interval = 120000 };
            this.UpdateCheckTimer.Tick += async (o, a) =>
            {
                this.UpdateCheckTimer.Interval = 30 * 60 * 1000;
                await this.AutoCheckForUpdatesAsync();
            };
            this.UpdateCheckTimer.Start();

            //5 seconds after start, see whether an update started from Download was installed
            System.Windows.Forms.Timer pending = new System.Windows.Forms.Timer { Interval = 5000 };
            pending.Tick += (o, a) =>
            {
                pending.Stop();
                pending.Dispose();
                this.CheckPendingUpdate();
            };
            pending.Start();

            this.notifyIcon.BalloonTipClicked += (o, a) =>
            {
                if (this.UpdateAvailableText.IsNotEmpty())
                    this.bt_CheckUpdates_Click(this, EventArgs.Empty);
            };
        }

        //After Check for updates > Download > OK, AITool closes and the installer runs. If this start is still
        //the older version, the update didn't install (for example the installer was cancelled), so the
        //Downloads folder is opened with the installer selected. Otherwise nothing is shown.
        private void CheckPendingUpdate()
        {
            try
            {
                string installer = AppSettings.Settings.UpdatePendingInstaller;
                string want = AppSettings.Settings.UpdatePendingVersion;
                if (installer.IsEmpty() || IsClosing || Global.IsService)
                    return;

                AppSettings.Settings.UpdatePendingInstaller = "";
                AppSettings.Settings.UpdatePendingVersion = "";
                AppSettings.SaveAsync(true);

                System.Version an = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                System.Version cur = new System.Version(an.Major, an.Minor, Math.Max(0, an.Build));
                System.Version.TryParse(want, out System.Version wanted);
                if (wanted != null && cur >= wanted)
                {
                    Log($"Update check: the update to {wanted} was installed.");
                    return;
                }

                Log($"Update check: the update to {want} wasn't installed (this is {cur}).");
                if (!System.IO.File.Exists(installer))
                    return;

                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{installer}\"");
                using System.Windows.Forms.Form onTop = new System.Windows.Forms.Form
                {
                    TopMost = true,
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen,
                    Size = new System.Drawing.Size(1, 1),
                    Opacity = 0
                };
                onTop.Show();
                MessageBox.Show(onTop, $"The update to AITool {want} wasn't installed. This is still {cur}.\r\n\r\n" +
                    $"Your Downloads folder is open with {System.IO.Path.GetFileName(installer)} selected.\r\n\r\n" +
                    "To install it, close AITool first (tray icon > Exit), then run the installer.", "Update not installed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log($"Debug: Checking the pending update: {ex.Msg()}");
            }
        }

        //The automatic check's "Yes": download the installer, then close AITool and start it (as Check for updates >
        //Download > OK does). If anything goes wrong, Check for updates opens instead.
        private async Task DownloadAndInstallUpdateAsync(Octokit.Release release, System.Version latest)
        {
            string filename = null;
            try
            {
                using Global_GUI.CursorWait cw = new Global_GUI.CursorWait();
                this.UpdateStats($"Downloading AITool {latest}...");
                filename = await Frm_UpdateCheck.DownloadSetupAsync(release);
            }
            catch (Exception ex)
            {
                Log($"Update check: the download failed: {ex.Msg()}");
                MessageBox.Show(this, "The update couldn't be downloaded (" + ex.Message + "). Check for updates will open, so you can try again.", "AITool update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.bt_CheckUpdates_Click(this, EventArgs.Empty);
                return;
            }
            finally
            {
                this.UpdateStats("Idle.");
            }

            if (!Frm_UpdateCheck.InstallAfterExit(filename, latest))
            {
                MessageBox.Show(this, $"The installer was downloaded, but couldn't be started. Close AITool (tray icon > Exit), then run {Path.GetFileName(filename)} from your Downloads folder.", "AITool update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{filename}\""); } catch { }
                return;
            }
            CloseImmediately = true;
            Application.Exit();   //saves the settings first; the installer starts once AITool has closed
        }

        private async Task AutoCheckForUpdatesAsync()
        {
            int days = AppSettings.Settings.UpdateAutoCheckDays;
            if (this.UpdateCheckBusy || IsClosing || days <= 0 || (DateTime.Now - AppSettings.Settings.UpdateLastAutoCheck).TotalDays < days)
                return;
            this.UpdateCheckBusy = true;
            try
            {
                AppSettings.Settings.UpdateLastAutoCheck = DateTime.Now;
                AppSettings.SaveAsync(true);

                System.Version an = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                System.Version cur = new System.Version(an.Major, an.Minor, Math.Max(0, an.Build));
                (Octokit.Release release, System.Version latest) = await Frm_UpdateCheck.GetLatestReleaseAsync();
                if (release == null || latest == null)
                {
                    Log("Debug: Update check: no release with an installer found.");
                    return;
                }
                if (cur.Build == 0)
                {
                    Log($"Update check: the latest release is {latest} (this is your own build, {cur}).");
                    return;
                }
                if (latest <= cur)
                {
                    Log($"Update check: you're running the latest version ({cur}).");
                    return;
                }
                if (AppSettings.Settings.UpdateSkipVersion == latest.ToString())
                {
                    Log($"Update check: {latest} is available, but you chose to skip it.");
                    return;
                }

                this.UpdateAvailableText = $"AITool {latest} is available (you have {cur}).";
                Log($"Update check: {this.UpdateAvailableText}");
                if (Global.IsService)
                {
                    //running as the Windows service: nobody to ask, so only log it
                    Log("Update check: AITool is running as a Windows service: open AITool to install the update.");
                    return;
                }
                if (!this.Visible || this.WindowState == FormWindowState.Minimized)
                {
                    //minimised to the tray: a note from the tray icon (clicking it opens Check for updates)
                    if (this.notifyIcon.Visible)
                        this.notifyIcon.ShowBalloonTip(20000, "AITool update", this.UpdateAvailableText + " Click here to see it.", ToolTipIcon.Info);
                    return;
                }
                //list what's new (the "What's new" part of the release pages): in every release since this one, if
                //some were missed
                string whatsNew = await Frm_UpdateCheck.WhatsNewSinceAsync(cur, release);
                if (!string.IsNullOrEmpty(whatsNew))
                    whatsNew = (whatsNew.StartsWith("In ") ? $"\r\n\r\nWhat's new since {cur.Major}.{cur.Minor}:\r\n\r\n" : "\r\n\r\nWhat's new:\r\n\r\n") + whatsNew;
                DialogResult r = MessageBox.Show(this, this.UpdateAvailableText + whatsNew + "\r\n\r\nYes: Download and install\r\n(AITool closes while the installer runs; your settings, cameras and history are kept)\r\n\r\nNo: Remind me at the next check\r\n\r\nCancel: Skip this version", "AITool update", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
                if (r == DialogResult.Yes)
                    await this.DownloadAndInstallUpdateAsync(release, latest);
                else if (r == DialogResult.Cancel)
                {
                    AppSettings.Settings.UpdateSkipVersion = latest.ToString();
                    AppSettings.SaveAsync(true);
                    Log($"Update check: you chose to skip {latest}.");
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Update check: {ex.Msg()}");
            }
            finally
            {
                this.UpdateCheckBusy = false;
            }
        }

        //---------------- History fills its tab (patch 42) ----------------
        //The window's tabs, the History list and the picture were anchored to stretch with the window, but on some
        //PCs they stayed at an earlier size when the window was made bigger (for example maximised). Docking doesn't
        //depend on remembered sizes, so they're docked instead: the tabs fill the window above the status bar, the
        //list and picture fill the History tab under its toolbar, and the picture fills its half under the
        //objects line.
        private string HistoryLayoutLogged = "";

        private void StartFitHistoryToTab()
        {
            try
            {
                //Filled controls must be in front, so the status bar and toolbars take their space first
                this.tabControl1.Dock = System.Windows.Forms.DockStyle.Fill;
                this.tabControl1.BringToFront();

                //The History toolbar sits along the top of the tab, and the list and picture fill the rest.
                //(toolStripContainer1 is an empty leftover behind the toolbar; it's hidden so it can't cover it.)
                this.toolStripContainer1.Visible = false;
                this.tabHistory.Padding = new System.Windows.Forms.Padding(2, this.toolStrip1.Top, 2, 2);
                this.toolStrip1.Dock = System.Windows.Forms.DockStyle.Top;
                this.splitContainer2.Dock = System.Windows.Forms.DockStyle.Fill;
                this.toolStrip1.BringToFront();
                this.splitContainer2.BringToFront();

                this.splitContainer2.Panel2.Padding = new System.Windows.Forms.Padding(this.pictureBox1.Left, this.lbl_objects.Bottom + 3, 2, 2);
                this.pictureBox1.Dock = System.Windows.Forms.DockStyle.Fill;
                this.pictureBox1.BringToFront();
            }
            catch (Exception ex)
            {
                Log($"Debug: Docking the History tab: {ex.Msg()}");
            }

            this.splitContainer2.Panel2.Resize += (o, a) => this.FitHistoryLabel();
            this.tabHistory.VisibleChanged += (o, a) => this.LogHistoryLayout();
            this.tabControl1.SelectedIndexChanged += (o, a) => this.LogHistoryLayout();
            this.Shown += (o, a) => this.LogHistoryLayout();
            this.FitHistoryLabel();
        }

        //The objects line above the picture stretches across its half
        private void FitHistoryLabel()
        {
            try
            {
                if (this.lbl_objects == null || this.lbl_objects.Parent == null)
                    return;
                int lw = this.lbl_objects.Parent.ClientSize.Width - this.lbl_objects.Left - 2;
                if (lw > 50 && this.lbl_objects.Width != lw)
                    this.lbl_objects.Width = lw;
            }
            catch { }
        }

        //Each time History is opened at a new window size, say what sizes were used, so a problem can be found from the log
        private void LogHistoryLayout()
        {
            try
            {
                if (!this.tabHistory.Visible || this.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                    return;
                string sizes = $"window {this.ClientSize.Width}x{this.ClientSize.Height} ({this.WindowState}), tabs {this.tabControl1.Width}x{this.tabControl1.Height}, History tab {this.tabHistory.ClientSize.Width}x{this.tabHistory.ClientSize.Height}, list and picture {this.splitContainer2.Width}x{this.splitContainer2.Height}, picture {this.pictureBox1.Width}x{this.pictureBox1.Height}, scaling {this.DeviceDpi * 100 / 96}%";
                if (sizes == this.HistoryLayoutLogged)
                    return;
                this.HistoryLayoutLogged = sizes;
                Log($"History layout: {sizes}");
            }
            catch { }
        }

        private async void Shell_Load(object sender, EventArgs e)
        {
            this.StartFitHistoryToTab();
            this.StartUIContextGuard();
            this.StartSizeLearningTimer();
            this.StartUpdateCheckTimer();
            this.AddScriptMenus();
            PhoneServer.Start();   //phone page (optional extra), if it's switched on in Other settings
            //marking from the phone uses the History menu's own code, on the window's thread
            PhoneServer.RelevantIndexes = h => RelevantIndexes(h);
            PhoneServer.ToggleObjectMark = (h, i) =>
            {
                try { this.Invoke(new System.Windows.Forms.MethodInvoker(() => this.ToggleObjectMark(h, i))); }
                catch (Exception ex) { Log($"Phone page: marking failed: {ex.Msg()}"); }
            };
            //settings changed from the phone: show them in the Settings and Cameras tabs too
            PhoneSettings.Changed += () =>
            {
                //(the Cameras tab isn't refreshed over unsaved camera changes)
                try { this.BeginInvoke(new System.Windows.Forms.MethodInvoker(() => { this.LoadSettingsTab(); if (!this.CameraIsDirty) this.DisplayCameraSettings(); })); }
                catch { }
            };
            //PlayOOG("D:\\TEMP\\AwACAgEAAxkBAAI7OGGhP0AhP-aBlubv3Vbq4OahTbkAAy4CAAJ59AlFMssC4x5Yy3wiBA.ogg");

            //using var synth = new SpeechSynthesizer();
            //foreach (InstalledVoice voice in synth.GetInstalledVoices())
            //{
            //    VoiceInfo info = voice.VoiceInfo;
            //    Console.WriteLine(" Voice Name: " + info.Name);
            //}
            //string test = CompressToBase64String(" er 2 35464353 4t f fg wefg wer gwe gw t345 y4 t4 rtw w egfgkfkkkk");
            //bool isbase = IsBase64String(test);
            //TimeSpan ts = TimeSpan.FromDays(1.2);
            //Debug.Print(ts.FormatTS(true));
            //Debug.Print(ts);

            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 06, 00, 00), "dusk-dawn");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 23, 00, 00), "dusk-dawn");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 07, 00, 00), "dusk-dawn");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 21, 00, 00), "dusk-dawn");

            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 06, 00, 00), "dawn-dusk");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 23, 00, 00), "dawn-dusk");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 07, 00, 00), "dawn-dusk");
            //Global.IsTimeBetween(new DateTime(2021, 6, 13, 21, 00, 00), "dawn-dusk");

            //Rectangle img = new Rectangle(0, 0, 3840, 2160);
            //Rectangle prd = new Rectangle(0, 0, 155, 204);  // .38% of the original image
            //Rectangle prd = new Rectangle(0, 0, img.Width / 2, img.Height);  //half of the original image = 50%
            //Rectangle prd = new Rectangle(0, 0, img.Width, img.Height / 2);  //half of the original image = 50%
            //Rectangle prd = new Rectangle(0, 0, img.Width / 2, img.Height / 2);  //a quarter of the original image = 25%

            //double percent = img.PercentOfSize(prd);

            Debug.Print("load tid=" + Thread.CurrentThread.ManagedThreadId);

            //Uri pth = new Uri("\\\\[2600:6c64:6b7f:f8d8::1d4]\\c$");

            //ClsDoodsRequest cdr = new ClsDoodsRequest();

            //cdr.Detect.MinPercentMatch = 50;

            //string testjson = JsonConvert.SerializeObject(cdr);


            using var cw = new Global_GUI.CursorWait(true);

            //---------------------------------------------------------------------------
            //INITIALIZE HISTORY DB, load settings, ETC

            //---- running as the Windows service (patch 44) ----
            //No one can see the window, so keep it out of the way, and close when Windows stops the service
            if (Global.IsService)
            {
                try
                {
                    this.ShowInTaskbar = false;
                    this.WindowState = FormWindowState.Minimized;
                    this.notifyIcon.Visible = false;
                }
                catch { }
                WindowsService.StopRequested = () =>
                {
                    try { this.BeginInvoke(new System.Windows.Forms.MethodInvoker(() => { CloseImmediately = true; this.Close(); })); }
                    catch { }
                };
                Log("AITool is running as a Windows service (no window: use the phone page and the Log; open AITool to use its window).");
            }

            if (AppSettings.AlreadyRunning && !Global.IsService)
            {
                if (MessageBox.Show("AITOOL.EXE is already running.  If you need to modify settings:\r\n\r\n1) Close this copy.\r\n2) Stop the other service/instance. \r\n3) Restart AITOOL.\r\n\r\nCLOSE THIS COPY?", "Already running", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    this.SplashScreen.Close();
                    this.SplashScreen = null;
                    CloseImmediately = true;
                    Application.Exit();
                }
            }

            Stopwatch sw = Stopwatch.StartNew();

            await AITOOL.InitializeBackend();

            //The phone page starts again here, once the settings are loaded (when the window first opens they may not be
            //yet), and once more 30 seconds after start in case anything was still starting. It does nothing if it's on.
            PhoneServer.Start();
            System.Windows.Forms.Timer phoneStart = new System.Windows.Forms.Timer { Interval = 30000 };
            phoneStart.Tick += (phoneSender, phoneArgs) => { phoneStart.Stop(); phoneStart.Dispose(); PhoneServer.Start(); };
            phoneStart.Start();


            //Camera testcam = GetCamera("c:\\test\\CAMNAME.1.123456.jpg");

            //ClsImageQueueItem cli = new ClsImageQueueItem("C:\\Downloads\\TestImage.jpg", 0);
            //NPushover.RequestObjects.Message msg = new NPushover.RequestObjects.Message();
            //msg.Timestamp = DateTime.Now;
            //msg.Title = "Test title";
            //msg.Body = "Some message";

            //AITOOL.pushoverClient = new NPushover.Pushover(AppSettings.Settings.pushover_APIKey);
            //NPushover.ResponseObjects.PushoverUserResponse usr = await AITOOL.pushoverClient.SendPushoverMessageAsync(msg, "", cli);

            Log($"Debug: Back end initialization completed in {sw.ElapsedMilliseconds}ms.");


            //since async stuff continues on another thread, we have to do this:

            Global_GUI.InvokeIFRequired(this, () =>
            {
                //---------------------------------------------------------------------------
                //HISTORY TAB
                Global_GUI.ConfigureFOLV(this.folv_history, typeof(History), new Font("Segoe UI", (float)9.75, FontStyle.Regular), this.HistoryImageList, GridLines: false);
                this.SlimListColumns(this.folv_history, new[] { "Date", "Camera", "Success", "IsPerson", "Detections", "Size" });
                //this.folv_history.EmptyListMsg = "Initializing database";
                this.cb_showMask.Checked = AppSettings.Settings.HistoryShowMask;
                this.cb_showObjects.Checked = AppSettings.Settings.HistoryShowObjects;
                this.cb_follow.Checked = AppSettings.Settings.HistoryFollow;
                this.automaticallyRefreshToolStripMenuItem.Checked = AppSettings.Settings.HistoryAutoRefresh;
                this.storeFalseAlertsToolStripMenuItem.Checked = AppSettings.Settings.HistoryStoreFalseAlerts;
                this.storeMaskedAlertsToolStripMenuItem.Checked = AppSettings.Settings.HistoryStoreMaskedAlerts;
                this.storeUnknownObjectsToolStripMenuItem.Checked = AppSettings.Settings.HistoryStoreUnknownObjects;
                this.showOnlyRelevantObjectsToolStripMenuItem.Checked = AppSettings.Settings.HistoryOnlyDisplayRelevantObjects;
                this.restrictThresholdAtSourceToolStripMenuItem.Checked = AppSettings.Settings.HistoryRestrictMinThresholdAtSource;
                this.mergeDuplicatePredictionsToolStripMenuItem.Checked = AppSettings.Settings.HistoryMergeDuplicatePredictions;
                this.cb_filter_animal.Checked = AppSettings.Settings.HistoryFilterAnimals;
                this.UpdateDayTimeFilterMenu();
                this.cb_filter_masked.Checked = AppSettings.Settings.HistoryFilterMasked;
                this.cb_filter_hidemarked.Checked = AppSettings.Settings.HistoryFilterHideMarkedFalse;
                this.cb_filter_onlymarked.Checked = AppSettings.Settings.HistoryFilterOnlyMarkedFalse;
                this.cb_filter_nosuccess.Checked = AppSettings.Settings.HistoryFilterNoSuccess;
                this.cb_filter_person.Checked = AppSettings.Settings.HistoryFilterPeople;
                this.cb_filter_skipped.Checked = AppSettings.Settings.HistoryFilterSkipped;
                this.cb_filter_success.Checked = AppSettings.Settings.HistoryFilterRelevant;
                this.cb_filter_vehicle.Checked = AppSettings.Settings.HistoryFilterVehicles;
                this.UpdateTypeMenus();
                this.HistoryUpdateListTimer.Interval = AppSettings.Settings.TimeBetweenListRefreshsMS;

                //---------------------------------------------------------------------------
                //CAMERAS TAB

                Global_GUI.ConfigureFOLV(this.FOLV_Cameras, typeof(Camera), new Font("Segoe UI", (float)9.75, FontStyle.Regular), CameraImageList, GridLines: false);
                this.SlimListColumns(this.FOLV_Cameras, new[] { "Name" });


                this.comboBox_filter_camera.SelectedIndex = this.comboBox_filter_camera.FindStringExact("All Cameras"); //select all cameras entry

                //---------------------------------------------------------------------------
                //SETTINGS TAB

                this.LoadSettingsTab();

                //---------------------------------------------------------------------------
                //STATS TAB
                this.comboBox1.Items.Add("All Cameras"); //add all cameras stats entry
                this.comboBox1.SelectedIndex = this.comboBox1.FindStringExact("All Cameras"); //select all cameras entry


                //---------------------------------------------------------------------------
                //Deepstack server TAB


                if (!DeepStackServerControl.IsInstalled)
                {
                    //remove the DeepStack tab when the (discontinued) DeepStack Windows app isn't installed.
                    //DeepStack-type AI servers in the AI Servers list (CodeProject.AI, NCS2 etc.) are not affected.
                    TabPage dsTab = this.tabControl1.TabPages["tabDeepStack"];
                    if (dsTab != null)
                    {
                        Log("Debug: Hiding the DeepStack tab because the DeepStack Windows app is not installed.");
                        this.tabControl1.TabPages.Remove(dsTab);
                    }
                }
                else
                {
                    if (DeepStackServerControl.NeedsSaving)
                    {
                        //this may happen if the already running instance has a different port, etc, so we update the config
                        this.SaveDeepStackTabAsync();
                    }
                    this.LoadDeepStackTab();
                }

                //---------------------------------------------------------------------------
                //LOG TAB

                Global_GUI.ConfigureFOLV(this.folv_log, typeof(ClsLogItm), null, null, GridLines: false);

                this.UpdateLogAddedRemovedAsync(true);
                this.LogUpdateListTimer.Interval = AppSettings.Settings.TimeBetweenListRefreshsMS;

                if (this.toolStripButtonPauseLog.Checked)
                {
                    this.LogUpdateListTimer.Enabled = false;
                    this.LogUpdateListTimer.Stop();
                }
                else
                {
                    this.LogUpdateListTimer.Enabled = true;
                    this.LogUpdateListTimer.Start();
                }

                this.UpdateLogAddedRemovedAsync(true);

                this.tmr = new System.Timers.Timer();
                this.tmr.Interval = 300;
                this.tmr.Elapsed += new System.Timers.ElapsedEventHandler(this.tmr_Elapsed);
                this.tmr.Stop();

                this.ToolStripComboBoxSearch.Text = Global.GetRegSetting("SearchText", "");
                this.mnu_Filter.Checked = AppSettings.Settings.log_mnu_Filter;
                this.mnu_Highlight.Checked = AppSettings.Settings.log_mnu_Highlight;

                if (string.Equals(AppSettings.Settings.LogLevel, "off", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_off.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "fatal", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_fatal.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "error", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_error.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "warn", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_warn.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "info", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_info.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "debug", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_debug.Checked = true;
                }
                else if (string.Equals(AppSettings.Settings.LogLevel, "trace", StringComparison.OrdinalIgnoreCase))
                {
                    this.mnu_log_filter_trace.Checked = true;
                }

                folv_log.MouseWheel += ListScrollZoom;
                folv_history.MouseWheel += ListScrollZoom;

                //---------------------------------------------------------------------------
                // finish up

                string AssemVer = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                this.lbl_version.Text = $"Version {AssemVer} built on {Global.RetrieveLinkerTimestamp()}";

                //---------------------------------------------------------------------------------------------------------

                IsLoading = false;

                this.Resize += new System.EventHandler(this.Form1_Resize); //resize event to enable 'minimize to tray'

                Log($"{{yellow}}APP START complete.  Initialized in {this.StartupSW.Elapsed.TotalSeconds.ToString("##0.0")} seconds ({this.StartupSW.ElapsedMilliseconds}ms)");

                this.SplashScreen.Close();
                this.SplashScreen = null;

                Global_GUI.RestoreWindowState(this);

                this.LoadCameras(); //load camera list

                if (Environment.CommandLine.IndexOf("/min", StringComparison.OrdinalIgnoreCase) == -1)
                {
                    this.ShowForm();
                }


            });


        }

        private void ListScrollZoom(object sender, MouseEventArgs e)
        {
            if (Control.ModifierKeys != Keys.Control)
                return;
            float delta = (e.Delta > 0 ? 2f : -2f);
            FastObjectListView folv = ((FastObjectListView)sender);
            folv.Font = new Font(folv.Font.FontFamily, folv.Font.Size + delta);
            folv.AutoResizeColumns(ColumnHeaderAutoResizeStyle.ColumnContent);
        }
        private void LoadSettingsTab()
        {

            // fill settings tab with stored settings

            this.cmbInput.Text = AppSettings.Settings.input_path;
            this.cb_inputpathsubfolders.Checked = AppSettings.Settings.input_path_includesubfolders;
            this.cmbInput.Items.Clear();
            foreach (string pth in AITOOL.BlueIrisInfo.ClipPaths)
            {
                this.cmbInput.Items.Add(pth);

            }

            //this.tbDeepstackUrl.Text = AppSettings.Settings.deepstack_url;
            this.cb_DeepStackURLsQueued.Checked = AppSettings.Settings.deepstack_urls_are_queued;

            this.Chk_AutoScroll.Checked = AppSettings.Settings.Autoscroll_log;

            this.tb_telegram_chatid.Text = String.Join(",", AppSettings.Settings.telegram_chatids);
            this.tb_telegram_token.Text = AppSettings.Settings.telegram_token;
            this.tb_telegram_cooldown.Text = AppSettings.Settings.telegram_cooldown_seconds.ToString();

            this.cb_send_telegram_errors.Checked = AppSettings.Settings.send_telegram_errors;
            this.cb_send_pushover_errors.Checked = AppSettings.Settings.send_pushover_errors;
            this.cbStartWithWindows.Checked = AppSettings.Settings.startwithwindows;
            this.cbMinimizeToTray.Checked = AppSettings.Settings.MinimizeToTray;
            this.EnsureAskBeforeCloseBox();
            this.cbAskBeforeClose.Checked = AppSettings.Settings.close_instantly <= 0;   //-1 = not asked yet | 0 = ask | 1 = don't ask

            this.tb_username.Text = AppSettings.Settings.DefaultUserName;
            this.tb_password.Text = AppSettings.Settings.DefaultPasswordEncrypted.Decrypt();

            this.tb_BlueIrisServer.Text = AppSettings.Settings.BlueIrisServer;


            if (AITOOL.BlueIrisInfo.Result == BlueIrisResult.Valid)
            {
                lbl_blueirisserver.Text = "BI Config: " + AITOOL.BlueIrisInfo.Result;
                lbl_blueirisserver.Text += $";  WebServer is configured for {AITOOL.BlueIrisInfo.URL}";
                lbl_blueirisserver.ForeColor = Color.DodgerBlue;
                if (Global.IsValidIPAddress(AppSettings.Settings.BlueIrisServer, out IPAddress foundip) && !AppSettings.Settings.BlueIrisServer.EqualsIgnoreCase(AITOOL.BlueIrisInfo.ServerName) && AppSettings.Settings.BlueIrisServer != "127.0.0.1")
                {
                    Log($"Warning: BlueIris Settings > Web Server > Local IP address is set to a different IP: AITOOL={AppSettings.Settings.BlueIrisServer}, BI={AITOOL.BlueIrisInfo.ServerName}");
                }
            }
            else if (!AppSettings.Settings.BlueIrisServer.IsEmpty())
            {
                lbl_blueirisserver.Text = "BI Config: Error - " + AITOOL.BlueIrisInfo.Result;
                lbl_blueirisserver.ForeColor = Color.MediumPurple;
            }
            else
            {
                lbl_blueirisserver.Text = "";
            }

            this.tb_Pushover_APIKey.Text = AppSettings.Settings.pushover_APIKey;
            this.tb_Pushover_UserKey.Text = AppSettings.Settings.pushover_UserKey;
            this.tb_Pushover_Cooldown.Text = AppSettings.Settings.pushover_cooldown_seconds.ToString();

            this.EnsureMqttRow();
            this.LoadMqttRow();
            this.UpdateSendErrorBoxes();

        }
        private void tmr_Elapsed(object sender, ElapsedEventArgs e)
        {
            if ((DateTime.Now - this.TimeSinceType).Milliseconds >= 600)
            {
                Global_GUI.InvokeIFRequired(this.toolStripStatusLabelHistoryItems.GetCurrentParent(), () =>
                {
                    this.tmr.Stop();
                    this.tmr.Enabled = false;
                    if (Global.IsRegexPatternValid(this.ToolStripComboBoxSearch.Text) || this.ToolStripComboBoxSearch.Text.Length == 0)
                    {
                        this.ToolStripComboBoxSearch.ForeColor = Color.Blue;
                        if (this.ToolStripComboBoxSearch.FindStringExact(this.ToolStripComboBoxSearch.Text) == -1)
                            this.ToolStripComboBoxSearch.Items.Add(this.ToolStripComboBoxSearch.Text);

                        Global_GUI.FilterFOLV(this.folv_log, this.ToolStripComboBoxSearch.Text, this.mnu_Filter.Checked);
                    }
                    else
                    {
                        this.ToolStripComboBoxSearch.ForeColor = Color.Red;
                    }
                });
            }
        }

        private async Task UpdateLogAddedRemovedAsync(bool Follow = false, bool Force = false)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            if (IsLoading)
                return;

            if (!this.IsLogListUpdating && Force ||
                !this.IsLogListUpdating &&
                (this.tabControl1.SelectedTab == this.tabControl1.TabPages["tabLog"]) &&
                this.Visible &&
                !(this.WindowState == FormWindowState.Minimized) &&
                LogMan != null)
            {
                //run in another thread so gui doesnt freeze
                //await Task.Run(() =>
                //{
                Stopwatch sw = Stopwatch.StartNew();

                this.IsLogListUpdating = true;

                Global_GUI.InvokeIFRequired(this.folv_log, async () =>
                {
                    if (this.folv_log.Items.Count == 0)
                        this.folv_log.EmptyListMsg = "Loading log...";

                    List<ClsLogItm> added = LogMan.GetRecentlyAdded();
                    List<ClsLogItm> removed = LogMan.GetRecentlyDeleted();

                    if (added.Count > 2000 || this.folv_log.Items.Count == 0)
                    {
                        //do it all in one update so it is faster:
                        using var cw = new Global_GUI.CursorWait();
                        // run in another thread so gui doesnt freeze
                        await Task.Run(() =>
                        {
                            Global_GUI.UpdateFOLV(this.folv_log, LogMan.Values, (Follow || AppSettings.Settings.Autoscroll_log), FullRefresh: true);
                        });
                    }
                    else
                    {
                        if (removed.Count > 0)
                            this.folv_log.RemoveObjects(removed);

                        if (added.Count > 0)
                            Global_GUI.UpdateFOLV(this.folv_log, added, (Follow || AppSettings.Settings.Autoscroll_log));
                    }


                    if (sw.ElapsedMilliseconds > 5000 && sw.ElapsedMilliseconds < 10000)
                    {
                        Log($"Debug: ---- Log window update took {sw.ElapsedMilliseconds}ms to load. {added.Count} added, {removed.Count} removed, {this.folv_history.Items.Count} total. Consider lowering the '{nameof(AppSettings.Settings.MaxGUILogItems)}' setting in JSON file (Currently {AppSettings.Settings.MaxGUILogItems}) ");
                    }
                    else if (sw.ElapsedMilliseconds > 10000)
                    {
                        Log($"Warn: ---- Log window update took {sw.ElapsedMilliseconds}ms to load. {added.Count} added, {removed.Count} removed, {this.folv_history.Items.Count} total. Consider lowering the '{nameof(AppSettings.Settings.MaxGUILogItems)}' setting in JSON file (Currently {AppSettings.Settings.MaxGUILogItems}) ");
                    }

                    this.UpdateStats();


                });

                //});

                this.IsLogListUpdating = false;

            }
            else
            {

            }
        }
        async Task UpdateHistoryAddedRemoved()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            //Log("===Enter");
            //this should be a quicker full list update
            if (AppSettings.Settings.HistoryAutoRefresh &&
                !this.IsHistoryListUpdating &&
                this.tabControl1.SelectedIndex == 2 &&
                this.Visible &&
                !(this.WindowState == FormWindowState.Minimized) &&
                (DateTime.Now - this.LastListUpdate).TotalMilliseconds >= AppSettings.Settings.TimeBetweenListRefreshsMS &&
                this.DatabaseInitialized &&
                !IsLoading &&
                await HistoryDB.HasUpdates())
            {
                //Set here and ALWAYS cleared in the finally below. Before, it was only cleared at the end
                //of the update, so one error (or a skipped update) left it set and the History list
                //stopped refreshing until AITool was restarted.
                this.IsHistoryListUpdating = true;
                try
                {
                // run in another thread so gui doesnt freeze (the list itself is only changed on the window's thread)
                await Task.Run(() =>
                {

                    this.RunOnWindowThread(() =>
                    {

                        //Log($"Debug:  Updating list...({AddedHistoryItems.Count} added, {DeletedHistoryItems.Count} deleted)");

                        //UpdateToolstrip("Updating list...");

                        List<History> added = HistoryDB.GetRecentlyAdded();
                        List<History> removed = HistoryDB.GetRecentlyDeleted();

                        if (removed.Count > 0)
                            this.folv_history.RemoveObjects(removed);

                        if (added.Count > 0)
                        {
                            //find the last item that is unfiltered:
                            History lasthist = null;
                            for (int i = added.Count - 1; i >= 0; i--)
                            {
                                if (this.checkListFilters(added[i]))
                                {
                                    lasthist = added[i];
                                    break;
                                }
                            }

                            Global_GUI.UpdateFOLV(this.folv_history, added, AppSettings.Settings.HistoryFollow, UseSelected: true, SelectObject: lasthist);

                        }

                        if (AppSettings.Settings.HistoryFollow && this.folv_history.SelectedObject == null && this.folv_history.GetItemCount() > 0)
                        {
                            if (this.folv_history.IsFiltering)
                            {
                                //use the last filtered object as the selected object
                                this.folv_history.SelectedObject = this.folv_history.FilteredObjects.Cast<object>().Last();
                            }
                            else if (!this.folv_history.IsFiltering)
                            {
                                this.folv_history.SelectedObject = this.folv_history.Objects.Cast<object>().Last();
                            }

                            if (this.folv_history.SelectedObject != null)
                                this.folv_history.EnsureModelVisible(this.folv_history.SelectedObject);

                        }

                        this.LastListUpdate = DateTime.Now;

                        //UpdateToolstrip("");

                    }, "Updating the History list (new rows)");

                });
                }
                catch (Exception ex)
                {
                    Log("Error: History list update failed: " + ex.Msg());
                }
                finally
                {
                    this.IsHistoryListUpdating = false;
                }

            }
            else
            {
                //Log($"Debug: List not updated - Refresh={AppSettings.Settings.HistoryAutoRefresh}, Visible={tabControl1.SelectedIndex == 2 && this.Visible && !(this.WindowState == FormWindowState.Minimized)}, IsListUpdating={this.IsListUpdating}, LastListUpdateMS={(DateTime.Now - this.LastListUpdate).TotalMilliseconds}");
            }
            //Log("===Exit");


        }

        private void HistoryStartStop()
        {
            if (AppSettings.Settings.HistoryAutoRefresh)
            {
                this.HistoryUpdateListTimer.Enabled = true;
                this.HistoryUpdateListTimer.Start();
                Log("Debug: History update timer started.");
            }
            else
            {
                this.HistoryUpdateListTimer.Enabled = false;
                this.HistoryUpdateListTimer.Stop();
                Log("Debug: History update timer stopped.");
            }
        }

        async void EventMessage(ClsMessage msg)
        {
            if (IsClosing)
                return;

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            //output messages from the deepstack, blueiris, etc class to the text log window and log file
            if (msg.MessageType == MessageType.LogEntry)
            {
                Log(msg.Description, "");
            }
            else if (msg.MessageType == MessageType.DatabaseInitialized)
            {

                Log("debug: Database initialized.");

                this.folv_history.EmptyListMsg = "No History";

                this.DatabaseInitialized = true;
                await this.LoadHistoryAsync(true, true);
                this.HistoryStartStop();

            }
            else if (msg.MessageType == MessageType.UpdateDeepstackStatus)
            {

                Log($"debug: Deepstack control message '{msg.Description}'");

                LoadDeepStackTab();

            }
            else if (msg.MessageType == MessageType.CreateHistoryItem)
            {
                JsonSerializerSettings jset = new JsonSerializerSettings { };
                jset.TypeNameHandling = TypeNameHandling.All;
                jset.PreserveReferencesHandling = PreserveReferencesHandling.Objects;
                jset.ContractResolver = Global.JSONContractResolver;

                History hist = JsonConvert.DeserializeObject<History>(msg.JSONPayload, jset);

                //One line per picture with its result, written even at the Info logging level, so the log can say
                //what happened to any picture (Other settings > "Log one line per picture")
                if (hist != null && AppSettings.Settings.LogEachPicture)
                {
                    try
                    {
                        string result = hist.Success ? "Relevant" : hist.WasSkipped ? "Skipped" : hist.HasError ? "Error" : hist.WasMasked ? "Masked" : "Not relevant";
                        string file = Path.GetFileName(hist.Filename);
                        Log($"Picture: {file}: {hist.Detections} - {result} ({hist.analysisDurationMS} ms)", hist.AIServer, hist.Camera, file);
                    }
                    catch { }
                }


                if (!HistoryDB.ReadOnly)
                {
                    bool StoreMasked = hist.Success || !hist.WasMasked || (hist.WasMasked && AppSettings.Settings.HistoryStoreMaskedAlerts);
                    bool StoreFalse = hist.Success || !(hist.Detections.IndexOf("false alert", StringComparison.OrdinalIgnoreCase) >= 0) || (hist.Detections.IndexOf("false alert", StringComparison.OrdinalIgnoreCase) >= 0 && AppSettings.Settings.HistoryStoreFalseAlerts);
                    bool StoreUnknown = hist.Success || AppSettings.Settings.HistoryStoreUnknownObjects || !OnlyUnknownObjects(hist);
                    bool Save = true;
                    if (!StoreMasked || !StoreFalse || !StoreUnknown)
                        Save = false;

                    if (Save)
                    {
                        HistoryDB.InsertHistoryQueue(hist);
                    }
                    else
                    {
                        Log($"debug: Not storing item in db - StoreMasked={StoreMasked}, StoreFalse={StoreFalse}, StoreUnknown={StoreUnknown}: {hist.Detections}");
                    }
                }

                //UpdateHistoryAddedRemoved();

                this.UpdateStats();
            }
            else if (msg.MessageType == MessageType.DeleteHistoryItem)
            {

                if (!HistoryDB.ReadOnly)  //assume service or other instance will be handling 
                {
                    HistoryDB.DeleteHistoryQueue(msg.Description);
                }

                //UpdateHistoryAddedRemoved();

                this.UpdateStats();

            }
            else if (msg.MessageType == MessageType.ImageAddedToQueue)
            {
                this.UpdateStats();
            }
            else if (msg.MessageType == MessageType.UpdateStatus)
            {
                this.UpdateStats();
            }
            else if (msg.MessageType == MessageType.UpdateProgressBar)
            {

                this.UpdateProgressBar(msg.Description, msg.CurVal, msg.MinVal, msg.MaxVal);

            }
            else if (msg.MessageType == MessageType.BeginProcessImage)
            {
                this.BeginProcessImage(msg.Description);
            }
            else if (msg.MessageType == MessageType.EndProcessImage)
            {
                this.EndProcessImage(msg.Description);
                this.UpdateStats();
            }
            else if (msg.MessageType == MessageType.UpdateLabel)
            {
                string lblcontrolname = (string)Global.SetJSONString<object>(msg.JSONPayload);

                if (!string.IsNullOrWhiteSpace(lblcontrolname))
                {
                    Label lbl = null;
                    try
                    {
                        lbl = this.Controls.Find(lblcontrolname, true).FirstOrDefault() as Label;
                    }
                    catch (Exception ex)
                    {

                        Log($"Error: Could not find label '{lblcontrolname}': {ex.Msg()}");
                    }

                    if (lbl != null)
                    {
                        Global_GUI.InvokeIFRequired(lbl, () =>
                        {
                            lbl.Show();
                            lbl.Text = msg.Description;
                        });

                    }
                    else
                    {
                        Log($"Error: Could not find label '{lblcontrolname}'?");

                    }

                }
                else
                {
                    Log($"Error: No label name passed - '{msg.Description}'");

                }

                this.UpdateStats();
            }
            else
            {
                Log($"Error: Unhandled message type '{msg.MessageType}'");
            }
        }

        private void UpdateProgressBar(string Message, int CurVal = -1, int MinVal = -1, int MaxVal = -1)
        {

            if (IsClosing)
                return;

            if (this.SplashScreen != null)
            {
                Global_GUI.InvokeIFRequired(this.SplashScreen.progressBar, () =>
                {

                    if (MaxVal != -1 && this.SplashScreen.progressBar.Maximum != MaxVal)
                        this.SplashScreen.progressBar.Maximum = MaxVal;

                    if (MinVal != -1 && this.SplashScreen.progressBar.Minimum != MinVal)
                        this.SplashScreen.progressBar.Minimum = MinVal;

                    if (this.SplashScreen.progressBar.Style != ProgressBarStyle.Continuous)
                        this.SplashScreen.progressBar.Style = ProgressBarStyle.Continuous;

                    if (CurVal == 1 && MinVal == 1 && MaxVal == 1)
                    {
                        this.SplashScreen.progressBar.Maximum = 2;
                        this.SplashScreen.progressBar.Value = this.SplashScreen.progressBar.Maximum;

                    }
                    else
                    {

                        if (CurVal > -1)
                        {
                            if (CurVal >= this.SplashScreen.progressBar.Minimum && CurVal <= this.SplashScreen.progressBar.Maximum)
                                this.SplashScreen.progressBar.Value = CurVal;
                            if (CurVal < this.SplashScreen.progressBar.Minimum)
                                this.SplashScreen.progressBar.Value = this.SplashScreen.progressBar.Minimum;
                            if (CurVal > this.SplashScreen.progressBar.Maximum)
                                this.SplashScreen.progressBar.Value = this.SplashScreen.progressBar.Maximum;
                        }
                    }

                    string msg = Global.ReplaceCaseInsensitive(Message, "debug:", "").Trim();
                    if (msg != this.SplashScreen.lbl_status.Text)
                    {
                        this.SplashScreen.lbl_status.Text = msg;
                        //SplashScreen.Refresh();
                    }

                    //SplashScreen.progressBar.Refresh();
                    //Application.DoEvents();  //causes all sorts of issues

                });

            }
            else
            {
                Global_GUI.InvokeIFRequired(this.toolStripProgressBar1.GetCurrentParent(), () =>
                {

                    if (MaxVal != -1 && this.toolStripProgressBar1.Maximum != MaxVal)
                        this.toolStripProgressBar1.Maximum = MaxVal;

                    if (MinVal != -1 && this.toolStripProgressBar1.Minimum != MinVal)
                        this.toolStripProgressBar1.Minimum = MinVal;

                    if (this.toolStripProgressBar1.Style != ProgressBarStyle.Continuous)
                        this.toolStripProgressBar1.Style = ProgressBarStyle.Continuous;

                    if (CurVal == 1 && MinVal == 1 && MaxVal == 1)
                    {
                        this.toolStripProgressBar1.Maximum = 2;
                        this.toolStripProgressBar1.Value = this.toolStripProgressBar1.Maximum;

                    }
                    else
                    {

                        if (CurVal > -1)
                        {
                            if (CurVal >= this.toolStripProgressBar1.Minimum && CurVal <= this.toolStripProgressBar1.Maximum)
                                this.toolStripProgressBar1.Value = CurVal;
                            if (CurVal < this.toolStripProgressBar1.Minimum)
                                this.toolStripProgressBar1.Value = this.toolStripProgressBar1.Minimum;
                            if (CurVal > this.toolStripProgressBar1.Maximum)
                                this.toolStripProgressBar1.Value = this.toolStripProgressBar1.Maximum;
                        }
                    }

                    if (this.toolStripProgressBar1.Value > 0 && !this.Visible)
                    {
                        this.Visible = true;
                    }
                    else if (this.toolStripProgressBar1.Value == 0 && this.Visible)
                    {
                        this.Visible = false;
                    }

                    this.toolStripProgressBar1.GetCurrentParent().Refresh();
                    //Application.DoEvents();  //causes all sorts of issues

                });


                this.UpdateStats(Message);

            }

        }

        //----------------------------------------------------------------------------------------------------------
        //CORE
        //----------------------------------------------------------------------------------------------------------


        //add text to log
        //public async void Log(string text, [CallerMemberName] string memberName = null)
        //{

        //    if (IsClosing)
        //        return;

        //    try
        //    {

        //        //get current date and time

        //        string time = DateTime.Now.ToString("dd.MM.yyyy, HH:mm:ss");
        //        string rtftime = DateTime.Now.ToString("dHH:mm:ss");  //no need for date in log tab
        //        string ModName = "";
        //        if (memberName == ".ctor")
        //            memberName = "Constructor";

        //        if (AppSettings.Settings.log_everything == true || AppSettings.Settings.deepstack_debug)
        //        {
        //            time = DateTime.Now.ToString("dd.MM.yyyy, HH:mm:ss.fff");
        //            rtftime = DateTime.Now.ToString("HH:mm:ss.fff");
        //            if (memberName != null && !string.IsNullOrEmpty(memberName))
        //                ModName = memberName.PadLeft(24) + "> ";

        //            //when the global logger reports back to the progress logger we cant use CallerMemberName, so extract the member name from text

        //            int gg = text.IndexOf(">> ");

        //            if (gg > 0 && gg <= 24)
        //            {
        //                string modfromglobal = Global.GetWordBetween(text, "", ">> ");
        //                if (!string.IsNullOrEmpty(modfromglobal))
        //                {
        //                    ModName = modfromglobal.PadLeft(24) + "> ";
        //                    text = Global.GetWordBetween(text, ">> ", "");
        //                }

        //            }
        //        }

        //        //check for messages coming from deepstack processes and kill them if we didnt ask for debugging messages
        //        if (!AppSettings.Settings.deepstack_debug)
        //        {
        //            if (text.ToLower().Contains("redis-server.exe>") || text.ToLower().Contains("python.exe>"))
        //            {
        //                return;
        //            }
        //        }

        //        //make the error and warning detection case insensitive:
        //        bool HasError = (text.IndexOf("error", StringComparison.InvariantCultureIgnoreCase) > -1) || (text.IndexOf("exception", StringComparison.InvariantCultureIgnoreCase) > -1);
        //        bool HasWarning = (text.IndexOf("warning:", StringComparison.InvariantCultureIgnoreCase) > -1);
        //        bool HasInfo = (text.IndexOf("info:", StringComparison.InvariantCultureIgnoreCase) > -1);
        //        bool HasDebug = (text.IndexOf("debug:", StringComparison.InvariantCultureIgnoreCase) > -1);
        //        bool IsDeepStackMsg = (memberName.IndexOf("deepstack", StringComparison.InvariantCultureIgnoreCase) > -1) || (text.IndexOf("deepstack", StringComparison.InvariantCultureIgnoreCase) > -1) || (ModName.IndexOf("deepstack", StringComparison.InvariantCultureIgnoreCase) > -1);

        //        string RTFText = "";

        //        //set the color for RTF text window:
        //        if (HasError)
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{{red}}{text}";
        //        }
        //        else if (HasWarning)
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{{mediumorchid}}{text}";
        //        }
        //        else if (IsDeepStackMsg)
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{{lime}}{text}";
        //        }
        //        else if (HasInfo)
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{{yellow}}{text}";
        //        }
        //        else if (HasDebug)
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{text}";
        //        }
        //        else
        //        {
        //            RTFText = $"{{gray}}[{rtftime}]: {ModName}{{white}}{text}";
        //        }

        //        if (!AppSettings.AlreadyRunning)
        //        {
        //            Global.SaveSetting("LastLogEntry", RTFText);
        //            Global.SaveSetting("LastShutdownState", $"checkpoint: GUI.Log: {DateTime.Now}");
        //        }

        //        //get rid of any common color coding before logging to file or console
        //        text = text.Replace("{yellow}", "").Replace("{red}", "").Replace("{white}", "").Replace("{orange}", "").Replace("{lime}", "").Replace("{orange}", "mediumorchid");

        //        //if log everything is disabled and the text is neither an ERROR, nor a WARNING: write only to console and ABORT
        //        if (AppSettings.Settings.log_everything == false && !HasError && !HasWarning)
        //        {
        //            //Creates a lot of extra text in immediate window while debugging, disabling -Vorlon
        //            //text += "Enabling \'Log everything\' might give more information.";
        //            Console.WriteLine($"[{rtftime}]: {ModName}{text}");

        //            return;
        //        }



        //        RTFLogger.LogToRTF(RTFText);
        //        LogWriter.WriteToLog($"[{time}]:  {ModName}{text}", HasError);



        //                        //add log text to console


        //    }
        //    catch (Exception ex)
        //    {

        //        Console.WriteLine("Error: In LOG, got: " + ex.Message);
        //    }

        //}



        //----------------------------------------------------------------------------------------------------------
        //GUI
        //----------------------------------------------------------------------------------------------------------

        //minimize to tray
        private void Form1_Resize(object sender, EventArgs e)
        {

            if (IsLoading)
                return;

            if (IsClosing)
                return;

            if (this.WindowState == FormWindowState.Minimized)
            {
                HideForm();
            }

            UpdateErrorIcon();

        }

        //open from tray
        private void notifyIcon_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            ShowForm();
        }

        //protected override void SetVisibleCore(bool value)
        //{
        //    base.SetVisibleCore(AllowShowDisplay ? value : AllowShowDisplay);
        //}

        private async void ShowForm()
        {

            if (IsClosing)
                return;

            try
            {
                //this.AllowShowDisplay = true;
                this.Opacity = 100;
                this.TopMost = true;
                this.TopMost = false;
                this.Show();
                this.WindowState = FormWindowState.Normal;
                this.ShowInTaskbar = true;
                this.notifyIcon.Visible = false;
                this.LoadHistoryAsync(true, true);
                this.UpdateLogAddedRemovedAsync(true, true);
                this.Activate();
                Application.DoEvents();

            }
            catch { }
        }

        private async void HideForm()
        {

            if (IsClosing)
                return;

            if (!AppSettings.Settings.MinimizeToTray)
                return;

            try
            {
                this.Hide();
                this.Opacity = 0;
                this.notifyIcon.Visible = true;
                //Log($"Debug: Hiding app. Visible={this.Visible}, state={this.WindowState}, tbicon={this.ShowInTaskbar}, trayicon={this.notifyIcon.Visible}");
                Application.DoEvents();

            }
            catch { }

        }
        //open Log when clicking or error message
        private void lbl_errors_Click(object sender, EventArgs e)
        {
            this.ShowErrors();

        }

        private void ShowErrors()
        {

            //filter the main log list for errors
            this.chk_filterErrors.Checked = true;
            this.tabControl1.SelectedTab = this.tabLog;
            this.FilterLogErrors();
        }


        //EVENTS:

        //event: mouse click on tab control
        private void tabControl1_MouseDown(object sender, MouseEventArgs e)
        {
        }

        //event: another tab selected (Only load certain things in tabs if they are actually open)
        private async void tabControl1_SelectedIndexChanged(object sender, EventArgs e)
        {
            //Application.DoEvents();
            using var Trace = new Trace();

            try
            {
                if (this.tabControl1.SelectedIndex == 1)
                {
                    this.UpdatePieChart(); _ = this.RefreshStatsChartsAsync(true);
                }
                else if (this.tabControl1.SelectedIndex == 2)
                {
                    await this.LoadHistoryAsync(true, true);
                }
                else if (this.tabControl1.SelectedIndex == 3)
                {
                    this.LoadCameras();
                }
                else if (this.tabControl1.SelectedIndex == 4)
                {
                    this.LoadSettingsTab();
                }
                else if (this.tabControl1.SelectedTab == this.tabControl1.TabPages["tabDeepStack"])
                {
                    this.LoadDeepStackTab();
                }
                else if (this.tabControl1.SelectedTab == this.tabControl1.TabPages["tabLog"])
                {
                    //scroll to bottom, only when tab is active for better performance 
                    if (!this.toolStripButtonPauseLog.Checked)
                    {
                        await this.UpdateLogAddedRemovedAsync(true, true);
                    }
                }
                UpdateStats();

            }
            catch (Exception ex)
            {
                string err = $"Error: While changing to tab {this.tabControl1.SelectedTab.Name}, got error: {ex.Msg()}";
                Log(err);
                MessageBox.Show(err);

            }

        }


        //----------------------------------------------------------------------------------------------------------
        //STATS TAB
        //----------------------------------------------------------------------------------------------------------

        //other camera in combobox selected, display according PieChart
        private void comboBox1_SelectedIndexChanged_1(object sender, EventArgs e)
        {

        }

        //update pie chart
        public void UpdatePieChart()
        {

            if (this.tabControl1.SelectedIndex != 1 || !this.Visible || this.WindowState == FormWindowState.Minimized || string.IsNullOrEmpty(this.comboBox1.Text))
                return;

            int alerts = 0;
            int irrelevantalerts = 0;
            int falsealerts = 0;
            int skipped = 0;
            Series ser = this.chart1.Series[0];


            if (this.comboBox1.Text == "All Cameras")
            {
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    alerts += cam.stats_alerts;
                    irrelevantalerts += cam.stats_irrelevant_alerts;
                    falsealerts += cam.stats_false_alerts;
                    skipped += cam.stats_skipped_images;
                }
            }
            else
            {

                Camera cam = AITOOL.GetCamera(this.comboBox1.Text);  //int i = AppSettings.Settings.CameraList.FindIndex(x => x.name.ToLower().Trim() == comboBox1.Text.ToLower().Trim());
                if (cam != null)
                {
                    alerts = cam.stats_alerts;
                    irrelevantalerts = cam.stats_irrelevant_alerts;
                    falsealerts = cam.stats_false_alerts;
                    skipped = cam.stats_skipped_images;
                }
                else
                {
                    alerts = 0;
                    irrelevantalerts = 0;
                    falsealerts = 0;
                    skipped = 0;
                    Log($"Error: Could not match combobox dropdown '{this.comboBox1.Text}' to a known camera name?");
                }
            }

            ser.Points.Clear();
            ser.IsVisibleInLegend = true;


            ser.LegendText = "#LABEL"; //"#VALY"; //"#VALY #VALX"
            //ser["PieLabelStyle"] = "Disabled";

            int index = -1;

            //show Alerts label
            index = ser.Points.AddXY("Alerts", alerts);
            ser.Points[index].Color = System.Drawing.Color.Green;
            ser.Points[index].LegendText = $"{alerts.ToString("00000")} - Alerts";
            ser.Points[index].Label = "Alerts";

            //show irrelevant Alerts label
            index = ser.Points.AddXY("Irrelevant Alerts", irrelevantalerts);
            ser.Points[index].Color = System.Drawing.Color.Orange;
            ser.Points[index].LegendText = $"{irrelevantalerts.ToString("00000")} - Irrelevant Alerts";
            ser.Points[index].Label = "Irrelevant";

            //show false Alerts label
            index = ser.Points.AddXY("False Alerts", falsealerts);
            ser.Points[index].Color = System.Drawing.Color.OrangeRed;
            ser.Points[index].LegendText = $"{falsealerts.ToString("00000")} - False Alerts";
            ser.Points[index].Label = "False";

            //show skipped label
            index = ser.Points.AddXY("Skipped Images", skipped);
            ser.Points[index].Color = System.Drawing.Color.Purple;
            ser.Points[index].LegendText = $"{skipped.ToString("00000")} - Skipped Images";
            ser.Points[index].Label = "Skipped";



        }

        //=====================================================================================
        // Stats tab graphs (timeline + confidence frequencies).
        // Both are now filled from ONE read of the history, done on a background thread, so the
        // window doesn't freeze ("Not Responding"). After each processed image they refresh at most
        // every 10 seconds; switching tab, choosing a camera or Reset Stats refresh straight away.
        // Only the chosen camera's own history is counted (exact name, so "Gate" no longer includes
        // "Gate-Close" etc.), and only history since that camera's last "Reset Stats".
        //=====================================================================================
        private class StatsChartData
        {
            public int[] All = new int[48];        //every int is one half hour (0 = 0:00-0:30, 1 = 0:30-1:00, ...)
            public int[] Falses = new int[48];
            public int[] Irrelevant = new int[48];
            public int[] Relevant = new int[48];
            public int[] Skipped = new int[48];
            public int[] Green = new int[101];     //confidence 0-100% of relevant detections
            public int[] Orange = new int[101];    //confidence 0-100% of irrelevant detections
        }

        private bool _statsRefreshing = false;
        private bool _statsRefreshPending = false;
        private DateTime _statsLastRefresh = DateTime.MinValue;

        //kept so existing callers still work: refreshes both graphs (throttled)
        public void UpdateTimeline()
        {
            _ = this.RefreshStatsChartsAsync(false);
        }

        //both graphs are now filled together by RefreshStatsChartsAsync
        public void UpdateConfidenceChart()
        {
        }

        public async Task RefreshStatsChartsAsync(bool force)
        {
            if (IsClosing || this.tabControl1.SelectedIndex != 1 || !this.Visible || this.WindowState == FormWindowState.Minimized || string.IsNullOrEmpty(this.comboBox1.Text))
                return;

            if (this._statsRefreshing)
            {
                if (force)
                    this._statsRefreshPending = true;   //run again when the current refresh finishes
                return;
            }

            if (!force && (DateTime.Now - this._statsLastRefresh).TotalSeconds < 10)
                return;

            this._statsRefreshing = true;
            try
            {
                string camName = this.comboBox1.Text.Trim();
                bool allCams = string.Equals(camName, "All Cameras", StringComparison.OrdinalIgnoreCase);

                Dictionary<string, DateTime> resetTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    if (cam != null && !string.IsNullOrEmpty(cam.Name))
                        resetTimes[cam.Name.Trim()] = cam.StatsResetTime;
                }

                Log("Debug: Loading stats graphs from history database ...");
                StatsChartData data = await Task.Run(() => ComputeStatsChartData(camName, allCams, resetTimes));

                if (IsClosing)
                    return;

                this.FillTimeline(data);
                this.FillConfidenceChart(data);
                this._statsLastRefresh = DateTime.Now;
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
            }
            finally
            {
                this._statsRefreshing = false;
            }

            if (this._statsRefreshPending)
            {
                this._statsRefreshPending = false;
                await this.RefreshStatsChartsAsync(true);
            }
        }

        private static StatsChartData ComputeStatsChartData(string camName, bool allCams, Dictionary<string, DateTime> resetTimes)
        {
            StatsChartData d = new StatsChartData();

            foreach (History hist in HistoryDB.GetAllValues())
            {
                if (hist == null)
                    continue;

                string histCam = (hist.Camera ?? "").Trim();

                if (!allCams && !string.Equals(histCam, camName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (resetTimes.TryGetValue(histCam, out DateTime resetTime) && hist.Date < resetTime)
                    continue;   //from before this camera's last "Reset Stats"

                //---- timeline ----
                int halfhour = hist.Date.Hour * 2 + (hist.Date.Minute >= 30 ? 1 : 0);

                if (hist.MarkedFalse)
                {
                    //marked as wrongly relevant: counts as a false alert, and is left out of the confidence graph
                    d.Falses[halfhour]++;
                    d.All[halfhour]++;
                    continue;
                }

                if (hist.Success)
                    d.Relevant[halfhour]++;
                else if (string.Equals(hist.Detections, "false alert", StringComparison.OrdinalIgnoreCase))
                    d.Falses[halfhour]++;
                else
                    d.Irrelevant[halfhour]++;

                if (hist.WasSkipped)
                    d.Skipped[halfhour]++;

                d.All[halfhour]++;

                //---- confidence frequencies ----
                //example of detections column entry: "person (41%); person (97%);" or "masked: person (41%); person (97%);"
                string detections_column = hist.Detections ?? "";
                if (detections_column.Contains(':'))
                {
                    detections_column = detections_column.Split(':')[1];
                    foreach (string detection in detections_column.Split(';'))
                    {
                        int x_value = Global.GetNumberInt(detection);  // gets a number anywhere in the string

                        //fix temp bug from earlier where whole number percentages were multiplied by 100 when they shouldnt have been.
                        if (x_value > 500)
                            x_value = x_value / 100;

                        if (x_value > 0 && x_value <= d.Orange.Length - 1)
                            d.Orange[x_value]++;
                    }
                }
                else
                {
                    foreach (string detection in detections_column.Split(';'))
                    {
                        int x_value = Global.GetNumberInt(detection);  // gets first number anywhere in the string
                        if (x_value > 0 && x_value <= d.Green.Length - 1)
                            d.Green[x_value]++;
                    }
                }
            }

            return d;
        }

        private void FillTimeline(StatsChartData d)
        {
            int[][] series = { d.All, d.Falses, d.Irrelevant, d.Relevant, d.Skipped };

            for (int s = 0; s < series.Length; s++)
            {
                int[] values = series[s];
                this.timeline.Series[s].Points.Clear();

                /*the graph would have a gap at each end, so the first point is at -0.25 with the value of the
                * last visible point, and the last point is at 24.25 with the value of the first visible point. */
                this.timeline.Series[s].Points.AddXY(-0.25, values[47]);
                double x = 0.25;
                foreach (int halfhour in values)
                {
                    this.timeline.Series[s].Points.AddXY(x, halfhour);
                    x = x + 0.5;
                }
                this.timeline.Series[s].Points.AddXY(24.25, values[0]);
            }
        }

        private void FillConfidenceChart(StatsChartData d)
        {
            this.chart_confidence.Series[0].Points.Clear();
            this.chart_confidence.Series[1].Points.Clear();

            for (int i = 0; i < d.Green.Length; i++)
                this.chart_confidence.Series[1].Points.AddXY(i, d.Green[i]);

            for (int i = 0; i < d.Orange.Length; i++)
                this.chart_confidence.Series[0].Points.AddXY(i, d.Orange[i]);
        }


        //=====================================================================================
        // "Mark as Wrongly Relevant" (History right-click menu)
        //=====================================================================================
        private ToolStripMenuItem menuMarkFalse;
        private ToolStripMenuItem cb_filter_hidemarked;
        private ToolStripMenuItem cb_filter_onlymarked;

        private List<History> SelectedHistoryItems()
        {
            List<History> ret = new List<History>();
            if (this.folv_history.SelectedObjects != null)
                foreach (object o in this.folv_history.SelectedObjects)
                    if (o is History h)
                        ret.Add(h);
            return ret;
        }

        private async void menuMarkFalse_Click(object sender, EventArgs e)
        {
            if (sender == this.menuMarkFalse && this.menuMarkFalse.HasDropDownItems)
                return;   //a picture with more than one relevant object: the choice is made in the sub-menu

            List<History> sel = this.SelectedHistoryItems();
            if (sel.Count == 0)
                return;

            bool mark = !sel.All(h => h.MarkedFalse);   //all marked already = unmark them
            List<History> changed = new List<History>();

            foreach (History hist in sel)
            {
                if (hist.MarkedFalse == mark)
                    continue;

                string oldObjects = hist.MarkedFalseObjects;
                hist.MarkedFalse = mark;
                hist.MarkedFalseObjects = "";   //the whole picture marked (or unmarked) replaces single object marks
                if (!HistoryDB.UpdateHistoryItem(hist))
                {
                    hist.MarkedFalse = !mark;
                    hist.MarkedFalseObjects = oldObjects;
                    continue;
                }
                changed.Add(hist);

                //Input Rates counters: move it between Alerts and False Alerts
                Camera cam = AITOOL.GetCamera(hist.Camera);
                if (cam != null && hist.Success)
                {
                    if (mark)
                    {
                        cam.stats_alerts = Math.Max(0, cam.stats_alerts - 1);
                        cam.stats_false_alerts++;
                    }
                    else
                    {
                        cam.stats_alerts++;
                        cam.stats_false_alerts = Math.Max(0, cam.stats_false_alerts - 1);
                    }
                }
            }

            if (changed.Count == 0)
                return;

            Log($"{(mark ? "Marked" : "Unmarked")} {changed.Count} history image(s) as wrongly relevant.");
            this.UpdateMarkedFalseList(changed, mark);
            this.folv_history.RefreshObjects(changed);

            //Rebuild the size stats of the objects involved, from History, leaving out marked images
            try
            {
                await Task.Run(() => RebuildSizeStatsFromHistory(changed));
            }
            catch (Exception ex)
            {
                Log($"Error: Rebuilding size stats: {ex.Msg()}");
            }

            AppSettings.SaveAsync(true);
            this.UpdatePieChart();
            _ = this.RefreshStatsChartsAsync(true);
        }

        //---------------- Marking single objects ----------------
        //A picture with more than one relevant object (e.g. a real Person and a wrong Car): "Mark as Wrongly Relevant"
        //becomes a sub-menu, so just the wrong object can be marked. Then the picture is still a real alert, and only the
        //marked object is left out of the size stats. Marking every relevant object = the whole picture is marked.

        private static List<int> RelevantIndexes(History hist)
        {
            List<int> ret = new List<int>();
            List<ClsPrediction> preds = hist.Predictions();
            for (int i = 0; i < preds.Count; i++)
                if (preds[i].Result == ResultType.Relevant)
                    ret.Add(i);
            return ret;
        }

        private void BuildMarkObjectsMenu(List<History> sel)
        {
            this.menuMarkFalse.DropDownItems.Clear();
            if (sel.Count != 1)
                return;

            History hist = sel[0];
            List<ClsPrediction> preds = hist.Predictions();
            List<int> rel = RelevantIndexes(hist);
            if (rel.Count < 2)
                return;

            this.menuMarkFalse.Text = "Mark as Wrongly Relevant";
            ToolStripMenuItem whole = new ToolStripMenuItem("Whole picture") { Checked = hist.MarkedFalse };
            whole.Click += this.menuMarkFalse_Click;
            this.menuMarkFalse.DropDownItems.Add(whole);
            this.menuMarkFalse.DropDownItems.Add(new ToolStripSeparator());
            this.menuMarkFalse.DropDownItems.Add(new ToolStripMenuItem("Just this object (ticked = marked as wrong):") { Enabled = false });

            foreach (int i in rel)
            {
                ClsPrediction p = preds[i];
                int idx = i;
                ToolStripMenuItem item = new ToolStripMenuItem($"{p.Label}  {Math.Round(p.Confidence)}%,  {Math.Round(p.PercentOfImage, 2)}% of picture,  {WhereInPicture(p)}")
                {
                    Checked = hist.IsObjectMarkedFalse(i)
                };
                item.Click += (o, a) => this.ToggleObjectMark(hist, idx);
                this.menuMarkFalse.DropDownItems.Add(item);
            }
        }

        //e.g. "top left", "middle", "bottom right": tells two objects of the same kind apart
        private static string WhereInPicture(ClsPrediction p)
        {
            if (p.ImageWidth <= 0 || p.ImageHeight <= 0)
                return "";
            double x = (p.XMin + p.XMax) / 2 / p.ImageWidth;
            double y = (p.YMin + p.YMax) / 2 / p.ImageHeight;
            string v = y < 0.34 ? "top" : y > 0.66 ? "bottom" : "middle";
            string h = x < 0.34 ? "left" : x > 0.66 ? "right" : "";
            return v == "middle" && h != "" ? h : (v + " " + h).Trim();
        }

        //Input Rates counters: move a relevant picture between Alerts and False Alerts
        private static void MoveAlertCount(History hist, bool toFalse)
        {
            Camera cam = AITOOL.GetCamera(hist.Camera);
            if (cam == null || !hist.Success)
                return;
            if (toFalse)
            {
                cam.stats_alerts = Math.Max(0, cam.stats_alerts - 1);
                cam.stats_false_alerts++;
            }
            else
            {
                cam.stats_alerts++;
                cam.stats_false_alerts = Math.Max(0, cam.stats_false_alerts - 1);
            }
        }

        private async void ToggleObjectMark(History hist, int index)
        {
            List<int> rel = RelevantIndexes(hist);
            bool wasWhole = hist.MarkedFalse;
            string oldObjects = hist.MarkedFalseObjects;

            //the whole picture marked = every relevant object marked
            HashSet<int> set = wasWhole ? new HashSet<int>(rel) : hist.MarkedObjectIndexes();
            bool nowMarked = !set.Contains(index);
            if (nowMarked)
                set.Add(index);
            else
                set.Remove(index);

            bool whole = rel.Count > 0 && rel.All(set.Contains);
            hist.MarkedFalse = whole;
            hist.MarkedFalseObjects = whole ? "" : string.Join(",", set.OrderBy(i => i));
            if (!HistoryDB.UpdateHistoryItem(hist))
            {
                hist.MarkedFalse = wasWhole;
                hist.MarkedFalseObjects = oldObjects;
                return;
            }
            if (whole != wasWhole)
                MoveAlertCount(hist, whole);

            List<ClsPrediction> preds = hist.Predictions();
            string label = index < preds.Count ? preds[index].Label : $"object {index + 1}";
            Log($"{(nowMarked ? "Marked" : "Unmarked")} '{label}' as wrongly relevant in {Path.GetFileName(hist.Filename)}" +
                (whole ? " (every relevant object is now marked, so the whole picture is)." : "."));

            List<History> changed = new List<History> { hist };
            this.UpdateMarkedFalseList(changed, true);
            this.folv_history.RefreshObjects(changed);

            try
            {
                await Task.Run(() => RebuildSizeStatsFromHistory(changed));
            }
            catch (Exception ex)
            {
                Log($"Error: Rebuilding size stats: {ex.Msg()}");
            }

            AppSettings.SaveAsync(true);
            this.UpdatePieChart();
            _ = this.RefreshStatsChartsAsync(true);
        }

        //Rebuilds smallest / average / largest size of the objects in the changed images, per camera (main list),
        //from History, leaving out images marked as wrongly relevant and anything before the last "Reset Size Stats".
        private static void RebuildSizeStatsFromHistory(List<History> changed)
        {
            List<History> all = HistoryDB.GetAllValues();

            foreach (IGrouping<string, History> camGroup in changed.GroupBy(h => (h.Camera ?? "").Trim(), StringComparer.OrdinalIgnoreCase))
            {
                Camera cam = AITOOL.GetCamera(camGroup.Key);
                if (cam == null || cam.DefaultTriggeringObjects == null)
                    continue;
                ClsRelevantObjectManager rom = cam.DefaultTriggeringObjects;

                //which objects were in the changed images
                HashSet<string> labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (History h in camGroup)
                    foreach (ClsPrediction p in h.Predictions())
                        if (!string.IsNullOrEmpty(p.Label))
                            labels.Add(p.Label.Trim());

                Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>> pct = new Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>>();
                Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>> wid = new Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>>();
                Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>> hei = new Dictionary<ClsRelevantObject, List<KeyValuePair<DateTime, decimal>>>();
                Dictionary<ClsRelevantObject, List<string>> fil = new Dictionary<ClsRelevantObject, List<string>>();
                foreach (ClsRelevantObject ro in rom.ObjectList)
                {
                    if (ro != null && labels.Contains((ro.Name ?? "").Trim()))
                    {
                        pct[ro] = new List<KeyValuePair<DateTime, decimal>>();
                        wid[ro] = new List<KeyValuePair<DateTime, decimal>>();
                        hei[ro] = new List<KeyValuePair<DateTime, decimal>>();
                        fil[ro] = new List<string>();
                    }
                }
                if (pct.Count == 0)
                    continue;

                foreach (History h in all.Where(x => !x.MarkedFalse && string.Equals((x.Camera ?? "").Trim(), camGroup.Key, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Date))
                {
                    List<ClsPrediction> hpreds = h.Predictions();
                    for (int pi = 0; pi < hpreds.Count; pi++)
                    {
                        ClsPrediction p = hpreds[pi];
                        if (h.IsObjectMarkedFalse(pi))
                            continue;   //this object was marked as wrongly relevant

                        if (p.Result == ResultType.DynamicMasked || p.Result == ResultType.StaticMasked || p.Result == ResultType.ImageMasked)
                            continue;   //masked detections don't count towards the size figures

                        List<ClsRelevantObject> entries = pct.Keys.Where(o => (o.Name ?? "").Trim().Equals((p.Label ?? "").Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        if (entries.Count == 0)
                            continue;

                        //the entry that was in use at that time (day/night versions), as AITool does
                        ClsRelevantObject ro = entries.FirstOrDefault(o => o.Enabled && Global.IsTimeBetween(h.Date, o.ActiveTimeRange))
                                               ?? entries.FirstOrDefault(o => o.Enabled) ?? entries[0];

                        if (h.Date < ro.PercentSizeStats.ResetTime)
                            continue;   //from before the last "Reset Size Stats"

                        if (p.Confidence == 0 || p.Confidence.Round() >= ro.Threshold_lower)
                        {
                            pct[ro].Add(new KeyValuePair<DateTime, decimal>(h.Date, Convert.ToDecimal(p.PercentOfImage)));
                            wid[ro].Add(new KeyValuePair<DateTime, decimal>(h.Date, Convert.ToDecimal(p.RectWidth)));
                            hei[ro].Add(new KeyValuePair<DateTime, decimal>(h.Date, Convert.ToDecimal(p.RectHeight)));
                            fil[ro].Add(h.Filename);
                        }
                    }
                }

                foreach (ClsRelevantObject ro in pct.Keys)
                {
                    ro.PercentSizeStats.RebuildFrom(pct[ro], fil[ro]);
                    SizeRecords.Keep(ro.PercentSizeStats.MaxFile);
                    SizeRecords.Keep(ro.PercentSizeStats.MinFile);
                    ro.WidthStats.RebuildFrom(wid[ro]);
                    ro.HeightStats.RebuildFrom(hei[ro]);
                    Log($"Debug: Rebuilt size stats for {cam.Name} / {ro.Name} from {pct[ro].Count} History detections (marked images left out).");
                }
            }
        }

        //Keeps MarkedFalseAlerts.csv (in the settings folder) in step: one line per relevant object in each marked image
        private void UpdateMarkedFalseList(List<History> changed, bool mark)
        {
            try
            {
                string folder = Path.GetDirectoryName(AppSettings.Settings.SettingsFileName);
                if (string.IsNullOrEmpty(folder))
                    return;
                string file = Path.Combine(folder, "MarkedFalseAlerts.csv");
                string header = "\"MarkedOn\",\"ImageTime\",\"Camera\",\"Object\",\"Confidence\",\"PercentOfImage\",\"Width\",\"Height\",\"Detections\",\"Filename\"";

                List<string> lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
                if (lines.Count == 0 || lines[0] != header)
                    lines.Insert(0, header);

                foreach (History h in changed)
                {
                    string fnField = Q(h.Filename);
                    lines.RemoveAll(l => l.EndsWith("," + fnField, StringComparison.OrdinalIgnoreCase));   //no duplicates; unmark removes

                    if (!h.MarkedFalse && !h.HasMarkedObjects)
                        continue;   //unmarked

                    //the whole picture: every relevant object. Single objects marked: just those.
                    List<ClsPrediction> all = h.Predictions();
                    List<ClsPrediction> preds = all.Where((p, i) => p.Result == ResultType.Relevant && h.IsObjectMarkedFalse(i)).ToList();
                    if (preds.Count == 0 && h.MarkedFalse)
                        lines.Add(string.Join(",", Q(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), Q(h.Date.ToString("yyyy-MM-dd HH:mm:ss")), Q(h.Camera), Q(""), Q(""), Q(""), Q(""), Q(""), Q(h.Detections), fnField));
                    foreach (ClsPrediction p in preds)
                        lines.Add(string.Join(",", Q(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), Q(h.Date.ToString("yyyy-MM-dd HH:mm:ss")), Q(h.Camera), Q(p.Label),
                            Q(Math.Round(p.Confidence, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                            Q(Math.Round(p.PercentOfImage, 2).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                            Q(Math.Round(p.RectWidth).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                            Q(Math.Round(p.RectHeight).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                            Q(h.Detections), fnField));
                }

                File.WriteAllLines(file, lines);
            }
            catch (Exception ex)
            {
                Log($"Error: Could not update MarkedFalseAlerts.csv: {ex.Msg()}");
            }

            static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        }

        private void showHideMask()
        {
            if (this.cb_showMask.Checked == true) //show overlay
            {
                //Log("Show mask toggled.");

                if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
                {
                    History hist = (History)this.folv_history.SelectedObjects[0];

                    string imagefile = AITOOL.GetMaskFile(hist.Camera);

                    if (File.Exists(imagefile))
                    {
                        using (var img = new Bitmap(imagefile))
                        {
                            this.pictureBox1.Image = new Bitmap(img); //load mask as overlay
                        }
                    }
                    else
                    {
                        this.pictureBox1.Image = null; //if file does not exist, empty mask overlay (from possible overlays of previous images)
                    }

                }
                else
                {
                    this.pictureBox1.Image = null; //nothing selected: don't leave the previous camera's mask on screen
                }

            }
            else //if showmask toggle-button is not checked, hide the mask overlay
            {
                this.pictureBox1.Image = null;
            }

        }

        //show rectangle overlay
        //        private void showObject(PaintEventArgs e, double _xmin, double _ymin, double _xmax, double _ymax, string text, ResultType result)
        //        {
        //            try
        //            {
        //                if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0 && (this.pictureBox1 != null) && (this.pictureBox1.BackgroundImage != null))
        //                {

        //                    System.Drawing.Color color = new System.Drawing.Color();
        //                    int BorderWidth = AppSettings.Settings.RectBorderWidth
        //;

        //                    if (result == ResultType.Relevant)
        //                    {
        //                        color = System.Drawing.Color.FromArgb(AppSettings.Settings.RectRelevantColorAlpha, AppSettings.Settings.RectRelevantColor);
        //                    }
        //                    else if (result == ResultType.DynamicMasked || result == ResultType.ImageMasked || result == ResultType.StaticMasked)
        //                    {
        //                        color = System.Drawing.Color.FromArgb(AppSettings.Settings.RectMaskedColorAlpha, AppSettings.Settings.RectMaskedColor);
        //                    }
        //                    else
        //                    {
        //                        color = System.Drawing.Color.FromArgb(AppSettings.Settings.RectIrrelevantColorAlpha, AppSettings.Settings.RectIrrelevantColor);
        //                    }

        //                    //1. get the padding between the image and the picturebox border

        //                    //get dimensions of the image and the picturebox
        //                    double imgWidth = this.pictureBox1.BackgroundImage.Width;
        //                    double imgHeight = this.pictureBox1.BackgroundImage.Height;
        //                    double boxWidth = this.pictureBox1.Width;
        //                    double boxHeight = this.pictureBox1.Height;
        //                    //double clnWidth = this.pictureBox1.ClientSize.Width;
        //                    //double clnHeight = this.pictureBox1.ClientSize.Height;
        //                    //double rctWidth = this.pictureBox1.ClientRectangle.Width;
        //                    //double rctHeight = this.pictureBox1.ClientRectangle.Height;

        //                    //these variables store the padding between image border and picturebox border
        //                    double absX = 0;
        //                    double absY = 0;

        //                    //because the sizemode of the picturebox is set to 'zoom', the image is scaled down
        //                    double scale = 1;


        //                    //Comparing the aspect ratio of both the control and the image itself.
        //                    if (imgWidth / imgHeight > boxWidth / boxHeight) //if the image is p.e. 16:9 and the picturebox is 4:3
        //                    {
        //                        scale = boxWidth / imgWidth; //get scale factor
        //                        absY = (boxHeight - scale * imgHeight) / 2; //padding on top and below the image
        //                    }
        //                    else //if the image is p.e. 4:3 and the picturebox is widescreen 16:9
        //                    {
        //                        scale = boxHeight / imgHeight; //get scale factor
        //                        absX = (boxWidth - scale * imgWidth) / 2; //padding left and right of the image
        //                    }

        //                    //2. inputted position values are for the original image size. As the image is probably smaller in the picturebox, the positions must be adapted. 
        //                    double xmin = (scale * _xmin) + absX;
        //                    double xmax = (scale * _xmax) + absX;
        //                    double ymin = (scale * _ymin) + absY;
        //                    double ymax = (scale * _ymax) + absY;

        //                    double sclWidth = xmax - xmin;
        //                    double sclHeight = ymax - ymin;

        //                    double sclxmax = boxWidth - (absX * 2);
        //                    double sclymax = boxHeight - (absY * 2);
        //                    double sclxmin = absX;
        //                    double sclymin = absY;

        //                    //3. paint rectangle
        //                    System.Drawing.Rectangle rect = new System.Drawing.Rectangle(xmin.ToInt(),
        //                                                                                 ymin.ToInt(),
        //                                                                                 sclWidth.ToInt(),
        //                                                                                 sclHeight.ToInt());
        //                    using (Pen pen = new Pen(color, BorderWidth))
        //                    {
        //                        e.Graphics.DrawRectangle(pen, rect); //draw rectangle
        //                    }


        //                    ///testing=================================================
        //                    //3. paint rectangle
        //                    //rect = new System.Drawing.Rectangle(absX + 5,
        //                    //                                    absY + 5,
        //                    //                                    sclxmax - 10,
        //                    //                                    sclymax - 10);

        //                    //using (Pen pen = new Pen(Color.Red, BorderWidth))
        //                    //{
        //                    //    e.Graphics.DrawRectangle(pen, rect); //draw rectangle
        //                    //}
        //                    ///testing=================================================

        //                    //we need this since people can change the border width in the json file
        //                    double halfbrd = BorderWidth / 2;


        //                    System.Drawing.SizeF TextSize = e.Graphics.MeasureString(text, new Font(AppSettings.Settings.RectDetectionTextFont, AppSettings.Settings.RectDetectionTextSize)); //finds size of text to draw the background rectangle


        //                    //object name text below rectangle

        //                    double x = xmin - halfbrd;
        //                    double y = ymax + halfbrd;


        //                    //adjust the x / width label so it doesnt go off screen
        //                    double EndX = x + TextSize.Width;
        //                    if (EndX > sclxmax)
        //                    {
        //                        //int diffx = x - sclxmax;
        //                        x = xmax - TextSize.Width + halfbrd;
        //                    }

        //                    if (x < sclxmin)
        //                        x = sclxmin;

        //                    if (x < 0)
        //                        x = 0;

        //                    //adjust the y / height label so it doesnt go off screen
        //                    double EndY = y + TextSize.Height;
        //                    if (EndY > sclymax)
        //                    {
        //                        //float diffy = EndY - sclymax;
        //                        y = ymax - TextSize.Height - halfbrd;
        //                    }

        //                    if (y < 0)
        //                        y = 0;


        //                    rect = new System.Drawing.Rectangle(x.ToInt(),
        //                                                        y.ToInt(),
        //                                                        boxWidth.ToInt(),
        //                                                        boxHeight.ToInt()); //sets bounding box for drawn text


        //                    Brush brush = new SolidBrush(color); //sets background rectangle color
        //                    if (AppSettings.Settings.RectDetectionTextBackColor != Color.Gainsboro)
        //                        brush = new SolidBrush(AppSettings.Settings.RectDetectionTextBackColor);

        //                    Brush forecolor = Brushes.Black;
        //                    if (AppSettings.Settings.RectDetectionTextForeColor != Color.Gainsboro)
        //                        forecolor = new SolidBrush(AppSettings.Settings.RectDetectionTextForeColor);

        //                    e.Graphics.FillRectangle(brush,
        //                                             x.ToInt(),
        //                                             y.ToInt(),
        //                                             TextSize.Width,
        //                                             TextSize.Height); //draw grey background rectangle for detection text

        //                    e.Graphics.DrawString(text,
        //                                          new Font(AppSettings.Settings.RectDetectionTextFont,
        //                                          AppSettings.Settings.RectDetectionTextSize),
        //                                          forecolor,
        //                                          rect); //draw detection text


        //                }

        //            }
        //            catch (Exception ex)
        //            {

        //                Log("Error: " + ex.Msg());
        //            }
        //        }

        //load object rectangle overlays
        //TODO: refactor detections
        private void pictureBox1_Paint(object sender, PaintEventArgs e)
        {
            if (this.pictureBox1.BackgroundImage.IsNull())
                return;

            if (AppSettings.Settings.HistoryShowObjects && this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0) //if checkbox button is enabled
            {
                //Log("Loading object rectangles...");
                History hist = (History)this.folv_history.SelectedObjects[0];

                if (hist == null)
                {
                    Log("Warn: Selected history item is null?");
                    return;
                }

                string positions = hist.Positions;
                string detections = hist.Detections;

                //int XOffset = 0;
                //int YOffset = 0;

                //Camera cam = AITOOL.GetCamera(hist.Camera);
                //if (cam != null)
                //{
                //    //apply offset if one is defined by user in json file
                //    XOffset = cam.XOffset;
                //    YOffset = cam.YOffset;
                //}

                try
                {

                    if (!string.IsNullOrEmpty(hist.PredictionsJSON))
                    {
                        List<ClsPrediction> predictions = hist.Predictions();

                        if (predictions.Count > 0)
                        {
                            //draw in reverse, assuming most important should be on top
                            for (int i = predictions.Count - 1; i >= 0; i--)
                            {
                                ClsPrediction pred = predictions[i];
                                if (pred != null)
                                {

                                    AITOOL.DrawAnnotation(e.Graphics,
                                                          pred,
                                                          this.pictureBox1.BackgroundImage.Width,
                                                          this.pictureBox1.BackgroundImage.Height,
                                                          this.pictureBox1.Width,
                                                          this.pictureBox1.Height);

                                    //if (AppSettings.Settings.HistoryOnlyDisplayRelevantObjects && pred.Result == ResultType.Relevant)
                                    //{
                                    //    this.showObject(e, pred.XMin + XOffset, pred.YMin + YOffset, pred.XMax, pred.YMax, pred.ToString(), pred.Result); //call rectangle drawing method, calls appropriate detection text
                                    //}
                                    //else if (!AppSettings.Settings.HistoryOnlyDisplayRelevantObjects)
                                    //{
                                    //    this.showObject(e, pred.XMin + XOffset, pred.YMin + YOffset, pred.XMax, pred.YMax, pred.ToString(), pred.Result); //call rectangle drawing method, calls appropriate detection text
                                    //}
                                }
                                else
                                {
                                    Log($"Warn: Prediction #{i + 1} of {predictions.Count} is empty?");

                                }

                            }
                        }
                        else
                        {
                            Log("Warn: No predictions for the selected history item.");
                        }

                    }
                    //else
                    //{

                    //    //we should never get here after all old AITOOL entries have been deleted
                    //    List<string> positionssArray = positions.SplitStr(";");//creates array of detected objects, used for adding text overlay

                    //    int countr = positionssArray.Count;

                    //    ResultType result = ResultType.Unknown;

                    //    if (detections.IndexOf("irrelevant", StringComparison.OrdinalIgnoreCase) >= 0 || detections.IndexOf("masked", StringComparison.OrdinalIgnoreCase) >= 0 || detections.IndexOf("confidence", StringComparison.OrdinalIgnoreCase) >= 0)
                    //    {
                    //        detections = detections.Split(':')[1]; //removes the "1x masked, 3x irrelevant:" before the actual detection, otherwise this would be displayed in the detection tags
                    //        if (detections.Contains("masked"))
                    //        {
                    //            result = ResultType.ImageMasked;
                    //        }
                    //        else
                    //        {
                    //            result = ResultType.Unknown;
                    //        }
                    //    }
                    //    else
                    //    {
                    //        result = ResultType.Relevant;
                    //    }

                    //    List<string> detectionsArray = detections.SplitStr(";");//creates array of detected objects, used for adding text overlay

                    //    if (cam != null)
                    //    {
                    //        //apply offset if one is defined by user in json file
                    //        XOffset = cam.XOffset;
                    //        YOffset = cam.YOffset;
                    //    }

                    //    //display a rectangle around each relevant object
                    //    for (int i = 0; i < countr; i++)
                    //    {

                    //        //load 'xmin,ymin,xmax,ymax' from third column into a string
                    //        List<string> positionsplt = positionssArray[i].SplitStr(",");

                    //        //store xmin, ymin, xmax, ymax in separate variables
                    //        Int32.TryParse(positionsplt[0], out int xmin);
                    //        Int32.TryParse(positionsplt[1], out int ymin);
                    //        Int32.TryParse(positionsplt[2], out int xmax);
                    //        Int32.TryParse(positionsplt[3], out int ymax);


                    //        this.showObject(e, xmin + XOffset, ymin + YOffset, xmax, ymax, detectionsArray[i], result); //call rectangle drawing method, calls appropriate detection text

                    //    }

                    //}


                }
                catch (Exception ex)
                {

                    Log($"Error: Positions (subitem4) ='{positions}', Detections (subitem3) ='{detections}': {ex.Msg()}");
                }

            }
        }

        // add new entry in left list
        private bool showingtrayerr = false;
        private bool showingtrayok = false;

        private void UpdateErrorIcon()
        {
            try
            {
                //make tray icon red if there are errors
                if (LogMan.ErrorCount == 0 && !showingtrayok)
                {
                    this.notifyIcon.Icon = AITool.Properties.Resources.Logo_old;
                    this.Icon = AITool.Properties.Resources.Logo_old;
                    this.Refresh();
                    showingtrayok = true;
                    showingtrayerr = false;
                }
                else if (LogMan.ErrorCount > 0 && !showingtrayerr)
                {
                    this.notifyIcon.Icon = AITool.Properties.Resources.Logo_Error_old;
                    this.Icon = AITool.Properties.Resources.Logo_Error_old;
                    this.Refresh();
                    showingtrayok = false;
                    showingtrayerr = true;
                }

            }
            catch { }
        }



        //Status bar text is only set when it changes: each change makes the status bar lay itself out and redraw
        private DateTime LastStatsUpdate = DateTime.MinValue;

        private static void SetStatusText(System.Windows.Forms.ToolStripItem item, string text)
        {
            if (item != null && item.Text != text)
                item.Text = text;
        }

        private void UpdateStats(string Message = "")
        {
            try
            {
                UpdateErrorIcon();


                if (!this.Visible || (this.WindowState == FormWindowState.Minimized) || this.IsStatsUpdating || IsClosing)
                    return;  //save a tree

                //at most once a second (it's called several times for every picture); a message is always shown
                if (string.IsNullOrEmpty(Message) && (DateTime.UtcNow - this.LastStatsUpdate).TotalMilliseconds < 1000)
                    return;
                this.LastStatsUpdate = DateTime.UtcNow;

                this.IsStatsUpdating = true;

                int alerts = 0;
                int irrelevantalerts = 0;
                int falsealerts = 0;
                int newskipped = 0;
                int skipped = 0;
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    alerts += cam.stats_alerts;
                    irrelevantalerts += cam.stats_irrelevant_alerts;
                    falsealerts += cam.stats_false_alerts;
                    skipped += cam.stats_skipped_images;
                    newskipped += cam.stats_skipped_images_session;
                }

                Global_GUI.InvokeIFRequired(this.toolStripStatusLabelHistoryItems.GetCurrentParent(), () =>
                {

                    double hpm = 0;
                    int items = 0;
                    int removed = 0;

                    if (HistoryDB != null)
                    {
                        items = HistoryDB.HistoryDic.Count;
                        removed = HistoryDB.DeletedCount;
                    }

                    if (HistoryDB != null && HistoryDB.AddedCount > 0)
                        hpm = HistoryDB.AddedCount / (DateTime.Now - HistoryDB.InitializeTime).TotalMinutes;

                    SetStatusText(this.toolStripStatusLabelHistoryItems, $"{items} history items ({hpm.ToString("###0")}/MIN) | {removed} removed |");
                    int TriggerActionQueueCount = 0;
                    if (TriggerActionQueue != null)
                        TriggerActionQueueCount = TriggerActionQueue.Count;

                    SetStatusText(this.toolStripStatusLabel1, $"| {alerts} Alerts | {irrelevantalerts} Irrelevant | {falsealerts} False | {skipped} Skipped ({newskipped} new) | {qcalc.Count} ImgProcessed ({qcalc.ItemsPerMinute().ToString("###0")}/MIN) | {ImageProcessQueue.Count} ImgQueued (Max={scalc.Max},Avg={Math.Round(scalc.Avg, 0)}) | {TriggerActionQueueCount} ActQueued (Min={TriggerActionQueue.ActionTimeCalc.Min.Round(0)}ms/Max={TriggerActionQueue.ActionTimeCalc.Max.Round(0)}ms)");

                    SetStatusText(this.toolStripStatusErrors, $"{LogMan.ErrorCount} Errors");

                    if (!string.IsNullOrEmpty(Message))
                    {
                        SetStatusText(this.toolStripStatusLabelInfo, Message);
                    }
                    else if (ImageProcessQueue.Count > 0 && this.toolStripProgressBar1.Value == 0)
                    {
                        SetStatusText(this.toolStripStatusLabelInfo, "Working...");
                    }
                    else if (this.toolStripProgressBar1.Value == 0)
                    {
                        SetStatusText(this.toolStripStatusLabelInfo, "Idle.");
                    }

                    //if (toolStripProgressBar1.Style == ProgressBarStyle.Marquee && toolStripStatusLabelInfo.Text == "Idle.")
                    //{
                    //    toolStripProgressBar1.Style = ProgressBarStyle.Continuous;
                    //}


                    if (LogMan.ErrorCount > 0)
                    {
                        this.toolStripStatusErrors.ForeColor = Color.Black;
                        this.toolStripStatusErrors.BackColor = Color.Red;
                    }
                    else
                    {
                        this.toolStripStatusErrors.ForeColor = this.toolStripStatusLabelHistoryItems.GetCurrentParent().ForeColor;
                        this.toolStripStatusErrors.BackColor = this.toolStripStatusLabelHistoryItems.GetCurrentParent().BackColor;
                    }

                    this.toolStripStatusErrors.GetCurrentParent().Refresh();

                });

                Global_GUI.InvokeIFRequired(this.lblQueue, () =>
                {
                    this.lblQueue.Text = $"Images in queue: {ImageProcessQueue.Count}, Max: {scalc.Max} ({qcalc.Max}ms), Average: {scalc.Avg.ToString("#####")} ({qcalc.Avg.ToString("#####")}ms queue wait time, Trigger Actions Min={TriggerActionQueue.ActionTimeCalc.Min.Round(0)}ms/Max={TriggerActionQueue.ActionTimeCalc.Max.Round(0)}ms/Avg={TriggerActionQueue.ActionTimeCalc.Avg.Round(0)}ms)";

                });
                Global_GUI.InvokeIFRequired(this.lbl_errors, () =>
                {
                    if (LogMan.ErrorCount > 0)
                        this.lbl_errors.Text = $"{LogMan.ErrorCount} error(s) occurred. Click to open Log."; //update error counter label
                    else
                        this.lbl_errors.Text = "";

                });



            }
            catch (Exception ex)
            {

                Log("Error: " + ex.Msg());
            }
            finally
            {
                this.IsStatsUpdating = false;
            }
        }
        //load stored entries in history CSV into history ListView
        //The window's thread needs its WindowsFormsSynchronizationContext: it's how code that awaits something gets back
        //to the window's thread afterwards. If it's lost, that code carries on on a background thread, which corrupted
        //the History list and crashed Save. This puts it back (checked every half second, and when it matters) and
        //logs that it happened, to help find what removes it.
        private System.Windows.Forms.Timer UIContextGuard = null;
        private int UIContextLostCount = 0;

        //The Cameras tab's stats line and the Overview tab's "Processing... / Idle" line change with every picture.
        //They sized themselves to their text, so every change made Windows lay out the whole tab again, which made
        //AITool pause for about half a second every picture on the Cameras tab. They keep a fixed size now (the
        //full width of their place), and long text ends in "...".
        private void FixChangingLabels()
        {
            try
            {
                foreach (System.Windows.Forms.Label l in new System.Windows.Forms.Label[] { this.lbl_camstats, this.label2 })
                {
                    if (l == null || !l.AutoSize)
                        continue;
                    int h = Math.Max(l.PreferredHeight, l.Height);
                    l.AutoSize = false;
                    l.AutoEllipsis = true;
                    l.Anchor = System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
                    l.Height = h;
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Fixing label sizes: {ex.Msg()}");
            }
        }

        //The Cameras and History lists make a column for every property of a camera (~100) or History row (~20). Every
        //cell of every column is drawn each time a list is redrawn (and sized on every visit to the Cameras tab), which
        //made AITool pause for about half a second at a time on the Cameras tab. So: if the list's saved columns were
        //put back (AITool saves them when it closes) and no more than 20 show, they're kept: that's the user's choice
        //(the list's right-click menu). Otherwise (nothing saved, the saved columns no longer match because an update
        //added properties, or nearly all of them show) only a sensible few are shown.
        private void SlimListColumns(BrightIdeasSoftware.FastObjectListView folv, string[] show)
        {
            try
            {
                bool restored = string.Equals(folv.Tag as string, "resizedcols", StringComparison.OrdinalIgnoreCase);   //set when saved columns were put back
                int visible = folv.AllColumns.Count(c => c.IsVisible);
                if (restored && visible <= 20)
                    return;   //keep the columns the user chose

                bool changed = false;
                foreach (BrightIdeasSoftware.OLVColumn c in folv.AllColumns)
                {
                    bool want = show.Any(n => string.Equals(c.AspectName, n, StringComparison.OrdinalIgnoreCase));
                    if (c.IsVisible != want)
                    {
                        c.IsVisible = want;
                        changed = true;
                    }
                }
                if (changed)
                {
                    folv.RebuildColumns();
                    Log($"Debug: The {folv.Name} list now shows only {string.Join(", ", show)} (right-click its header to choose more columns).");
                }
            }
            catch (Exception ex)
            {
                Log($"Debug: Slimming the {folv.Name} list's columns: {ex.Msg()}");
            }
        }

        private void StartUIContextGuard()
        {
            this.UIThreadId = Environment.CurrentManagedThreadId;   //for HistoryCameraFilter
            this.FixChangingLabels();
            this.EnsureUIContext("start");
            this.UIContextGuard = new System.Windows.Forms.Timer { Interval = 500 };
            this.UIContextGuard.Tick += (o, a) => this.EnsureUIContext("check");
            this.UIContextGuard.Start();
        }

        private void EnsureUIContext(string when)
        {
            try
            {
                if (this.InvokeRequired || IsClosing)
                    return;   //only on the window's own thread
                if (System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext)
                    return;
                string found = System.Threading.SynchronizationContext.Current?.GetType().FullName ?? "none";
                System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                this.UIContextLostCount++;
                if (this.UIContextLostCount <= 20)
                    Log($"Warn: The window's synchronization context was missing ({when}, {this.UIContextLostCount}x so far, found: {found}): put back. Last open window: {Form.ActiveForm?.Name ?? "none"}");
            }
            catch (Exception ex)
            {
                Log($"Error: Checking the window's synchronization context: {ex.Msg()}");
            }
        }

        //Runs a change to the window's controls on the window's own thread and waits for it to finish. The form is
        //used (not the list) because a list whose handle is being re-created can wrongly say it doesn't need Invoke.
        private void RunOnWindowThread(Action action, string what)
        {
            if (IsClosing || this.IsDisposed || !this.IsHandleCreated)
                return;
            void Run()
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log($"Error: {what}: {ex.Msg()}");
                }
            }
            if (this.InvokeRequired)
                this.Invoke((System.Windows.Forms.MethodInvoker)Run);
            else
                Run();
        }

        private async Task LoadHistoryAsync(bool FilterChanged, bool Follow)
        {

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.


            //if (IsLoading)  //when you set checkboxes during init, it may trigger the event to load the history
            //{
            //    //Log("---Exit (still loading)");
            //    return;
            //}

            //make sure only one thread updating at a time
            //await Semaphore_List_Updating.WaitAsync();

            if (this.IsHistoryListUpdating)
            {
                if (FilterChanged)
                    this.HistoryReloadPending = true;   //done when the current update finishes
                Log("Trace: ---Exit (already updating)");
                return;
            }

            Stopwatch semsw = Stopwatch.StartNew();

            this.IsHistoryListUpdating = true;
            this.LastListUpdate = DateTime.Now;

            Global_GUI.CursorWait cw = null;

            try
            {
                if (semsw.ElapsedMilliseconds >= AppSettings.Settings.loop_delay_ms)
                    Log($"debug: Waited {semsw.ElapsedMilliseconds}ms while waiting for other threads to finish.");

                //wait a bit for the list to be available
                Stopwatch sw = Stopwatch.StartNew();
                bool displayed = false;
                do
                {
                    if (HistoryDB != null && HistoryDB.HistoryDic != null && this.folv_history != null && this.DatabaseInitialized)
                        break;
                    else if (!displayed)
                    {

                        Log("debug: Waiting for database to finish initializing...");
                        displayed = true;
                    }
                    await Task.Delay(AppSettings.Settings.loop_delay_ms);

                } while (sw.ElapsedMilliseconds < 60000);

                if (displayed)
                    Log($"...debug: Waited {sw.ElapsedMilliseconds}ms for the database to finish initializing/cleaning.");

                //Dont update list unless we are on the tab and it is visible for performance reasons.
                if (FilterChanged || this.folv_history.Items.Count == 0 || (this.tabControl1.SelectedIndex == 2 && this.Visible && !(this.WindowState == FormWindowState.Minimized)))
                {


                    if (this.Visible && !(this.WindowState == FormWindowState.Minimized))
                        this.UpdateStats("Updating History List...");

                    if (FilterChanged)
                        cw = new Global_GUI.CursorWait();

                    if (await HistoryDB.HasUpdates() || FilterChanged)
                    {

                        //Every change to the list happens on the window's own thread, one step after another (Invoke
                        //on the form, and no await in the middle). Before, the update was an async lambda: it
                        //returned at its first await, so the History timer could change the list at the same time,
                        //and the rest of it could run on a background thread. That corrupted the list (AITool closed
                        //with "Operations that change non-concurrent collections must have exclusive access"), or
                        //left the list's selection events switched off, so clicking a row no longer showed its
                        //picture. An error in here is logged instead of closing AITool.
                        this.RunOnWindowThread(() =>
                        {
                            List<History> histlist = HistoryDB.GetAllValues();
                            //find the last item that is unfiltered:
                            History lasthist = null;
                            for (int i = histlist.Count - 1; i >= 0; i--)
                            {
                                if (this.checkListFilters(histlist[i]))
                                {
                                    lasthist = histlist[i];
                                    break;
                                }
                            }

                            Global_GUI.UpdateFOLV(this.folv_history, histlist, Follow || AppSettings.Settings.HistoryFollow, UseSelected: true, SelectObject: lasthist, FullRefresh: true);

                            //reset any that snuck in while waiting since we just did a full list update
                            HistoryDB.GetRecentlyAdded();
                            HistoryDB.GetRecentlyDeleted();

                            if (FilterChanged)
                            {

                                //(Only Masked and the Marked filters were missing here, so on their own they didn't filter)
                                if (this.comboBox_filter_camera.Text != "All Cameras" || this.cb_filter_animal.Checked || this.cb_filter_nosuccess.Checked || this.cb_filter_person.Checked || this.cb_filter_success.Checked || this.cb_filter_vehicle.Checked || this.cb_filter_skipped.Checked
                                    || this.cb_filter_masked.Checked || (this.cb_filter_hidemarked != null && this.cb_filter_hidemarked.Checked) || (this.cb_filter_onlymarked != null && this.cb_filter_onlymarked.Checked) || this.DayTimeFilterOn())
                                {
                                    //filter
                                    this.folv_history.ModelFilter = new BrightIdeasSoftware.ModelFilter((object x) =>
                                    {
                                        History hist = (History)x;
                                        return this.checkListFilters(hist);
                                    });
                                }
                                else
                                {
                                    this.folv_history.ModelFilter = null;
                                }
                            }

                            if (Follow && this.folv_history.SelectedObject == null && this.folv_history.GetItemCount() > 0)
                            {
                                if (this.folv_history.IsFiltering)
                                {
                                    //use the last filtered object as the selected object
                                    this.folv_history.SelectedObject = this.folv_history.FilteredObjects.Cast<object>().Last();
                                }
                                else if (!this.folv_history.IsFiltering)
                                {
                                    this.folv_history.SelectedObject = this.folv_history.Objects.Cast<object>().Last();
                                }

                                if (this.folv_history.SelectedObject != null)
                                    this.folv_history.EnsureModelVisible(this.folv_history.SelectedObject);
                            }
                        }, "Updating the History list");
                    }
                    else
                    {
                        //Log("debug: No history file updates.");
                    }

                    if (this.Visible && !(this.WindowState == FormWindowState.Minimized))
                        this.UpdateStats("Idle.");

                }
                else
                {
                    //Log("debug: Not updating history, window not visible or history tab not selected.");
                }

            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
            }
            finally
            {
                if (cw != null)
                    cw.Dispose();
                this.LastListUpdate = DateTime.Now;
                this.IsHistoryListUpdating = false;
                //a filter was changed while this update was running: apply it now
                if (this.HistoryReloadPending && !IsClosing)
                {
                    this.HistoryReloadPending = false;
                    _ = this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow);
                }
                //Semaphore_List_Updating.Release();
                //Log("---Exit");

            }

        }

        //---------------- History: Day and Time filter (toolbar button) ----------------
        //Shows only History rows from a day (today, yesterday, the last 7 days, or from one date to another) and/or
        //a time of day (e.g. 22:00 to 06:00, which crosses midnight). Kept in HistoryFilterDay / HistoryFilterTimeFrom / To.
        private ToolStripButton menuFilterDayTime = null;

        //A small calendar picture for the Day and Time button, drawn here (AITool has no calendar image of its own)
        private static System.Drawing.Bitmap CalendarIcon(System.Drawing.Size size)
        {
            int w = Math.Max(16, size.Width), h = Math.Max(16, size.Height);
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(w, h);
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                float m = w / 10f;
                System.Drawing.RectangleF page = new System.Drawing.RectangleF(m, m * 1.8f, w - 2 * m - 1, h - m * 2.6f);
                using (System.Drawing.SolidBrush white = new System.Drawing.SolidBrush(System.Drawing.Color.White))
                    g.FillRectangle(white, page);
                using (System.Drawing.SolidBrush red = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(220, 60, 50)))
                    g.FillRectangle(red, page.X, page.Y, page.Width, page.Height * 0.28f);
                using (System.Drawing.Pen edge = new System.Drawing.Pen(System.Drawing.Color.FromArgb(90, 90, 90), Math.Max(1f, w / 20f)))
                    g.DrawRectangle(edge, page.X, page.Y, page.Width, page.Height);
                //the two rings at the top
                using (System.Drawing.Pen ring = new System.Drawing.Pen(System.Drawing.Color.FromArgb(70, 70, 70), Math.Max(1.5f, w / 12f)))
                {
                    g.DrawLine(ring, page.X + page.Width * 0.28f, m * 0.6f, page.X + page.Width * 0.28f, page.Y + m);
                    g.DrawLine(ring, page.X + page.Width * 0.72f, m * 0.6f, page.X + page.Width * 0.72f, page.Y + m);
                }
                //the days: a 3 x 3 grid of small squares
                using (System.Drawing.SolidBrush day = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(120, 120, 120)))
                {
                    float top = page.Y + page.Height * 0.40f, cellW = page.Width / 4f, cellH = page.Height * 0.55f / 3f, d = Math.Max(1.5f, Math.Min(cellW, cellH) * 0.55f);
                    for (int r = 0; r < 3; r++)
                        for (int c = 0; c < 3; c++)
                            g.FillRectangle(day, page.X + cellW * (c + 0.75f) - d / 2, top + cellH * (r + 0.5f) - d / 2, d, d);
                }
            }
            return bmp;
        }

        private bool DayTimeFilterOn()
        {
            return AppSettings.Settings.HistoryFilterDay.IsNotEmpty() || this.TimeFilterOn();
        }

        private bool TimeFilterOn()
        {
            return AppSettings.Settings.HistoryFilterTimeFrom.IsNotEmpty() && AppSettings.Settings.HistoryFilterTimeTo.IsNotEmpty();
        }

        private static bool TryParseDayRange(string day, out DateTime from, out DateTime to)
        {
            from = DateTime.MinValue; to = DateTime.MinValue;
            string[] parts = (day ?? "").Split('|');
            return parts.Length == 2 &&
                DateTime.TryParseExact(parts[0], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out from) &&
                DateTime.TryParseExact(parts[1], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out to);
        }

        private static int MinuteOfDay(string hhmm)
        {
            return TimeSpan.TryParseExact(hhmm ?? "", @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out TimeSpan t) ? (int)t.TotalMinutes : -1;
        }

        private bool DayTimeFilterMatches(DateTime when)
        {
            string day = AppSettings.Settings.HistoryFilterDay;
            if (day.IsNotEmpty())
            {
                DateTime today = DateTime.Today;
                if (day == "Today" && when.Date != today)
                    return false;
                if (day == "Yesterday" && when.Date != today.AddDays(-1))
                    return false;
                if (day == "Last7" && when.Date < today.AddDays(-6))
                    return false;
                if (TryParseDayRange(day, out DateTime from, out DateTime to) && (when.Date < from.Date || when.Date > to.Date))
                    return false;
            }
            if (this.TimeFilterOn())
            {
                int f = MinuteOfDay(AppSettings.Settings.HistoryFilterTimeFrom);
                int t = MinuteOfDay(AppSettings.Settings.HistoryFilterTimeTo);
                int m = when.Hour * 60 + when.Minute;
                if (f >= 0 && t >= 0)
                {
                    bool inside = f <= t ? (m >= f && m <= t) : (m >= f || m <= t);   //f > t: overnight, e.g. 22:00 to 06:00
                    if (!inside)
                        return false;
                }
            }
            return true;
        }

        private string DayTimeFilterText()
        {
            List<string> parts = new List<string>();
            string day = AppSettings.Settings.HistoryFilterDay;
            if (day == "Today") parts.Add("Today");
            else if (day == "Yesterday") parts.Add("Yesterday");
            else if (day == "Last7") parts.Add("Last 7 days");
            else if (TryParseDayRange(day, out DateTime from, out DateTime to))
                parts.Add(from.Date == to.Date ? from.ToShortDateString() : $"{from.ToShortDateString()} to {to.ToShortDateString()}");
            if (this.TimeFilterOn())
                parts.Add($"{AppSettings.Settings.HistoryFilterTimeFrom} to {AppSettings.Settings.HistoryFilterTimeTo}");
            return string.Join(", ", parts);
        }

        private void UpdateDayTimeFilterMenu()
        {
            if (this.menuFilterDayTime == null)
                return;
            //Shown pressed in while it's filtering, with what it shows (e.g. "Day and Time: Today, 22:00 to 06:00")
            bool on = this.DayTimeFilterOn();
            this.menuFilterDayTime.Checked = on;
            this.menuFilterDayTime.Text = on ? $"Day and Time: {this.DayTimeFilterText()}" : "Day and Time";
            this.menuFilterDayTime.ToolTipText = on ? "History shows only " + this.DayTimeFilterText() + ". Click to change or clear." : "Show History from a day and/or time of day only";
        }

        private void ShowDayTimeFilter()
        {
            try
            {
                using System.Windows.Forms.Form f = new System.Windows.Forms.Form
                {
                    Text = "History: Day and Time",
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    ShowInTaskbar = false,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterParent,
                    AutoSize = true,
                    AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink,
                    Font = this.Font,
                    Padding = new System.Windows.Forms.Padding(12)
                };
                FlowLayoutPanel col = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
                FlowLayoutPanel Row(params System.Windows.Forms.Control[] c) { FlowLayoutPanel r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new System.Windows.Forms.Padding(0) }; r.Controls.AddRange(c); return r; }
                System.Windows.Forms.Label L(string text, bool bold = false) => new System.Windows.Forms.Label { Text = text, AutoSize = true, Margin = new System.Windows.Forms.Padding(3, bold ? 10 : 6, 3, 3), Font = bold ? new System.Drawing.Font(f.Font, System.Drawing.FontStyle.Bold) : f.Font };
                RadioButton R(string text) => new RadioButton { Text = text, AutoSize = true, Margin = new System.Windows.Forms.Padding(12, 3, 3, 3) };

                //Day
                RadioButton rAny = R("Any day"), rToday = R("Today"), rYesterday = R("Yesterday"), rLast7 = R("Last 7 days"), rRange = R("From");
                DateTimePicker dFrom = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 110 };
                DateTimePicker dTo = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 110 };
                string day = AppSettings.Settings.HistoryFilterDay;
                if (TryParseDayRange(day, out DateTime from, out DateTime to)) { rRange.Checked = true; dFrom.Value = from; dTo.Value = to; }
                else if (day == "Today") rToday.Checked = true;
                else if (day == "Yesterday") rYesterday.Checked = true;
                else if (day == "Last7") rLast7.Checked = true;
                else rAny.Checked = true;
                dFrom.ValueChanged += (o, a) => rRange.Checked = true;
                dTo.ValueChanged += (o, a) => rRange.Checked = true;
                col.Controls.Add(L("Day:", true));
                col.Controls.Add(rAny);
                col.Controls.Add(rToday);
                col.Controls.Add(rYesterday);
                col.Controls.Add(rLast7);
                col.Controls.Add(Row(rRange, dFrom, L("to"), dTo));
                col.Controls.Add(new System.Windows.Forms.Label { Text = "(For one day, set both to the same date.)", AutoSize = true, ForeColor = System.Drawing.Color.DimGray, Margin = new System.Windows.Forms.Padding(30, 0, 3, 3) });

                //Time of day
                CheckBox cbTime = new CheckBox { Text = "Only between", AutoSize = true, Margin = new System.Windows.Forms.Padding(12, 6, 3, 3) };
                DateTimePicker tFrom = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 70 };
                DateTimePicker tTo = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 70 };
                int mf = MinuteOfDay(AppSettings.Settings.HistoryFilterTimeFrom), mt = MinuteOfDay(AppSettings.Settings.HistoryFilterTimeTo);
                tFrom.Value = DateTime.Today.AddMinutes(mf >= 0 ? mf : 22 * 60);
                tTo.Value = DateTime.Today.AddMinutes(mt >= 0 ? mt : 6 * 60);
                cbTime.Checked = this.TimeFilterOn();
                tFrom.ValueChanged += (o, a) => cbTime.Checked = true;
                tTo.ValueChanged += (o, a) => cbTime.Checked = true;
                col.Controls.Add(L("Time of day:", true));
                col.Controls.Add(Row(cbTime, tFrom, L("and"), tTo));
                col.Controls.Add(new System.Windows.Forms.Label { Text = "(It can cross midnight, e.g. 22:00 and 06:00 for overnight.)", AutoSize = true, ForeColor = System.Drawing.Color.DimGray, Margin = new System.Windows.Forms.Padding(30, 0, 3, 3) });

                //Buttons
                System.Windows.Forms.Button ok = new System.Windows.Forms.Button { Text = "OK", Width = 80, Height = 28 };
                System.Windows.Forms.Button clear = new System.Windows.Forms.Button { Text = "Clear", Width = 80, Height = 28 };
                System.Windows.Forms.Button cancel = new System.Windows.Forms.Button { Text = "Cancel", Width = 80, Height = 28, DialogResult = DialogResult.Cancel };
                FlowLayoutPanel btns = Row(ok, clear, cancel);
                btns.Margin = new System.Windows.Forms.Padding(0, 14, 0, 0);
                col.Controls.Add(btns);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.Controls.Add(col);

                bool changed = false;
                ok.Click += (o, a) =>
                {
                    DateTime d1 = dFrom.Value.Date, d2 = dTo.Value.Date;
                    if (d2 < d1) { DateTime x = d1; d1 = d2; d2 = x; }
                    AppSettings.Settings.HistoryFilterDay = rToday.Checked ? "Today" : rYesterday.Checked ? "Yesterday" : rLast7.Checked ? "Last7"
                        : rRange.Checked ? $"{d1:yyyy-MM-dd}|{d2:yyyy-MM-dd}" : "";
                    AppSettings.Settings.HistoryFilterTimeFrom = cbTime.Checked ? tFrom.Value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
                    AppSettings.Settings.HistoryFilterTimeTo = cbTime.Checked ? tTo.Value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
                    changed = true;
                    f.Close();
                };
                clear.Click += (o, a) =>
                {
                    AppSettings.Settings.HistoryFilterDay = "";
                    AppSettings.Settings.HistoryFilterTimeFrom = "";
                    AppSettings.Settings.HistoryFilterTimeTo = "";
                    changed = true;
                    f.Close();
                };

                f.ShowDialog(this);

                if (changed)
                {
                    this.UpdateDayTimeFilterMenu();
                    Log($"History filter Day and Time: {(this.DayTimeFilterOn() ? this.DayTimeFilterText() : "off")}");
                    this.cb_filter_masked_Click(null, EventArgs.Empty);   //save the filters and reload History, as the other filters do
                }
            }
            catch (Exception ex)
            {
                Log($"Error: History Day and Time filter: {ex.Msg()}");
            }
        }

        //check if a filter applies on given string of history list entry 
        //The camera list's text, remembered for a quarter of a second. Reading a ComboBox's Text asks Windows each time,
        //and the History list runs checkListFilters for EVERY row whenever it adds rows or a filter changes: with
        //thousands of rows that took seconds and made AITool pause every few seconds.
        private string CameraFilterText = "All Cameras";
        private DateTime CameraFilterRead = DateTime.MinValue;
        private int UIThreadId = -1;

        private string HistoryCameraFilter()
        {
            if (this.UIThreadId == -1)
                return (this.comboBox_filter_camera.Text ?? "").Trim();   //(before the window has fully started: read it each time, as before)
            if (Environment.CurrentManagedThreadId == this.UIThreadId && (DateTime.UtcNow - this.CameraFilterRead).TotalMilliseconds > 250)
            {
                this.CameraFilterText = (this.comboBox_filter_camera.Text ?? "").Trim();
                this.CameraFilterRead = DateTime.UtcNow;
            }
            return this.CameraFilterText;
        }

        private bool checkListFilters(History hist)   //string cameraname, string success, string objects_and_confidence
        {

            bool ret = true;

            if (!hist.Success && this.cb_filter_success.Checked)
                ret = false;

            if (hist.Success && this.cb_filter_nosuccess.Checked)
                ret = false;

            if (!hist.WasSkipped && this.cb_filter_skipped.Checked)
                ret = false;

            if (!hist.WasMasked && this.cb_filter_masked.Checked)
                ret = false;

            if (!hist.IsPerson && this.cb_filter_person.Checked)
                ret = false;

            if (!hist.IsVehicle && this.cb_filter_vehicle.Checked)
                ret = false;

            if (ret && this.TypeFilters != null)
                foreach (TypeFilter tf in this.TypeFilters)
                    if (tf.Parent.Checked && !string.IsNullOrEmpty(tf.Get()) && !IsObjectType(hist, tf.Get()))
                        ret = false;

            if (!hist.IsAnimal && this.cb_filter_animal.Checked)
                ret = false;

            if (hist.MarkedFalse && this.cb_filter_hidemarked != null && this.cb_filter_hidemarked.Checked)
                ret = false;

            if (!hist.MarkedFalse && !hist.HasMarkedObjects && this.cb_filter_onlymarked != null && this.cb_filter_onlymarked.Checked)
                ret = false;

            if (ret && !this.DayTimeFilterMatches(hist.Date))
                ret = false;

            string camf = this.HistoryCameraFilter();
            bool CameraValid = string.Equals(camf, "All Cameras", StringComparison.OrdinalIgnoreCase) || string.Equals(hist.Camera.Trim(), camf, StringComparison.OrdinalIgnoreCase);

            if (!CameraValid)
                ret = false;

            return ret;


        }



        //EVENTS

        private void BeginProcessImage(string image_path)
        {

            string filename = Path.GetFileName(image_path);

            Global_GUI.InvokeIFRequired(this.label2, () => { string t = $"Processing {filename}..."; if (this.label2.Text != t) this.label2.Text = t; });

            this.UpdateStats();

        }

        private void EndProcessImage(string image_path)
        {

            string filename = Path.GetFileName(image_path);


            //output Running on Overview Tab
            Global_GUI.InvokeIFRequired(this.label2, () => { if (this.label2.Text != "Idle") this.label2.Text = "Idle"; });

            //only update charts if stats tab is open

            if (this.tabControl1.SelectedIndex == 1)
            {
                Global_GUI.InvokeIFRequired(this, () => { this.UpdatePieChart(); this.UpdateTimeline(); this.UpdateConfidenceChart(); });
            }

            //load updated cameara stats info in camera tab if a camera is selected
            Global_GUI.InvokeIFRequired(this, () =>
            {
                if (this.FOLV_Cameras.SelectedObjects != null && this.FOLV_Cameras.SelectedObjects.Count > 0)
                {


                    //load only stats from Camera.cs object
                    //all camera objects are stored in the list CameraList, so firstly the position (stored in the second column for each entry) is gathered
                    Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);

                    //load cameras stats
                    string stats = $"Alerts: {cam.stats_alerts.ToString()} | Irrelevant Alerts: {cam.stats_irrelevant_alerts.ToString()} | False Alerts: {cam.stats_false_alerts.ToString()}";
                    if (cam.maskManager.MaskingEnabled)
                    {
                        stats += $" | Mask History Count: {cam.maskManager.LastPositionsHistory.Count} | Current Dynamic Masks: {cam.maskManager.MaskedPositions.Count}";
                    }
                    if (this.lbl_camstats.Text != stats)
                        this.lbl_camstats.Text = stats;
                }

            });


            this.UpdateStats();

        }


        //event: load selected image to picturebox


        //event: show mask button clicked
        private void cb_showMask_CheckedChanged(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                this.showHideMask();
            }
        }

        //event: show objects button clicked
        private void cb_showObjects_MouseUp(object sender, MouseEventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                this.pictureBox1.Refresh();
            }

        }

        //event: show history list filters button clicked
        //private void cb_showFilters_CheckedChanged(object sender, EventArgs e)
        //{
        //    if (cb_showFilters.Checked)
        //    {
        //        cb_showFilters.Text = "˅ Filter";
        //        splitContainer1.Panel2Collapsed = false;
        //    }
        //    else
        //    {
        //        cb_showFilters.Text = "˄ Filter";
        //        splitContainer1.Panel2Collapsed = true;
        //    }

        //    ResizeListViews();

        //}

        //event: filter "only revelant alerts" checked or unchecked



        //----------------------------------------------------------------------------------------------------------
        //CAMERAS TAB
        //----------------------------------------------------------------------------------------------------------

        //BASIC METHODS

        // load cameras to camera list
        public void LoadCameras()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            try
            {
                //Global_GUI.InvokeIFRequired(this.FOLV_Cameras, () =>
                //{
                //start by getting last selected camera if any
                string oldnamecameras = "";
                if (this.FOLV_Cameras.SelectedObjects != null && this.FOLV_Cameras.SelectedObjects.Count > 0)
                    oldnamecameras = ((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name;

                //if nothing was selected, then select the last saved camera:
                if (string.IsNullOrEmpty(oldnamecameras))
                    oldnamecameras = Global.GetRegSetting("LastSelectedCamera", "");

                if (string.IsNullOrEmpty(oldnamecameras))
                    oldnamecameras = "default";

                string oldnamefilters = "";
                if (this.comboBox_filter_camera.Items.Count > 0)
                    oldnamefilters = this.comboBox_filter_camera.Text;

                string oldnamestats = "";
                if (this.comboBox1.Items.Count > 0)
                    oldnamestats = this.comboBox1.Text;

                this.comboBox1.Items.Clear();
                this.comboBox1.Items.Add("All Cameras");
                this.comboBox_filter_camera.Items.Clear();
                this.comboBox_filter_camera.Items.Add("All Cameras");

                int i = 0;
                int oldidxcameras = 0;
                int oldidxfilters = 0;
                int oldidxstats = 0;
                Camera selectedcam = null;
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    //item.Tag = file; //tag is not used anywhere I can see
                    //add camera to combobox on overview tab and to camera filter combobox in the History tab 
                    this.comboBox1.Items.Add($"   {cam.Name}");
                    this.comboBox_filter_camera.Items.Add($"   {cam.Name}");
                    if (string.Equals(oldnamecameras.Trim(), cam.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        oldidxcameras = i;
                        selectedcam = cam;
                    }
                    if (string.Equals(oldnamefilters.Trim(), cam.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        oldidxfilters = i + 1;
                    }
                    if (string.Equals(oldnamestats.Trim(), cam.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        oldidxstats = i + 1;
                    }
                    i++;

                }

                if (selectedcam == null && AppSettings.Settings.CameraList.Count > 0)
                    selectedcam = AppSettings.Settings.CameraList[0];

                Global_GUI.UpdateFOLV(FOLV_Cameras, AppSettings.Settings.CameraList, false, ColumnHeaderAutoResizeStyle.ColumnContent, true, true, selectedcam);
                try { if (selectedcam != null) this.FOLV_Cameras.FocusedObject = selectedcam; } catch { }   //so the arrow keys start from the selected camera

                if (this.comboBox_filter_camera.Items.Count > 0)
                    this.comboBox_filter_camera.SelectedIndex = oldidxfilters;

                if (this.comboBox1.Items.Count > 0)
                    this.comboBox1.SelectedIndex = oldidxstats;

                //});

            }
            catch (Exception ex)
            {
                Log("ERROR: LoadCameras() failed: " + ex.Msg());
                if (!Global.IsService)
                    MessageBox.Show("ERROR: LoadCameras() failed: " + ex.Msg());
            }

        }

        //load existing camera (settings file exists) into CameraList, into Stats dropdown and into History filter dropdown 
        //private string LoadCamera(string config_path)
        //{
        //    //check if camera with specified name or its prefix already exists. If yes, then abort.
        //    foreach (Camera c in AppSettings.Settings.CameraList)
        //    {
        //        if (c.name == Path.GetFileNameWithoutExtension(config_path))
        //        {
        //            return ($"ERROR: Camera name must be unique,{Path.GetFileNameWithoutExtension(config_path)} already exists.");
        //        }
        //        if (c.prefix == System.IO.File.ReadAllLines(config_path)[2].Split('"')[1])
        //        {
        //            return ($"ERROR: Every camera must have a unique prefix ('Input file begins with'), but the prefix of {Path.GetFileNameWithoutExtension(config_path)} equals the prefix of the existing camera {c.name} .");
        //        }
        //    }
        //    Camera cam = new Camera(); //create new camera object
        //    Log("read config");
        //    cam.ReadConfig(config_path); //read camera's config from file
        //    Log("add");
        //    AppSettings.Settings.CameraList.Add(cam); //add created camera object to CameraList

        //    //add camera to combobox on overview tab and to camera filter combobox in the History tab 
        //    comboBox1.Items.Add($"   {cam.name}");
        //    comboBox_filter_camera.Items.Add($"   {cam.name}");

        //    return ($"SUCCESS: {Path.GetFileNameWithoutExtension(config_path)} loaded.");
        //}

        //add camera
        private string AddCamera(Camera cam) //, int history_mins, int mask_create_counter, int mask_remove_counter, double percent_variance)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            //check if camera with specified name already exists. If yes, then abort.
            foreach (Camera c in AppSettings.Settings.CameraList)
            {
                if (string.Equals(c.Name.Trim(), cam.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show($"ERROR: Camera name must be unique,{cam.Name} already exists.");
                    return ($"ERROR: Camera name must be unique,{cam.Name} already exists.");
                }
            }

            //check if name is empty
            if (cam.Name == "")
            {
                MessageBox.Show($"ERROR: Camera name may not be empty.");
                return ($"ERROR: Camera name may not be empty.");
            }


            if (AITOOL.BlueIrisInfo.Result == BlueIrisResult.Valid)
            {
                //http://10.0.1.99:81/admin?trigger&camera=BACKFOSCAM&user=AITools&pw=haha&memo=[summary]
                cam.trigger_urls_as_string = "[BlueIrisURL]/admin?camera=[camera]&trigger&user=[Username]&pw=[Password]&flagalert=2&memo=[summary]&jpeg=[ImagePathEscaped]";
            }

            //I dont think this is used anywhere
            cam.triggering_objects = cam.triggering_objects_as_string.SplitStr(",").ToArray();   //triggering_objects_as_string.Split(','); //split the row of triggering objects between every ','

            //Split by cr/lf or other common delimiters
            cam.trigger_urls = cam.trigger_urls_as_string.SplitStr("\r\n|").ToArray();  //all trigger urls in an array
            cam.cancel_urls = cam.cancel_urls_as_string.SplitStr("\r\n|").ToArray();  //all trigger urls in an array

            cam.BICamName = cam.Name;

            cam.MaskFileName = $"{cam.Name}.bmp";

            AppSettings.Settings.CameraList.Add(cam); //add created camera object to CameraList

            this.LoadCameras();

            return ($"SUCCESS: {cam.Name} created.");
        }



        //remove camera
        private void RemoveCamera(System.Collections.IList objs)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            for (int i = 0; i < objs.Count; i++)
            {
                Log($"Removing camera {((Camera)objs[i]).Name}...");

                AppSettings.Settings.CameraList.Remove((Camera)objs[i]);

            }
            if (this.FOLV_Cameras.Items.Count > 0)
                this.FOLV_Cameras.SelectedIndex = 0;
            AppSettings.SaveAsync(true);
            this.LoadCameras();

        }

        //display camera settings for selected camera
        //---------------- Cameras tab: unsaved changes ----------------
        //Save only saves the camera that's shown, and picking another camera used to throw away unsaved changes
        //without a word. Now: when a camera is shown its boxes are noted; any change makes Save say "Save *" and
        //turns on "Undo changes"; and picking another camera, leaving the tab or closing AITool asks whether to save.
        private string CameraSnapshot = null;
        private string ShownCameraName = null;
        private bool CameraEditsLoading = false;
        private bool CameraSelectionBusy = false;
        private bool CameraEditTrackingStarted = false;
        private System.Windows.Forms.Button btnCameraUndo = null;

        private List<System.Windows.Forms.Control> CameraEditControls()
        {
            List<System.Windows.Forms.Control> ret = new List<System.Windows.Forms.Control>();
            void Walk(System.Windows.Forms.Control parent)
            {
                foreach (System.Windows.Forms.Control c in parent.Controls)
                {
                    if ((c is System.Windows.Forms.TextBox tb && !tb.ReadOnly) || c is System.Windows.Forms.ComboBox || c is System.Windows.Forms.CheckBox ||
                        c is System.Windows.Forms.NumericUpDown || c is System.Windows.Forms.RadioButton)
                        ret.Add(c);
                    if (c.HasChildren)
                        Walk(c);
                }
            }
            if (this.tableLayoutPanel7 != null)
                Walk(this.tableLayoutPanel7);
            return ret;
        }

        private string CameraSignature()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (System.Windows.Forms.Control c in this.CameraEditControls())
            {
                string v = c is System.Windows.Forms.CheckBox cb ? cb.Checked.ToString()
                         : c is System.Windows.Forms.RadioButton rb ? rb.Checked.ToString()
                         : c is System.Windows.Forms.NumericUpDown nud ? nud.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                         : c.Text;
                sb.Append(c.Name).Append('=').Append(v).Append('\u0001');
            }
            return sb.ToString();
        }

        private bool CameraIsDirty => !this.CameraEditsLoading && this.CameraSnapshot != null && this.ShownCameraName != null && this.CameraSignature() != this.CameraSnapshot;

        private void UpdateCameraSaveButton()
        {
            try
            {
                bool dirty = this.CameraIsDirty;
                string t = dirty ? "Save *" : "Save";
                if (this.btnCameraSave.Text != t)
                    this.btnCameraSave.Text = t;
                if (this.btnCameraUndo != null && this.btnCameraUndo.Enabled != dirty)
                    this.btnCameraUndo.Enabled = dirty;
            }
            catch { }
        }

        //Called (posted) after DisplayCameraSettings has filled the boxes: note them as the saved state
        private void AfterDisplayCamera()
        {
            try
            {
                this.CameraEditsLoading = false;
                this.ShownCameraName = this.FOLV_Cameras.SelectedObjects != null && this.FOLV_Cameras.SelectedObjects.Count > 0 ? ((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name : null;
                this.CameraSnapshot = this.ShownCameraName != null ? this.CameraSignature() : null;
                this.UpdateCameraSaveButton();
            }
            catch { }
        }

        private void StartCameraEditTracking()
        {
            if (this.CameraEditTrackingStarted || this.InvokeRequired)
                return;   //once, on the window's thread
            this.CameraEditTrackingStarted = true;
            try
            {
                //Arrow keys in the camera list: move the selection ourselves (the list's own key handling
                //could leave it on the same camera, because its focus mark wasn't on the selected camera)
                this.FOLV_Cameras.KeyDown += (o, a) =>
                {
                    try
                    {
                        if (a.Modifiers != System.Windows.Forms.Keys.None)
                            return;
                        int n = this.FOLV_Cameras.GetItemCount();
                        if (n == 0)
                            return;
                        int cur = this.FOLV_Cameras.SelectedIndex;
                        int to;
                        switch (a.KeyCode)
                        {
                            case System.Windows.Forms.Keys.Down: to = cur < 0 ? 0 : cur + 1; break;
                            case System.Windows.Forms.Keys.Up: to = cur < 0 ? 0 : cur - 1; break;
                            case System.Windows.Forms.Keys.Home: to = 0; break;
                            case System.Windows.Forms.Keys.End: to = n - 1; break;
                            case System.Windows.Forms.Keys.PageDown: to = cur + 10; break;
                            case System.Windows.Forms.Keys.PageUp: to = cur - 10; break;
                            default: return;
                        }
                        a.Handled = true;
                        a.SuppressKeyPress = true;
                        to = Math.Max(0, Math.Min(n - 1, to));
                        if (to == cur)
                            return;
                        this.FOLV_Cameras.SelectedIndex = to;
                        OLVListItem item = this.FOLV_Cameras.GetItem(to);
                        if (item != null)
                            item.Focused = true;
                        this.FOLV_Cameras.EnsureVisible(to);
                    }
                    catch (Exception ex) { Log($"Debug: Camera list arrow key: {ex.Msg()}"); }
                };

                foreach (System.Windows.Forms.Control c in this.CameraEditControls())
                {
                    if (c is System.Windows.Forms.CheckBox cb) cb.CheckedChanged += (o, a) => this.UpdateCameraSaveButton();
                    else if (c is System.Windows.Forms.RadioButton rb) rb.CheckedChanged += (o, a) => this.UpdateCameraSaveButton();
                    else if (c is System.Windows.Forms.NumericUpDown nud) nud.ValueChanged += (o, a) => this.UpdateCameraSaveButton();
                    else c.TextChanged += (o, a) => this.UpdateCameraSaveButton();
                    if (c is System.Windows.Forms.ComboBox cmb) cmb.SelectedIndexChanged += (o, a) => this.UpdateCameraSaveButton();
                }

                //"Undo changes" next to Save: Add | Delete | Save To | Pause | Undo changes | Save
                this.btnCameraUndo = new System.Windows.Forms.Button { Text = "Undo changes", Size = this.btnCameraSave.Size, AutoSize = true, Anchor = this.btnCameraSave.Anchor, Enabled = false, UseVisualStyleBackColor = true };
                this.btnCameraUndo.Click += (o, a) => this.DisplayCameraSettings();
                this.toolTip1.SetToolTip(this.btnCameraUndo, "Put this camera's boxes back to its saved settings");
                TableLayoutPanel row = this.tableLayoutPanel11;
                row.SuspendLayout();
                row.Controls.Remove(this.btnCameraSave);
                row.ColumnStyles.Clear();
                row.ColumnCount = 6;
                for (int i = 0; i < 6; i++)
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 6));
                row.Controls.Add(this.btnCameraUndo, 4, 0);
                row.Controls.Add(this.btnCameraSave, 5, 0);
                row.ResumeLayout(true);

                //leaving the Cameras tab with unsaved changes
                this.tabControl1.Deselecting += (o, a) =>
                {
                    if (a.TabPage == this.tabCameras && !this.ConfirmCameraChanges(true))
                        a.Cancel = true;
                };
            }
            catch (Exception ex)
            {
                Log($"Debug: Camera edit tracking: {ex.Msg()}");
            }
        }

        //Unsaved changes on the camera that's shown: ask whether to save them. Returns false if the user chose Cancel.
        private bool ConfirmCameraChanges(bool allowCancel)
        {
            try
            {
                if (!this.CameraIsDirty)
                    return true;
                DialogResult r = MessageBox.Show(this, $"You changed camera '{this.ShownCameraName}' but didn't save it.\r\n\r\nSave the changes?",
                    "Unsaved camera changes", allowCancel ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel)
                    return false;
                if (r == DialogResult.Yes)
                {
                    this.CameraSave(false);
                    this.BeginInvoke(new System.Windows.Forms.MethodInvoker(this.AfterDisplayCamera));
                }
                else
                {
                    Log($"Debug: Unsaved changes to camera '{this.ShownCameraName}' were discarded.");
                    this.CameraSnapshot = null;   //nothing to keep
                    this.UpdateCameraSaveButton();
                }
                return true;
            }
            catch (Exception ex)
            {
                Log($"Debug: Checking unsaved camera changes: {ex.Msg()}");
                return true;
            }
        }

        private void SelectCameraQuietly(string name)
        {
            Camera c = AppSettings.Settings.CameraList.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (c == null)
                return;
            this.CameraSelectionBusy = true;
            try { this.FOLV_Cameras.SelectedObject = c; this.FOLV_Cameras.FocusedObject = c; }
            finally { this.CameraSelectionBusy = false; }
        }

        private void DisplayCameraSettings()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            //the boxes are about to be filled: note them as saved once that's done (and start watching them)
            this.StartCameraEditTracking();
            this.CameraEditsLoading = true;
            if (this.IsHandleCreated)
                this.BeginInvoke(new System.Windows.Forms.MethodInvoker(this.AfterDisplayCamera));

            try
            {
                if (this.FOLV_Cameras.SelectedObjects != null && this.FOLV_Cameras.SelectedObjects.Count > 0)
                {
                    Camera cam = ((Camera)this.FOLV_Cameras.SelectedObjects[0]);

                    if (cam.last_image_file.IsNotEmpty() && File.Exists(cam.last_image_file))
                    {
                        using (var img = new Bitmap(cam.last_image_file))
                        {
                            this.pictureBoxCamera.Image = new Bitmap(img); //load mask as overlay
                        }
                    }
                    else
                    {
                        this.pictureBoxCamera.Image = null; //if file does not exist, empty mask overlay (from possible overlays of previous images)
                    }

                    UpdateActionsLabel(cam);

                    Lbl_PredictionTolerances.Text = $"Threshold: {cam.threshold_lower}-{cam.threshold_upper}, Size: {cam.PredSizeMinPercentOfImage.ToPercent()}-{cam.PredSizeMaxPercentOfImage.ToPercent()} ; Width: {cam.PredSizeMinWidth}-{cam.PredSizeMaxWidth}, Height: {cam.PredSizeMinHeight}-{cam.PredSizeMaxHeight}, PredictionMatch: {cam.MergePredictionsMinMatchPercent.ToPercent()}";

                    this.tableLayoutPanel6.Enabled = true;

                    this.tbName.Text = cam.Name; //load name textbox from name in list2
                    this.tbBiCamName.Text = cam.BICamName;
                    this.tbCustomMaskFile.Text = cam.MaskFileName;

                    //load cameras stats
                    string stats = $"Alerts: {cam.stats_alerts.ToString()} | Irrelevant Alerts: {cam.stats_irrelevant_alerts.ToString()} | False Alerts: {cam.stats_false_alerts.ToString()}";

                    if (cam.maskManager.MaskingEnabled)
                    {
                        stats += $" | Mask History Count: {cam.maskManager.LastPositionsHistory.Count} | Current Dynamic Masks: {cam.maskManager.MaskedPositions.Count}";
                    }
                    this.lbl_camstats.Text = stats;

                    //load if ai detection is active for the camera
                    if (cam.enabled == true)
                    {
                        this.cb_enabled.Checked = true;
                    }
                    else
                    {
                        this.cb_enabled.Checked = false;
                    }
                    this.tbPrefix.Text = cam.Prefix; //load 'input file begins with'
                    this.lbl_prefix.Text = this.tbPrefix.Text + ".××××××.jpg"; //prefix live preview

                    this.cmbcaminput.Text = cam.input_path;
                    this.cmbcaminput.Items.Clear();
                    foreach (string pth in AITOOL.BlueIrisInfo.ClipPaths)
                    {
                        this.cmbcaminput.Items.Add(pth);
                    }

                    this.cb_monitorCamInputfolder.Checked = cam.input_path_includesubfolders;

                    this.tb_camera_telegram_chatid.Text = cam.telegram_chatid;
                    //only shown when Telegram is set up
                    this.tb_camera_telegram_chatid.Visible = NotifyServices.TelegramInUse;
                    this.label21.Visible = this.tb_camera_telegram_chatid.Visible;

                    //load is masking enabled 
                    this.cb_masking_enabled.Checked = cam.maskManager.MaskingEnabled;


                    this.lbl_RelevantObjects.Text = cam.DefaultTriggeringObjects.ToString();
                    ////load triggering objects
                    ////first create arrays with all checkboxes stored in
                    //CheckBox[] cbarray = new CheckBox[] { this.cb_airplane, this.cb_bear, this.cb_bicycle, this.cb_bird, this.cb_boat, this.cb_bus, this.cb_car, this.cb_cat, this.cb_cow, this.cb_dog, this.cb_horse, this.cb_motorcycle, this.cb_person, this.cb_sheep, this.cb_truck };
                    ////create array with strings of the triggering_objects related to the checkboxes in the same order
                    //string[] cbstringarray = new string[] { "Airplane", "Bear", "Bicycle", "Bird", "Boat", "Bus", "Car", "Cat", "Cow", "Dog", "Horse", "Motorcycle", "Person", "Sheep", "Truck" };

                    ////clear all checkmarks
                    //foreach (CheckBox cb in cbarray)
                    //{
                    //    cb.Checked = false;
                    //}

                    ////check for every triggering_object string if it is active in the settings file. If yes, check according checkbox
                    //for (int j = 0; j < cbarray.Length; j++)
                    //{
                    //    if (cam.triggering_objects_as_string.IndexOf(cbstringarray[j], StringComparison.OrdinalIgnoreCase) >= 0)
                    //    {
                    //        cbarray[j].Checked = true;
                    //    }
                    //}

                    //this.tbAdditionalRelevantObjects.Text = cam.additional_triggering_objects_as_string;


                }

            }
            catch (Exception ex)
            {

                string err = $"Error: While displaying camera settings, got error: {ex.Msg()}";
                Log(err);
                MessageBox.Show(err);
            }
        }



        // SPECIAL METHODS

        //input file begins with live preview
        private void tbPrefix_TextChanged(object sender, EventArgs e)
        {
            this.lbl_prefix.Text = this.tbPrefix.Text + ".××××××.jpg";
        }



        //event: camera list another item selected


        //event: camera add button
        private void btnCameraAdd_Click(object sender, EventArgs e)
        {

            using (Frm_CameraAdd frm = new Frm_CameraAdd())
            {

                //add only cameras not already installed
                foreach (string camstr in AITOOL.BlueIrisInfo.Cameras)
                {
                    if (GetCamera(camstr, false) == null)
                        frm.checkedListBoxCameras.Items.Add(camstr, false);

                }

                if (frm.ShowDialog() == DialogResult.OK)
                {
                    int added = 0;
                    List<string> cams = frm.tb_Cameras.Text.SplitStr("\r\n|;,");
                    Camera DefCam = GetCamera("default", true);

                    foreach (var cs in cams)
                    {

                        string cn = cs;

                        //if (cn.StartsWith("ai", StringComparison.OrdinalIgnoreCase))
                        //{
                        //    cn = Name.Substring(2).TrimStart(@"_-".ToCharArray()).Trim();  //if using dupe cam that may start with AICAMNAME or AI_CAMNAME
                        //    string maskfile = AITOOL.GetMaskFile(cn);
                        //    string newfile = AITOOL.GetMaskFile(cs);
                        //    if (File.Exists(maskfile) && !File.Exists(newfile))
                        //        File.Move(maskfile, newfile);
                        //}

                        if (GetCamera(cn, false) == null)
                        {

                            Camera cam = null;   // new Camera(cn);

                            //Try to use the default camera settings when creating a new camera
                            if (!DefCam.IsNull())
                            {
                                cam = DefCam.CloneJson();
                                cam.Name = cn;
                                cam.BICamName = cn;
                                cam.Prefix = cn;
                                //a new camera's Telegram / Pushover / MQTT use its own Relevant Objects, whatever the
                                //Default camera has (it may have its own lists from before patch 47)
                                cam.TelegramSameObjects = true;
                                cam.PushoverSameObjects = true;
                                cam.MQTTSameObjects = true;
                                cam.UpdateCamera();
                            }
                            else
                            {
                                cam = new Camera(cn);
                            }

                            string camresult = this.AddCamera(cam);

                            Log(camresult);
                            if (camresult.StartsWith("success", StringComparison.OrdinalIgnoreCase))
                            {
                                added++;
                                Global.SaveRegSetting("LastSelectedCamera", cam.Name);
                            }

                        }
                        else
                        {
                            Log($"Error: Camera already existed {cs}.");
                        }

                    }

                    MessageBox.Show($"Added {added} out of {cams.Count}.  See log for details.");

                }
            }

            //using (var form = new InputForm("Camera Name:", "New Camera", cbitems: BlueIrisInfo.Cameras))
            //{
            //    var result = form.ShowDialog();
            //    if (result == DialogResult.OK)
            //    {
            //        Camera cam = new Camera(form.text);

            //        string camresult = this.AddCamera(cam);

            //        // Old way...
            //        //string name, string prefix, string trigger_urls_as_string, string triggering_objects_as_string, bool telegram_enabled, bool enabled, double cooldown_time, int threshold_lower, int threshold_upper,
            //        //                                 string _input_path, bool _input_path_includesubfolders,
            //        //                                 bool masking_enabled,
            //        //                                 bool trigger_cancels

            //        MessageBox.Show(camresult);
            //    }
            //}
        }

        //event: save camera settings button
        private void btnCameraSave_Click_1(object sender, EventArgs e)
        {

            this.CameraSave(false);
            this.BeginInvoke(new System.Windows.Forms.MethodInvoker(this.AfterDisplayCamera));   //saved: no unsaved changes now
        }

        private void CameraSave(bool SaveTo)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            try
            {
                if (this.FOLV_Cameras.SelectedObjects.Count > 0)
                {
                    //check if name is empty
                    if (String.IsNullOrWhiteSpace(this.tbName.Text))
                    {
                        this.DisplayCameraSettings(); //reset displayed settings
                        MessageBox.Show($"WARNING: Camera name may not be empty.", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    if (!string.Equals(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name.Trim(), this.tbName.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        //camera renamed, make sure name doesnt exist
                        Camera CamCheck = AITOOL.GetCamera(this.tbName.Text, false);
                        if (CamCheck != null)
                        {
                            //Its a dupe
                            MessageBox.Show($"WARNING: Camera name must be unique, but new camera name '{this.tbName.Text}' already exists.", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            this.DisplayCameraSettings(); //reset displayed settings
                            return;
                        }
                    }

                    Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name, false);

                    if (cam == null)
                    {
                        //should not happen, but...
                        MessageBox.Show($"WARNING: Camera not found???  '{((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name}'", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        this.DisplayCameraSettings(); //reset displayed settings
                        return;
                    }

                    if (cam.input_path.IsNotNull() && cam.Action_network_folder.IsNotNull() && cam.input_path.TrimEnd("\\".ToCharArray()).EqualsIgnoreCase(cam.Action_network_folder.TrimEnd("\\".ToCharArray())))
                    {
                        //You dont want to watch, then copy the same file back to the same folder
                        MessageBox.Show($"WARNING: Input path ({cam.input_path}) & 'Copy alert images to folder' path may not be the same for camera '{cam.Name}'", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        this.DisplayCameraSettings(); //reset displayed settings
                        return;
                    }

                    //1. GET SETTINGS INPUTTED
                    //all checkboxes in one array

                    //person,   bicycle,   car,   motorcycle,   airplane,
                    //bus,   train,   truck,   boat,   traffic light,   fire hydrant,   stop_sign,
                    //parking meter,   bench,   bird,   cat,   dog,   horse,   sheep,   cow,   elephant,
                    //bear,   zebra, giraffe,   backpack,   umbrella,   handbag,   tie,   suitcase,
                    //frisbee,   skis,   snowboard, sports ball,   kite,   baseball bat,   baseball glove,
                    //skateboard,   surfboard,   tennis racket, bottle,   wine glass,   cup,   fork,
                    //knife,   spoon,   bowl,   banana,   apple,   sandwich,   orange, broccoli,   carrot,
                    //hot dog,   pizza,   donot,   cake,   chair,   couch,   potted plant,   bed, dining table,
                    //toilet,   tv,   laptop,   mouse,   remote,   keyboard,   cell phone,   microwave,
                    //oven,   toaster,   sink,   refrigerator,   book,   clock,   vase,   scissors,   teddy bear,
                    //hair dryer, toothbrush.

                    //CheckBox[] cbarray = new CheckBox[] { this.cb_airplane, this.cb_bear, this.cb_bicycle, this.cb_bird, this.cb_boat, this.cb_bus, this.cb_car, this.cb_cat, this.cb_cow, this.cb_dog, this.cb_horse, this.cb_motorcycle, this.cb_person, this.cb_sheep, this.cb_truck };
                    ////create array with strings of the triggering_objects related to the checkboxes in the same order
                    //string[] cbstringarray = new string[] { "Airplane", "Bear", "Bicycle", "Bird", "Boat", "Bus", "Car", "Cat", "Cow", "Dog", "Horse", "Motorcycle", "Person", "Sheep", "Truck" };

                    ////go through all checkboxes and write all triggering_objects in one string
                    //cam.triggering_objects_as_string = "";
                    //for (int i = 0; i < cbarray.Length; i++)
                    //{
                    //    if (cbarray[i].Checked == true)
                    //    {
                    //        cam.triggering_objects_as_string += $"{cbstringarray[i].Trim()}, ";
                    //    }
                    //}


                    //cam.triggering_objects = cam.triggering_objects_as_string.Split(",").ToArray();   //triggering_objects_as_string.Split(','); //split the row of triggering objects between every ','

                    //cam.additional_triggering_objects_as_string = this.tbAdditionalRelevantObjects.Text.Trim();

                    cam.trigger_urls = cam.trigger_urls_as_string.SplitStr("\r\n|").ToArray();  //all trigger urls in an array
                    cam.cancel_urls = cam.cancel_urls_as_string.SplitStr("\r\n|").ToArray();

                    if (cam.Name != this.tbName.Text.Trim())
                    {
                        string Oldmaskfile = cam.GetMaskFile(false);
                        if (!string.IsNullOrEmpty(Oldmaskfile) && File.Exists(Oldmaskfile))
                        {
                            string ext = Path.GetExtension(Oldmaskfile);
                            string pth = Path.GetDirectoryName(Oldmaskfile);
                            string NewMaskFile = Path.Combine(pth, this.tbName.Text.Trim() + ext);
                            File.Move(Oldmaskfile, NewMaskFile);
                            cam.MaskFileName = NewMaskFile;
                        }
                        Log($"Renaming Camera '{cam.Name}' to '{this.tbName.Text}'");
                        cam.Name = this.tbName.Text.Trim();  //just in case we needed to rename it
                    }

                    cam.BICamName = this.tbBiCamName.Text.Trim();
                    cam.MaskFileName = this.tbCustomMaskFile.Text.Trim();

                    cam.Prefix = this.tbPrefix.Text.Trim();
                    cam.enabled = this.cb_enabled.Checked;
                    cam.maskManager.MaskingEnabled = this.cb_masking_enabled.Checked;
                    cam.input_path = this.cmbcaminput.Text.Trim();
                    cam.input_path_includesubfolders = this.cb_monitorCamInputfolder.Checked;

                    cam.telegram_chatid = this.tb_camera_telegram_chatid.Text.Trim();

                    int ccnt = 0;

                    if (SaveTo)
                    {
                        using (Frm_ApplyCameraTo frm = new Frm_ApplyCameraTo())
                        {
                            foreach (Camera ccam in AppSettings.Settings.CameraList)
                            {
                                if (ccam.Name != cam.Name)
                                    frm.checkedListBoxCameras.Items.Add(ccam.Name, false);
                            }

                            if (frm.ShowDialog() == DialogResult.OK)
                            {
                                for (int i = 0; i < frm.checkedListBoxCameras.Items.Count; i++)
                                {
                                    if (frm.checkedListBoxCameras.GetItemChecked(i))
                                    {
                                        Camera icam = AITOOL.GetCamera(frm.checkedListBoxCameras.Items[i].ToString(), false);
                                        if (icam != null)
                                        {
                                            ccnt++;

                                            Log($"Updating camera '{cam.Name}' with settings from '{icam.Name}'...");

                                            //icam.BICamName = cam.BICamName;


                                            if (frm.cb_apply_confidence_limits.Checked)
                                            {
                                                icam.threshold_lower = cam.threshold_lower;
                                                icam.threshold_upper = cam.threshold_upper;
                                                icam.MergePredictionsMinMatchPercent = cam.MergePredictionsMinMatchPercent;
                                                icam.PredSizeMinHeight = cam.PredSizeMinHeight;
                                                icam.PredSizeMinWidth = cam.PredSizeMinWidth;
                                                icam.PredSizeMaxHeight = cam.PredSizeMaxHeight;
                                                icam.PredSizeMaxWidth = cam.PredSizeMaxWidth;
                                                icam.PredSizeMaxPercentOfImage = cam.PredSizeMaxPercentOfImage;
                                                icam.PredSizeMinPercentOfImage = cam.PredSizeMinPercentOfImage;
                                            }
                                            if (frm.cb_apply_objects.Checked)
                                            {
                                                icam.triggering_objects_as_string = cam.triggering_objects_as_string;
                                                icam.additional_triggering_objects_as_string = cam.additional_triggering_objects_as_string;
                                                icam.triggering_objects = cam.triggering_objects_as_string.SplitStr(",").ToArray();   //triggering_objects_as_string.Split(','); //split the row of triggering objects between every ','

                                                icam.Action_pushover_triggering_objects = cam.Action_pushover_triggering_objects;
                                                icam.DefaultTriggeringObjects.ObjectList = cam.DefaultTriggeringObjects.CloneObjectList();
                                                icam.TelegramTriggeringObjects.ObjectList = cam.TelegramTriggeringObjects.CloneObjectList();
                                                icam.MQTTTriggeringObjects.ObjectList = cam.MQTTTriggeringObjects.CloneObjectList();
                                                icam.PushoverTriggeringObjects.ObjectList = cam.PushoverTriggeringObjects.CloneObjectList();
                                                icam.TelegramSameObjects = cam.TelegramSameObjects;
                                                icam.PushoverSameObjects = cam.PushoverSameObjects;
                                                icam.MQTTSameObjects = cam.MQTTSameObjects;
                                                icam.maskManager.MaskTriggeringObjects.ObjectList = cam.maskManager.MaskTriggeringObjects.CloneObjectList();

                                            }
                                            if (frm.cb_apply_actions.Checked)
                                            {
                                                icam.trigger_urls_as_string = cam.trigger_urls_as_string;
                                                icam.trigger_urls = cam.trigger_urls;
                                                icam.Action_TriggerURL_Enabled = cam.Action_TriggerURL_Enabled;
                                                icam.Action_CancelURL_Enabled = cam.Action_CancelURL_Enabled;
                                                icam.cancel_urls_as_string = cam.cancel_urls_as_string;
                                                icam.cancel_urls = cam.cancel_urls;
                                                icam.cooldown_time_seconds = cam.cooldown_time_seconds;

                                                icam.DetectionDisplayFormat = cam.DetectionDisplayFormat;


                                                icam.telegram_enabled = cam.telegram_enabled;
                                                icam.telegram_caption = cam.telegram_caption;
                                                icam.telegram_chatid = cam.telegram_chatid;
                                                icam.telegram_active_time_range = cam.telegram_active_time_range;

                                                icam.Action_image_copy_enabled = cam.Action_image_copy_enabled;
                                                icam.Action_network_folder = cam.Action_network_folder;
                                                icam.Action_network_folder_filename = cam.Action_network_folder_filename;
                                                icam.Action_RunProgram = cam.Action_RunProgram;
                                                icam.Action_RunProgramString = cam.Action_RunProgramString;
                                                icam.Action_RunProgramArgsString = cam.Action_RunProgramArgsString;
                                                icam.Action_PlaySounds = cam.Action_PlaySounds;
                                                icam.Action_Sounds = cam.Action_Sounds;

                                                icam.Action_mqtt_enabled = cam.Action_mqtt_enabled;
                                                icam.Action_mqtt_payload = cam.Action_mqtt_payload;
                                                icam.Action_mqtt_topic = cam.Action_mqtt_topic;
                                                icam.Action_mqtt_payload_cancel = cam.Action_mqtt_payload_cancel;
                                                icam.Action_mqtt_topic_cancel = cam.Action_mqtt_topic_cancel;

                                                icam.Action_image_merge_detections = cam.Action_image_merge_detections;
                                                icam.Action_image_merge_jpegquality = cam.Action_image_merge_jpegquality;

                                                icam.Action_pushover_enabled = cam.Action_pushover_enabled;
                                                icam.Action_pushover_title = cam.Action_pushover_title;
                                                icam.Action_pushover_message = cam.Action_pushover_message;
                                                icam.Action_pushover_device = cam.Action_pushover_device;
                                                icam.Action_pushover_Sound = cam.Action_pushover_Sound;
                                                icam.Action_pushover_Priority = cam.Action_pushover_Priority;
                                                icam.Action_pushover_retrycallback_url = cam.Action_pushover_retrycallback_url;
                                                icam.Action_pushover_SupplementaryUrl = cam.Action_pushover_SupplementaryUrl;
                                                icam.Action_pushover_expire_seconds = cam.Action_pushover_expire_seconds;
                                                icam.Action_pushover_retry_seconds = cam.Action_pushover_retry_seconds;

                                                icam.Action_pushover_active_time_range = cam.Action_pushover_active_time_range;

                                                icam.Action_queued = cam.Action_queued;
                                            }
                                            if (frm.cb_apply_mask_settings.Checked)
                                            {
                                                icam.maskManager.MaskingEnabled = cam.maskManager.MaskingEnabled;

                                                icam.maskManager.HistorySaveMins = cam.maskManager.HistorySaveMins;
                                                icam.maskManager.HistoryThresholdCount = cam.maskManager.HistoryThresholdCount;
                                                icam.maskManager.MaskRemoveThreshold = cam.maskManager.MaskRemoveThreshold;
                                                icam.maskManager.MaskRemoveMins = cam.maskManager.MaskRemoveMins;

                                                icam.maskManager.PercentMatch = cam.maskManager.PercentMatch;

                                                icam.maskManager.ScaleConfig.IsScaledObject = cam.maskManager.ScaleConfig.IsScaledObject;
                                                icam.maskManager.ScaleConfig.MediumObjectMatchPercent = cam.maskManager.ScaleConfig.MediumObjectMatchPercent;
                                                icam.maskManager.ScaleConfig.MediumObjectMaxPercent = cam.maskManager.ScaleConfig.MediumObjectMaxPercent;
                                                icam.maskManager.ScaleConfig.SmallObjectMatchPercent = cam.maskManager.ScaleConfig.SmallObjectMatchPercent;
                                                icam.maskManager.ScaleConfig.SmallObjectMaxPercent = cam.maskManager.ScaleConfig.SmallObjectMaxPercent;

                                            }

                                        }
                                    }

                                }

                            }
                        }
                    }
                    else
                    {
                        ccnt = 1;
                    }

                    this.LoadCameras();

                    AppSettings.SaveAsync(true);

                    UpdateWatchers(true);

                    string saved = $"{ccnt} Camera(s) saved.";
                    Log(saved);

                    MessageBox.Show(saved, "", MessageBoxButtons.OK, MessageBoxIcon.Information);


                    ////2. UPDATE SETTINGS
                    //// save new camera settings, display result in MessageBox
                    //string result = UpdateCamera(list2.SelectedItems[0].Text, tbName.Text, tbPrefix.Text, tbTriggerUrl.Text, triggering_objects_as_string, cb_telegram.Checked, cb_enabled.Checked, cooldown_time, threshold_lower, threshold_upper,
                    //                             cmbcaminput.Text, cb_monitorCamInputfolder.Checked,
                    //                             cb_masking_enabled.Checked,
                    //                             cb_TriggerCancels.Checked); //, history_mins, mask_create_counter, mask_remove_counter, percent_variance);



                    //1     2       3                             4                       5                 6        7              8                9
                    //name, prefix, triggering_objects_as_string, trigger_urls_as_string, telegram_enabled, enabled, cooldown_time, threshold_lower, threshold_upper,
                    //                                                               10           11  
                    //                                                               _input_path, _input_path_includesubfolders,
                    //                                                          12   masking_enabled,
                    //                                                          13   trigger_cancel



                }
                this.DisplayCameraSettings();

            }
            catch (Exception ex)
            {

                string err = $"Error: While saving camera, got error: {ex.Msg()}";
                Log(err);
                MessageBox.Show(err);
            }

        }
        //event: delete camera button
        private void btnCameraDel_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count > 0)
            {
                using (var form = new InputForm($"Delete camera {((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name} ?", "Delete Camera?", false))
                {
                    var result = form.ShowDialog();
                    if (result == DialogResult.OK)
                    {
                        //Log("about to del cam");
                        this.RemoveCamera(this.FOLV_Cameras.SelectedObjects);
                    }
                }
            }
        }

        //event: DELETE key pressed
        private void list2_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete)
            {
                if (this.FOLV_Cameras.SelectedObjects.Count > 0)
                {
                    using (var form = new InputForm($"Delete camera {((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name} ?", "Delete Camera?", false))
                    {
                        var result = form.ShowDialog();
                        if (result == DialogResult.OK)
                        {
                            this.RemoveCamera(this.FOLV_Cameras.SelectedObjects);
                        }
                    }
                }
            }
        }


        //----------------------------------------------------------------------------------------------------------
        //SETTING TAB
        //----------------------------------------------------------------------------------------------------------



        //settings save button
        private async void BtnSettingsSave_Click_1(object sender, EventArgs e)
        {
            this.EnsureUIContext("Save");
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            Global_GUI.InvokeIFRequired(this.BtnSettingsSave, () =>
            {
                BtnSettingsSave.Enabled = false;
                BtnSettingsSave.Text = "Saving...";
            });


            Application.DoEvents();

            Log($"Saving settings to {AppSettings.Settings.SettingsFileName}");
            //save inputted settings into App.settings
            AppSettings.Settings.input_path = this.cmbInput.Text.Trim();
            AppSettings.Settings.input_path_includesubfolders = this.cb_inputpathsubfolders.Checked;
            AppSettings.Settings.deepstack_urls_are_queued = this.cb_DeepStackURLsQueued.Checked;
            AppSettings.Settings.telegram_chatids = this.tb_telegram_chatid.Text.SplitStr("|;,", true, true);
            AppSettings.Settings.telegram_token = this.tb_telegram_token.Text.Trim();
            AppSettings.Settings.telegram_cooldown_seconds = GetNumberInt(this.tb_telegram_cooldown.Text.Trim());
            AppSettings.Settings.send_telegram_errors = this.cb_send_telegram_errors.Checked;
            AppSettings.Settings.send_pushover_errors = this.cb_send_pushover_errors.Checked;
            AppSettings.Settings.startwithwindows = this.cbStartWithWindows.Checked;
            AppSettings.Settings.MinimizeToTray = this.cbMinimizeToTray.Checked;
            this.EnsureAskBeforeCloseBox();
            if (!this.cbAskBeforeClose.Checked)
                AppSettings.Settings.close_instantly = 1;
            else if (AppSettings.Settings.close_instantly == 1)
                AppSettings.Settings.close_instantly = 0;

            AppSettings.Settings.DefaultUserName = this.tb_username.Text.Trim();
            AppSettings.Settings.DefaultPasswordEncrypted = this.tb_password.Text.Trim().Encrypt();

            AppSettings.Settings.BlueIrisServer = this.tb_BlueIrisServer.Text.Trim();

            AppSettings.Settings.pushover_APIKey = this.tb_Pushover_APIKey.Text.Trim();
            AppSettings.Settings.pushover_UserKey = this.tb_Pushover_UserKey.Text.Trim();
            AppSettings.Settings.pushover_cooldown_seconds = GetNumberInt(this.tb_Pushover_Cooldown.Text.Trim());
            this.SaveMqttRow();

            Global.Startup(AppSettings.Settings.startwithwindows);

            UpdateAIURLs();

            if (await AppSettings.SaveAsync(true))
            {
                Log("...Saved.");
            }
            else
            {
                Log("...Not saved.  No changes?");
            }
            //update variables
            //input_path = AppSettings.Settings.input_path;
            //deepstack_url = AppSettings.Settings.deepstack_url;
            //telegram_chatid = AppSettings.Settings.telegram_chatid;
            //telegram_chatids = telegram_chatid.Replace(" ", "").Split(','); //for multiple Telegram chats that receive alert images
            //telegram_token = AppSettings.Settings.telegram_token;
            //log_everything = AppSettings.Settings.log_everything;
            //send_errors = AppSettings.Settings.send_errors;

            Application.DoEvents();

            //update fswatcher to watch new input folder
            UpdateWatchers(true);

            //Update blue iris info
            Application.DoEvents();

            await AITOOL.BlueIrisInfo.RefreshBIInfoAsync(AppSettings.Settings.BlueIrisServer);

            AITOOL.UpdateLatLong();

            Application.DoEvents();

            await AITOOL.Telegram.TryStartTelegram();

            //(on the window's thread: after the awaits above this can be a background thread, and the Input
            //folder list can't be filled from there - AITool closed with "Interface not registered")
            this.RunOnWindowThread(() =>
            {
                this.cmbInput.Items.Clear();
                foreach (string pth in AITOOL.BlueIrisInfo.ClipPaths)
                    this.cmbInput.Items.Add(pth);

                this.LoadSettingsTab();

                if (AITOOL.BlueIrisInfo.Result != BlueIrisResult.Valid && AITOOL.BlueIrisInfo.Result != BlueIrisResult.NotInstalled)
                    MessageBox.Show(this, $"Error: Could not connect to BlueIris server: '{AITOOL.BlueIrisInfo.Result}'.  See log for more detail.", "Error", MessageBoxButtons.OK, icon: MessageBoxIcon.Error);
            }, "Reloading the Settings tab after saving");

            Global_GUI.InvokeIFRequired(this.BtnSettingsSave, () =>
            {
                BtnSettingsSave.Enabled = true;
                BtnSettingsSave.Text = "Save";
            });

            Application.DoEvents();


        }

        //input path select dialog button
        private void btn_input_path_Click(object sender, EventArgs e)
        {
            string picked = PickFolder("Select the input folder (where Blue Iris saves the pictures)", this.cmbInput.Text);
            if (picked != null)
                this.cmbInput.Text = picked;
        }

        //Folder picker. Windows Forms' own one (the same modern Windows "Select folder" window): the one used before
        //(WindowsAPICodePack) needs WPF (PresentationFramework), which the self-contained installer doesn't include,
        //so Select... failed with "Could not load file or assembly 'PresentationFramework'".
        private string PickFolder(string title, string start)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true })
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(start) && System.IO.Directory.Exists(start.Trim()))
                        dialog.SelectedPath = start.Trim();
                }
                catch { }
                return dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dialog.SelectedPath) ? dialog.SelectedPath : null;
            }
        }

        //open log button
        private void btn_open_log_Click(object sender, EventArgs e)
        {
            OpenLogFile();

        }

        //ask before closing AI Tool to prevent accidentally closing
        private async void Shell_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (IsClosing)
                return;

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            Log($"------Closing------- CloseReason: {e.CloseReason}");

            //unsaved changes on the Cameras tab (when closing for an update or import, only Yes / No: no Cancel)
            if (!Global.IsService && !ResetSettings && e.CloseReason != CloseReason.WindowsShutDown && !this.ConfirmCameraChanges(!CloseImmediately && !Restart))
            {
                e.Cancel = true;
                return;
            }


            //Closed by hand (the X, or Exit in the tray menu) while an AITool Windows service that starts with Windows
            //(Automatic) is stopped (e.g. stopped to open this window): ask whether to keep AITool running as the
            //service. A Manual or Disabled service isn't asked about: it's only run when you choose to.
            //This question also does the job of "Stop and close AI Tool?" (Cancel keeps the window open), so that
            //isn't asked as well.
            bool askedAboutService = false;
            if (!Global.IsService && !Restart && !ResetSettings && !CloseImmediately &&
                (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.ApplicationExitCall) &&
                WindowsService.GetState() == WindowsService.Stopped && WindowsService.StartsWithWindows)
            {
                askedAboutService = true;
                string which = $"the Windows service '{WindowsService.Name}'" + (WindowsService.IsOurs ? "" : $" (set up with {WindowsService.ProgramName})");
                DialogResult r = MessageBox.Show(this,
                    $"Keep AITool running in the background as {which}?\r\n\r\n" +
                    "Yes: Close this window and start the service\r\n(Windows will ask for permission)\r\n\r\n" +
                    "No: Close AITool completely\r\n(the service starts again when Windows next starts)\r\n\r\n" +
                    "Cancel: Don't close",
                    "Close AITool", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
                if (r == DialogResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
                WindowsService.StartOnExit = (r == DialogResult.Yes);
                Log(WindowsService.StartOnExit ? "Closing AITool: the Windows service will be started in its place." : "Closing AITool: the Windows service was left stopped.");
            }

            try
            {
                //(not as a service, e.g. when NSSM closes it to stop the service: nobody could answer, and it would wait
                //until NSSM forced it shut; and not when another program closes it: "TaskManagerClosing")
                if (!Global.IsService && !askedAboutService && !Restart && !ResetSettings && !CloseImmediately && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing && AppSettings.Settings.close_instantly <= 0) //if it's either enabled or not set  -1 = not set | 0 = ask for confirmation | 1 = don't ask
                {
                    using (var form = new InputForm($"Stop and close AI Tool?", "AI Tool", false))
                    {
                        var result = form.ShowDialog();
                        if (AppSettings.Settings.close_instantly == -1)
                        {
                            //if it's the first time, ask if the confirmation dialog should ever appear again
                            using (var form1 = new InputForm($"Confirm closing AI Tool every time?", "AI Tool", false, "NO", "YES"))
                            {
                                var result1 = form1.ShowDialog();
                                if (result1 == DialogResult.Cancel)
                                {
                                    AppSettings.Settings.close_instantly = 0;
                                }
                                else
                                {
                                    AppSettings.Settings.close_instantly = 1;
                                }
                            }
                        }

                        e.Cancel = (result == DialogResult.Cancel);
                    }
                }


                if (!e.Cancel)
                {
                    IsClosing = true;   //stop timers writing shutdown checkpoints while we close

                    if (!Restart)
                    {
                        try
                        { Global_GUI.SaveWindowState(this); }
                        catch (Exception ex)
                        { Log($"Error: Could not save window state during shutdown: {ex.Message}"); }
                    }

                    //save settings in any case, and WAIT for the save to finish.
                    //The settings file can be tens of MB; exiting mid-write truncates it.
                    PhoneServer.Stop();
                    SaveSettingsBeforeExit();

                    //if (AITOOL.DeepStackServerControl.IsInstalled && AITOOL.DeepStackServerControl.IsStarted && AppSettings.Settings.deepstack_autostart)
                    //    await AITOOL.DeepStackServerControl.StopAsync();

                    if (!AppSettings.AlreadyRunning)
                        Global.SaveRegSetting("LastShutdownState", "graceful shutdown");

                    MasterCTS.Cancel();

                    //wait a bit for the loops to cancel to avoid other threading errors on shutdown and to allow the logs to finish updating if we need to reset settings
                    Global.ResponsiveSleep(1000);

                    //Other settings > Import: the current settings were just saved; keep them as a backup and put
                    //the imported file in their place, so AITool starts again with it
                    if (!string.IsNullOrEmpty(this.ImportSettingsFile))
                    {
                        try
                        {
                            string cur = AppSettings.Settings.SettingsFileName;
                            string bak = cur + ".before-import-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                            System.IO.File.Copy(cur, bak, true);
                            System.IO.File.Copy(this.ImportSettingsFile, cur, true);
                            if (System.IO.File.Exists(cur + ".bak"))
                                System.IO.File.Copy(this.ImportSettingsFile, cur + ".bak", true);
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("The imported settings couldn't be put in place, so AITool keeps its current settings: " + ex.Message, "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }

                    if (Restart)
                    {
                        //as the Windows service, Windows starts it again (see WindowsService.cs)
                        if (Global.IsService)
                            WindowsService.RestartAfterExit = true;
                        else
                            Application.Restart();
                    }

                    if (ResetSettings)
                    {
                        //make a backup copy:
                        string cursettingsfolder = Path.GetDirectoryName(AppSettings.Settings.SettingsFileName);
                        string baksettingsfolder = cursettingsfolder + "_RESET_" + DateTime.Now.ToString("s").Replace(":", "_");
                        if (Global.DirectoryCopy(cursettingsfolder, baksettingsfolder, true, true))
                        {
                            MessageBox.Show($"Reset successful. Backup folder created.  Folder={baksettingsfolder}");
                            //delete the settings folder
                            try
                            { Directory.Delete(cursettingsfolder, true); }
                            catch { }
                            //restart so it creates all new settings
                            Global.DeleteRegSettings();
                            Application.Restart();
                        }
                        else
                        {
                            MessageBox.Show($"Error: Failed to fully copy to the backup folder.  NOT reset.  Folder={baksettingsfolder}", "Error", buttons: MessageBoxButtons.OK, icon: MessageBoxIcon.Error);
                        }
                    }

                }

            }
            catch (Exception ex)
            {
                Log($"Error: Exception during shutdown: {ex}");
            }



        }

        /// <summary>
        /// Saves settings at shutdown and waits (up to 2 minutes) for the save to complete,
        /// including any periodic save that was already running, while keeping the UI responsive.
        /// </summary>
        private void SaveSettingsBeforeExit()
        {
            try
            {
                Stopwatch sw = Stopwatch.StartNew();

                //let a save that is already running finish first, otherwise SaveAsync(true) just returns
                while (AppSettings.IsSaving && sw.Elapsed.TotalSeconds < 60)
                    Global.ResponsiveSleep(100);

                Task<bool> save = AppSettings.SaveAsync(true);

                while (!save.IsCompleted && sw.Elapsed.TotalSeconds < 120)
                    Global.ResponsiveSleep(100);

                if (!save.IsCompleted)
                    Log($"Error: Settings save did not finish within {sw.Elapsed.TotalSeconds:0}s during shutdown.");
                else if (save.IsFaulted)
                    Log($"Error: Settings save failed during shutdown: {save.Exception?.GetBaseException().Message}");
                else
                    Log($"Debug: Settings saved before exit in {sw.ElapsedMilliseconds}ms (result={save.Result})");
            }
            catch (Exception ex)
            {
                Log($"Error: Saving settings during shutdown: {ex.Message}");
            }
        }

        private async Task SaveDeepStackTabAsync()
        {

            Global_GUI.InvokeIFRequired(this, async () =>
            {

                if (DeepStackServerControl == null)
                    DeepStackServerControl = new DeepStack(AppSettings.Settings.deepstack_adminkey, AppSettings.Settings.deepstack_apikey, AppSettings.Settings.deepstack_mode, AppSettings.Settings.deepstack_sceneapienabled, AppSettings.Settings.deepstack_faceapienabled, AppSettings.Settings.deepstack_detectionapienabled, AppSettings.Settings.deepstack_port, AppSettings.Settings.deepstack_customModelPath, AppSettings.Settings.deepstack_stopbeforestart, AppSettings.Settings.deepstack_customModelName, AppSettings.Settings.deepstack_customModelPort, AppSettings.Settings.deepstack_customModelMode, AppSettings.Settings.deepstack_customModelApiEnabled);

                DeepStackServerControl.GetDeepStackRun();

                if (this.RB_Medium.Checked)
                    AppSettings.Settings.deepstack_mode = "Medium";
                if (this.RB_Low.Checked)
                    AppSettings.Settings.deepstack_mode = "Low";
                if (this.RB_High.Checked)
                    AppSettings.Settings.deepstack_mode = "High";

                AppSettings.Settings.deepstack_detectionapienabled = this.Chk_DetectionAPI.Checked;
                AppSettings.Settings.deepstack_faceapienabled = this.Chk_FaceAPI.Checked;
                AppSettings.Settings.deepstack_sceneapienabled = this.Chk_SceneAPI.Checked;
                AppSettings.Settings.deepstack_autostart = this.Chk_AutoStart.Checked;
                AppSettings.Settings.deepstack_autoadd = this.chk_AutoAdd.Checked;
                AppSettings.Settings.deepstack_debug = this.Chk_DSDebug.Checked;
                AppSettings.Settings.deepstack_highpriority = this.chk_HighPriority.Checked;
                //AppSettings.Settings.deepstack_adminkey = this.Txt_AdminKey.Text.Trim();
                //AppSettings.Settings.deepstack_apikey = this.Txt_APIKey.Text.Trim();
                AppSettings.Settings.deepstack_installfolder = this.Txt_DeepStackInstallFolder.Text.Trim();
                AppSettings.Settings.deepstack_port = this.Txt_Port.Text.Trim();
                AppSettings.Settings.deepstack_customModelPath = this.Txt_CustomModelPath.Text.Trim();
                AppSettings.Settings.deepstack_customModelName = this.Txt_CustomModelName.Text.Trim();
                AppSettings.Settings.deepstack_customModelPort = this.Txt_CustomModelPort.Text.Trim();
                AppSettings.Settings.deepstack_customModelMode = this.Txt_CustomModelMode.Text.Trim();
                AppSettings.Settings.deepstack_customModelApiEnabled = this.Chk_CustomModelAPI.Checked;

                AppSettings.Settings.deepstack_stopbeforestart = this.chk_stopbeforestart.Checked;

                AppSettings.Settings.deepstack_autorestart = this.Chk_AutoReStart.Checked;
                AppSettings.Settings.deepstack_autorestart_fail_count = GetNumberInt(this.txt_DeepstackRestartFailCount.Text);
                AppSettings.Settings.deepstack_autorestart_minutes_between_restart_attempts = this.txt_DeepstackNoMoreOftenThanMins.Text.ToDouble();

                if (AppSettings.Settings.deepstack_autorestart_fail_count >= AppSettings.Settings.MaxQueueItemRetries)
                {
                    MessageBox.Show($"Note: Deepstack restart fail count is '{AppSettings.Settings.deepstack_autorestart_fail_count}' but the maximum \r\nnumber of times a URL can fail before being disabled is '{AppSettings.Settings.MaxQueueItemRetries}'\r\nTo change, see 'MaxQueueItemRetries' in AITOOL.SETTINGS.JSON file.");
                }

                await AppSettings.SaveAsync(true);


                if (DeepStackServerControl.IsInstalled)
                {
                    if (DeepStackServerControl.IsStarted)
                    {


                        if (DeepStackServerControl.IsActivated)
                        {
                            this.Lbl_BlueStackRunning.Text = "*RUNNING*";
                            this.Lbl_BlueStackRunning.ForeColor = Color.Green;

                            this.Btn_Start.Enabled = false;
                            this.Btn_Stop.Enabled = true;
                        }
                        else
                        {
                            this.Lbl_BlueStackRunning.Text = "*NOT ACTIVATED, RUNNING*";

                            this.Btn_Start.Enabled = false;
                            this.Btn_Stop.Enabled = true;
                        }
                    }
                    else
                    {
                        if (DeepStackServerControl.Starting)
                        {
                            this.Lbl_BlueStackRunning.Text = "STARTING...";
                            this.Lbl_BlueStackRunning.ForeColor = Color.DodgerBlue;
                            this.Btn_Start.Enabled = false;
                            this.Btn_Stop.Enabled = true;

                        }
                        else if (DeepStackServerControl.Stopping)
                        {
                            this.Lbl_BlueStackRunning.Text = "STOPPING...";
                            this.Lbl_BlueStackRunning.ForeColor = Color.DodgerBlue;
                            this.Btn_Start.Enabled = false;
                            this.Btn_Stop.Enabled = false;

                        }
                        else
                        {
                            this.Lbl_BlueStackRunning.Text = "*NOT RUNNING*";
                            this.Lbl_BlueStackRunning.ForeColor = Color.Black;

                            this.Btn_Start.Enabled = true;
                            this.Btn_Stop.Enabled = false;

                        }
                    }
                }
                else
                {
                    this.Btn_Start.Enabled = false;
                    this.Btn_Stop.Enabled = false;
                    this.Lbl_BlueStackRunning.Text = "*NOT INSTALLED*";


                }

                DeepStackServerControl.Update(AppSettings.Settings.deepstack_adminkey, AppSettings.Settings.deepstack_apikey, AppSettings.Settings.deepstack_mode, AppSettings.Settings.deepstack_sceneapienabled, AppSettings.Settings.deepstack_faceapienabled, AppSettings.Settings.deepstack_detectionapienabled, AppSettings.Settings.deepstack_port, AppSettings.Settings.deepstack_customModelPath, AppSettings.Settings.deepstack_stopbeforestart, AppSettings.Settings.deepstack_customModelName, AppSettings.Settings.deepstack_customModelPort, AppSettings.Settings.deepstack_customModelMode, AppSettings.Settings.deepstack_customModelApiEnabled);


            });

        }

        private async Task LoadDeepStackTab()
        {

            try
            {

                Global_GUI.InvokeIFRequired(this, () =>
                {

                    if (DeepStackServerControl == null)
                        DeepStackServerControl = new DeepStack(AppSettings.Settings.deepstack_adminkey, AppSettings.Settings.deepstack_apikey, AppSettings.Settings.deepstack_mode, AppSettings.Settings.deepstack_sceneapienabled, AppSettings.Settings.deepstack_faceapienabled, AppSettings.Settings.deepstack_detectionapienabled, AppSettings.Settings.deepstack_port, AppSettings.Settings.deepstack_customModelPath, AppSettings.Settings.deepstack_stopbeforestart, AppSettings.Settings.deepstack_customModelName, AppSettings.Settings.deepstack_customModelPort, AppSettings.Settings.deepstack_customModelMode, AppSettings.Settings.deepstack_customModelApiEnabled);


                    //first update the port in the deepstack_url if found
                    //string prt = Global.GetWordBetween(AppSettings.Settings.deepstack_url, ":", " |/");
                    //if (!string.IsNullOrEmpty(prt) && (Convert.ToInt32(prt) > 0))
                    //{
                    //    DeepStackServerControl.Port = prt;
                    //}

                    //This will OVERRIDE the port if the deepstack processes found running already have a different port, mode, etc:
                    DeepStackServerControl.GetDeepStackRun();

                    if (string.Equals(DeepStackServerControl.Mode, "medium", StringComparison.OrdinalIgnoreCase))
                        this.RB_Medium.Checked = true;
                    if (string.Equals(DeepStackServerControl.Mode, "low", StringComparison.OrdinalIgnoreCase))
                        this.RB_Low.Checked = true;
                    if (string.Equals(DeepStackServerControl.Mode, "high", StringComparison.OrdinalIgnoreCase))
                        this.RB_High.Checked = true;

                    this.Chk_DetectionAPI.Checked = DeepStackServerControl.DetectionAPIEnabled;
                    this.Chk_FaceAPI.Checked = DeepStackServerControl.FaceAPIEnabled;
                    this.Chk_SceneAPI.Checked = DeepStackServerControl.SceneAPIEnabled;
                    this.Chk_CustomModelAPI.Checked = DeepStackServerControl.CustomModelEnabled;

                    Global_GUI.GroupboxEnableDisable(groupBoxCustomModel, Chk_CustomModelAPI);

                    //have seen a few cases nothing is checked but it is required
                    if (!this.Chk_DetectionAPI.Checked && !this.Chk_FaceAPI.Checked && !this.Chk_SceneAPI.Checked && !this.Chk_CustomModelAPI.Checked)
                    {
                        //If NOTHING else is enabled, force regular detection to be enabled
                        this.Chk_DetectionAPI.Checked = true;
                        DeepStackServerControl.DetectionAPIEnabled = true;
                    }

                    this.Chk_AutoStart.Checked = AppSettings.Settings.deepstack_autostart;
                    this.chk_AutoAdd.Checked = AppSettings.Settings.deepstack_autoadd;
                    this.Chk_DSDebug.Checked = AppSettings.Settings.deepstack_debug;
                    this.chk_HighPriority.Checked = AppSettings.Settings.deepstack_highpriority;
                    //this.Txt_AdminKey.Text = DeepStackServerControl.AdminKey;
                    //this.Txt_APIKey.Text = DeepStackServerControl.APIKey;
                    this.Txt_DeepStackInstallFolder.Text = DeepStackServerControl.DeepStackFolder;
                    this.Txt_Port.Text = DeepStackServerControl.Port;
                    this.Txt_CustomModelPath.Text = AppSettings.Settings.deepstack_customModelPath;
                    this.Txt_CustomModelName.Text = AppSettings.Settings.deepstack_customModelName;
                    this.Txt_CustomModelPort.Text = AppSettings.Settings.deepstack_customModelPort;
                    this.Txt_CustomModelMode.Text = AppSettings.Settings.deepstack_customModelMode;
                    this.chk_stopbeforestart.Checked = AppSettings.Settings.deepstack_stopbeforestart;

                    this.Chk_AutoReStart.Checked = AppSettings.Settings.deepstack_autorestart;
                    this.txt_DeepstackRestartFailCount.Text = AppSettings.Settings.deepstack_autorestart_fail_count.ToString();
                    this.txt_DeepstackNoMoreOftenThanMins.Text = AppSettings.Settings.deepstack_autorestart_minutes_between_restart_attempts.ToString();

                    if (!DeepStackServerControl.IsNewVersion)
                    {
                        this.Txt_CustomModelPath.Enabled = false;
                        this.Txt_CustomModelName.Enabled = false;
                        this.Txt_CustomModelPort.Enabled = false;
                    }

                    this.tb_DeepstackCommandLine.Text = DeepStackServerControl.CommandLine;
                    this.tb_DeepStackURLs.Text = DeepStackServerControl.URLS;

                    //if (prt != Txt_Port.Text)
                    //{
                    //    //server:port/maybe/more/path
                    //    string serv = Global.GetWordBetween(AppSettings.Settings.deepstack_url, "", ":");
                    //    if (!string.IsNullOrEmpty(serv))
                    //    {
                    //        tbDeepstackUrl.Text = serv + ":" + Txt_Port.Text;
                    //        //AppSettings.Settings.deepstack_url = serv + ":" + Txt_Port.Text;
                    //        //AppSettings.Settings.deepstack_url = tbDeepstackUrl.Text;
                    //        //AppSettings.Save();
                    //    }
                    //}

                    if (DeepStackServerControl.IsInstalled)
                    {
                        lbl_deepstackname.Text = DeepStackServerControl.DisplayName;
                        lbl_Deepstackversion.Text = DeepStackServerControl.DisplayVersion;
                        lbl_DeepstackType.Text = DeepStackServerControl.Type.ToString();

                        if (DeepStackServerControl.IsStarted && !DeepStackServerControl.HasError)
                        {
                            if (DeepStackServerControl.IsActivated && (DeepStackServerControl.VisionDetectionRunning || DeepStackServerControl.DetectionAPIEnabled || DeepStackServerControl.CustomModelEnabled || DeepStackServerControl.FaceAPIEnabled))
                            {

                                this.Lbl_BlueStackRunning.Text = "*RUNNING*";
                                this.Lbl_BlueStackRunning.ForeColor = Color.Green;

                                this.Btn_Start.Enabled = false;
                                this.Btn_Stop.Enabled = true;
                            }
                            else if (!DeepStackServerControl.IsActivated)
                            {
                                this.Lbl_BlueStackRunning.Text = "*NOT ACTIVATED, RUNNING*";

                                this.Btn_Start.Enabled = false;
                                this.Btn_Stop.Enabled = true;
                            }
                            else if (!DeepStackServerControl.VisionDetectionRunning || DeepStackServerControl.DetectionAPIEnabled)
                            {
                                this.Lbl_BlueStackRunning.Text = "*DETECTION API NOT RUNNING*";

                                this.Btn_Start.Enabled = false;
                                this.Btn_Stop.Enabled = true;
                            }

                        }
                        else if (DeepStackServerControl.HasError)
                        {
                            this.Lbl_BlueStackRunning.Text = "*ERROR*";
                            this.Lbl_BlueStackRunning.ForeColor = Color.Red;

                            this.Btn_Start.Enabled = true;
                            this.Btn_Stop.Enabled = true;
                        }
                        else
                        {
                            if (DeepStackServerControl.Starting)
                            {
                                this.Lbl_BlueStackRunning.Text = "STARTING...";
                                this.Lbl_BlueStackRunning.ForeColor = Color.DodgerBlue;
                                this.Btn_Start.Enabled = false;
                                this.Btn_Stop.Enabled = true;

                            }
                            else if (DeepStackServerControl.Stopping)
                            {
                                this.Lbl_BlueStackRunning.Text = "STOPPING...";
                                this.Lbl_BlueStackRunning.ForeColor = Color.DodgerBlue;
                                this.Btn_Start.Enabled = false;
                                this.Btn_Stop.Enabled = false;

                            }
                            else
                            {
                                this.Lbl_BlueStackRunning.Text = "*NOT RUNNING*";
                                this.Lbl_BlueStackRunning.ForeColor = Color.Black;

                                this.Btn_Start.Enabled = true;
                                this.Btn_Stop.Enabled = false;

                            }
                            //if (this.Chk_AutoStart.Checked && StartIfNeeded)
                            //{
                            //    if (await DeepStackServerControl.StartDeepstackAsync())
                            //    {
                            //        if (DeepStackServerControl.IsStarted && !DeepStackServerControl.HasError)
                            //        {
                            //            LabelUpdate = delegate { this.Lbl_BlueStackRunning.Text = "*RUNNING*"; };
                            //            this.Invoke(LabelUpdate);
                            //            this.Btn_Start.Enabled = false;
                            //            this.Btn_Stop.Enabled = true;
                            //        }
                            //        else if (DeepStackServerControl.HasError)
                            //        {
                            //            LabelUpdate = delegate { this.Lbl_BlueStackRunning.Text = "*ERROR*"; };
                            //            this.Invoke(LabelUpdate);

                            //            this.Btn_Start.Enabled = false;
                            //            this.Btn_Stop.Enabled = true;
                            //        }

                            //    }
                            //    else
                            //    {
                            //        LabelUpdate = delegate { this.Lbl_BlueStackRunning.Text = "*ERROR*"; };
                            //        this.Invoke(LabelUpdate);

                            //        this.Btn_Start.Enabled = false;
                            //        this.Btn_Stop.Enabled = true;
                            //    }
                            //}
                        }
                    }
                    else
                    {
                        this.Btn_Start.Enabled = false;
                        this.Btn_Stop.Enabled = false;
                        this.Lbl_BlueStackRunning.Text = "*NOT INSTALLED*";


                    }

                });


            }
            catch (Exception ex)
            {

                Log(ex.Msg());
            }
        }

        private async void Btn_Start_Click(object sender, EventArgs e)
        {
            Global_GUI.InvokeIFRequired(this, () =>
            {
                this.Lbl_BlueStackRunning.Text = "STARTING...";
                this.Btn_Start.Enabled = false;
                this.Btn_Stop.Enabled = false;

            });
            await this.SaveDeepStackTabAsync();
            await DeepStackServerControl.StartDeepstackAsync();
            //MessageBox.Show("Started");
            await this.LoadDeepStackTab();

        }

        private async void Btn_Save_Click(object sender, EventArgs e)
        {
            await this.SaveDeepStackTabAsync();
        }

        private async void Btn_Stop_Click(object sender, EventArgs e)
        {
            Global_GUI.InvokeIFRequired(this, () =>
            {
                this.Lbl_BlueStackRunning.Text = "STOPPING...";
                this.Btn_Start.Enabled = false;
                this.Btn_Stop.Enabled = false;

            });
            await this.SaveDeepStackTabAsync();
            await DeepStackServerControl.StopDeepstackAsync();
            //MessageBox.Show("Stopped");
            await this.LoadDeepStackTab();
        }


        private void btnViewLog_Click(object sender, EventArgs e)
        {
            OpenLogFile();
        }

        private void button1_Click(object sender, EventArgs e)
        {
            this.ShowErrors();
        }

        private void Chk_AutoScroll_CheckedChanged(object sender, EventArgs e)
        {
            AppSettings.Settings.Autoscroll_log = this.Chk_AutoScroll.Checked;
        }

        private void tableLayoutPanel7_Paint(object sender, PaintEventArgs e)
        {

        }

        private void button2_Click(object sender, EventArgs e)
        {
            string picked = PickFolder("Select this camera's input folder", this.cmbcaminput.Text);
            if (picked != null)
                this.cmbcaminput.Text = picked;
        }


        private void BtnDynamicMaskingSettings_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }

            using (Frm_DynamicMasking frm = new Frm_DynamicMasking())
            {
                Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
                frm.cam = cam;
                frm.Text = "Dynamic Masking Settings - " + cam.Name;

                //Merge ClassObject's code
                frm.num_history_mins.Value = cam.maskManager.HistorySaveMins;//load minutes to retain history objects that have yet to become masks
                frm.num_mask_create.Value = cam.maskManager.HistoryThresholdCount; // load mask create counter
                frm.num_mask_remove.Value = cam.maskManager.MaskRemoveMins; //load mask remove counter
                frm.num_percent_var.Value = (decimal)cam.maskManager.PercentMatch;
                frm.numMaskThreshold.Value = cam.maskManager.MaskRemoveThreshold;

                frm.num_max_unused.Value = cam.maskManager.MaxMaskUnusedDays;

                frm.cb_enabled.Checked = this.cb_masking_enabled.Checked;

                frm.lbl_objects.Text = cam.maskManager.MaskTriggeringObjects.ToString();

                if (frm.ShowDialog() == DialogResult.OK)
                {
                    ////get masking values from textboxes

                    cam.maskManager.HistorySaveMins = frm.num_history_mins.Text.ToInt();
                    cam.maskManager.HistoryThresholdCount = frm.num_mask_create.Text.ToInt();
                    cam.maskManager.MaskRemoveMins = frm.num_mask_remove.Text.ToInt();
                    cam.maskManager.MaskRemoveThreshold = frm.numMaskThreshold.Text.ToInt();
                    cam.maskManager.PercentMatch = frm.num_percent_var.Text.ToDouble();
                    cam.maskManager.MaxMaskUnusedDays = frm.num_max_unused.Text.ToInt();

                    this.cb_masking_enabled.Checked = frm.cb_enabled.Checked;
                    cam.maskManager.MaskingEnabled = this.cb_masking_enabled.Checked;
                    //cam.maskManager.Objects = frm.tb_objects.Text.Trim();

                    AppSettings.SaveAsync(true);
                }
            }
        }

        private void btnDetails_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }
            this.ShowMaskDetailsDialog(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
        }

        private void ShowMaskDetailsDialog(string cameraname)
        {
            using (Frm_DynamicMaskDetails frm = new Frm_DynamicMaskDetails())
            {

                Camera CurCam = GetCamera(cameraname);
                frm.cam = CurCam;

                frm.ShowDialog();

                this.cb_masking_enabled.Checked = CurCam.maskManager.MaskingEnabled;

            }

        }





        private void btnCustomMask_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }
            this.ShowEditImageMaskDialog(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
        }

        private void ShowEditImageMaskDialog(string cameraname)
        {
            using (Frm_CustomMasking frm = new Frm_CustomMasking())
            {
                Camera cam = AITOOL.GetCamera(cameraname);
                frm.Cam = cam;

                if (frm.ShowDialog() == DialogResult.OK)
                {
                    cam.mask_brush_size = frm.BrushSize;
                }
            }

        }

        //private void btnActions_Click(object sender, EventArgs e)
        //{
        //    using (Frm_LegacyActions frm = new Frm_LegacyActions())
        //    {


        //        Camera cam = AITOOL.GetCamera(list2.SelectedItems[0].Text);
        //        frm.cam = cam;

        //        frm.tbTriggerUrl.Text = string.Join("\r\n", Global.Split(cam.trigger_urls_as_string, "\r\n|;,"));
        //        frm.tbCancelUrl.Text = string.Join("\r\n", Global.Split(cam.cancel_urls_as_string, "\r\n|;,"));
        //        frm.tb_cooldown.Text = cam.cooldown_time.ToString(); //load cooldown time
        //        //load telegram image sending on/off option
        //        frm.cb_telegram.Checked = cam.telegram_enabled;

        //        frm.cb_copyAlertImages.Checked = cam.Action_image_copy_enabled;
        //        frm.tb_network_folder_filename.Text = cam.Action_network_folder_filename;
        //        frm.tb_network_folder.Text = cam.Action_network_folder;
        //        frm.cb_RunProgram.Checked = cam.Action_RunProgram;

        //        if (frm.ShowDialog() == DialogResult.OK)
        //        {
        //            cam.trigger_urls_as_string = string.Join(",", Global.Split(frm.tbTriggerUrl.Text.Trim(), "\r\n|;,"));
        //            cam.cancel_urls_as_string = string.Join(",", Global.Split(frm.tbCancelUrl.Text.Trim(), "\r\n|;,"));
        //            cam.cancel_urls = Global.Split(cam.cancel_urls_as_string, "\r\n|;,").ToArray();
        //            cam.cooldown_time = Convert.ToDouble(frm.tb_cooldown.Text.Trim());
        //            cam.telegram_enabled = frm.cb_telegram.Checked;
        //            cam.Action_image_copy_enabled = frm.cb_copyAlertImages.Checked;
        //            cam.Action_network_folder = frm.tb_network_folder.Text.Trim();
        //            cam.Action_network_folder_filename = frm.tb_network_folder_filename.Text;
        //            cam.Action_RunProgram = frm.cb_RunProgram.Checked;
        //            cam.Action_RunProgramString = frm.tb_RunExternalProgram.Text;

        //            AppSettings.Save();

        //        }
        //    }
        //}

        private void btnActions_Click_1(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }

            using (Frm_LegacyActions frm = new Frm_LegacyActions())
            {

                Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);

                frm.cam = cam;

                frm.tb_DetectionFormat.Text = cam.DetectionDisplayFormat;
                frm.lbl_DetectionFormat.Text = AITOOL.ReplaceParams(cam, null, null, frm.tb_DetectionFormat.Text, Global.IPType.Path);

                frm.tb_ConfidenceFormat.Text = AppSettings.Settings.DisplayPercentageFormat;
                frm.lbl_Confidence.Text = string.Format(frm.tb_ConfidenceFormat.Text, 99.123);


                if (cam.cancel_urls_as_string.IsEmpty())
                    cam.Action_CancelURL_Enabled = false;
                if (cam.trigger_urls_as_string.IsEmpty())
                    cam.Action_TriggerURL_Enabled = false;

                frm.cb_UrlTriggerEnabled.Checked = cam.Action_TriggerURL_Enabled;
                frm.cb_UrlCancelEnabled.Checked = cam.Action_CancelURL_Enabled;

                frm.tbTriggerUrl.Text = cam.trigger_urls_as_string.SplitStr("\r\n|").JoinStr("\r\n");
                frm.tbCancelUrl.Text = cam.cancel_urls_as_string.SplitStr("\r\n|").JoinStr("\r\n");

                frm.tb_ActionDelayMS.Text = AppSettings.Settings.ActionDelayMS.ToString();
                frm.tb_cooldown.Text = cam.cooldown_time_seconds.ToString(); //load cooldown time
                frm.tb_sound_cooldown.Text = cam.sound_cooldown_time_seconds.ToString(); //load cooldown time

                frm.tb_NetworkFolderCleanupDays.Text = cam.Action_network_folder_purge_older_than_days.ToString();

                //load telegram image sending on/off option
                frm.cb_telegram.Checked = cam.telegram_enabled;
                frm.tb_telegram_caption.Text = cam.telegram_caption;
                //frm.tb_telegram_triggering_objects.Text = cam.telegram_triggering_objects;

                frm.cb_telegram_active_time.Text = cam.telegram_active_time_range;

                frm.cb_copyAlertImages.Checked = cam.Action_image_copy_enabled;
                frm.tb_network_folder_filename.Text = cam.Action_network_folder_filename;
                frm.tb_network_folder.Text = cam.Action_network_folder;

                frm.cb_RunProgram.Checked = cam.Action_RunProgram;
                frm.tb_RunExternalProgram.Text = cam.Action_RunProgramString;
                frm.tb_RunExternalProgramArgs.Text = cam.Action_RunProgramArgsString;

                frm.cb_PlaySound.Checked = cam.Action_PlaySounds;
                frm.tb_Sounds.Text = cam.Action_Sounds;

                frm.cb_MQTT_enabled.Checked = cam.Action_mqtt_enabled;
                frm.tb_MQTT_Payload.Text = cam.Action_mqtt_payload;
                frm.tb_MQTT_Topic.Text = cam.Action_mqtt_topic;
                frm.tb_MQTT_Payload_cancel.Text = cam.Action_mqtt_payload_cancel;
                frm.tb_MQTT_Topic_Cancel.Text = cam.Action_mqtt_topic_cancel;
                frm.cb_MQTT_SendImage.Checked = cam.Action_mqtt_send_image;

                frm.cb_Pushover_Enabled.Checked = cam.Action_pushover_enabled;
                frm.tb_Pushover_Title.Text = cam.Action_pushover_title;
                frm.tb_Pushover_Message.Text = cam.Action_pushover_message;
                frm.tb_Pushover_Device.Text = cam.Action_pushover_device;
                //frm.tb_pushover_triggering_objects.Text = cam.Action_pushover_triggering_objects;
                frm.tb_Pushover_Priority.Text = cam.Action_pushover_Priority;
                frm.tb_Pushover_sound.Text = cam.Action_pushover_Sound;
                frm.cb_pushover_active_time.Text = cam.Action_pushover_active_time_range;

                frm.cb_queue_actions.Checked = cam.Action_queued;

                frm.cb_ActivateBlueIrisWindow.Checked = cam.Action_ActivateBlueIrisWindow;

                frm.cb_mergeannotations.Checked = cam.Action_image_merge_detections;

                frm.tb_jpeg_merge_quality.Text = cam.Action_image_merge_jpegquality.ToString();

                Global_GUI.GroupboxEnableDisable(frm.groupBoxPushover, frm.cb_Pushover_Enabled);
                Global_GUI.GroupboxEnableDisable(frm.groupBoxTelegram, frm.cb_telegram);
                Global_GUI.GroupboxEnableDisable(frm.groupBoxMQTT, frm.cb_MQTT_enabled);
                Global_GUI.GroupboxEnableDisable(frm.groupBoxUrlTrigger, frm.cb_UrlTriggerEnabled);
                Global_GUI.GroupboxEnableDisable(frm.groupBoxUrlCancel, frm.cb_UrlCancelEnabled);

                frm.tb_Sounds.Enabled = frm.cb_PlaySound.Checked;
                frm.tb_RunExternalProgram.Enabled = frm.cb_RunProgram.Checked;
                frm.tb_RunExternalProgramArgs.Enabled = frm.cb_RunProgram.Checked;
                frm.tb_network_folder.Enabled = frm.cb_copyAlertImages.Checked;
                frm.tb_network_folder_filename.Enabled = frm.cb_copyAlertImages.Checked;

                frm.tb_ActionCancelSecs.Text = AppSettings.Settings.ActionCancelSeconds.ToString();

                frm.cb_ShowOnlyRelevant.Checked = AppSettings.Settings.HistoryOnlyDisplayRelevantObjects;

                if (frm.cb_mergeannotations.Checked)
                    frm.tb_jpeg_merge_quality.Enabled = true;
                else
                    frm.tb_jpeg_merge_quality.Enabled = false;

                if (frm.ShowDialog() == DialogResult.OK)
                {
                    cam.DetectionDisplayFormat = frm.tb_DetectionFormat.Text.Trim();
                    AppSettings.Settings.DisplayPercentageFormat = frm.tb_ConfidenceFormat.Text.Trim();

                    //clean up the trigger lists by splitting and re-joining 
                    cam.trigger_urls_as_string = frm.tbTriggerUrl.Text.Trim().SplitStr("\r\n|").JoinStr("|");
                    cam.trigger_urls = cam.trigger_urls_as_string.SplitStr("\r\n|").ToArray();

                    cam.cancel_urls_as_string = frm.tbCancelUrl.Text.Trim().SplitStr("\r\n|").JoinStr("|");
                    cam.cancel_urls = cam.cancel_urls_as_string.SplitStr("\r\n|").ToArray();

                    cam.Action_TriggerURL_Enabled = frm.cb_UrlTriggerEnabled.Checked;
                    cam.Action_CancelURL_Enabled = frm.cb_UrlCancelEnabled.Checked;

                    if (cam.cancel_urls.Count() == 0)
                        cam.Action_CancelURL_Enabled = false;
                    if (cam.trigger_urls.Count() == 0)
                        cam.Action_TriggerURL_Enabled = false;

                    AppSettings.Settings.ActionDelayMS = GetNumberInt(frm.tb_ActionDelayMS.Text.Trim());
                    cam.cooldown_time_seconds = GetNumberInt(frm.tb_cooldown.Text.Trim());
                    cam.sound_cooldown_time_seconds = GetNumberInt(frm.tb_sound_cooldown.Text.Trim());
                    cam.telegram_enabled = frm.cb_telegram.Checked;
                    cam.telegram_caption = frm.tb_telegram_caption.Text.Trim();
                    //cam.telegram_triggering_objects = frm.tb_telegram_triggering_objects.Text.Trim();

                    cam.Action_network_folder_purge_older_than_days = GetNumberInt(frm.tb_NetworkFolderCleanupDays.Text.Trim());

                    cam.telegram_active_time_range = frm.cb_telegram_active_time.Text.Trim();

                    cam.Action_image_copy_enabled = frm.cb_copyAlertImages.Checked;
                    cam.Action_network_folder = frm.tb_network_folder.Text.Trim();
                    cam.Action_network_folder_filename = frm.tb_network_folder_filename.Text;

                    cam.Action_RunProgram = frm.cb_RunProgram.Checked;
                    cam.Action_RunProgramString = frm.tb_RunExternalProgram.Text.Trim();
                    cam.Action_RunProgramArgsString = frm.tb_RunExternalProgramArgs.Text.Trim();

                    cam.Action_PlaySounds = frm.cb_PlaySound.Checked;
                    cam.Action_Sounds = frm.tb_Sounds.Text.Trim();

                    cam.Action_mqtt_enabled = frm.cb_MQTT_enabled.Checked;
                    cam.Action_mqtt_payload = frm.tb_MQTT_Payload.Text.Trim();
                    cam.Action_mqtt_topic = frm.tb_MQTT_Topic.Text.Trim();
                    cam.Action_mqtt_payload_cancel = frm.tb_MQTT_Payload_cancel.Text.Trim();
                    cam.Action_mqtt_topic_cancel = frm.tb_MQTT_Topic_Cancel.Text.Trim();
                    cam.Action_mqtt_send_image = frm.cb_MQTT_SendImage.Checked;

                    cam.Action_pushover_enabled = frm.cb_Pushover_Enabled.Checked;
                    cam.Action_pushover_title = frm.tb_Pushover_Title.Text.Trim();
                    cam.Action_pushover_message = frm.tb_Pushover_Message.Text.Trim();
                    cam.Action_pushover_device = frm.tb_Pushover_Device.Text.Trim();
                    //cam.Action_pushover_triggering_objects = frm.tb_pushover_triggering_objects.Text.Trim();
                    cam.Action_pushover_Sound = frm.tb_Pushover_sound.Text.Trim();
                    cam.Action_pushover_Priority = frm.tb_Pushover_Priority.Text.Trim();
                    cam.Action_pushover_active_time_range = frm.cb_pushover_active_time.Text.Trim();

                    cam.Action_image_merge_detections = frm.cb_mergeannotations.Checked;

                    cam.Action_image_merge_jpegquality = Convert.ToInt64(frm.tb_jpeg_merge_quality.Text);

                    cam.Action_queued = frm.cb_queue_actions.Checked;
                    cam.Action_ActivateBlueIrisWindow = frm.cb_ActivateBlueIrisWindow.Checked;

                    AppSettings.Settings.ActionCancelSeconds = GetNumberInt(frm.tb_ActionCancelSecs.Text);
                    AppSettings.Settings.HistoryOnlyDisplayRelevantObjects = frm.cb_ShowOnlyRelevant.Checked;


                    cam.UpdateCamera();

                    UpdateActionsLabel(cam);

                    AppSettings.SaveAsync(true);

                }
            }
        }

        private void UpdateActionsLabel(Camera cam)
        {
            Lbl_Actions.Text = "";
            if (cam.Action_TriggerURL_Enabled)
                Lbl_Actions.Text += "TriggerURL";
            if (cam.Action_CancelURL_Enabled)
                Lbl_Actions.Text += ", CancelURL";
            if (cam.telegram_enabled)
                Lbl_Actions.Text += ", Telegram";
            if (cam.Action_pushover_enabled)
                Lbl_Actions.Text += ", Pushover";
            if (cam.Action_mqtt_enabled)
                Lbl_Actions.Text += ", MQTT";
            if (cam.Action_RunProgram)
                Lbl_Actions.Text += ", Run";
            if (cam.Action_PlaySounds)
                Lbl_Actions.Text += ", Sound";
            if (cam.Action_image_copy_enabled)
                Lbl_Actions.Text += ", Copy";

            if (Lbl_Actions.Text.IsEmpty())
                Lbl_Actions.Text = "No Actions enabled.";
            else
                Lbl_Actions.Text = Lbl_Actions.Text.Trim(", ".ToCharArray());

        }

        private void tbDeepstackUrl_TextChanged(object sender, EventArgs e)
        {

        }

        private void tabLog_Click(object sender, EventArgs e)
        {

        }

        private void folv_history_SelectionChanged(object sender, EventArgs e)
        {

            if (IsClosing)
                return;

            string filename = "";

            try
            {
                if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
                {
                    History hist = (History)this.folv_history.SelectedObjects[0];

                    if (hist == null)
                        return;

                    filename = hist.Filename;

                    if (!filename.IsEmpty() && filename.Contains("\\") && File.Exists(filename))
                    {
                        this.lbl_objects.Text = $"Loading Image {filename}...";

                        using ClsImageQueueItem imgq = new ClsImageQueueItem(filename, 0);
                        if (imgq.IsValid())
                        {
                            this.pictureBox1.BackgroundImage = imgq.ToImage(); //load actual image as background, so that an overlay can be added as the image
                        }
                        this.showHideMask();
                        this.lbl_objects.Text = hist.Detections;
                    }
                    else
                    {
                        Log("Removing missing file from database: " + filename);
                        HistoryDB.DeleteHistoryQueue(filename);
                        this.lbl_objects.Text = "Image not found";
                        this.pictureBox1.BackgroundImage = null;
                        this.pictureBox1.Image = null;   //also clear the mask overlay of the previous image
                    }

                    if (!string.IsNullOrEmpty(hist.PredictionsJSON))
                    {
                        this.toolStripButtonDetails.Enabled = true;
                    }
                    else
                    {
                        this.toolStripButtonDetails.Enabled = false;
                    }

                    this.toolStripButtonEditImageMask.Enabled = true;
                    this.toolStripButtonMaskDetails.Enabled = true;
                    this.toolStripButtonEditURL.Enabled = true;

                }
                else
                {
                    this.lbl_objects.Text = "No selection";
                    this.pictureBox1.BackgroundImage = null;
                    this.pictureBox1.Image = null;   //also clear the mask overlay, or the previous camera's mask stays on screen
                    this.toolStripButtonDetails.Enabled = false;
                    this.toolStripButtonEditImageMask.Enabled = false;
                    this.toolStripButtonMaskDetails.Enabled = false;
                    this.toolStripButtonEditURL.Enabled = false;
                }

            }
            catch (Exception ex)
            {
                Log($"Error: {ex.Msg()} - Hist.Filename={filename}");

            }



        }

        private void folv_history_FormatRow(object sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            this.FormatHistoryRow(sender, e);
        }

        private void FormatHistoryRow(object Sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            try
            {
                History hist = (History)e.Model;

                // If SPI IsNot Nothing Then
                if (hist.MarkedFalse)
                {
                    //marked by the user as wrongly relevant
                    e.Item.ForeColor = Color.DarkOrange;
                    e.Item.Font = new Font(e.Item.Font, FontStyle.Strikeout);
                }
                else if (hist.HasMarkedObjects)
                {
                    //some objects marked as wrongly relevant, the rest is a real alert
                    e.Item.ForeColor = Color.DarkOrange;
                    e.Item.Font = new Font(e.Item.Font, FontStyle.Italic);
                }
                else if (hist.Success && !hist.HasError)
                    e.Item.ForeColor = Color.Green;
                else if (hist.HasError)
                {
                    e.Item.ForeColor = Color.Black;
                    e.Item.BackColor = Color.Red;
                }
                else if (hist.WasSkipped)
                    e.Item.ForeColor = Color.Red;
                else if (hist.WasMasked)
                {
                    e.Item.ForeColor = Color.Black;
                    e.Item.BackColor = Color.LightGray;
                }
                else if (!hist.Success && hist.Detections.IndexOf("false alert", StringComparison.OrdinalIgnoreCase) >= 0)
                    e.Item.ForeColor = Color.Gray;
                else
                    e.Item.ForeColor = Color.Black;
            }


            catch (Exception)
            {
            }
            // Log("Error: " & ex.Msg())
            finally
            {
            }
        }

        private void FormatCameraRow(object Sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            try
            {
                Camera cam = (Camera)e.Model;


                if (!cam.enabled)
                    e.Item.ForeColor = Color.Gray;
                else if (cam.Name.Equals("default", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(cam.Prefix))
                    e.Item.ForeColor = Color.Brown;
                else
                    e.Item.ForeColor = Color.Black;
            }


            catch (Exception)
            {
            }
            // Log("Error: " & ex.Msg())
            finally
            {
            }
        }
        private void btn_resetstats_Click(object sender, EventArgs e)
        {

            if (string.Equals(this.comboBox1.Text.Trim(), "All Cameras", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    cam.stats_alerts = 0;
                    cam.stats_irrelevant_alerts = 0;
                    cam.stats_false_alerts = 0;
                    cam.stats_skipped_images = 0;
                    cam.stats_skipped_images_session = 0;
                    cam.StatsResetTime = DateTime.Now;   //graphs start again from now
                }
            }
            else
            {

                Camera cam = AITOOL.GetCamera(this.comboBox1.Text);  //int i = AppSettings.Settings.CameraList.FindIndex(x => x.name.ToLower().Trim() == comboBox1.Text.ToLower().Trim());
                if (cam != null)
                {
                    cam.stats_alerts = 0;
                    cam.stats_irrelevant_alerts = 0;
                    cam.stats_false_alerts = 0;
                    cam.stats_skipped_images = 0;
                    cam.stats_skipped_images_session = 0;
                    cam.StatsResetTime = DateTime.Now;   //graphs start again from now
                }
            }

            fcalc.Clear();
            icalc.Clear();
            lcalc.Clear();
            qcalc.Clear();
            scalc.Clear();
            tcalc.Clear();

            LogMan.ErrorCount = 0;

            AppSettings.SaveAsync(true);

            this.UpdatePieChart(); _ = this.RefreshStatsChartsAsync(true);

            this.UpdateStats();
        }

        private async void cb_filter_skipped_CheckedChanged(object sender, EventArgs e)
        {
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private bool ShowingLimitRepairs = false;

        //Shows, in one window, any Min/Max limits that were the wrong way round and have been repaired (usually at startup)
        private void ShowLimitRepairs()
        {
            if (ShowingLimitRepairs || ClsRelevantObject.LimitRepairs.IsEmpty)
                return;
            ShowingLimitRepairs = true;   //the timer keeps ticking while the window is open
            try
            {
                List<string> lines = new List<string>();
                while (ClsRelevantObject.LimitRepairs.TryDequeue(out string line))
                    lines.Add("- " + line);

                if (Global.IsService)
                {
                    //running as the Windows service: nobody to show it to, so it goes in the Log
                    foreach (string line in lines)
                        Log("Limit repaired (Max was lower than Min): " + line.TrimStart('-', ' '));
                    return;
                }

                MessageBox.Show(this, "These limits had a Max lower than their Min, so the object could never trigger. They have been repaired - please check they're what you want:\r\n\r\n"
                    + string.Join("\r\n", lines.Take(30))
                    + (lines.Count > 30 ? $"\r\n... and {lines.Count - 30} more (see the Log tab: search for 'was lower than Min')." : ""),
                    "Limits repaired", MessageBoxButtons.OK, MessageBoxIcon.Information);

                AppSettings.SaveAsync(true);   //keep the repaired values
            }
            catch (Exception ex)
            {
                Log($"Error: {ex.Msg()}");
            }
            finally
            {
                ShowingLimitRepairs = false;
            }
        }

        //(patch 46) objects the AI servers can find are added to cameras' lists once, after AITool has started
        private bool FindableObjectsChecked = false;

        private async void HistoryUpdateListTimer_Tick(object sender, EventArgs e)
        {
            if (IsClosing)
                return;

            this.ShowLimitRepairs();

            //...and again when a server returns an object it wasn't known to find (e.g. from a custom model on the server)
            if (!this.FindableObjectsChecked || ServerLabels.NewObjectsSeen)
            {
                bool learned = ServerLabels.NewObjectsSeen;
                this.FindableObjectsChecked = true;
                ServerLabels.NewObjectsSeen = false;
                if (ServerLabels.AddFindableObjects() == 0 && learned)
                    AppSettings.SaveAsync();   //keep what was learned even if nothing needed adding
            }

            if (!AppSettings.AlreadyRunning)
                Global.SaveRegSetting("LastShutdownState", $"checkpoint: HistoryUpdateTimer: {DateTime.Now}");

            await this.UpdateHistoryAddedRemoved();

            this.UpdateStats();
        }

        private void folv_history_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void toolStripStatusErrors_Click(object sender, EventArgs e)
        {
            this.ShowErrors();
            LogMan.ErrorCount = 0;
        }

        private async void cb_follow_CheckedChanged(object sender, EventArgs e)
        {
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void comboBox_filter_camera_SelectionChangeCommitted(object sender, EventArgs e)
        {
            this.CameraFilterRead = DateTime.MinValue;   //read the newly picked camera the next time the list is filtered
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private void comboBox1_SelectionChangeCommitted(object sender, EventArgs e)
        {
            if (this.tabControl1.SelectedIndex == 1)
            {

                this.UpdatePieChart(); _ = this.RefreshStatsChartsAsync(true);
            }
        }

        private void Shell_DpiChanged(object sender, DpiChangedEventArgs e)
        {
            //Controls get really messed up when DPI changes when app is open.   Just trying to figure out the right way to handle....
            Log($"[System DPI Changed from {e.DeviceDpiOld} to {e.DeviceDpiNew}]");

            //we need to figure out how to force a full resize of all components - something is preventing that from happening
            //automatically upon DPI change.   A suspicion is the custom DBLayoutPanel, but its a clusterfuck to try to 
            //revert back to TableLayoutPanel for everything.

        }

        private void SaveFilters()
        {
            AppSettings.Settings.HistoryFilterAnimals = cb_filter_animal.Checked;
            AppSettings.Settings.HistoryFilterMasked = cb_filter_masked.Checked;
            AppSettings.Settings.HistoryFilterHideMarkedFalse = cb_filter_hidemarked.Checked;
            AppSettings.Settings.HistoryFilterOnlyMarkedFalse = cb_filter_onlymarked.Checked;
            AppSettings.Settings.HistoryFilterNoSuccess = cb_filter_nosuccess.Checked;
            AppSettings.Settings.HistoryFilterPeople = cb_filter_person.Checked;
            AppSettings.Settings.HistoryFilterSkipped = cb_filter_skipped.Checked;
            AppSettings.Settings.HistoryFilterRelevant = cb_filter_success.Checked;
            AppSettings.Settings.HistoryFilterVehicles = cb_filter_vehicle.Checked;

            AppSettings.SaveAsync(true);
        }

        private async void cb_filter_success_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void cb_filter_nosuccess_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
            AppSettings.SaveAsync(true);
        }

        private async void cb_filter_person_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
            AppSettings.SaveAsync(true);
        }

        private async void cb_filter_animal_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        //People / Animals / Vehicles filter: Off, Any, or one type
        private class TypeFilter
        {
            public readonly string Title;
            public readonly ToolStripMenuItem Parent;   //the (hidden) Only People etc. tick: whether the filter is on
            public readonly string[] Types;
            public readonly Func<string> Get;
            public readonly Action<string> Set;
            public readonly ToolStripMenuItem Menu;

            public TypeFilter(string title, ToolStripMenuItem parent, string[] types, Func<string> get, Action<string> set)
            {
                this.Title = title;
                this.Parent = parent;
                this.Types = types;
                this.Get = () => get() ?? "";
                this.Set = set;
                this.Menu = new ToolStripMenuItem(title);
            }
        }
        private List<TypeFilter> TypeFilters;

        //Whole words, as in the filters themselves (patch 27): "Truck" includes "pickup truck", "Motorcycle" includes "motorbike"
        private static bool IsObjectType(History hist, string type)
        {
            string words = type.ToLowerInvariant() switch
            {
                "truck" => "truck|pickup truck",
                "motorcycle" => "motorcycle|motorbike",
                "airplane" => "airplane|aeroplane",
                "person" => "person|people",
                _ => System.Text.RegularExpressions.Regex.Escape(type.ToLowerInvariant()),
            };
            return System.Text.RegularExpressions.Regex.IsMatch(hist.Detections ?? "", $@"\b({words})s?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private void UpdateTypeMenus()
        {
            if (this.TypeFilters == null)
                return;
            foreach (TypeFilter tf in this.TypeFilters)
            {
                bool on = tf.Parent.Checked;
                string cur = tf.Get();
                foreach (ToolStripItem i in tf.Menu.DropDownItems)
                    if (i is ToolStripMenuItem mi)
                        mi.Checked = mi.Tag == null ? !on : on && string.Equals((string)mi.Tag, cur, StringComparison.OrdinalIgnoreCase);
                tf.Menu.Text = $"{tf.Title}: " + (!on ? "Off" : cur == "" ? "Any" : cur);
                tf.Menu.Checked = on;
            }
        }

        //type: null = Off, "" = any of this kind, otherwise one type
        private async Task TypeFilter_Click(TypeFilter tf, string type)
        {
            tf.Parent.Checked = type != null;
            if (type != null)
                tf.Set(type);
            this.UpdateTypeMenus();
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void cb_filter_vehicle_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void cb_filter_skipped_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void cb_filter_masked_Click(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private async void comboBox_filter_camera_DropDownClosed(object sender, EventArgs e)
        {
            SaveFilters();
            await this.LoadHistoryAsync(true, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private void cb_showMask_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryShowMask = this.cb_showMask.Checked;
            AppSettings.SaveAsync(true);
            this.showHideMask();
        }

        private void cb_showObjects_CheckedChanged(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                this.pictureBox1.Refresh();
            }
        }

        private void automaticallyRefreshToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryAutoRefresh = this.automaticallyRefreshToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
            this.HistoryStartStop();

        }

        private void cb_showObjects_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryShowObjects = this.cb_showObjects.Checked;
            AppSettings.SaveAsync(true);
            this.pictureBox1.Refresh();
        }

        private void cb_follow_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryFollow = this.cb_follow.Checked;
            AppSettings.SaveAsync(true);
        }

        private void toolStripButtonDetails_Click(object sender, EventArgs e)
        {
            this.ViewPredictionDetails();
        }

        private void ViewPredictionDetails()
        {
            try
            {
                List<ClsPrediction> allpredictions = new List<ClsPrediction>();
                string filename = "";
                foreach (History hist in this.folv_history.SelectedObjects)
                {
                    List<ClsPrediction> predictions = hist.Predictions();

                    if (predictions.Count > 0)
                    {
                        allpredictions.AddRange(predictions);
                        filename = hist.Filename;
                    }
                    else
                    {
                        Log($"debug: No predictions for image {hist.Filename}: Json='{hist.PredictionsJSON}'");
                    }

                }

                Frm_ObjectDetail frm = new Frm_ObjectDetail();
                frm.PredictionObjectDetailsList = allpredictions;
                frm.ImageFileName = filename;
                frm.Show();

            }
            catch (Exception ex)
            {

                Log("Error: " + ex.Msg());
            }
        }



        private void testDetectionAgainToolStripMenuItem_Click(object sender, EventArgs e)
        {


            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                Log("----------------------- TESTING TRIGGERS ----------------------------");

                foreach (History hist in this.folv_history.SelectedObjects)
                {
                    if (!string.IsNullOrEmpty(hist.Filename) && File.Exists(hist.Filename))
                    {
                        //test by copying the file as a new file into the watched folder'
                        string folder = Path.GetDirectoryName(hist.Filename);
                        string filename = Path.GetFileNameWithoutExtension(hist.Filename);
                        //strip out anything after the first _AITOOLTEST_ in the filename
                        filename = filename.GetWord("", "_AITOOLTEST_");
                        string ext = Path.GetExtension(hist.Filename);
                        string testfile = Path.Combine(folder, $"{filename}_AITOOLTEST_{DateTime.Now.TimeOfDay.TotalSeconds.Round(0)}{ext}");
                        File.Copy(hist.Filename, testfile, true);
                        string str = "Created test image file based on last detected object for the camera: " + testfile;
                        Log(str);
                    }
                    else
                    {
                        Log("Error: File does not exist for testing: " + hist.Filename);

                    }


                }

                Log("---------------------- DONE TESTING TRIGGERS -------------------------");

            }

        }

        private void detailsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ViewPredictionDetails();
        }

        private async void refreshToolStripMenuItem_Click(object sender, EventArgs e)
        {
            await this.LoadHistoryAsync(false, AppSettings.Settings.HistoryFollow).ConfigureAwait(false);
        }

        private void folv_history_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            this.ViewPredictionDetails();
        }

        private void toolStripButtonMaskDetails_Click(object sender, EventArgs e)
        {

            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];
                this.ShowMaskDetailsDialog(hist.Camera);

            }

        }

        private void dynamicMaskDetailsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];
                this.ShowMaskDetailsDialog(hist.Camera);

            }
        }

        private void toolStripButtonEditImageMask_Click(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];
                this.ShowEditImageMaskDialog(hist.Camera);

            }
        }

        private void btn_enabletelegram_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.send_telegram_errors = cb_send_telegram_errors.Checked;
            AppSettings.Settings.send_pushover_errors = cb_send_pushover_errors.Checked;

            foreach (Camera cam in AppSettings.Settings.CameraList)
            {
                if (AppSettings.Settings.send_telegram_errors && !cam.telegram_enabled)
                {
                    cam.telegram_enabled = true;
                    Log($"Enabled Telegram on camera '{cam.Name}'.");
                }
                if (AppSettings.Settings.send_pushover_errors && !cam.Action_pushover_enabled)
                {
                    cam.Action_pushover_enabled = true;
                    Log($"Enabled Pushover on camera '{cam.Name}'.");
                }
            }
            AppSettings.SaveAsync(true);
        }

        private void btn_disabletelegram_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.send_telegram_errors = cb_send_telegram_errors.Checked;
            AppSettings.Settings.send_pushover_errors = cb_send_pushover_errors.Checked;

            foreach (Camera cam in AppSettings.Settings.CameraList)
            {
                if (AppSettings.Settings.send_telegram_errors && cam.telegram_enabled)
                {
                    cam.telegram_enabled = false;
                    Log($"Disabled Telegram on camera '{cam.Name}'.");
                }
                if (AppSettings.Settings.send_pushover_errors && cam.Action_pushover_enabled)
                {
                    cam.Action_pushover_enabled = false;
                    Log($"Disabled Pushover on camera '{cam.Name}'.");
                }
            }
            AppSettings.SaveAsync(true);
        }

        private void storeFalseAlertsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryStoreFalseAlerts = this.storeFalseAlertsToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
        }

        private void storeUnknownObjectsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryStoreUnknownObjects = this.storeUnknownObjectsToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
        }

        //True if objects were found but none of them is in the camera's own object list (e.g. only a 'Tv')
        private static bool OnlyUnknownObjects(History hist)
        {
            try
            {
                List<ClsPrediction> preds = hist.Predictions();
                if (preds.Count == 0)
                    return false;   //nothing found: that's a "false alert", which has its own setting

                Camera cam = AITOOL.GetCamera(hist.Camera, false);
                if (cam?.DefaultTriggeringObjects?.ObjectList == null)
                    return false;

                foreach (ClsPrediction p in preds)
                {
                    string label = (p.Label ?? "").Trim();
                    if (cam.DefaultTriggeringObjects.ObjectList.Any(o => string.Equals((o.Name ?? "").Trim(), label, StringComparison.OrdinalIgnoreCase)))
                        return false;   //at least one object the camera knows
                }
                return true;
            }
            catch
            {
                return false;   //if in doubt, store it
            }
        }

        private void storeMaskedAlertsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryStoreMaskedAlerts = this.storeMaskedAlertsToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);

        }

        private void showOnlyRelevantObjectsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryOnlyDisplayRelevantObjects = this.showOnlyRelevantObjectsToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
            this.pictureBox1.Refresh();

        }

        private void btnSaveTo_Click(object sender, EventArgs e)
        {
            this.CameraSave(true);
        }

        private async void LogUpdateListTimer_Tick(object sender, EventArgs e)
        {
            await this.UpdateLogAddedRemovedAsync();
        }

        private void Chk_AutoScroll_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.Autoscroll_log = this.Chk_AutoScroll.Checked;
        }



        private void Chk_AutoScroll_Click_1(object sender, EventArgs e)
        {
            AppSettings.Settings.Autoscroll_log = this.Chk_AutoScroll.Checked;
        }

        private void chk_filterErrors_Click(object sender, EventArgs e)
        {
            this.FilterLogErrors();
        }

        private async void FilterLogErrors()
        {
            if (IsLoading)
                return;


            if (this.chk_filterErrors.Checked)
            {
                //filter
                Global_GUI.InvokeIFRequired(this.folv_log, () =>
                {
                    using var cw = new Global_GUI.CursorWait();
                    this.folv_log.ModelFilter = new BrightIdeasSoftware.ModelFilter((object x) =>
                    {
                        ClsLogItm CLI = (ClsLogItm)x;
                        return (CLI.Level == LogLevel.Error || CLI.Level == LogLevel.Warn || CLI.Level == LogLevel.Fatal);
                    });
                });
            }
            else
            {
                this.folv_log.ModelFilter = null;
                await this.UpdateLogAddedRemovedAsync(true);
            }

        }

        private async Task<bool> FilterHistItem(History hist)
        {
            if (IsLoading)
                return false;

            bool ret = false;

            try
            {

                this.toolStripButtonPauseLog.Checked = true; //pause for a bit, and stay paused if results found

                using var cw = new Global_GUI.CursorWait();

                Stopwatch sw = new Stopwatch();

                //first search directly through log files (the history entry may not be from todays log)
                string justfile = Path.GetFileName(hist.Filename);

                List<ClsLogItm> found = new List<ClsLogItm>();

                //AITool.[2020-10-19].log
                //AITool.[2020-10-19.1].log.zip
                List<FileInfo> files = Global.GetFiles(Path.GetDirectoryName(AppSettings.Settings.LogFileName), "AITOOL.[*].LOG|AITOOL.[*].LOG.ZIP", SearchOption.TopDirectoryOnly);

                //sort by date so newest files are searched first
                files = files.OrderByDescending((d) => d.LastWriteTime).ToList();

                string imagemaskkey = "";
                string matchedmaskkey = "";

                foreach (var fi in files)
                {
                    //AITool.[2020-10-19.1].log.zip
                    //        ------------
                    string date = fi.FullName.GetWord("[", "]");
                    //AITool.[2020-10-19.1].log.zip
                    //        ----------
                    date = date.GetWord("", ".");

                    if (string.IsNullOrEmpty(date))
                    {
                        Log("Error: Date in filename is unexpected: " + fi.FullName);
                        continue;
                    }

                    DateTime DATE = DateTime.MinValue;

                    if (Global.GetDateStrict(date, ref DATE, "yyyy-MM-dd"))
                    {
                        if (DATE.ToString("yyyy-MM-dd") == hist.Date.ToString("yyyy-MM-dd") || fi.LastWriteTime.ToString("yyyy-MM-dd") == hist.Date.ToString("yyyy-MM-dd") || fi.CreationTime.ToString("yyyy-MM-dd") == hist.Date.ToString("yyyy-MM-dd"))
                        {
                            //load into memory
                            Log($"Debug: Searching log file (namedate='{DATE.ToString("yyyy-MM-dd")}',moddate='{fi.LastWriteTime.ToString("yyyy-MM-dd")}',createdate='{fi.CreationTime.ToString("yyyy-MM-dd")}'): {fi.Name}...");

                            this.UpdateProgressBar($"Searching {fi.Name}...", 1, 1, 1);

                            List<ClsLogItm> curlist = await LogMan.LoadLogFileAsync(fi.FullName, false, false);

                            this.UpdateProgressBar($"Searching {fi.Name}...", 1, 1, curlist.Count);

                            DateTime FirstSeen = DateTime.MinValue;

                            int fnd = 0;
                            int cnt = 0;
                            foreach (var CLI in curlist)
                            {
                                cnt++;
                                //this.UpdateProgressBar($"Searching {fi.Name}...", cnt, 1, curlist.Count);

                                if (CLI.Detail.IndexOf(justfile, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    if (FirstSeen == DateTime.MinValue)
                                        FirstSeen = CLI.Date;
                                    fnd++;

                                    if (!found.Contains(CLI))
                                        found.Add(CLI);

                                    // Current object detected: key=2249882, name=Person, xmin=1789,
                                    if (CLI.Detail.IndexOf("Current object detected:", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        imagemaskkey = "key=" + CLI.Detail.GetWord("key=", ",| ");
                                        Log("Debug: " + imagemaskkey);
                                    }
                                    //   Found 'Person' (Key=191457) in last_positions_history: key=198932, name=Person, xmin=1108
                                    else if (CLI.Detail.IndexOf("last_positions_history: key=", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        matchedmaskkey = "key=" + CLI.Detail.GetWord("history: key=", ",| ");
                                        Log("Debug: " + matchedmaskkey);
                                    }
                                }
                                else if (CLI.Detail.Contains(imagemaskkey) && ((CLI.Date - FirstSeen).TotalMinutes <= 20 || CLI.Func.StartsWith("CleanUpExpired")))
                                {
                                    if (!found.Contains(CLI))
                                    {
                                        fnd++;
                                        found.Add(CLI);
                                    }
                                }
                                else if (CLI.Detail.Contains(matchedmaskkey) && ((CLI.Date - FirstSeen).TotalMinutes <= 20 || CLI.Func.StartsWith("CleanUpExpired")))
                                {
                                    if (!found.Contains(CLI))
                                    {
                                        fnd++;
                                        found.Add(CLI);
                                    }
                                }
                                else if (string.Equals(CLI.Image, justfile, StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!found.Contains(CLI))
                                    {
                                        fnd++;
                                        found.Add(CLI);
                                    }
                                }
                            }

                            if (curlist.Count > 0)
                                Log($"Debug: ...Found {fnd} out of {curlist.Count} line matches for a total of {found.Count} in {fi.Name}...");
                            else
                                Log("Error: Log may be corrupt or an old format since no lines where returned: " + fi.Name);

                        }
                        else
                        {
                            Log($"Debug: Skipping file because Dates dont match: file ('{DATE.ToString("yyyy-MM-dd")}' != history '{hist.Date.ToString("yyyy-MM-dd")}') :{fi.Name}");
                        }
                    }
                    else
                    {
                        Log($"Error: Could not parse date '{date}' in filename, Hist.Date='{hist.Date.ToString("yyyy-MM-dd")}': " + fi.FullName);
                    }

                }

                Log($"Found {found.Count} total matched lines in {sw.ElapsedMilliseconds}ms for image '{justfile}'.");

                if (found.Count > 0)
                {
                    LogMan.Clear();
                    LogMan.AddRange(found);
                    String search = justfile;
                    if (!string.IsNullOrEmpty(imagemaskkey))
                        search += "|" + imagemaskkey;
                    if (!string.IsNullOrEmpty(matchedmaskkey))
                        search += "|" + matchedmaskkey;
                    this.tabControl1.SelectedTab = this.tabLog;
                    this.ToolStripComboBoxSearch.Text = search;  //this should trigger textchanged and filer in a second.
                }
                else
                {
                    this.toolStripButtonPauseLog.Checked = false; //start
                    MessageBox.Show($"Could not find matching log entries for '{justfile}'?  See log for details. Note this function only works well if the DEBUG logging mode has been enabled.");
                }

                ret = true;
            }
            catch (Exception ex)
            {

                Log("Error: " + ex.Msg());
            }
            finally
            {
                this.UpdateProgressBar($"", 0, 0, 0);
            }

            return ret;
        }

        private void folv_log_FormatRow(object sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            if (e.Model != null)
                this.FormatLogRow(sender, e);
        }
        private void FormatLogRow(object Sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            try
            {
                ClsLogItm li = (ClsLogItm)e.Model;

                // If SPI IsNot Nothing Then
                if (li.FromFile)
                {
                    e.Item.BackColor = Color.Black;
                }
            }



            catch (Exception)
            {
            }
            finally
            {
            }
        }

        private void folv_log_FormatCell(object sender, BrightIdeasSoftware.FormatCellEventArgs e)
        {
            if (e.Model != null)
                this.FormatCellLog(sender, e);
        }

        private void FormatCellLog(object sender, BrightIdeasSoftware.FormatCellEventArgs e)
        {
            if (e.Column.Name == nameof(ClsLogItm.Detail))
            {
                ClsLogItm li = (ClsLogItm)e.Model;
                if (li.Level == LogLevel.Error || li.Level == LogLevel.Fatal)
                {
                    e.SubItem.ForeColor = Color.White;
                    e.SubItem.BackColor = Color.Red;
                }
                else if (li.Level == LogLevel.Warn)
                {
                    e.SubItem.ForeColor = Color.Red;
                    e.SubItem.BackColor = ((FastObjectListView)sender).BackColor;
                }
                else if (li.Level == LogLevel.Trace || li.Level == LogLevel.Debug)
                {
                    e.SubItem.ForeColor = Color.Gray;
                }
                else if (!string.IsNullOrEmpty(li.Color))
                {
                    e.SubItem.ForeColor = Color.FromName(li.Color);
                }
                else
                {
                    e.SubItem.ForeColor = Color.White;
                }
            }
            else
            {
                e.SubItem.ForeColor = Color.DarkGray;
            }
        }

        private void mnu_highlight_CheckStateChanged(object sender, EventArgs e)
        {
            this.filter_CheckStateChanged(sender, e);

        }

        private void filter_CheckStateChanged(object sender, EventArgs e)
        {

            if (IsLoading)
                return;

            ToolStripMenuItem currentItem = (ToolStripMenuItem)sender;
            ToolStripDropDownButton parentItem = (ToolStripDropDownButton)currentItem.OwnerItem;
            if (currentItem.Checked)
            {
                foreach (ToolStripMenuItem sibling in parentItem.DropDownItems)
                {
                    if (sibling != currentItem)
                    {
                        sibling.Checked = false;
                    }
                }

                if (!this.mnu_Filter.Checked || !this.mnu_Highlight.Checked)
                    this.mnu_Filter.Checked = true;

                AppSettings.Settings.log_mnu_Filter = this.mnu_Filter.Checked;
                AppSettings.Settings.log_mnu_Highlight = this.mnu_Highlight.Checked;

                if (!IsLoading && Global.IsRegexPatternValid(this.ToolStripComboBoxSearch.Text))
                {
                    bool Filter = false;
                    if (this.mnu_Filter.Checked && !this.mnu_Highlight.Checked)
                        Filter = true;
                    else
                        Filter = false;

                    Global_GUI.FilterFOLV(this.folv_log, this.ToolStripComboBoxSearch.Text, Filter);

                }
            }

        }

        private void Log_Filter_CheckStateChanged(object sender, EventArgs e)
        {

            if (IsLoading)
                return;

            ToolStripMenuItem currentItem = (ToolStripMenuItem)sender;
            ToolStripMenuItem parentItem = (ToolStripMenuItem)currentItem.OwnerItem;
            if (currentItem.Checked)
            {
                //uncheck everything else
                foreach (ToolStripMenuItem sibling in parentItem.DropDownItems)
                {
                    if (sibling != currentItem)
                    {
                        sibling.Checked = false;
                    }
                }

                if (!IsLoading)
                {
                    AppSettings.Settings.LogLevel = currentItem.Text;

                    LogMan.UpdateNLog(LogLevel.FromString(AppSettings.Settings.LogLevel), AppSettings.Settings.LogFileName, AppSettings.Settings.MaxLogFileSize, AppSettings.Settings.MaxLogFileAgeDays, AppSettings.Settings.MaxGUILogItems);
                }

                Log($"Debug: Logging level changed to '{currentItem.Text}'");
            }

        }
        private void mnu_Filter_CheckStateChanged(object sender, EventArgs e)
        {
            this.filter_CheckStateChanged(sender, e);
        }

        private void ToolStripComboBoxSearch_Leave(object sender, EventArgs e)
        {
        }

        private void ToolStripComboBoxSearch_TextChanged(object sender, EventArgs e)
        {
            if (IsLoading)
                return;

            if (!this.tmr.Enabled)
            {
                this.tmr.Enabled = true;
                this.tmr.Start();
            }

            this.TimeSinceType = DateTime.Now;

        }

        private void mnu_Filter_Click(object sender, EventArgs e)
        {

        }

        private void openToolStripButton_Click(object sender, EventArgs e)
        {
            OpenLogFile();
        }

        private void OpenLogFile()
        {
            if (System.IO.File.Exists(LogMan.GetCurrentLogFileName()))
            {
                Global.OpenWithWindows(LogMan.GetCurrentLogFileName());
                this.lbl_errors.Text = "";
            }
            else
            {
                MessageBox.Show("log missing");
            }
        }

        private void mnu_log_filter_off_Click(object sender, EventArgs e)
        {

        }

        private void mnu_log_filter_off_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);
        }

        private void mnu_log_filter_fatal_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void mnu_log_filter_error_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void mnu_log_filter_warn_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void mnu_log_filter_info_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void mnu_log_filter_debug_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void mnu_log_filter_trace_CheckStateChanged(object sender, EventArgs e)
        {
            this.Log_Filter_CheckStateChanged(sender, e);

        }

        private void clearRecentErrorsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LogMan.ErrorCount = 0;
        }

        private async void locateInLogToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];
                await this.FilterHistItem(hist);

            }
        }

        private void toolStripButtonPauseLog_Click(object sender, EventArgs e)
        {
            this.StartPauseLog();
        }

        private void StartPauseLog()
        {
            if (IsLoading)
                return;

            if (!this.toolStripButtonPauseLog.Checked)
            {
                this.LogUpdateListTimer.Enabled = true;
                this.LogUpdateListTimer.Start();
                Log("Started auto log refresh");
            }
            else
            {
                this.LogUpdateListTimer.Stop();
                this.LogUpdateListTimer.Enabled = false;
                Log("Stopped auto log refresh");
            }
        }

        private async void toolStripButtonReload_ClickAsync(object sender, EventArgs e)
        {
            this.ReloadLog();
        }

        private async void ReloadLog()
        {
            if (IsLoading)
                return;

            using var cw = new Global_GUI.CursorWait();
            this.chk_filterErrors.Checked = false;
            this.chk_filterErrorsAll.Checked = false;
            LogMan.Clear();
            this.folv_log.ClearObjects();
            this.folv_log.ModelFilter = null;
            await LogMan.LoadLogFileAsync(LogMan.GetCurrentLogFileName(), true, false);
            Log($"Loaded {LogMan.Values.Count} lines in {LogMan.LastLoadTimeMS}ms from {LogMan.GetCurrentLogFileName()}.");
            await this.UpdateLogAddedRemovedAsync(true);
            this.toolStripButtonPauseLog.Checked = false;

        }

        private void toolStripComboBoxFiles_Click(object sender, EventArgs e)
        {

        }

        private void toolStripComboBoxFiles_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private async void toolStripButtonLoad_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {

                string LastFile = Global.GetRegSetting("LastLoadedLogFile", LogMan.GetCurrentLogFileName());

                ofd.InitialDirectory = Path.GetDirectoryName(LastFile);
                ofd.FileName = LastFile;
                ofd.Title = "Browse for AITOOL Log Files";
                ofd.CheckFileExists = true;
                ofd.CheckPathExists = true;
                ofd.DefaultExt = "log";
                ofd.Filter = "LOG Files (AITOOL.[*.log;AITOOL.[*.zip)|AITOOL.[*.log;AITOOL.[*.zip";
                ofd.FilterIndex = 1;
                ofd.RestoreDirectory = true;

                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    using var cw = new Global_GUI.CursorWait();
                    this.toolStripButtonPauseLog.Checked = true;
                    this.chk_filterErrors.Checked = false;
                    Global.SaveRegSetting("LastLoadedLogFile", ofd.FileName);
                    LogMan.Clear();
                    this.folv_log.ClearObjects();
                    this.folv_log.ModelFilter = null;
                    await LogMan.LoadLogFileAsync(ofd.FileName, true, false);
                    Log($"Loaded {LogMan.Values.Count} lines in {LogMan.LastLoadTimeMS}ms from {ofd.FileName}.");
                    this.UpdateLogAddedRemovedAsync(true);
                }


            }

        }

        private void chk_filterErrors_Click_1(object sender, EventArgs e)
        {
            this.FilterLogErrors();
        }

        private async void chk_filterErrorsAll_Click(object sender, EventArgs e)
        {
            if (IsLoading)
                return;

            if (!this.chk_filterErrorsAll.Checked)
            {
                this.ReloadLog();
                return;
            }

            try
            {

                this.toolStripButtonPauseLog.Checked = true; //pause for a bit, and stay paused if results found

                this.folv_log.ClearObjects();
                this.folv_log.ModelFilter = null;
                this.folv_log.EmptyListMsg = "Searching...";

                this.StartPauseLog();

                using var cw = new Global_GUI.CursorWait();

                Stopwatch sw = new Stopwatch();

                List<ClsLogItm> found = new List<ClsLogItm>();

                //AITool.[2020-10-19].log
                //AITool.[2020-10-19.1].log.zip
                List<FileInfo> files = Global.GetFiles(AppSettings.Settings.LogFileName, "AITOOL.[*].LOG|AITOOL.[*].LOG.ZIP", SearchOption.TopDirectoryOnly, DateTime.Now.AddDays(-2), DateTime.Now.AddMinutes(1));

                //sort by date so newest files are searched first
                files = files.OrderByDescending((d) => d.LastWriteTime).ToList();

                int cur = 0;
                foreach (var fi in files)
                {
                    try
                    {

                        cur++;


                        //load into memory
                        Log($"Debug: Searching back 2 days - {cur} of {files.Count}: {fi.Name}...", "None", "None", "None");

                        this.UpdateProgressBar($"Searching {cur} of {files.Count}: {fi.Name}...", 1, 1, 1);

                        List<ClsLogItm> curlist = await LogMan.LoadLogFileAsync(fi.FullName, false, false);

                        this.UpdateProgressBar($"Searching {cur} of {files.Count}: {fi.Name}...", 1, 1, curlist.Count);


                        int fnd = 0;
                        int cnt = 0;
                        int CurListCount = curlist.Count;
                        int HalfList = CurListCount / 2;
                        long LastMS = sw.ElapsedMilliseconds;
                        foreach (var CLI in curlist)
                        {
                            cnt++;

                            //if (cnt == 1 || cnt == HalfList || cnt > (CurListCount - 5) || (sw.ElapsedMilliseconds - LastMS >= 500))
                            //{
                            //    Global.UpdateProgressBar($"Searching {cur} of {files.Count}: {fi.Name}...", cnt, 1, CurListCount);
                            //    LastMS = sw.ElapsedMilliseconds;
                            //}

                            if (CLI.Level == LogLevel.Error || CLI.Level == LogLevel.Warn || CLI.Level == LogLevel.Fatal)
                            {
                                fnd++;
                                found.Add(CLI);
                            }

                        }

                        Log($"Debug: ...Found {fnd} of {curlist.Count} lines that had an error for a total of {found.Count} lines in {fi.Name}...");

                    }
                    catch (Exception ex)
                    {

                        Log("Error: " + ex.Msg());
                    }

                }

                Log($"Found {found.Count} errors in {sw.ElapsedMilliseconds}ms");

                if (found.Count > 0)
                {
                    LogMan.Clear();
                    LogMan.AddRange(found);
                    this.UpdateLogAddedRemovedAsync(false);
                }
                else
                {
                    MessageBox.Show($"Could not find any error log entries in {files.Count} files.");
                    this.chk_filterErrorsAll.Checked = false;
                    this.toolStripButtonPauseLog.Checked = false; //start
                    this.StartPauseLog();
                }

            }
            catch (Exception ex)
            {

                Log("Error: " + ex.Msg());
            }
            finally
            {
                this.UpdateProgressBar($"", 0, 0, 0);
            }
        }

        private async void toolStripButton1_Click(object sender, EventArgs e)
        {
            Debug.Print("About to run");
            try
            {
                await Task.Run(() => longrunningtask()).CancelAfter(MasterCTS.Token, "my task canceled");
                Debug.Print("After run");

            }
            catch (Exception ex)
            {
                Debug.Print("Error: " + ex.ToString());
            }
            Debug.Print("Done.");

        }


        private void longrunningtask()
        {
            Debug.Print("Starting sleep...");
            while (true)
            {
                Debug.Print(DateTime.Now + ": working");
                Thread.Sleep(2000);
            }
            Debug.Print("After sleep");  //should never get here

        }

        private void toolStripButton2_Click(object sender, EventArgs e)
        {
            Debug.Print("Canceling...");
            MasterCTS.Cancel();
            MasterCTS.Dispose();
            MasterCTS = new CancellationTokenSource();
            Debug.Print("Canceled.");
        }

        private void cb_person_CheckedChanged(object sender, EventArgs e)
        {

        }

        private async void manuallyAddImagesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {

                string LastFile = Global.GetRegSetting("LastLoadedImageFile", "");

                if (!string.IsNullOrEmpty(LastFile))
                    ofd.InitialDirectory = Path.GetDirectoryName(LastFile);

                ofd.Multiselect = true;
                ofd.FileName = LastFile;
                ofd.Title = "Browse for image files for AI to process";
                ofd.CheckFileExists = true;
                ofd.CheckPathExists = true;
                ofd.DefaultExt = "jpg";
                ofd.Filter = "Image Files (*.jpg)|*.jpg|All files (*.*)|*.*";
                ofd.FilterIndex = 1;
                ofd.RestoreDirectory = true;

                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    // Read the files
                    foreach (String file in ofd.FileNames)
                    {
                        Global.SaveRegSetting("LastLoadedImageFile", file);
                        AddImageToQueue(file);
                        //small delay
                        await Task.Delay(AppSettings.Settings.loop_delay_ms);
                    }
                }


            }
        }

        private void restrictThresholdAtSourceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryRestrictMinThresholdAtSource = this.restrictThresholdAtSourceToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
        }

        private void pictureBox1_Click(object sender, EventArgs e)
        {

        }

        private void button1_Click_1(object sender, EventArgs e)
        {
            UpdateAIURLs();

            using (Frm_AIServers frm = new Frm_AIServers())
            {

                frm.ShowDialog(this);
                //sort AIURLList so that all items enabled are at the top. Use OrderbyDescending so that the order is preserved
                AppSettings.Settings.AIURLList = AppSettings.Settings.AIURLList.OrderByDescending(x => x.Enabled).ToList();
            }
            //a server that finds new objects (e.g. ipcam-general's "Vehicle") adds them to the cameras' lists (patch 46)
            ServerLabels.AddFindableObjects();

            UpdateAIURLs();
        }

        private void linkLabel1_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows("https://docs.deepstack.cc/windows/index.html");
        }

        private void bt_DeepstackReset_Click(object sender, EventArgs e)
        {
            this.Lbl_BlueStackRunning.Text = "RESETTING...";
            this.Btn_Start.Enabled = false;
            this.Btn_Stop.Enabled = false;
            this.Btn_DeepstackReset.Enabled = false;
            this.SaveDeepStackTabAsync();
            DeepStackServerControl.ResetDeepstack();
            this.Btn_DeepstackReset.Enabled = true;
            this.LoadDeepStackTab();
        }

        private void Btn_ViewLog_Click(object sender, EventArgs e)
        {
            string errfile = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), "DeepStack", "logs", "stderr.txt");
            if (File.Exists(errfile))
            {
                if (new FileInfo(errfile).Length > 4)
                {
                    try
                    {
                        Global.OpenWithWindows(errfile);
                    }
                    catch (Exception)
                    {
                        MessageBox.Show("Error:  Please correct the WINDOWS File Association for .TXT files.");
                    }
                }
                else
                    MessageBox.Show("File has no lines " + errfile);
            }
            else
            {
                MessageBox.Show("Cannot find " + errfile);
            }
        }

        private void Txt_CustomModelName_TextChanged(object sender, EventArgs e)
        {

        }

        private void Chk_CustomModelAPI_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxCustomModel, Chk_CustomModelAPI);
        }

        private void toolStripButtonEditURL_Click(object sender, EventArgs e)
        {
            using (Frm_AIServerDeepstackEdit frm = new Frm_AIServerDeepstackEdit())
            {
                string srv = ((History)this.folv_history.SelectedObjects[0]).AIServer;
                ClsURLItem url = AITOOL.GetURL(srv, false, false);
                if (url != null)
                {
                    frm.CurURL = url;
                    frm.ShowDialog();
                }
            }
        }

        private void button3_Click(object sender, EventArgs e)
        {

            if (MessageBox.Show("Are you sure you want to reset ALL settings?", "RESET?", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                ResetSettings = true;
                this.Close();
            }


        }

        private void viewImageToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];
                Global.OpenWithWindows(hist.Filename);

            }
        }

        private void jumpToImageToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.folv_history.SelectedObjects != null && this.folv_history.SelectedObjects.Count > 0)
            {
                History hist = (History)this.folv_history.SelectedObjects[0];

                // combine the arguments together
                // it doesn't matter if there is a space after ','
                string argument = "/select, \"" + hist.Filename + "\"";

                Process.Start("explorer.exe", argument);
            }

        }

        private void flowLayoutPanel1_Paint(object sender, PaintEventArgs e)
        {

        }

        private void dbLayoutPanel11_Paint(object sender, PaintEventArgs e)
        {

        }

        private void BtnPredictionSize_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }

            using (Frm_PredSizeLimits frm = new Frm_PredSizeLimits())
            {

                Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);

                frm.tb_ConfidenceLower.Text = cam.threshold_lower.ToString();
                frm.tb_ConfidenceUpper.Text = cam.threshold_upper.ToString();

                frm.tb_maxheight.Text = cam.PredSizeMaxHeight.ToString();
                frm.tb_maxwidth.Text = cam.PredSizeMaxWidth.ToString();
                frm.tb_minwidth.Text = cam.PredSizeMinWidth.ToString();
                frm.tb_minheight.Text = cam.PredSizeMinHeight.ToString();
                frm.tb_maxpercent.Text = cam.PredSizeMaxPercentOfImage.ToString();
                frm.tb_MinPercent.Text = cam.PredSizeMinPercentOfImage.ToString();

                frm.tb_duplicatepercent.Text = cam.MergePredictionsMinMatchPercent.ToString();

                if (frm.ShowDialog() == DialogResult.OK)
                {
                    cam.threshold_lower = GetNumberInt(frm.tb_ConfidenceLower.Text);
                    cam.threshold_upper = GetNumberInt(frm.tb_ConfidenceUpper.Text);
                    cam.PredSizeMaxHeight = GetNumberInt(frm.tb_maxheight.Text);
                    cam.PredSizeMaxWidth = GetNumberInt(frm.tb_maxwidth.Text);
                    cam.PredSizeMinWidth = GetNumberInt(frm.tb_minwidth.Text);
                    cam.PredSizeMinHeight = GetNumberInt(frm.tb_minheight.Text);
                    cam.PredSizeMaxPercentOfImage = frm.tb_maxpercent.Text.ToDouble();
                    cam.PredSizeMinPercentOfImage = frm.tb_MinPercent.Text.ToDouble();
                    cam.MergePredictionsMinMatchPercent = frm.tb_duplicatepercent.Text.ToDouble();

                    Lbl_PredictionTolerances.Text = $"Threshold: {cam.threshold_lower}-{cam.threshold_upper}, Size: {cam.PredSizeMinPercentOfImage.ToPercent()}-{cam.PredSizeMaxPercentOfImage.ToPercent()} ; Width: {cam.PredSizeMinWidth}-{cam.PredSizeMaxWidth}, Height: {cam.PredSizeMinHeight}-{cam.PredSizeMaxHeight}, PredictionMatch: {cam.MergePredictionsMinMatchPercent.ToPercent()}";

                    AppSettings.SaveAsync(true);
                }
            }

        }

        private void tb_threshold_lower_TextChanged(object sender, EventArgs e)
        {

        }

        private void FOLV_Cameras_SelectionChanged(object sender, EventArgs e)
        {
            if (this.CameraSelectionBusy)
                return;
            string newName = FOLV_Cameras.SelectedObjects.Count > 0 ? ((Camera)FOLV_Cameras.SelectedObjects[0]).Name : null;

            //unsaved changes on the camera that was shown: ask before showing another
            if (this.ShownCameraName != null && this.CameraIsDirty)
            {
                if (string.Equals(newName, this.ShownCameraName, StringComparison.OrdinalIgnoreCase))
                    return;   //(back on the same camera, e.g. after Cancel: keep the changes)
                string oldName = this.ShownCameraName;
                this.SelectCameraQuietly(oldName);   //so Save (or Cancel) works on that camera
                if (!this.ConfirmCameraChanges(true))
                    return;   //Cancel: stay on it, changes kept
                if (newName != null)
                    this.SelectCameraQuietly(newName);
            }

            if (FOLV_Cameras.SelectedObjects.Count > 0)
                Global.SaveRegSetting("LastSelectedCamera", ((Camera)FOLV_Cameras.SelectedObjects[0]).Name);

            DisplayCameraSettings();
        }

        private void FOLV_Cameras_FormatRow(object sender, FormatRowEventArgs e)
        {
            this.FormatCameraRow(sender, e);
        }

        private void BtnRelevantObjects_Click(object sender, EventArgs e)
        {
            if (this.FOLV_Cameras.SelectedObjects.Count == 0)
            {
                MessageBox.Show("Select a camera first");
                return;
            }

            using (Frm_RelevantObjects frm = new Frm_RelevantObjects())
            {
                Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
                frm.ROMName = $"{cam.Name}\\{cam.DefaultTriggeringObjects.TypeName}";
                if (frm.ShowDialog(this) == DialogResult.OK)
                {
                    DisplayCameraSettings();
                }
            }
        }

        private void toolStripButtonAdjustAnno_Click(object sender, EventArgs e)
        {
            using (Frm_AnnoAdjust frm = new Frm_AnnoAdjust())
            {
                frm.ShowDialog();
            }
        }

        private void btnPause_Click(object sender, EventArgs e)
        {
            using (Frm_Pause frm = new Frm_Pause())
            {

                //Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
                //frm.CurrentCam = cam;
                frm.ShowDialog(this);
            }
        }

        private void bt_CheckUpdates_Click(object sender, EventArgs e)
        {
            using (Frm_UpdateCheck frm = new Frm_UpdateCheck())
            {
                if (frm.ShowDialog(this) == DialogResult.OK)
                {
                    CloseImmediately = true;
                    Application.Exit();

                }
            }
        }

        private void mergeDuplicatePredictionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            AppSettings.Settings.HistoryMergeDuplicatePredictions = this.mergeDuplicatePredictionsToolStripMenuItem.Checked;
            AppSettings.SaveAsync(true);
        }

        private void notifyIcon_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                this.ShowForm();
            }
            else
            {
                this.notifyIcon.ContextMenuStrip.Show();
            }
        }

        //Settings tab: "Ask before closing AITool", next to "Minimize to Tray". The answer to "Confirm closing
        //AI Tool every time?" (the first time AITool is closed) is saved as close_instantly, and this tick box
        //turns it on and off again.
        private System.Windows.Forms.CheckBox cbAskBeforeClose = null;

        private TextBox tbMqttServer, tbMqttUser, tbMqttPassword;
        private Button btMqttMore;

        /// <summary>
        /// Adds the MQTT row to the Settings page, under Pushover: Server:Port, User, Password, and More...
        /// for TLS, client ID, last will and a test. Leave the server blank if you don't use MQTT.
        /// </summary>
        private void EnsureMqttRow()
        {
            if (this.tbMqttServer != null)
                return;
            try
            {
                TableLayoutPanel outer = this.tableLayoutPanel5;
                int row = outer.GetRow(this.dbLayoutPanel8) + 1;
                outer.SuspendLayout();

                //move everything below Pushover down one row
                foreach (Control c in outer.Controls.Cast<Control>().OrderByDescending(x => outer.GetRow(x)).ToList())
                {
                    int r = outer.GetRow(c);
                    if (r >= row)
                        outer.SetRow(c, r + 1);
                }
                outer.RowCount += 1;
                outer.RowStyles.Insert(row, new RowStyle(outer.RowStyles[row - 1].SizeType, outer.RowStyles[row - 1].Height));

                Label lbl = new Label { Anchor = this.label29.Anchor, AutoSize = true, Text = "MQTT Server:Port" };

                TableLayoutPanel p = new TableLayoutPanel
                {
                    Anchor = this.dbLayoutPanel8.Anchor,
                    Margin = this.dbLayoutPanel8.Margin,
                    ColumnCount = 6,
                    RowCount = 1,
                    Name = "tlpMqtt"
                };
                foreach (ColumnStyle cs in this.dbLayoutPanel8.ColumnStyles)
                    p.ColumnStyles.Add(new ColumnStyle(cs.SizeType, cs.Width));
                p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                p.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

                this.tbMqttServer = new TextBox { Anchor = this.tb_Pushover_APIKey.Anchor, Font = this.tb_Pushover_APIKey.Font, Name = "tbMqttServer" };
                this.tbMqttUser = new TextBox { Anchor = this.tb_Pushover_UserKey.Anchor, Font = this.tb_Pushover_UserKey.Font, Name = "tbMqttUser" };
                this.tbMqttPassword = new TextBox { Anchor = this.tb_Pushover_Cooldown.Anchor, Font = this.tb_Pushover_Cooldown.Font, UseSystemPasswordChar = true, Name = "tbMqttPassword" };
                this.btMqttMore = new Button { Text = "More...", AutoSize = true, Anchor = AnchorStyles.Left, UseVisualStyleBackColor = true };
                this.btMqttMore.Click += (s, e) => this.ShowMqttMore();

                this.toolTip1.SetToolTip(this.tbMqttServer, "Your MQTT broker, for example 192.168.1.10:1883.\r\nLeave blank if you don't use MQTT: the MQTT options are then hidden on the camera screens.");
                this.toolTip1.SetToolTip(this.btMqttMore, "TLS, client ID, last will, and a test message");

                p.Controls.Add(this.tbMqttServer, 0, 0);
                p.Controls.Add(new Label { Anchor = this.label30.Anchor, AutoSize = true, Text = "User:" }, 1, 0);
                p.Controls.Add(this.tbMqttUser, 2, 0);
                p.Controls.Add(new Label { Anchor = this.label31.Anchor, AutoSize = true, Text = "Password:" }, 3, 0);
                p.Controls.Add(this.tbMqttPassword, 4, 0);
                p.Controls.Add(this.btMqttMore, 5, 0);

                outer.Controls.Add(lbl, 0, row);
                outer.Controls.Add(p, 1, row);
                outer.ResumeLayout(true);

                NotifyServices.MqttChanged += () => Global_GUI.InvokeIFRequired(this.tbMqttServer, () => this.LoadMqttRow());
            }
            catch (Exception ex)
            {
                Log($"Error: Adding the MQTT settings row: {ex.Msg()}");
            }
        }

        private void LoadMqttRow()
        {
            if (this.tbMqttServer == null)
                return;
            this.tbMqttServer.Text = AppSettings.Settings.mqtt_serverandport;
            this.tbMqttUser.Text = AppSettings.Settings.mqtt_username;
            this.tbMqttPassword.Text = AppSettings.Settings.mqtt_password;
        }

        private void SaveMqttRow()
        {
            if (this.tbMqttServer == null)
                return;
            AppSettings.Settings.mqtt_serverandport = this.tbMqttServer.Text.Trim();
            AppSettings.Settings.mqtt_username = this.tbMqttUser.Text.Trim();
            AppSettings.Settings.mqtt_password = this.tbMqttPassword.Text.Trim();
        }

        private void ShowMqttMore()
        {
            using (Frm_MQTTSettings frm = new Frm_MQTTSettings())
            {
                //the test message is sent as the camera selected on the Cameras tab (or the first camera)
                Camera cam = null;
                if (this.FOLV_Cameras.SelectedObjects.Count > 0)
                    cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
                if (cam == null)
                    cam = AppSettings.Settings.CameraList.FirstOrDefault();
                frm.cam = cam;

                frm.tb_ServerPort.Text = this.tbMqttServer.Text.Trim();
                frm.tb_Username.Text = this.tbMqttUser.Text.Trim();
                frm.tb_Password.Text = this.tbMqttPassword.Text.Trim();
                frm.cb_UseTLS.Checked = AppSettings.Settings.mqtt_UseTLS;
                frm.tb_ClientID.Text = AppSettings.Settings.mqtt_clientid;
                frm.tb_LWTTopic.Text = AppSettings.Settings.mqtt_LastWillTopic;
                frm.tb_LWTPayload.Text = AppSettings.Settings.mqtt_LastWillPayload;
                frm.tb_Topic.Text = "AITool/test";
                frm.tb_Payload.Text = "Test from AITool";
                frm.cb_Retain.Visible = false;   //Retain is set per camera, on its Actions window

                if (frm.ShowDialog(this) == DialogResult.OK)
                {
                    AppSettings.Settings.mqtt_serverandport = frm.tb_ServerPort.Text.Trim();
                    AppSettings.Settings.mqtt_username = frm.tb_Username.Text.Trim();
                    AppSettings.Settings.mqtt_password = frm.tb_Password.Text.Trim();
                    AppSettings.Settings.mqtt_UseTLS = frm.cb_UseTLS.Checked;
                    AppSettings.Settings.mqtt_clientid = frm.tb_ClientID.Text.Trim();
                    AppSettings.Settings.mqtt_LastWillTopic = frm.tb_LWTTopic.Text.Trim();
                    AppSettings.Settings.mqtt_LastWillPayload = frm.tb_LWTPayload.Text.Trim();
                    AppSettings.SaveAsync();
                    NotifyServices.RaiseMqttChanged();
                }
            }
        }

        //The Telegram / Pushover "Send Errors" boxes only show once everything needed to send is entered
        //(Telegram: token and chat ID; Pushover: API key and user key)
        private bool SendErrorBoxesHooked = false;
        private void UpdateSendErrorBoxes()
        {
            if (!this.SendErrorBoxesHooked)
            {
                this.SendErrorBoxesHooked = true;
                this.tb_telegram_token.TextChanged += (s, e) => this.UpdateSendErrorBoxes();
                this.tb_telegram_chatid.TextChanged += (s, e) => this.UpdateSendErrorBoxes();
                this.tb_Pushover_APIKey.TextChanged += (s, e) => this.UpdateSendErrorBoxes();
                this.tb_Pushover_UserKey.TextChanged += (s, e) => this.UpdateSendErrorBoxes();
            }
            this.cb_send_telegram_errors.Visible = (this.tb_telegram_token.Text.Trim().Length > 0 && this.tb_telegram_chatid.Text.Trim(" ,;|".ToCharArray()).Length > 0) || this.cb_send_telegram_errors.Checked;
            this.cb_send_pushover_errors.Visible = (this.tb_Pushover_APIKey.Text.Trim().Length > 0 && this.tb_Pushover_UserKey.Text.Trim().Length > 0) || this.cb_send_pushover_errors.Checked;
        }

        private void EnsureAskBeforeCloseBox()
        {
            if (this.cbAskBeforeClose != null)
                return;
            this.cbAskBeforeClose = new System.Windows.Forms.CheckBox
            {
                AutoSize = true,
                Text = "Ask before closing AITool",
                Anchor = System.Windows.Forms.AnchorStyles.Left,
                Margin = this.cbMinimizeToTray.Margin,
                UseVisualStyleBackColor = true
            };

            //"Misc Settings" and "Send Errors" above it get three columns of the same width, so the tick boxes
            //are evenly spaced and line up: Telegram / Pushover above Start with user login / Minimize to Tray /
            //Ask before closing AITool.
            foreach (TableLayoutPanel tlp in new TableLayoutPanel[] { this.dbLayoutPanel9, this.dbLayoutPanel3 })
            {
                tlp.SuspendLayout();
                tlp.ColumnStyles.Clear();
                tlp.ColumnCount = 3;
                for (int i = 0; i < 3; i++)
                    tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
                tlp.ResumeLayout(true);
            }
            this.dbLayoutPanel9.Controls.Add(this.cbAskBeforeClose, 2, 0);
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void pauseToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (Frm_Pause frm = new Frm_Pause())
            {

                //Camera cam = AITOOL.GetCamera(((Camera)this.FOLV_Cameras.SelectedObjects[0]).Name);
                //frm.CurrentCam = cam;
                frm.ShowDialog(this);
            }
        }

        private void pauseAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            double pausetime = 0;
            foreach (var cam in AppSettings.Settings.CameraList)
            {
                pausetime = cam.PauseMinutes;
                if (!cam.Paused)
                    cam.Pause();
            }
            MessageBox.Show($"Paused all cameras for {pausetime} minutes");
        }

        private void resumeAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            foreach (var cam in AppSettings.Settings.CameraList)
            {
                if (cam.Paused)
                    cam.Resume();
            }

            MessageBox.Show("Resumed all cameras.");
        }

        private void Shell_Activated(object sender, EventArgs e)
        {
            //bring this form to the top of all other windows:
            this.TopMost = true;
            this.TopMost = false;
            this.Show();
            Log($"Trace: App Activated. TopMost={this.TopMost}, Visible={this.Visible}, state={this.WindowState}, tbicon={this.ShowInTaskbar}, trayicon={this.notifyIcon.Visible}");


        }
    }

    //enhanced TableLayoutPanel loads faster
    public partial class DBLayoutPanel:TableLayoutPanel
    {
        public DBLayoutPanel()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint |
              ControlStyles.OptimizedDoubleBuffer |
              ControlStyles.UserPaint, true);
        }

        public DBLayoutPanel(IContainer container)
        {
            container.Add(this);
            this.SetStyle(ControlStyles.AllPaintingInWmPaint |
              ControlStyles.OptimizedDoubleBuffer |
              ControlStyles.UserPaint, true);
        }
    }
}


