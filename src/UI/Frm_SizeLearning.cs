using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

using static AITool.AITOOL;

namespace AITool
{
    //Size Learning: per camera, start/stop learning the main objects' Min % / Max %, and see at any time what has
    //been learned, with the 5 largest and 5 smallest sizes of each object. A picture can be opened (with its box
    //drawn) and marked as wrong, which leaves it out and works the limits out again.
    public class Frm_SizeLearning : Form
    {
        private readonly Shell shell;
        private readonly ComboBox cbCam = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        private readonly CheckBox chkLearn = new CheckBox { Text = "Learn size limits for", AutoSize = true, Margin = new Padding(12, 6, 0, 0) };
        private readonly NumericUpDown numDays = new NumericUpDown { Minimum = 1, Maximum = 90, Value = 7, Width = 50 };
        private readonly Label lblStatus = new Label { AutoSize = true, Margin = new Padding(12, 6, 0, 0), ForeColor = Color.DarkGreen };
        private readonly NumericUpDown numMaxMargin = new NumericUpDown { Minimum = 0, Maximum = 200, DecimalPlaces = 0, Width = 50 };
        private readonly NumericUpDown numMinMargin = new NumericUpDown { Minimum = 0, Maximum = 90, DecimalPlaces = 0, Width = 50 };
        private readonly NumericUpDown numTrim = new NumericUpDown { Minimum = 0, Maximum = 20, DecimalPlaces = 1, Width = 50 };
        private readonly NumericUpDown numMinDet = new NumericUpDown { Minimum = 1, Maximum = 5000, Width = 60 };
        private readonly ComboBox cbSort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        private readonly ListView lvObjects = NewList();
        private readonly ListView lvLargest = NewList();
        private readonly ListView lvSmallest = NewList();
        private List<LearnedObject> learned = new List<LearnedObject>();
        private bool loading = false;
        private const int ShowCount = 5;

        private static ListView NewList() => new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill, GridLines = true };

