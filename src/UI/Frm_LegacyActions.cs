using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

using static AITool.AITOOL;

namespace AITool
{
    public partial class Frm_LegacyActions : Form
    {
        public Camera cam;

        public Frm_LegacyActions()
        {
            this.InitializeComponent();
        }

        private CheckBox cbTelegramSame, cbPushoverSame, cbMQTTSame;

        private void Frm_LegacyActions_Load(object sender, EventArgs e)
        {
            Global_GUI.RestoreWindowState(this);
            this.SetUpNotifyServices();
        }

        /// <summary>
        /// Hides Telegram / Pushover / MQTT when they aren't set up on the Settings page,
        /// and adds the "Same objects as the camera" tick box to each one.
        /// </summary>
        private void SetUpNotifyServices()
        {
            try
            {
                CheckBox Make(GroupBox gb, bool? same, LinkLabel link)
                {
                    CheckBox cb = new CheckBox
                    {
                        AutoSize = true,
                        Text = "Same objects as the camera",
                        Checked = same != false,
                        Name = gb.Name + "_SameObjects"
                    };
                    new ToolTip().SetToolTip(cb, "Ticked: only alert for the camera's own Relevant Objects (the Relevant Objects button on the Cameras tab).\r\nUntick to choose different objects with Triggering Objects.");
                    gb.Controls.Add(cb);
                    cb.BringToFront();
                    cb.CheckedChanged += (s, e) => this.SameObjectsChanged((CheckBox)s);

                    //The tick box and the "Triggering Objects" link go together, on the section's top line at the right:
                    //[ ] Same objects as the camera   Triggering Objects
                    link.AutoSize = true;
                    link.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                    cb.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                    link.Location = new Point(gb.ClientSize.Width - link.PreferredWidth - 12, 1);
                    cb.Location = new Point(link.Left - cb.PreferredSize.Width - 6, 0);
                    link.BringToFront();
                    return cb;
                }

                this.cbTelegramSame = Make(this.groupBoxTelegram, this.cam?.TelegramSameObjects, this.lnkTelegramTriggeringObjects);
                this.cbPushoverSame = Make(this.groupBoxPushover, this.cam?.PushoverSameObjects, this.LnkPushoverObjects);
                this.cbMQTTSame = Make(this.groupBoxMQTT, this.cam?.MQTTSameObjects, this.linkLabel1);
                //greys out the new tick boxes too when a service is turned off for this camera
                Global_GUI.GroupboxEnableDisable(this.groupBoxTelegram, this.cb_telegram);
                Global_GUI.GroupboxEnableDisable(this.groupBoxPushover, this.cb_Pushover_Enabled);
                Global_GUI.GroupboxEnableDisable(this.groupBoxMQTT, this.cb_MQTT_enabled);
                this.UpdateSameLinks();

                List<Control> hide = new List<Control>();
                if (!NotifyServices.TelegramInUse) hide.Add(this.groupBoxTelegram);
                if (!NotifyServices.PushoverInUse) hide.Add(this.groupBoxPushover);
                if (!NotifyServices.MqttInUse) hide.Add(this.groupBoxMQTT);
                if (hide.Count > 0)
                    NotifyServices.HideAndClose(this.groupBoxTelegram.Parent, hide.ToArray());
            }
            catch (Exception ex)
            {
                Log($"Error: {ex.Msg()}");
            }
        }

        private void SameObjectsChanged(CheckBox cb)
        {
            //Unticked: the service's own list starts as a copy of the camera's current objects
            if (!cb.Checked && this.cam != null && this.cam.DefaultTriggeringObjects != null)
            {
                ClsRelevantObjectManager list = cb == this.cbTelegramSame ? this.cam.TelegramTriggeringObjects
                                              : cb == this.cbPushoverSame ? this.cam.PushoverTriggeringObjects
                                              : this.cam.MQTTTriggeringObjects;
                if (list != null)
                    list.ObjectList = this.cam.DefaultTriggeringObjects.CloneObjectList();
            }
            this.UpdateSameLinks();
        }

        //"Triggering Objects" can only be used when the service has its own list
        private void UpdateSameLinks()
        {
            if (this.cbTelegramSame == null)
                return;
            this.lnkTelegramTriggeringObjects.Enabled = this.cb_telegram.Checked && !this.cbTelegramSame.Checked;
            this.LnkPushoverObjects.Enabled = this.cb_Pushover_Enabled.Checked && !this.cbPushoverSame.Checked;
            this.linkLabel1.Enabled = this.cb_MQTT_enabled.Checked && !this.cbMQTTSame.Checked;
        }

