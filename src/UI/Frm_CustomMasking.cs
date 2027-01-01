using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using static AITool.AITOOL;

namespace AITool
{
    public partial class Frm_CustomMasking : Form
    {
        public Camera Cam { get; set; }
        private Bitmap _transparentLayer, _cameraLayer, _inProgessLayer;
        private string _maskfilename { get; set; } = "";
        private const float DEFAULT_OPACITY = .5f;
        public int BrushSize { get; set; }
        private bool _drawing = false;

        private ImageResItem _imageRes = null;
        //brush drawing
        private PointHistory _currentPoints = new PointHistory(); //Contains all points since the mouse down event fired. Draw all points at once in Paint method. Prevents tearing and performance issues
        //Erase: the brush or rectangle takes the mask away instead of adding it (the Erase tick box,
        //or drag with the RIGHT mouse button)
        private CheckBox cbErase;
        private bool _erasing = false;
        private List<PointHistory> _allPointLists = new List<PointHistory>();  //History of all points. Reserved for future undo feature

        //rectangle drawing
        private Point _startRectanglePoint = Point.Empty;      // mouse-down position 
        private Point _currentRectanglePoint = Point.Empty;    // current mouse position 


        //Which mask is being edited: "" = the camera's normal mask (applies to everything), or an object name (applies to that object only)
        private string _maskObject = "";
        private bool _dirty = false;
        private ComboBox cbMaskFor;
        private bool _changingMaskFor = false;

        public Frm_CustomMasking()
        {
            this.InitializeComponent();
            this.AddMaskForBar();
        }

        private class MaskForItem
        {
            public string Name = "";   //"" = everything
            public string Text = "";
            public override string ToString() => this.Text;
        }

