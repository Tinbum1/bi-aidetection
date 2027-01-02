using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AITool
{
    public partial class Frm_PredSizeLimits : Form
    {
        public Frm_PredSizeLimits()
        {
            InitializeComponent();
            Global_GUI.MakeFixedSize(this);   //nothing here can stretch, so no maximise / no dragging bigger
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            //Max must not be lower than Min. For width, height and size a Max of 0 means "no limit" here.
            List<string> problems = new List<string>();

            double lo = this.tb_ConfidenceLower.Text.ToDouble();
            double hi = this.tb_ConfidenceUpper.Text.ToDouble();
            if (lo < 0 || hi > 100 || hi < lo)
                problems.Add($"Confidence: Max ({hi}%) must be from Min ({lo}%) up to 100%.");

            double minPct = this.tb_MinPercent.Text.ToDouble();
            double maxPct = this.tb_maxpercent.Text.ToDouble();
            if (minPct < 0 || maxPct > 100 || (maxPct > 0 && maxPct < minPct))
                problems.Add($"Size: Max % ({maxPct}) must be from Min % ({minPct}) up to 100, or 0 for no limit.");

            double minW = this.tb_minwidth.Text.ToDouble();
            double maxW = this.tb_maxwidth.Text.ToDouble();
            if (minW < 0 || (maxW > 0 && maxW < minW))
                problems.Add($"Width: Max ({maxW}) must not be lower than Min ({minW}), or 0 for no limit.");

            double minH = this.tb_minheight.Text.ToDouble();
            double maxH = this.tb_maxheight.Text.ToDouble();
            if (minH < 0 || (maxH > 0 && maxH < minH))
                problems.Add($"Height: Max ({maxH}) must not be lower than Min ({minH}), or 0 for no limit.");

            if (problems.Count > 0)
            {
                MessageBox.Show(this, $"Please correct these before saving:\r\n\r\n{string.Join("\r\n", problems)}", "Prediction limits", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;   //keep the window open
            }

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void Frm_PredSizeLimits_Load(object sender, EventArgs e)
        {
            Global_GUI.RestoreWindowState(this);
        }

        private void Frm_PredSizeLimits_FormClosed(object sender, FormClosedEventArgs e)
        {
            Global_GUI.SaveWindowState(this);
        }
    }
}