        private void Frm_LegacyActions_FormClosing(object sender, FormClosingEventArgs e)
        {
            Global_GUI.SaveWindowState(this);
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            if (this.cam != null && this.cbTelegramSame != null)
            {
                this.cam.TelegramSameObjects = this.cbTelegramSame.Checked;
                this.cam.PushoverSameObjects = this.cbPushoverSame.Checked;
                this.cam.MQTTSameObjects = this.cbMQTTSame.Checked;
            }
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void linkLabelMqttSettings_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            using (Frm_MQTTSettings frm = new Frm_MQTTSettings())
            {

                frm.cam = this.cam;

                frm.tb_ServerPort.Text = AppSettings.Settings.mqtt_serverandport;
                frm.cb_UseTLS.Checked = AppSettings.Settings.mqtt_UseTLS;
                frm.tb_Password.Text = AppSettings.Settings.mqtt_password;
                frm.tb_Username.Text = AppSettings.Settings.mqtt_username;
                frm.tb_ClientID.Text = AppSettings.Settings.mqtt_clientid;

                frm.tb_LWTTopic.Text = AppSettings.Settings.mqtt_LastWillTopic;
                frm.tb_LWTPayload.Text = AppSettings.Settings.mqtt_LastWillPayload;

                frm.tb_Topic.Text = this.tb_MQTT_Topic.Text.Trim();
                frm.tb_Payload.Text = this.tb_MQTT_Payload.Text.Trim();

                frm.cb_Retain.Checked = this.cam.Action_mqtt_retain_message;

                if (frm.ShowDialog() == DialogResult.OK)
                {

                    AppSettings.Settings.mqtt_UseTLS = frm.cb_UseTLS.Checked;
                    AppSettings.Settings.mqtt_username = frm.tb_Username.Text.Trim();
                    AppSettings.Settings.mqtt_serverandport = frm.tb_ServerPort.Text.Trim();
                    AppSettings.Settings.mqtt_password = frm.tb_Password.Text.Trim();
                    AppSettings.Settings.mqtt_clientid = frm.tb_ClientID.Text.Trim();

                    AppSettings.Settings.mqtt_LastWillTopic = frm.tb_LWTTopic.Text.Trim();
                    AppSettings.Settings.mqtt_LastWillPayload = frm.tb_LWTPayload.Text.Trim();

                    this.tb_MQTT_Payload.Text = frm.tb_Payload.Text.Trim();
                    this.tb_MQTT_Topic.Text = frm.tb_Topic.Text.Trim();

                    this.cam.Action_mqtt_retain_message = frm.cb_Retain.Checked;

                    AppSettings.SaveAsync();
                    NotifyServices.RaiseMqttChanged();

                }
            }
        }

        private async void btTest_Click(object sender, EventArgs e)
        {
            this.btnCancel.Enabled = false;
            this.btnSave.Enabled = false;
            this.btTest.Enabled = false;
            try
            {
                using (Global_GUI.CursorWait cw = new Global_GUI.CursorWait())
                {
                    Log("----------------------- TESTING TRIGGERS ----------------------------");

                    if (!string.IsNullOrEmpty(this.cam.last_image_file_with_detections) && File.Exists(this.cam.last_image_file_with_detections))
                    {
                        //test by copying the file as a new file into the watched folder'
                        string folder = Path.GetDirectoryName(this.cam.last_image_file_with_detections);
                        string filename = Path.GetFileNameWithoutExtension(this.cam.last_image_file_with_detections);
                        filename = filename.GetWord("", "_AITOOLTEST_");

                        string ext = Path.GetExtension(this.cam.last_image_file_with_detections);
                        string testfile = Path.Combine(folder, $"{filename}_AITOOLTEST_{DateTime.Now.TimeOfDay.TotalSeconds.Round(0)}{ext}");
                        File.Copy(this.cam.last_image_file_with_detections, testfile, true);
                        string str = "Created test image file based on last detected object for the camera: " + testfile;
                        Log(str);
                        MessageBox.Show(str, "", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        //do a generic test of the trigger
                        //bool result = await AITOOL.Trigger(cam, null, true);
                        bool result = await AITOOL.TriggerActionQueue.AddTriggerActionAsync(TriggerType.All, this.cam, null, null, true, true, null, "");

                        if (result)
                        {
                            MessageBox.Show($"Succeeded! See log for details.", "", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        else
                        {
                            MessageBox.Show($"Failed. See log for details.", "", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }

                    }

                    Log("---------------------- DONE TESTING TRIGGERS -------------------------");
                }
            }
            catch { }
            finally
            {
                this.btnCancel.Enabled = true;
                this.btnSave.Enabled = true;
                this.btTest.Enabled = true;

            }

        }

        private void label3_Click(object sender, EventArgs e)
        {
            //MessageBox.Show(AITOOL.ReplaceParams(this.cam, null, null, this.label3.Text));
        }

        private void cb_mergeannotations_CheckedChanged(object sender, EventArgs e)
        {
            if (this.cb_mergeannotations.Checked)
                this.tb_jpeg_merge_quality.Enabled = true;
            else
                this.tb_jpeg_merge_quality.Enabled = false;

        }

        private void cb_Pushover_Enabled_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxPushover, (CheckBox)sender);
            this.UpdateSameLinks();
        }

        private void cb_telegram_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxTelegram, (CheckBox)sender);
            this.UpdateSameLinks();
        }