        //"Mask for:" choice above the picture: the normal mask, or a mask for one object only
        private void AddMaskForBar()
        {
            Label lbl = new Label { Text = "Mask for:", AutoSize = true, Location = new Point(4, 9) };
            this.cbMaskFor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(70, 5), Width = 240 };
            //Save this mask and keep the editor open, e.g. to go on to another object's mask
            //  It sits with Clear / OK / Cancel at the bottom, the same size and 12px gap, just left of Clear
            Button btnSaveHere = new Button
            {
                Text = "Save",
                Size = this.btnClear.Size,
                Location = new Point(this.btnClear.Left - (this.btnSave.Left - this.btnClear.Left), this.btnClear.Top),
                Anchor = this.btnClear.Anchor,
                TabIndex = this.btnClear.TabIndex,
            };
            new ToolTip().SetToolTip(btnSaveHere, "Save this mask and keep the window open");
            btnSaveHere.Click += (o, a) =>
            {
                string what = this._maskObject == "" ? "everything" : $"'{this._maskObject}'";
                if (this._transparentLayer == null)
                {
                    MessageBox.Show(this, "There's nothing to save: no picture is loaded.", "Custom Masking", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (this.SaveCurrentMask())
                {
                    this.FillMaskForList();   //update "has a mask"
                    this.Text = this.Text.Split(new[] { "  (saved" }, StringSplitOptions.None)[0] + $"  (saved {DateTime.Now:HH:mm:ss})";
                }
                else
                    MessageBox.Show(this, $"Couldn't save the mask for {what}. See the log for why.", "Custom Masking", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Label hint = new Label
            {
                AutoSize = true,
                Location = new Point(320, 9),
                ForeColor = Color.DimGray,
                Text = "Everything = the normal mask. An object's own mask masks only that object; All vehicles masks every vehicle type.",
            };
            this.cbMaskFor.SelectedIndexChanged += this.cbMaskFor_SelectedIndexChanged;
            this.Controls.Add(lbl);
            this.Controls.Add(this.cbMaskFor);
            this.Controls.Add(btnSaveHere);
            this.Controls.Add(hint);

            //make room above the picture
            this.panel1.Top += 30;
            this.panel1.Height -= 30;
        }

        private void FillMaskForList()
        {
            this._changingMaskFor = true;
            try
            {
                this.cbMaskFor.Items.Clear();
                string main = this.Cam.GetMaskFile(false, null, this._imageRes);
                this.cbMaskFor.Items.Add(new MaskForItem { Name = "", Text = "Everything (normal mask)" + (File.Exists(main) ? "" : "  - none yet") });

                List<string> names = new List<string>();
                if (this.Cam?.DefaultTriggeringObjects?.ObjectList != null)
                    foreach (ClsRelevantObject ro in this.Cam.DefaultTriggeringObjects.ObjectList)
                        if (!string.IsNullOrWhiteSpace(ro?.Name) && !names.Exists(n => n.Equals(ro.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                            names.Add(ro.Name.Trim());

                //one mask for every vehicle type: car, truck, bus, motorcycle, bicycle, van...
                bool hasAll = File.Exists(Camera.ObjectMaskPath(main, Camera.AllVehiclesMask));
                this.cbMaskFor.Items.Add(new MaskForItem { Name = Camera.AllVehiclesMask, Text = "All vehicles (car, truck, bus, motorcycle...)" + (hasAll ? "  - has a mask" : "") });
                names.RemoveAll(n => n.Equals(Camera.AllVehiclesMask, StringComparison.OrdinalIgnoreCase));

                foreach (string n in names)
                {
                    bool has = File.Exists(Camera.ObjectMaskPath(main, n));
                    this.cbMaskFor.Items.Add(new MaskForItem { Name = n, Text = $"{n} only" + (has ? "  - has a mask" : "") });
                }

                int sel = 0;
                for (int i = 0; i < this.cbMaskFor.Items.Count; i++)
                    if (((MaskForItem)this.cbMaskFor.Items[i]).Name.Equals(this._maskObject, StringComparison.OrdinalIgnoreCase))
                        sel = i;
                this.cbMaskFor.SelectedIndex = sel;
            }
            finally
            {
                this._changingMaskFor = false;
            }
        }

        private void cbMaskFor_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this._changingMaskFor || !(this.cbMaskFor.SelectedItem is MaskForItem item) || item.Name.Equals(this._maskObject, StringComparison.OrdinalIgnoreCase))
                return;

            if (this._dirty)
            {
                DialogResult dr = MessageBox.Show(this, $"Save the changes to the mask for {(this._maskObject == "" ? "everything" : $"'{this._maskObject}'")} first?", "Custom Masking", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel)
                {
                    this.FillMaskForList();   //back to the mask being edited
                    return;
                }
                if (dr == DialogResult.Yes)
                    this.SaveCurrentMask();
            }

            this._maskObject = item.Name;
            this._dirty = false;
            this._allPointLists.Clear();
            this._transparentLayer = null;
            this._inProgessLayer = null;
            this.pbMaskImage.Tag = null;   //makes ShowImage load the chosen mask
            this.UpdateMaskFile();
        }

        /********************* Start EVENT section*************************************/

        private void Frm_CustomMasking_Load(object sender, EventArgs e)
        {
            Global_GUI.RestoreWindowState(this);

            this.SetupEraseOption();

            UpdateRes();

            UpdateMaskFile();

            this.FillMaskForList();

        }

        private void UpdateMaskFile()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            try
            {


                string main = this.Cam.GetMaskFile(false, null, this._imageRes);
                this._maskfilename = string.IsNullOrEmpty(this._maskObject) ? main : Camera.ObjectMaskPath(main, this._maskObject);
                this.Text = "Custom Masking - " + (string.IsNullOrEmpty(this._maskObject) ? "everything" : $"'{this._maskObject}' only") + " - " + this._maskfilename;

                if (!File.Exists(this._maskfilename))
                    this.Text += " (Missing)";

                this.BrushSize = this.Cam.mask_brush_size;
                this.numBrushSize.Value = this.Cam.mask_brush_size;
                this.ShowImage();

            }
            catch (Exception ex)
            {
                AITOOL.Log($"Error: {ex.Msg()}");
            }

        }

        private void UpdateRes()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            cbResolution.Items.Clear();
            foreach (ImageResItem res in this.Cam.ImageResolutions)
            {
                cbResolution.Items.Add(res);
            }

            if (cbResolution.Items.Count > 0)
            {
                cbResolution.SelectedIndex = 0;
                if (cbResolution.SelectedValue != null)
                    this._imageRes = (ImageResItem)cbResolution.SelectedValue;

            }

        }

        private async void linkLabelScan_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            linkLabelScan.Text = "Scanning 60 secs...";
            linkLabelScan.Enabled = false;
            linkLabelScan.Update();
            await this.Cam.ScanImagesAsync();
            linkLabelScan.Text = "Scan";
            linkLabelScan.Update();
            linkLabelScan.Enabled = true;

            this.UpdateRes();
            this.UpdateMaskFile();


        }

        private void cbResolution_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void ShowImage()
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.
            try
            {
                string lastimage = "";

                if (this._imageRes == null && this.Cam.ImageResolutions.Count > 0)
                    this._imageRes = this.Cam.ImageResolutions[0];

                if (this._imageRes != null)
                    lastimage = this._imageRes.LastFileName;

                //first check for saved image in cameras folder. If doesn't exist load the last camera image.
                if (this.pbMaskImage.Tag == null || !string.Equals(this.pbMaskImage.Tag.ToString(), lastimage, StringComparison.OrdinalIgnoreCase))
                {
                    this.pbMaskImage.Tag = lastimage;

                    if ((!string.IsNullOrWhiteSpace(lastimage)) && (File.Exists(lastimage)))
                    {
                        this._cameraLayer = new Bitmap(lastimage);

                        //merge layer if masks exist
                        if (File.Exists(this._maskfilename))
                        {
                            using (Bitmap maskLayer = new Bitmap(this._maskfilename))
                            {
                                this.pbMaskImage.Image = this.MergeBitmaps(this._cameraLayer, maskLayer);
                                this._transparentLayer = new Bitmap(this.AdjustImageOpacity(maskLayer, 2f)); // create new bitmap here to prevent file locks and increase to 100% opacity
                            }
                        }
                        else //if there are no masks
                        {
                            this.pbMaskImage.Image = new Bitmap(this._cameraLayer);
                            this._transparentLayer = new Bitmap(this.pbMaskImage.Image.Width, this.pbMaskImage.Image.Height, PixelFormat.Format32bppPArgb);
                        }
                    }
                    else
                    {
                        //lbl_imagefile.ForeColor = Color.Gray;
                        //this.Text += " (Missing)";
                    }
                }

                this.pbMaskImage.Refresh();

            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
            }
        }

