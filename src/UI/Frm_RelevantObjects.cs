using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

using BrightIdeasSoftware;

using SQLite;

namespace AITool
{
    public partial class Frm_RelevantObjects:Form
    {
        private ClsRelevantObjectManager ObjectManager = null;
        private ClsRelevantObjectManager TempObjectManager = null;
        public string ROMName = "";
        private ClsRelevantObject ro = null;
        private bool NeedsSaving = false;
        private bool Loading = false;

        private Button btnResetSizeStats;
        private Button btnResetSizeStatsAll;

        public Frm_RelevantObjects()
        {
            InitializeComponent();

            //"Add Defaults" was a fixed 80 pixels wide: at larger Windows text sizes its text wrapped (only "Add" showed)
            //and it didn't line up with Reset. It now sizes itself to its text, on the same line and height as Reset.
            this.btn_adddefaults.AutoSize = true;
            this.btn_adddefaults.AutoSizeMode = AutoSizeMode.GrowOnly;
            this.btn_adddefaults.Size = new Size(this.btn_adddefaults.Width, this.btnReset.Height);
            this.btn_adddefaults.Location = new Point(this.btnReset.Right + 8, this.btnReset.Top);

            //"Reset Size Stats" next to Reset / Add Defaults: clears the recorded object sizes only
            this.btnResetSizeStats = new Button
            {
                Text = "Reset Size Stats",
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                Size = new Size(this.btn_adddefaults.Width + 30, this.btn_adddefaults.Height),
                Location = new Point(this.btn_adddefaults.Right + 8, this.btn_adddefaults.Top),
                UseVisualStyleBackColor = true
            };
            this.btnResetSizeStats.Click += this.btnResetSizeStats_Click;
            this.Controls.Add(this.btnResetSizeStats);

            //...and the same for every list on every camera
            this.btnResetSizeStatsAll = new Button
            {
                Text = "Reset Size Stats (All Cameras)",
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                AutoSize = true,
                Height = this.btn_adddefaults.Height,
                Location = new Point(this.btnResetSizeStats.Right + 8, this.btnResetSizeStats.Top),
                UseVisualStyleBackColor = true
            };
            this.btnResetSizeStatsAll.Click += this.btnResetSizeStatsAll_Click;
            this.Controls.Add(this.btnResetSizeStatsAll);

            //keep the row in line if Add Defaults grows to fit its text
            this.btn_adddefaults.SizeChanged += (o, a) => this.LineUpBottomButtons();
            this.Shown += (o, a) => this.LineUpBottomButtons();
        }

        private void LineUpBottomButtons()
        {
            int top = this.btnReset.Top, h = this.btnReset.Height;
            this.btn_adddefaults.Top = top;
            this.btn_adddefaults.Left = this.btnReset.Right + 8;
            if (this.btnResetSizeStats != null)
            {
                this.btnResetSizeStats.Top = top;
                this.btnResetSizeStats.Height = h;
                this.btnResetSizeStats.Left = this.btn_adddefaults.Right + 8;
            }
            if (this.btnResetSizeStatsAll != null)
            {
                this.btnResetSizeStatsAll.Top = top;
                this.btnResetSizeStatsAll.Height = h;
                this.btnResetSizeStatsAll.Left = this.btnResetSizeStats.Right + 8;
            }
        }

        private void btnResetSizeStatsAll_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();