        private void cb_MQTT_enabled_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxMQTT, (CheckBox)sender);
            this.UpdateSameLinks();
        }

        private void cb_PlaySound_CheckedChanged(object sender, EventArgs e)
        {
            tb_Sounds.Enabled = cb_PlaySound.Checked;
            tb_sound_cooldown.Enabled = cb_PlaySound.Checked;
        }

        private void cb_RunProgram_CheckedChanged(object sender, EventArgs e)
        {
            tb_RunExternalProgram.Enabled = cb_RunProgram.Checked;
            tb_RunExternalProgramArgs.Enabled = cb_RunProgram.Checked;
        }

        private void cb_copyAlertImages_CheckedChanged(object sender, EventArgs e)
        {
            tb_network_folder.Enabled = cb_copyAlertImages.Checked;
            tb_network_folder_filename.Enabled = cb_copyAlertImages.Checked;
        }

        private void tb_DetectionFormat_TextChanged(object sender, EventArgs e)
        {
            Updateformat();
        }

        private void tb_ConfidenceFormat_TextChanged(object sender, EventArgs e)
        {
            Updateformat();
        }

        private void Updateformat()
        {
            try
            {
                lbl_Confidence.Text = string.Format(tb_ConfidenceFormat.Text.Trim(), 99.123);
                if (!string.IsNullOrEmpty(tb_ConfidenceFormat.Text.Trim()))
                    AppSettings.Settings.DisplayPercentageFormat = tb_ConfidenceFormat.Text.Trim();

                lbl_Confidence.ForeColor = Color.DarkGreen;
                lbl_DetectionFormat.Text = AITOOL.ReplaceParams(cam, null, null, tb_DetectionFormat.Text, Global.IPType.Path);
                lbl_DetectionFormat.Text = lbl_DetectionFormat.Text.Replace("[]", "").Replace("()", "").Replace("   ", " ").Replace("  ", " ");
            }
            catch (Exception)
            {
                lbl_Confidence.ForeColor = Color.Red;
            }
        }

        private void bt_variables_Click(object sender, EventArgs e)
        {
            try
            {
                string vars = "[Camera];[Prefix];[CamInputFolder];[InputFolder];[ImagePath];[ImagePathEscaped];[ImageFilename];[ImageFilenameNoExt];[Username];[Password];[BlueIrisServerIP];[BlueIrisURL];[SummaryNonEscaped];[Summary];[Detection];[Label];[Detail];[DetailEscaped];[Result];[Position];[Confidence];[Detections];[Confidences];[SummaryJson];[DetectionsJson];[AllJson];[PercentOfImage];%DATE%;%TIME%;%DATETIME%;%TEMP%;%APPDATA%;%USERPROFILE%;%USERNAME%";
                List<string> varlist = vars.SplitStr(";");
                List<ClsProp> props = new List<ClsProp>();
                foreach (var varitm in varlist)
                {
                    string value = AITOOL.ReplaceParams(cam, null, null, varitm, Global.IPType.URL);
                    props.Add(new ClsProp(varitm, value));
                }
                using (Frm_Variables frm = new Frm_Variables())
                {
                    frm.props = props;
                    frm.ShowDialog();
                }

            }
            catch (Exception ex)
            {

                MessageBox.Show("Error: " + ex.Message);
            }
        }

        private void lbl_DetectionFormat_Click(object sender, EventArgs e)
        {

        }

        private void LnkPushoverObjects_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            using (Frm_RelevantObjects frm = new Frm_RelevantObjects())
            {
                frm.ROMName = $"{cam.Name}\\{cam.PushoverTriggeringObjects.TypeName}";
                frm.ShowDialog(this);
            }
        }

        private void lnkTelegramTriggeringObjects_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            using (Frm_RelevantObjects frm = new Frm_RelevantObjects())
            {
                frm.ROMName = $"{cam.Name}\\{cam.TelegramTriggeringObjects.TypeName}";

                frm.ShowDialog(this);
            }
        }

        private void linkLabel1_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            using (Frm_RelevantObjects frm = new Frm_RelevantObjects())
            {
                frm.ROMName = $"{cam.Name}\\{cam.MQTTTriggeringObjects.TypeName}";
                frm.ShowDialog(this);
            }
        }

        private void cb_TriggerURLEnabled_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxUrlTrigger, cb_UrlTriggerEnabled);
        }

        private void cb_CancelURLEnabled_CheckedChanged(object sender, EventArgs e)
        {
            Global_GUI.GroupboxEnableDisable(groupBoxUrlCancel, cb_UrlCancelEnabled);

        }

        private void checkBox1_CheckedChanged(object sender, EventArgs e)
        {

        }

        private void cb_queue_actions_CheckedChanged(object sender, EventArgs e)
        {

        }
    }
}