        private Bitmap MergeBitmaps(Bitmap cameraImage, Bitmap layer)
        {
            Bitmap newImage = new Bitmap(cameraImage.Width, cameraImage.Height, PixelFormat.Format32bppPArgb);

            using (Graphics g = Graphics.FromImage(newImage))
            {
                g.DrawImage(cameraImage, Point.Empty);
                g.DrawImage(layer, Point.Empty);
            }
            return newImage;
        }

        private Point AdjustZoomMousePosition(Point point)
        {
            //return point;
            if (point == null || point.IsEmpty || this.pbMaskImage.Image == null)
            {
                return point;
            }
            //default to current values
            double xScaled = point.X;
            double yScaled = point.Y;

            //get dimensions of picturebox and scaled image
            double imgWidth = this.pbMaskImage.Image.Width;
            double imgHeight = this.pbMaskImage.Image.Height;
            double picboxWidth = this.pbMaskImage.Width;
            double picboxHeight = this.pbMaskImage.Height;

            double picAspect = picboxWidth / picboxHeight;
            double imgAspect = imgWidth / imgHeight;

            if (picAspect > imgAspect)
            {
                // pictureBox is wider/shorter than the image.
                yScaled = (imgHeight * point.Y / picboxHeight);

                // image fills the height of the PictureBox.
                // Get width.
                double scaledWidth = imgWidth * picboxHeight / imgHeight;
                double dx = (picboxWidth - scaledWidth) / 2;
                xScaled = ((point.X - dx) * imgHeight / picboxHeight);
            }
            else
            {
                // pictureBox is taller/thinner than the image.
                xScaled = (imgWidth * point.X / picboxWidth);

                // image fills the height of the PictureBox.
                // Get height.
                double scaledHeight = imgHeight * picboxWidth / imgWidth;
                double dy = (picboxHeight - scaledHeight) / 2;
                yScaled = ((point.Y - dy) * imgWidth / picboxWidth);
            }

            return new Point(xScaled.ToInt(), yScaled.ToInt());
        }