            if (MessageBox.Show(this,
                    "Clear the recorded sizes (smallest, average and largest seen) of every object, in every list, on ALL cameras?\r\n\r\n" +
                    "Your size limits, confidence limits and other settings are NOT changed. New sizes are recorded from now on.",
                    "Reset Size Stats (All Cameras)", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            int lists = 0;
            int count = 0;
            foreach (Camera cam in AppSettings.Settings.CameraList)
            {
                if (cam == null)
                    continue;

                List<ClsRelevantObjectManager> managers = new List<ClsRelevantObjectManager>();
                foreach (PropertyInfo prop in cam.GetType().GetProperties())
                {
                    if (prop.PropertyType == typeof(ClsRelevantObjectManager) && prop.GetValue(cam) is ClsRelevantObjectManager rom)
                        managers.Add(rom);
                }
                if (cam.maskManager != null && cam.maskManager.MaskTriggeringObjects != null)
                    managers.Add(cam.maskManager.MaskTriggeringObjects);

                foreach (ClsRelevantObjectManager rom in managers)
                {
                    lists++;
                    foreach (ClsRelevantObject obj in rom.ObjectList)
                    {
                        if (obj == null)
                            continue;
                        obj.PercentSizeStats?.Clear();
                        obj.WidthStats?.Clear();
                        obj.HeightStats?.Clear();
                        count++;
                    }
                }
            }

            AITOOL.Log($"Reset the recorded size stats of {count} objects in {lists} lists on all cameras.");
            AppSettings.SaveAsync(true);
            MessageBox.Show(this, $"Cleared the recorded sizes of {count} objects in {lists} lists.", "Reset Size Stats (All Cameras)", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void btnResetSizeStats_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();
            if (this.TempObjectManager == null)
                return;

            if (MessageBox.Show(this,
                    "Clear the recorded sizes (smallest, average and largest seen) of every object in this list?\r\n\r\n" +
                    "Your size limits, confidence limits and other settings are NOT changed. New sizes are recorded from now on.",
                    "Reset Size Stats", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            int count = 0;
            foreach (ClsRelevantObject obj in this.TempObjectManager.ObjectList)
            {
                if (obj == null)
                    continue;
                obj.PercentSizeStats?.Clear();
                obj.WidthStats?.Clear();
                obj.HeightStats?.Clear();
                count++;
            }

            AITOOL.Log($"Reset the recorded size stats of {count} objects in '{this.ROMName}'.");
            AppSettings.SaveAsync(true);
        }

        private void Frm_RelevantObjects_Load(object sender, EventArgs e)
        {
            Loading = true;

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.


            Global_GUI.ConfigureFOLV(FOLV_RelevantObjects, typeof(ClsRelevantObject));

            this.FOLV_RelevantObjects.BooleanCheckStateGetter = delegate (Object rowObject)
            {
                return !rowObject.IsNull() && ((ClsRelevantObject)rowObject).Enabled;
            };

            this.FOLV_RelevantObjects.BooleanCheckStatePutter = delegate (Object rowObject, bool newValue)
            {
                if (rowObject.IsNull())
                    return false;
                ((ClsRelevantObject)rowObject).Enabled = newValue;
                return newValue;
            };

            this.FillCombo();
            this.SetROM();
            this.LoadROMList();

            Global_GUI.RestoreWindowState(this);

            Loading = false;

        }

        //---- Hide objects no AI server can find (patch 46) ----
        //e.g. with only CodeProject.AI's ipcam-general model (Person, Vehicle), "TV", "Bench" and "Bear" can never be
        //found, so they're hidden from this list. They aren't deleted: their settings are kept, and they show again
        //if a server that can find them is added (or untick the button to see them all).
        private ToolStripButton btHideUnfindable = null;
        private ToolStripButton btRemoveUnfindable = null;

        private void ApplyHideUnfindable()
        {
            try
            {
                if (this.btHideUnfindable == null)
                {
                    this.btHideUnfindable = new ToolStripButton
                    {
                        CheckOnClick = true,
                        Checked = AppSettings.Settings.HideObjectsNoServerFinds,
                        DisplayStyle = ToolStripItemDisplayStyle.Text
                        //left, straight after Down: at the right-hand end it was pushed off a narrow window
                    };
                    this.btHideUnfindable.CheckedChanged += (o, a) =>
                    {
                        AppSettings.Settings.HideObjectsNoServerFinds = this.btHideUnfindable.Checked;
                        AppSettings.SaveAsync(true);
                        this.ApplyHideUnfindable();
                    };
                    this.toolStrip1.Items.Add(this.btHideUnfindable);

                    //...and to get rid of them for good
                    this.btRemoveUnfindable = new ToolStripButton
                    {
                        DisplayStyle = ToolStripItemDisplayStyle.Text,
                        Text = "Remove..."
                    };
                    this.btRemoveUnfindable.Click += (o, a) => this.RemoveUnfindable();
                    this.toolStrip1.Items.Add(this.btRemoveUnfindable);
                }

                Camera cam = this.TempObjectManager == null ? null : AppSettings.Settings.CameraList.FirstOrDefault(c => c != null && c.Name.EqualsIgnoreCase(this.TempObjectManager.CameraName));
                HashSet<string> findable = ServerLabels.FindableFor(cam);
                int hidden = 0;
                if (findable != null && this.TempObjectManager != null)
                    hidden = this.TempObjectManager.ObjectList.Count(ro => ServerLabels.WouldHide(ro, findable));

                this.FOLV_RelevantObjects.UseFiltering = true;
                this.FOLV_RelevantObjects.ModelFilter = new ModelFilter(o => !ServerLabels.IsHidden(o as ClsRelevantObject, findable));

                this.btHideUnfindable.Visible = findable != null && hidden > 0;
                this.btRemoveUnfindable.Visible = this.btHideUnfindable.Visible;
                this.btRemoveUnfindable.ToolTipText = $"Permanently remove the {hidden} objects no AI server here can find (this list, or every camera's lists)";
                this.btHideUnfindable.Text = AppSettings.Settings.HideObjectsNoServerFinds
                    ? $"{hidden} hidden"
                    : $"Hide {hidden}";   //short, so it fits a narrow window; the tooltip explains
                this.btHideUnfindable.ToolTipText = findable == null
                    ? ""
                    : (AppSettings.Settings.HideObjectsNoServerFinds ? $"{hidden} objects are hidden: " : $"Click to hide the {hidden} objects ") +
                      "none of this camera's AI servers can find (e.g. TV or Bench with ipcam-general). Click to show or hide them.\r\n" +
                      "Hidden ones are kept with their settings, and show again if you add a server that can find them.\r\n" +
                      "The servers here can find: " + string.Join(", ", findable.OrderBy(l => l));
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Debug: Relevant Objects: hiding objects no server finds: {ex.Msg()}");
            }
        }

        /// <summary>
        /// Permanently removes the objects none of the camera's AI servers can find: from this list, or from every
        /// list of every camera (each camera judged by its own servers). Unlike hiding, their settings are gone.
        /// A list is never emptied (an empty list means "everything" and would be refilled with the defaults).
        /// </summary>
        private void RemoveUnfindable()
        {
            try
            {
                if (this.TempObjectManager == null)
                    return;
                Camera cam = AppSettings.Settings.CameraList.FirstOrDefault(c => c != null && c.Name.EqualsIgnoreCase(this.TempObjectManager.CameraName));
                HashSet<string> findable = ServerLabels.FindableFor(cam);
                if (findable == null)
                    return;
                List<string> names = this.TempObjectManager.ObjectList.Where(ro => ServerLabels.WouldHide(ro, findable))
                                         .Select(ro => ro.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
                if (names.Count == 0)
                    return;

                string shown = string.Join(", ", names.Take(40)) + (names.Count > 40 ? $" and {names.Count - 40} more" : "");
                DialogResult answer = MessageBox.Show(this,
                    $"Permanently remove the {names.Count} objects that none of {cam?.Name}'s AI servers can find?\r\n\r\n{shown}\r\n\r\n" +
                    "Yes: from every list of every camera (Relevant Objects, Telegram, Pushover, MQTT, dynamic masking), going by each camera's own AI servers.\r\n" +
                    $"No: from this list only ({this.ROMName}).\r\n" +
                    "Cancel: don't remove anything.\r\n\r\n" +
                    "Removed objects lose their settings (hidden ones keep them). Add Defaults puts the standard objects back.\r\n\r\n" +
                    "If an AI server runs its own custom model (e.g. a delivery model finding Amazon, FedEx or UPS), type those objects into that server's \"Also finds\" box first (Settings > AI servers > Edit), or they'll be removed too.",
                    "Remove objects no AI server can find", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
                if (answer == DialogResult.Cancel)
                    return;

                int Remove(ClsRelevantObjectManager rom, HashSet<string> canFind)
                {
                    if (rom?.ObjectList == null || canFind == null)
                        return 0;
                    List<ClsRelevantObject> keep = rom.ObjectList.Where(ro => !ServerLabels.WouldHide(ro, canFind)).ToList();
                    int gone = rom.ObjectList.Count - keep.Count;
                    if (gone == 0 || keep.Count == 0)
                        return 0;   //never empty a list
                    rom.ObjectList = keep;
                    AITOOL.Log($"Removed {gone} object(s) no AI server can find from {rom.CameraName}'s {rom.TypeName} objects.");
                    return gone;
                }

                int total = 0;
                if (answer == DialogResult.No)
                {
                    total = Remove(this.TempObjectManager, findable);
                }
                else
                {
                    foreach (Camera c in AppSettings.Settings.CameraList.ToList())
                    {
                        HashSet<string> canFind = c == null ? null : ServerLabels.FindableFor(c);
                        if (canFind == null)
                            continue;   //a camera with a server whose objects aren't known: leave its lists alone
                        foreach (ClsRelevantObjectManager rom in new[] { c.DefaultTriggeringObjects, c.TelegramTriggeringObjects, c.PushoverTriggeringObjects, c.MQTTTriggeringObjects, c.maskManager?.MaskTriggeringObjects })
                            total += Remove(rom, canFind);
                    }
                }

                this.ro = null;
                Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, FullRefresh: true);
                this.ApplyHideUnfindable();
                this.SelectionChanged();
                AppSettings.SaveAsync(true);
                MessageBox.Show(this, total > 0 ? $"Removed {total} object entries. The Log lists which lists they came from." : "Nothing was removed.", "Remove objects", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Error: Removing objects no AI server can find: {ex.Msg()}");
            }
        }

        private void LoadROMList()
        {
            //Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);
            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, FullRefresh: true);
            this.ApplyHideUnfindable();

            Global_GUI.GroupboxEnableDisable(groupBox1, cb_enabled);
        }

        private void FillCombo()
        {
            try
            {
                toolStripComboBoxCameras.Items.Clear();
                int idx = 0;
                int fnd = -1;
                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    foreach (PropertyInfo prop in cam.GetType().GetProperties())
                    {
                        if (prop.PropertyType == typeof(ClsRelevantObjectManager))
                        {
                            ClsRelevantObjectManager rom = (ClsRelevantObjectManager)prop.GetValue(cam);
                            string item = $"{cam.Name}\\{rom.TypeName}";
                            toolStripComboBoxCameras.Items.Add(item);
                            if (item.EqualsIgnoreCase(this.ROMName))
                                fnd = idx;
                            idx++;
                        }
                    }
                    string item2 = $"{cam.Name}\\{cam.maskManager.MaskTriggeringObjects.TypeName}";
                    toolStripComboBoxCameras.Items.Add(item2);
                    if (item2.EqualsIgnoreCase(this.ROMName))
                        fnd = idx;
                    idx++;

                }

                if (fnd != -1)
                    toolStripComboBoxCameras.SelectedIndex = fnd;
                else if (idx > 0)
                    toolStripComboBoxCameras.SelectedIndex = 0;

                this.Text = $"Relevant Objects - {this.ROMName}";

            }
            catch (Exception ex)
            {

                AITOOL.Log($"Error: {ex.Message}");
            }
        }

        private void SetROM()
        {
            try
            {
                if (this.ROMName.IsEmpty())
                    return;

                this.TempObjectManager = null;

                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    foreach (PropertyInfo prop in cam.GetType().GetProperties())
                    {
                        if (prop.PropertyType == typeof(ClsRelevantObjectManager))
                        {
                            ClsRelevantObjectManager rom = (ClsRelevantObjectManager)prop.GetValue(cam);
                            if ($"{cam.Name}\\{rom.TypeName}".EqualsIgnoreCase(this.ROMName))
                            {
                                this.TempObjectManager = rom;
                                break;
                            }
                        }
                    }

                    string item = $"{cam.Name}\\{cam.maskManager.MaskTriggeringObjects.TypeName}";
                    if (item.EqualsIgnoreCase(this.ROMName))
                    {
                        this.TempObjectManager = cam.maskManager.MaskTriggeringObjects;
                        break;
                    }
                }

                if (this.TempObjectManager.IsNull())
                    MessageBox.Show($"Error: Could not match '{this.ROMName}' to existing RelevantObjectManager?");
                else
                    this.TempObjectManager.Update();
            }
            catch (Exception ex)
            {

                AITOOL.Log($"Error: {ex.Message}");
            }
        }

        private void SaveROM()
        {
            try
            {
                if (this.ROMName.IsEmpty())
                    return;


                foreach (Camera cam in AppSettings.Settings.CameraList)
                {
                    foreach (PropertyInfo prop in cam.GetType().GetProperties())
                    {
                        if (prop.PropertyType == typeof(ClsRelevantObjectManager))
                        {
                            ClsRelevantObjectManager rom = (ClsRelevantObjectManager)prop.GetValue(cam);
                            if ($"{cam.Name}\\{rom.TypeName}".EqualsIgnoreCase(this.ROMName))
                            {
                                rom.ObjectList = this.TempObjectManager.ObjectList;
                                //rom = this.TempObjectManager;
                                break;
                            }
                        }
                    }

                    string item = $"{cam.Name}\\{cam.maskManager.MaskTriggeringObjects.TypeName}";
                    if (item.EqualsIgnoreCase(this.ROMName))
                    {
                        cam.maskManager.MaskTriggeringObjects.ObjectList = this.TempObjectManager.ObjectList;
                        break;
                    }
                }


            }
            catch (Exception ex)
            {

                AITOOL.Log($"Error: {ex.Message}");
            }
        }

        private void Frm_RelevantObjects_FormClosing(object sender, FormClosingEventArgs e)
        {
            Global_GUI.SaveWindowState(this);
        }

        private void cb_enabled_CheckedChanged(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            Global_GUI.GroupboxEnableDisable(groupBox1, cb_enabled);

            NeedsSaving = true;

            this.SaveRO();
        }

        private void FOLV_RelevantObjects_SelectionChanged(object sender, EventArgs e)
        {

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            SelectionChanged();
        }

        private void SelectionChanged()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            try
            {
                if (this.FOLV_RelevantObjects.SelectedObjects != null && this.FOLV_RelevantObjects.SelectedObjects.Count > 0)
                {
                    ////save the last one just in case
                    this.SaveRO();

                    //set current selected object
                    this.ro = (ClsRelevantObject)this.FOLV_RelevantObjects.SelectedObjects[0];

                    //enable toolstrip buttons
                    toolStripButtonDelete.Enabled = true;
                    toolStripButtonDown.Enabled = true;
                    toolStripButtonUp.Enabled = true;
                }
                else
                {
                    toolStripButtonDelete.Enabled = false;
                    toolStripButtonDown.Enabled = false;
                    toolStripButtonUp.Enabled = false;
                    this.ro = null;
                }

            }
            catch (Exception ex)
            {
                AITOOL.Log($"Error: {ex.Msg()}");

            }

            LoadRO();

        }

        private void LoadRO([CallerMemberName()] string memberName = null)
        {
            Loading = true;

            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            try
            {
                if (this.ro.IsNull())
                {
                    this.cb_enabled.Checked = false;
                    this.cb_enabled.Enabled = false;
                    this.tb_Name.Text = "";
                    this.tb_Time.Text = "";
                    this.tb_ConfidenceLower.Text = "";
                    this.tb_ConfidenceUpper.Text = "";
                    this.tb_MinPercent.Text = "";
                    this.tb_maxpercent.Text = "";

                }
                else
                {
                    this.cb_enabled.Checked = this.ro.Enabled;
                    this.cb_enabled.Enabled = true;
                    this.tb_Name.Text = this.ro.Name;
                    this.tb_Time.Text = this.ro.ActiveTimeRange;
                    this.tb_ConfidenceLower.Text = this.ro.Threshold_lower.ToString();
                    this.tb_ConfidenceUpper.Text = this.ro.Threshold_upper.ToString();

                    this.tb_MinPercent.Text = this.ro.PredSizeMinPercentOfImage.ToString();
                    this.tb_maxpercent.Text = this.ro.PredSizeMaxPercentOfImage.ToString();

                    if (this.tb_Name.Text.EqualsIgnoreCase("NEW OBJECT") || this.tb_Name.Text.IsEmpty())
                        this.tb_Name.Enabled = true;
                    else
                        this.tb_Name.Enabled = false;

                    this.cb_ObjectTriggers.Checked = this.ro.Trigger;

                    this.cb_ObjectIgnoreImageMask.Checked = this.ro.IgnoreImageMask;
                    if (this.ro.IgnoreDynamicMask.HasValue)
                        this.cb_ObjectIgnoreDynamicMask.Checked = this.ro.IgnoreDynamicMask.Value;

                    if (this.ROMName.Has("\\default"))
                    {
                        this.cb_ObjectIgnoreDynamicMask.Enabled = true;
                        this.cb_ObjectIgnoreImageMask.Enabled = true;
                    }
                    else
                    {
                        this.cb_ObjectIgnoreDynamicMask.Enabled = false;
                        this.cb_ObjectIgnoreImageMask.Enabled = false;
                    }

                }

                Global_GUI.GroupboxEnableDisable(groupBox1, cb_enabled);


            }
            catch (Exception ex)
            {

                AITOOL.Log("Error: " + ex.Msg());
            }
            finally
            {
                NeedsSaving = false;
                Loading = false;

            }
        }
        private void SaveRO([CallerMemberName()] string memberName = null)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            try
            {
                if (!Loading && NeedsSaving && !this.ro.IsNull() && !this.tb_Name.Text.IsEmpty())
                {
                    this.ro.Enabled = this.cb_enabled.Checked;
                    this.ro.Name = this.tb_Name.Text;
                    this.ro.ActiveTimeRange = this.tb_Time.Text;
                    this.ro.Trigger = this.cb_ObjectTriggers.Checked;
                    this.ro.IgnoreImageMask = this.cb_ObjectIgnoreImageMask.Checked;
                    this.ro.IgnoreDynamicMask = this.cb_ObjectIgnoreDynamicMask.Checked;
                    double lower = this.tb_ConfidenceLower.Text.ToDouble();
                    double upper = this.tb_ConfidenceUpper.Text.ToDouble();
                    //if (!this.TempObjectManager.TypeName.EqualsIgnoreCase("default"))
                    //{
                    //    ClsRelevantObject ro = this.TempObjectManager.Get(this.ro.Name, false, out int FoundIDX, UseMainCamList: true);
                    //    if (!ro.IsNull() && lower < ro.Threshold_lower || upper > ro.Threshold_upper)
                    //    {
                    //        MessageBox.Show($"The threshold cannot be lower or higher than {this.TempObjectManager.CameraName}\\Default setting: ({ro.Threshold_lower}-{ro.Threshold_upper}%)");
                    //        return;
                    //    }
                    //}
                    //Max must not be lower than Min (the object could then never trigger). If it is, keep the old
                    //values and say why - e.g. to raise both, change Max first.
                    double minPct = tb_MinPercent.Text.ToDouble();
                    double maxPct = tb_maxpercent.Text.ToDouble();
                    List<string> problems = new List<string>();

                    if (lower < 0 || upper > 100 || upper < lower)
                    {
                        problems.Add($"Confidence: Max ({upper}%) must be from Min ({lower}%) up to 100%.");
                        this.tb_ConfidenceLower.Text = this.ro.Threshold_lower.ToString();
                        this.tb_ConfidenceUpper.Text = this.ro.Threshold_upper.ToString();
                    }
                    else
                    {
                        this.ro.Threshold_lower = lower;
                        this.ro.Threshold_upper = upper;
                    }

                    if (minPct < 0 || maxPct > 100 || maxPct < minPct)
                    {
                        problems.Add($"Size: Max % ({maxPct}) must be from Min % ({minPct}) up to 100.");
                        this.tb_MinPercent.Text = this.ro.PredSizeMinPercentOfImage.ToString();
                        this.tb_maxpercent.Text = this.ro.PredSizeMaxPercentOfImage.ToString();
                    }
                    else
                    {
                        this.ro.PredSizeMinPercentOfImage = minPct;
                        this.ro.PredSizeMaxPercentOfImage = maxPct;
                    }

                    if (problems.Count > 0)
                        MessageBox.Show(this, $"Not changed for '{this.ro.Name}':\r\n\r\n{string.Join("\r\n", problems)}\r\n\r\nThe previous values have been put back. To raise both Min and Max, change Max first; to lower both, change Min first.", "Relevant Objects", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

            }
            catch (Exception ex)
            {

                AITOOL.Log("Error: " + ex.Msg());
            }
            finally
            {
                this.FOLV_RelevantObjects.Refresh();
                NeedsSaving = false;
            }
        }

        private void FOLV_RelevantObjects_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.LoadRO();
            //SelectionChanged();
        }

        private void FOLV_RelevantObjects_FormatRow(object sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            FormatRow(sender, e);
        }

        private void FormatRow(object Sender, BrightIdeasSoftware.FormatRowEventArgs e)
        {
            try
            {
                ClsRelevantObject ro = (ClsRelevantObject)e.Model;

                if (ro.IsNull())
                    return;

                // If SPI IsNot Nothing Then
                if (ro.Enabled && ro.Trigger)
                    e.Item.ForeColor = Color.Green;

                else if (ro.Enabled && !ro.Trigger)
                    e.Item.ForeColor = Color.DarkOrange;

                else if (!ro.Enabled)
                    e.Item.ForeColor = Color.Gray;
            }
            catch (Exception) { }

        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            try
            {

                //this.Save();
                this.DialogResult = DialogResult.OK;
                this.Close();

            }
            catch (Exception ex)
            {

                AITOOL.Log("Error: " + ex.Msg());
            }
        }

        private void Save()
        {
            SaveRO();

            List<ClsRelevantObject> rolist = new List<ClsRelevantObject>();
            foreach (ClsRelevantObject ro in FOLV_RelevantObjects.Objects)
            {
                rolist.Add(ro);
            }

            this.TempObjectManager.ObjectList = this.TempObjectManager.FromList(rolist, true, true);
            this.TempObjectManager.Update();

            //this.SaveROM();
        }

        private void toolStripButtonUp_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            if (this.ro == null)
                return;

            this.ro = this.TempObjectManager.MoveUp(ro, out int NewIDX);

            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);

        }