        public Frm_SizeLearning(Shell shell, string cameraName = null)
        {
            this.shell = shell;
            this.Text = "Size Learning";
            this.Name = "Frm_SizeLearning";
            this.Size = new Size(1000, 680);
            this.StartPosition = FormStartPosition.CenterParent;
            this.Font = new Font("Segoe UI", 9F);

            //---- top: camera, learning on/off, margins ----
            FlowLayoutPanel row1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 6, 6, 0), WrapContents = true };
            row1.Controls.Add(new Label { Text = "Camera:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            row1.Controls.Add(this.cbCam);
            row1.Controls.Add(this.chkLearn);
            row1.Controls.Add(this.numDays);
            row1.Controls.Add(new Label { Text = "days", AutoSize = true, Margin = new Padding(2, 6, 0, 0) });
            row1.Controls.Add(this.lblStatus);

            FlowLayoutPanel row2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 2, 6, 4), WrapContents = true };
            Button btStartAll = new Button { Text = "Start all cameras", AutoSize = true };
            Button btStopAll = new Button { Text = "Stop all cameras", AutoSize = true };
            Button btRefresh = new Button { Text = "Refresh", AutoSize = true };
            Button btApply = new Button { Text = "Set these limits now", AutoSize = true };
            row2.Controls.Add(btStartAll);
            row2.Controls.Add(btStopAll);
            row2.Controls.Add(new Label { Text = "  Max = largest +", AutoSize = true, Margin = new Padding(6, 8, 0, 0) });
            row2.Controls.Add(this.numMaxMargin);
            row2.Controls.Add(new Label { Text = "%   Min = smallest -", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
            row2.Controls.Add(this.numMinMargin);
            row2.Controls.Add(new Label { Text = "%   Leave out top/bottom", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
            row2.Controls.Add(this.numTrim);
            row2.Controls.Add(new Label { Text = "%   Needs", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
            row2.Controls.Add(this.numMinDet);
            row2.Controls.Add(new Label { Text = "detections", AutoSize = true, Margin = new Padding(0, 8, 6, 0) });
            row2.Controls.Add(btRefresh);
            row2.Controls.Add(btApply);
            row2.Controls.Add(new Label { Text = "  Sort:", AutoSize = true, Margin = new Padding(6, 8, 0, 0) });
            row2.Controls.Add(this.cbSort);
            this.cbSort.Items.AddRange(new object[] { "Alphabetical", "Active first" });

            ToolTip tips = new ToolTip();
            tips.SetToolTip(this.chkLearn, "While learning, this camera's Min % / Max % don't block its main objects, and are set from the sizes seen.\r\nIt switches itself off after the number of days.");
            tips.SetToolTip(btApply, "Set the learned Min % / Max % on this camera's objects now (objects with enough detections)");
            tips.SetToolTip(this.numMaxMargin, "Max % = the largest size seen plus this % of it (e.g. 10: 61.2% becomes 67.3%)");
            tips.SetToolTip(this.numMinMargin, "Min % = the smallest size seen minus this % of it (e.g. 10: 1.49% becomes 1.34%)");
            tips.SetToolTip(this.numTrim, "Leaves out this % of the largest and smallest sizes, so one odd detection doesn't set a limit");

            //---- middle: objects; bottom: 5 largest / 5 smallest ----
            foreach (string c in new[] { "Object", "Time range", "Detections", "Smallest seen", "Largest seen", "Min % now", "Min % learned", "Max % now", "Max % learned" })
                this.lvObjects.Columns.Add(c, c == "Object" ? 140 : c == "Time range" ? 130 : 95);
            foreach (ListView lv in new[] { this.lvLargest, this.lvSmallest })
            {
                lv.Columns.Add("Size %", 70);
                lv.Columns.Add("Date", 130);
                lv.Columns.Add("Picture", 260);
                lv.DoubleClick += (o, a) => this.OpenSelected((ListView)o);
            }

            GroupBox gLarge = new GroupBox { Text = $"{ShowCount} largest (double-click to see it)", Dock = DockStyle.Fill };
            GroupBox gSmall = new GroupBox { Text = $"{ShowCount} smallest (double-click to see it)", Dock = DockStyle.Fill };
            Button btWrongL = new Button { Text = "Mark as wrong", Dock = DockStyle.Bottom, Height = 28 };
            Button btWrongS = new Button { Text = "Mark as wrong", Dock = DockStyle.Bottom, Height = 28 };
            gLarge.Controls.Add(this.lvLargest);
            gLarge.Controls.Add(btWrongL);
            gSmall.Controls.Add(this.lvSmallest);
            gSmall.Controls.Add(btWrongS);
            TableLayoutPanel bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            bottom.Controls.Add(gLarge, 0, 0);
            bottom.Controls.Add(gSmall, 1, 0);

            SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(this.lvObjects);
            split.Panel2.Controls.Add(bottom);

            this.Controls.Add(split);
            this.Controls.Add(row2);
            this.Controls.Add(row1);
            this.Shown += (o, a) => { try { split.SplitterDistance = Math.Max(120, split.Height / 2 - 20); } catch { } };

            //---- values and events ----
            this.loading = true;
            this.numMaxMargin.Value = (decimal)Math.Round(Math.Max(0, Math.Min(200, AppSettings.Settings.LearnSizesMaxMargin)));
            this.numMinMargin.Value = (decimal)Math.Max(0, Math.Min(90, AppSettings.Settings.LearnSizesMinMarginPercent));
            this.numTrim.Value = (decimal)Math.Max(0, Math.Min(20, AppSettings.Settings.LearnSizesTrimPercent));
            this.numMinDet.Value = Math.Max(1, Math.Min(5000, AppSettings.Settings.LearnSizesMinDetections));
            this.cbSort.SelectedIndex = AppSettings.Settings.LearnSizesActiveFirst ? 1 : 0;
            foreach (Camera c in AppSettings.Settings.CameraList.OrderBy(x => x.Name))
                this.cbCam.Items.Add(c.Name);
            int sel = cameraName.IsNotEmpty() ? this.cbCam.Items.IndexOf(cameraName) : -1;
            this.cbCam.SelectedIndex = sel >= 0 ? sel : (this.cbCam.Items.Count > 0 ? 0 : -1);
            this.loading = false;

            this.cbCam.SelectedIndexChanged += async (o, a) => await this.RefreshAsync();
            this.chkLearn.CheckedChanged += async (o, a) => await this.LearnChangedAsync();
            this.numDays.ValueChanged += async (o, a) => { if (!this.loading) { Camera c = this.Cam; if (c != null && c.LearnSizes) { c.LearnSizesDays = (int)this.numDays.Value; this.Save(); } await this.RefreshAsync(); } };
            foreach (NumericUpDown n in new[] { this.numMaxMargin, this.numMinMargin, this.numTrim, this.numMinDet })
                n.ValueChanged += async (o, a) => { if (!this.loading) { this.SaveMargins(); await this.RefreshAsync(); } };
            btRefresh.Click += async (o, a) => await this.RefreshAsync();
            this.cbSort.SelectedIndexChanged += async (o, a) => { if (!this.loading) { AppSettings.Settings.LearnSizesActiveFirst = this.cbSort.SelectedIndex == 1; this.Save(); await this.RefreshAsync(); } };
            tips.SetToolTip(this.cbSort, "Active first: switched-on objects with detections (most first), then switched-on objects with none yet, then switched-off objects");
            btApply.Click += async (o, a) => await this.ApplyAsync(false);
            btStartAll.Click += async (o, a) => await this.AllAsync(true);
            btStopAll.Click += async (o, a) => await this.AllAsync(false);
            btWrongL.Click += async (o, a) => await this.MarkWrongAsync(this.lvLargest);
            btWrongS.Click += async (o, a) => await this.MarkWrongAsync(this.lvSmallest);
            this.lvObjects.SelectedIndexChanged += (o, a) => this.ShowSizes();
            this.Load += async (o, a) => await this.RefreshAsync();
        }

        private Camera Cam => this.cbCam.SelectedItem == null ? null : AppSettings.Settings.CameraList.FirstOrDefault(c => c.Name == (string)this.cbCam.SelectedItem);

        public void SelectCamera(string name)
        {
            int i = this.cbCam.Items.IndexOf(name);
            if (i >= 0)
                this.cbCam.SelectedIndex = i;
        }

        private void SaveMargins()
        {
            AppSettings.Settings.LearnSizesMaxMargin = (double)this.numMaxMargin.Value;
            AppSettings.Settings.LearnSizesMinMarginPercent = (double)this.numMinMargin.Value;
            AppSettings.Settings.LearnSizesTrimPercent = (double)this.numTrim.Value;
            AppSettings.Settings.LearnSizesMinDetections = (int)this.numMinDet.Value;
            this.Save();
        }

        private void Save()
        {
            AppSettings.SaveAsync(true);
        }

        private async Task LearnChangedAsync()
        {
            if (this.loading)
                return;
            Camera cam = this.Cam;
            if (cam == null)
                return;
            if (this.chkLearn.Checked && !cam.LearnSizes)
                SizeLearner.Start(cam, (int)this.numDays.Value);
            else if (!this.chkLearn.Checked && cam.LearnSizes)
            {
                List<LearnedObject> l = await Task.Run(() => SizeLearner.Analyse(cam));
                SizeLearner.Apply(l);
                SizeLearner.Stop(cam, "switched off in Size Learning");
            }
            this.Save();
            await this.RefreshAsync();
        }

        private async Task AllAsync(bool start)
        {
            string what = start ? $"Start learning size limits on ALL cameras for {this.numDays.Value} days?\r\n\r\nWhile learning, their Min % / Max % won't block detections, so you may get more alerts until it finishes."
                                : "Stop learning on all cameras? The limits learned so far are set first.";
            if (MessageBox.Show(this, what, "Size Learning", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            foreach (Camera cam in AppSettings.Settings.CameraList)
            {
                if (start && !cam.LearnSizes)
                    SizeLearner.Start(cam, (int)this.numDays.Value);
                else if (!start && cam.LearnSizes)
                {
                    List<LearnedObject> l = await Task.Run(() => SizeLearner.Analyse(cam));
                    SizeLearner.Apply(l);
                    SizeLearner.Stop(cam, "all cameras stopped in Size Learning");
                }
            }
            this.Save();
            await this.RefreshAsync();
        }

        private async Task ApplyAsync(bool quiet)
        {
            Camera cam = this.Cam;
            if (cam == null)
                return;
            List<string> changes = SizeLearner.Apply(this.learned);
            if (changes.Count > 0)
                this.Save();
            if (!quiet)
                MessageBox.Show(this, changes.Count == 0 ? "Nothing to change: the limits already match (or no object has enough detections yet)." : string.Join("\r\n", changes), "Size Learning", MessageBoxButtons.OK, MessageBoxIcon.Information);
            await this.RefreshAsync();
        }

        public async Task RefreshAsync()
        {
            if (this.loading || this.IsDisposed)
                return;
            Camera cam = this.Cam;
            if (cam == null)
                return;

            this.loading = true;
            try
            {
                this.chkLearn.Checked = cam.LearnSizes;
                if (cam.LearnSizes)
                    this.numDays.Value = Math.Max(1, Math.Min(90, cam.LearnSizesDays));
            }
            finally { this.loading = false; }

            DateTime? since = cam.LearnSizes ? (DateTime?)null : DateTime.Now.AddDays(-(double)this.numDays.Value);
            if (cam.LearnSizes)
            {
                DateTime end = SizeLearner.EndTime(cam);
                double left = Math.Max(0, (end - DateTime.Now).TotalDays);
                this.lblStatus.ForeColor = Color.DarkOrange;
                this.lblStatus.Text = $"Learning since {cam.LearnSizesStart:g}: finishes {end:g} ({left:0.#} days left). Min % / Max % don't block detections until then.";
            }
            else
            {
                this.lblStatus.ForeColor = Color.DarkGreen;
                this.lblStatus.Text = $"Not learning. Showing the sizes from the last {this.numDays.Value} days of History.";
            }

            LearnedObject was = this.lvObjects.SelectedItems.Count > 0 ? this.lvObjects.SelectedItems[0].Tag as LearnedObject : null;
            string selName = was != null ? was.Name + "|" + was.TimeRange : null;
            this.UseWaitCursor = true;
            try
            {
                this.learned = await Task.Run(() => SizeLearner.Analyse(cam, since));
            }
            catch (Exception ex)
            {
                Log("Error: Size learning: " + ex.Msg());
                this.learned = new List<LearnedObject>();
            }
            finally { this.UseWaitCursor = false; }

            //alphabetical, or active first: switched on with detections (most first), then switched on with none yet,
            //then switched off - each alphabetically after that
            IEnumerable<LearnedObject> ordered = this.learned.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.TimeRange);
            if (this.cbSort.SelectedIndex == 1)
                ordered = this.learned.OrderBy(x => !x.RO.Enabled ? 2 : x.Count > 0 ? 0 : 1).ThenByDescending(x => x.RO.Enabled ? x.Count : 0).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.TimeRange);

            this.lvObjects.BeginUpdate();
            this.lvObjects.Items.Clear();
            foreach (LearnedObject lo in ordered)
            {
                ListViewItem it = new ListViewItem(new[]
                {
                    lo.RO.Enabled ? lo.Name : lo.Name + " (off)", lo.TimeRange, lo.Count.ToString(),
                    lo.EdgeMin.HasValue ? lo.EdgeMin + "%" : "",
                    lo.EdgeMax.HasValue ? lo.EdgeMax + "%" : "",
                    lo.RO.PredSizeMinPercentOfImage + "%",
                    lo.NewMin.HasValue ? lo.NewMin + "%" : (lo.Count > 0 ? $"needs {AppSettings.Settings.LearnSizesMinDetections}" : ""),
                    lo.RO.PredSizeMaxPercentOfImage + "%",
                    lo.NewMax.HasValue ? lo.NewMax + "%" : ""
                })
                { Tag = lo };
                if (lo.NewMin.HasValue && (lo.NewMin.Value != Math.Round(lo.RO.PredSizeMinPercentOfImage, 2) || lo.NewMax.Value != Math.Round(lo.RO.PredSizeMaxPercentOfImage, 2)))
                    it.ForeColor = Color.DarkOrange;   //learned limits differ from the current ones
                else if (!lo.RO.Enabled)
                    it.ForeColor = Color.Gray;   //switched off in the camera's relevant objects
                this.lvObjects.Items.Add(it);
                if (selName != null && selName == lo.Name + "|" + lo.TimeRange)
                    it.Selected = true;
            }
            this.lvObjects.EndUpdate();
            if (this.lvObjects.SelectedItems.Count == 0 && this.lvObjects.Items.Count > 0)
            {
                ListViewItem first = this.lvObjects.Items.Cast<ListViewItem>().FirstOrDefault(i => ((LearnedObject)i.Tag).Count > 0) ?? this.lvObjects.Items[0];
                first.Selected = true;
            }
            this.ShowSizes();
        }

        private void ShowSizes()
        {
            LearnedObject lo = this.lvObjects.SelectedItems.Count > 0 ? (LearnedObject)this.lvObjects.SelectedItems[0].Tag : null;
            Fill(this.lvLargest, lo?.Largest(ShowCount));
            Fill(this.lvSmallest, lo?.Smallest(ShowCount));
        }

        private static void Fill(ListView lv, List<LearnedSize> sizes)
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            if (sizes != null)
            {
                foreach (LearnedSize s in sizes)
                    lv.Items.Add(new ListViewItem(new[] { Math.Round(s.Percent, 2) + "%", s.Date.ToString("g"), Path.GetFileName(s.Hist.Filename) }) { Tag = s });
            }
            lv.EndUpdate();
        }

        private static LearnedSize Selected(ListView lv) => lv.SelectedItems.Count > 0 ? (LearnedSize)lv.SelectedItems[0].Tag : null;

        private async Task MarkWrongAsync(ListView lv)
        {
            LearnedSize s = Selected(lv);
            if (s == null)
            {
                MessageBox.Show(this, "Click a picture in the list first.", "Size Learning", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<ClsPrediction> preds = s.Hist.Predictions();
            string label = s.Index < preds.Count ? preds[s.Index].Label : "object";
            if (MessageBox.Show(this, $"Mark the {label} ({Math.Round(s.Percent, 2)}%) in {Path.GetFileName(s.Hist.Filename)} as wrongly relevant?\r\n\r\nIt's left out of the sizes, and the limits are worked out again.", "Size Learning", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            this.shell.MarkObjectAsWrong(s.Hist, s.Index);
            await Task.Delay(300);
            await this.RefreshAsync();
            Camera cam = this.Cam;
            if (cam != null && cam.LearnSizes)
                await this.ApplyAsync(true);
        }

        //Opens the picture with the object's box drawn on it (like the size report)
        private void OpenSelected(ListView lv)
        {
            LearnedSize s = Selected(lv);
            if (s == null)
                return;
            string file = s.Hist.Filename;
            if (!File.Exists(file))
            {
                string kept = SizeRecords.KeptPath(file);
                if (File.Exists(kept))
                    file = kept;
                else
                {
                    MessageBox.Show(this, $"The picture isn't there any more:\r\n{s.Hist.Filename}", "Size Learning", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            try
            {
                List<ClsPrediction> preds = s.Hist.Predictions();
                string folder = Path.Combine(Path.GetTempPath(), "AITool size learning");
                Directory.CreateDirectory(folder);
                string outFile = Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + " box.jpg");
                using (Image src = Image.FromFile(file))
                using (Bitmap bmp = new Bitmap(src))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    for (int i = 0; i < preds.Count; i++)
                    {
                        ClsPrediction p = preds[i];
                        double sx = p.ImageWidth > 0 ? bmp.Width / p.ImageWidth : 1;
                        double sy = p.ImageHeight > 0 ? bmp.Height / p.ImageHeight : 1;
                        RectangleF r = new RectangleF((float)(p.XMin * sx), (float)(p.YMin * sy), (float)((p.XMax - p.XMin) * sx), (float)((p.YMax - p.YMin) * sy));
                        bool mine = i == s.Index;
                        using (Pen pen = new Pen(mine ? Color.Yellow : Color.DeepSkyBlue, mine ? 4 : 2))
                            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                        using (Font f = new Font("Segoe UI", Math.Max(10, bmp.Height / 50), FontStyle.Bold))
                        using (SolidBrush b = new SolidBrush(mine ? Color.Yellow : Color.DeepSkyBlue))
                            g.DrawString($"{p.Label} {Math.Round(p.PercentOfImage, 2)}%", f, b, r.X, Math.Max(0, r.Y - f.Height - 2));
                    }
                    bmp.Save(outFile, System.Drawing.Imaging.ImageFormat.Jpeg);
                }
                Global.OpenWithWindows(outFile);
            }
            catch (Exception ex)
            {
                Log("Error: Size learning: opening picture: " + ex.Msg());
                Global.OpenWithWindows(file);
            }
        }
    }
}