        private Bitmap AdjustImageOpacity(Image image, float alphaLevel)
        {
            // Initialize the color matrix.
            // Note the value {level} in row 4, column 4. this is for  the alpha channel
            float[][] matrixItems ={
               new float[] {1, 0, 0, 0, 0},
               new float[] {0, 1, 0, 0, 0},
               new float[] {0, 0, 1, 0, 0},
               new float[] {0, 0, 0, alphaLevel, 0},
               new float[] {0, 0, 0, 0, 1}};
            ColorMatrix colorMatrix = new ColorMatrix(matrixItems);

            // Create an ImageAttributes object and set its color matrix.
            ImageAttributes imageAtt = new ImageAttributes();
            imageAtt.SetColorMatrix(colorMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);

            // Now draw the semitransparent bitmap image.
            int iWidth = image.Width;
            int iHeight = image.Height;

            Bitmap newBmp = new Bitmap(image.Width, image.Height);

            using (Graphics g = Graphics.FromImage(newBmp))
            {
                g.DrawImage(
                    image,
                    new Rectangle(0, 0, iWidth, iHeight),  // destination rectangle
                    0.0f,                          // source rectangle x
                    0.0f,                          // source rectangle y
                    iWidth,                        // source rectangle width
                    iHeight,                       // source rectangle height
                    GraphicsUnit.Pixel,
                    imageAtt);
            }
            return newBmp;
        }

        private Rectangle getRectangle()
        {
            if (this._startRectanglePoint != Point.Empty && this._currentRectanglePoint != Point.Empty)
            {
                return new Rectangle(
                    Math.Min(this._startRectanglePoint.X, this._currentRectanglePoint.X),
                    Math.Min(this._startRectanglePoint.Y, this._currentRectanglePoint.Y),
                    Math.Abs(this._startRectanglePoint.X - this._currentRectanglePoint.X),
                    Math.Abs(this._startRectanglePoint.Y - this._currentRectanglePoint.Y));
            }

            else return new Rectangle();
        }

        private Rectangle getScaledRectangle()
        {
            if (this._startRectanglePoint != Point.Empty && this._currentRectanglePoint != Point.Empty)
            {
                Point scaledStart = this.AdjustZoomMousePosition(this._startRectanglePoint);
                Point scaleCurrent = this.AdjustZoomMousePosition(this._currentRectanglePoint);

                return new Rectangle(
                    Math.Min(scaledStart.X, scaleCurrent.X),
                    Math.Min(scaledStart.Y, scaleCurrent.Y),
                    Math.Abs(scaledStart.X - scaleCurrent.X),
                    Math.Abs(scaledStart.Y - scaleCurrent.Y));
            }

            else return new Rectangle();
        }

        private void SetupEraseOption()
        {
            try
            {
                this.cbErase = new CheckBox
                {
                    Text = "Erase",
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(14, 6, 6, 6),
                    Name = "cbErase"
                };
                //The tools row is a fixed width, and Rectangle had a wide gap after it, so Erase went onto a
                //hidden second line. Smaller gaps fit it on the same line; and the row no longer wraps, so
                //nothing can drop out of sight.
                this.label1.Margin = new Padding(8, 0, 6, 0);       //(was 22 on the left)
                this.rbBrush.Margin = new Padding(20, 6, 6, 6);     //(was 55 on the left)
                this.rbRectangle.Margin = new Padding(6, 6, 6, 6);  //(was 55 on the right)
                this.flowLayoutPanel1.WrapContents = false;
                this.flowLayoutPanel1.Controls.Add(this.cbErase);
                this.toolTip1.SetToolTip(this.cbErase, "Ticked: the brush or rectangle removes the mask instead of adding it.\r\nYou can also drag with the RIGHT mouse button to remove, without ticking this.");
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
            }
        }

        //Removes the mask wherever 'draw' paints (it draws with see-through colour straight onto the mask layer)
        private void EraseFromMask(Action<Graphics> draw)
        {
            if (this._transparentLayer == null)
                return;
            try
            {
                Bitmap nb = new Bitmap(this._transparentLayer.Width, this._transparentLayer.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(nb))
                {
                    g.DrawImage(this._transparentLayer, new Rectangle(0, 0, nb.Width, nb.Height));
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.SmoothingMode = SmoothingMode.None;
                    draw(g);
                }
                this._transparentLayer = nb;
                this.pbMaskImage.Image = this.MergeBitmaps(this._cameraLayer, this.AdjustImageOpacity(this._transparentLayer, DEFAULT_OPACITY));
                this._dirty = true;
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
            }
        }

        private void drawRectangle(Graphics e)
        {
            Color color = Color.FromArgb(255, 255, 255, 70);
            SolidBrush fillBrush = new SolidBrush(color);

            if (this._drawing)
            {
                e.DrawRectangle(this._erasing ? Pens.Red : Pens.Yellow, this.getRectangle());
            }
            else if (this._erasing)
            {
                //erasing: nothing to add (the mask is taken away when the mouse button is let go)
            }
            else if (this._startRectanglePoint.IsEmpty == false)
            {
                using (Graphics g = Graphics.FromImage(this._inProgessLayer))
                {
                    g.FillRectangle(fillBrush, this.getScaledRectangle());
                }
            }
        }