        private void toolStripButtonDown_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            if (this.ro == null)
                return;

            this.ro = this.TempObjectManager.MoveDown(ro, out int NewIDX);

            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);

        }

        private void toolStripButtonDelete_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            this.ro = this.TempObjectManager.Delete(ro, out int NewIDX);

            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);
        }

        private void toolStripButtonAdd_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            SaveRO();

            ClsRelevantObject ro = new ClsRelevantObject("NEW OBJECT");
            this.ro = ro;

            if (this.TempObjectManager.TryAdd(ro, true, out int NewIDX))
                Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);

        }

        private void btnReset_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.TempObjectManager.Reset(); // = new ClsRelevantObjectManager(AppSettings.Settings.ObjectPriority, this.ObjectManager.TypeName, this.ObjectManager.Camera);
            this.ro = null;
            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);

        }

        private void tb_Name_Leave(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void rb_trigger_CheckedChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void rb_ignore_CheckedChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();

        }

        private void tb_ConfidenceLower_Leave(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void tb_ConfidenceUpper_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();

        }

        private void tb_ConfidenceUpper_Leave(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void tb_Time_Leave(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void groupBox1_Enter(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();
        }

        private void groupBox1_Leave(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.SaveRO();

        }

        private void tb_Name_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();

        }

        private void tb_ConfidenceLower_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();

        }

        private void FOLV_RelevantObjects_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void tb_Time_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();
        }

        private void cb_ObjectTriggers_CheckedChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();
        }

        private void cb_IgnoreMask_CheckedChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();
        }

        private void btn_adddefaults_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            this.TempObjectManager.AddDefaults(); // = new ClsRelevantObjectManager(AppSettings.Settings.ObjectPriority, this.ObjectManager.TypeName, this.ObjectManager.Camera);
            this.ro = null;
            Global_GUI.UpdateFOLV(FOLV_RelevantObjects, this.TempObjectManager.ObjectList, UseSelected: true, SelectObject: this.ro, FullRefresh: true, ForcedSelection: true);
        }

        private void toolStripComboBoxCameras_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (toolStripComboBoxCameras.SelectedItem.ToString().IsNotEmpty())
            {
                this.ROMName = toolStripComboBoxCameras.SelectedItem.ToString();
                this.Text = $"Relevant Objects - {this.ROMName}";
                this.SetROM();
                this.LoadROMList();
                this.SelectionChanged();
            }
        }

        private void button1_Click(object sender, EventArgs e)
        {
            this.Save();
        }

        private void toolStripComboBoxCameras_Click(object sender, EventArgs e)
        {

        }

        private void btnCancel_Click(object sender, EventArgs e)
        {

        }

        private void FOLV_RelevantObjects_FormatCell(object sender, BrightIdeasSoftware.FormatCellEventArgs e)
        {
            FormatCell(sender, e);
        }

        private void FormatCell(object sender, BrightIdeasSoftware.FormatCellEventArgs e)
        {
            if (e.Column.Name.Contains("Ignore"))
            {
                if (!this.ROMName.Has("\\default"))
                    e.SubItem.ForeColor = Color.Gray;

            }
        }

        private void tb_MinPercent_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();
        }

        private void tb_maxpercent_TextChanged(object sender, EventArgs e)
        {
            NeedsSaving = true;
            this.SaveRO();
        }
    }
}