        private void drawBrush(Graphics e)
        {
            //erasing shows the stroke in see-through red, and only on screen: it's taken off the mask when the button is let go
            Color color = this._erasing ? Color.FromArgb(120, 255, 0, 0) : Color.FromArgb(255, 255, 255, 70);
            //first draw the image for the picturebox. Used as a readonly background layer
            using (Pen pen = new Pen(color, this.BrushSize))
            {
                pen.MiterLimit = pen.Width / 2;
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;

                if (this._currentPoints.GetPoints().Count > 1)
                {
                    using (Graphics g = Graphics.FromImage(this.pbMaskImage.Image))
                    {
                        //first draw the mask on the picturebox. Used as a readonly background layer
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLines(pen, this._currentPoints.GetPoints().ToArray());
                    }

                    if (!this._erasing)
                    using (Graphics g = Graphics.FromImage(this._inProgessLayer))
                    {
                        //second draw the mask on a transparent layer. Used as a mask overlay on background defined above.
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLines(pen, this._currentPoints.GetPoints().ToArray());
                    }
                }
            }
        }


        private void pbMaskImage_Paint(object sender, PaintEventArgs e)
        {
            if (this.pbMaskImage.Image != null)
            {
                if (this._inProgessLayer == null)
                {
                    this._inProgessLayer = new Bitmap(this._transparentLayer.Width, this._transparentLayer.Height, PixelFormat.Format32bppPArgb);
                }

                if (this.rbRectangle.Checked)
                {
                    this.drawRectangle(e.Graphics);
                }
                else if (this.rbBrush.Checked)
                {
                    this.drawBrush(e.Graphics);
                }
            }
        }

        private void pbMaskImage_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)
                return;
            this._erasing = e.Button == MouseButtons.Right || (this.cbErase != null && this.cbErase.Checked);

            if (this.rbBrush.Checked)
            {
                this._currentPoints = new PointHistory(this.AdjustZoomMousePosition(e.Location), this.BrushSize);
            }
            else if (this.rbRectangle.Checked)
            {
                this._currentRectanglePoint = this._startRectanglePoint = e.Location;
                this._drawing = true;
            }
        }

        private void pbMaskImage_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right)
            {
                this._currentPoints.AddPoint(this.AdjustZoomMousePosition(e.Location));
                this._currentRectanglePoint = e.Location;
                this.pbMaskImage.Invalidate();
            }
        }

        private void pbMaskImage_MouseUp(object sender, MouseEventArgs e)
        {
            if (this.rbBrush.Checked && this._erasing)
            {
                if (this._currentPoints.GetPoints().Count > 1)
                {
                    Point[] pts = this._currentPoints.GetPoints().ToArray();
                    int size = this.BrushSize;
                    this.EraseFromMask(g =>
                    {
                        using Pen clear = new Pen(Color.FromArgb(0, 0, 0, 0), size);
                        clear.LineJoin = LineJoin.Round;
                        clear.StartCap = LineCap.Round;
                        clear.EndCap = LineCap.Round;
                        g.DrawLines(clear, pts);
                    });
                }
                else
                    this.pbMaskImage.Image = this.MergeBitmaps(this._cameraLayer, this.AdjustImageOpacity(this._transparentLayer, DEFAULT_OPACITY));
                this._inProgessLayer = null;
                this._currentPoints = new PointHistory();
                this._erasing = false;
            }
            else if (this.rbRectangle.Checked && this._erasing && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right))
            {
                this._drawing = false;
                Rectangle r = this.getScaledRectangle();
                if (r.Width > 0 && r.Height > 0)
                {
                    using SolidBrush clear = new SolidBrush(Color.FromArgb(0, 0, 0, 0));
                    this.EraseFromMask(g => g.FillRectangle(clear, r));
                }
                this._startRectanglePoint = Point.Empty;
                this._currentRectanglePoint = Point.Empty;
                this._inProgessLayer = null;
                this._erasing = false;
                this.pbMaskImage.Invalidate();
            }
            else if (this.rbBrush.Checked)
            {
                if (this._inProgessLayer != null)
                {
                    this._transparentLayer = this.MergeBitmaps(this._transparentLayer, this._inProgessLayer);
                    this.pbMaskImage.Image = this.MergeBitmaps(this._cameraLayer, this.AdjustImageOpacity(this._transparentLayer, DEFAULT_OPACITY));
                    this._inProgessLayer = null;
                    this._dirty = true;
                }

                if (this._currentPoints.GetPoints().Count > 1)
                {
                    this._allPointLists.Add(this._currentPoints);
                    this._currentPoints = new PointHistory();
                }
            }
            else if (this.rbRectangle.Checked && e.Button == MouseButtons.Left)
            {
                this._drawing = false;

                if (this._inProgessLayer != null)
                {
                    this.pbMaskImage.Refresh(); // call paint to draw inprogress rectangle to image
                    this._transparentLayer = this.MergeBitmaps(this._transparentLayer, this._inProgessLayer);
                    this.pbMaskImage.Image = this.MergeBitmaps(this._cameraLayer, this.AdjustImageOpacity(this._transparentLayer, DEFAULT_OPACITY));

                    this._dirty = true;
                    //reset rectangle positions and in progress layer
                    this._startRectanglePoint = Point.Empty;
                    this._currentRectanglePoint = Point.Empty;
                    this._inProgessLayer = null;
                }
            }
        }

        private void numBrushSize_Leave(object sender, EventArgs e)
        {
            if (this.numBrushSize.Text == "")
            {
                this.numBrushSize.Text = this.numBrushSize.Value.ToString();
            }
        }

        private void btnClear_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            this._allPointLists.Clear();

            this.pbMaskImage.Tag = null;

            //if mask exists, delete it
            if (File.Exists(this._maskfilename))
            {
                File.Delete(this._maskfilename);
            }

            UpdateMaskFile();
            this.ShowImage();

            this._dirty = false;
            if (this.cbMaskFor != null)
                this.FillMaskForList();   //update "has a mask"
        }

        private void numBrushSize_ValueChanged(object sender, EventArgs e)
        {
            this.BrushSize = (int)this.numBrushSize.Value;
        }

        private void numBrushSize_KeyUp(object sender, KeyEventArgs e)
        {
            this.BrushSize = (int)this.numBrushSize.Value;
        }

        private void pbMaskImage_Click(object sender, EventArgs e)
        {

        }

        private void flowLayoutPanel2_Paint(object sender, PaintEventArgs e)
        {

        }

        private void Frm_CustomMasking_FormClosing(object sender, FormClosingEventArgs e)
        {
            Global_GUI.SaveWindowState(this);
        }

        private void cbResolution_SelectionChangeCommitted(object sender, EventArgs e)
        {
            UpdateMaskFile();
        }

        private bool SaveCurrentMask()
        {
            try
            {
                if (this._transparentLayer != null)
                {
                    //save masks at 50% opacity
                    Bitmap img = this.AdjustImageOpacity(this._transparentLayer, DEFAULT_OPACITY);
                    img.Save(this._maskfilename);
                    Log($"Mask file saved{(string.IsNullOrEmpty(this._maskObject) ? "" : $" (for '{this._maskObject}' only)")}.  Resolution={img.Width}x{img.Height}. Transparency Resolution={this._transparentLayer.Width}x{this._transparentLayer.Height} : " + this._maskfilename);
                }
                this._dirty = false;
                return true;
            }
            catch (Exception ex)
            {
                Log("Error: An error occurred saving custom mask with file name: " + this._maskfilename + ex.ToString());
                return false;
            }
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            using var Trace = new Trace();  //This c# 8.0 using feature will auto dispose when the function is done.

            try
            {
                if (this.SaveCurrentMask())
                    this.DialogResult = DialogResult.OK;
            }
            finally
            {
                this.Close();
            }
        }


        public class PointHistory
        {
            private List<Point> _points = new List<Point>();
            public int BrushSize { get; set; }

            public PointHistory()
            {
                this._points = new List<Point>();
                this.BrushSize = 40;
            }

            public PointHistory(Point point, int brushSize)
            {
                this._points.Add(point);
                this.BrushSize = brushSize;
            }

            public void AddPoint(Point point)
            {
                this._points.Add(point);
            }

            public List<Point> GetPoints()
            {
                return this._points;
            }

            public void ClearPoints()
            {
                this._points.Clear();
            }
        }
    }
}
