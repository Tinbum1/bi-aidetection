using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

using Octokit;
using Octokit.Helpers;
using Octokit.Internal;

using Telegram.Bot.Types;

using static AITool.AITOOL;

namespace AITool
{
    public partial class Frm_UpdateCheck:Form
    {
        private DateTime CurrentVerTime = DateTime.MinValue;
        private GitHubClient client = null;
        private IReadOnlyList<Release> releases = null;

        public Frm_UpdateCheck()
        {
            InitializeComponent();
        }

        private void Frm_UpdateCheck_Load(object sender, EventArgs e)
        {
            Global_GUI.RestoreWindowState(this);
            this.SetUpLabels();



        }

        private void Frm_UpdateCheck_FormClosing(object sender, FormClosingEventArgs e)
        {
            Global_GUI.SaveWindowState(this);
        }


        private class ReleaseNote
        {
            public DateTime Date;
            public String Title = "";
            public String Body = "";
            public string Type = "";
            public string Version = "";
        }

        //Where to look for updates: the patched version's GitHub repository (AppSettings: UpdateCheckGitHubRepo),
        //not VorlonCD's original, whose installer would replace the patched version with the unpatched 2.6.95.
        private const string OriginalOwner = "VorlonCD";
        private const string RepoName = "bi-aidetection";
        private Release LatestPatched = null;

        private static string[] RepoParts()
        {
            string r = (AppSettings.Settings?.UpdateCheckGitHubRepo ?? "").Trim();
            int gh = r.IndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
            if (gh >= 0)
                r = r.Substring(gh + "github.com/".Length);
            return r.Trim('/').Split('/');
        }
        private static string ForkOwner
        {
            get
            {
                string[] p = RepoParts();
                return p.Length > 0 && !string.IsNullOrWhiteSpace(p[0]) ? p[0].Trim() : "Tinbum1";
            }
        }
        private static string ForkRepo
        {
            get
            {
                string[] p = RepoParts();
                return p.Length > 1 && !string.IsNullOrWhiteSpace(p[1]) ? p[1].Trim() : RepoName;
            }
        }
        private static string ForkUrl => $"https://github.com/{ForkOwner}/{ForkRepo}";

        private void SetUpLabels()
        {
            this.label3.Text = "Latest release:";
            this.label2.Text = "Original (VorlonCD):";
            //labels lined up on the left, and the values in a column just after the widest label (a longer label
            //was cut off by its link before)
            const int labelLeft = 12;
            this.label1.Left = labelLeft;
            this.label3.Left = labelLeft;
            this.label2.Left = labelLeft;
            int valueLeft = labelLeft + Math.Max(this.label1.PreferredWidth, Math.Max(this.label2.PreferredWidth, this.label3.PreferredWidth)) + 6;
            this.lbl_CurrentVersion.Left = valueLeft;
            this.linkLabelBeta.Left = valueLeft;
            this.linkLabelRelease.Left = valueLeft;
            this.bt_InstallBeta.Text = "Download";
            this.bt_InstallBeta.Enabled = SetupAsset(this.LatestPatched) != null;
            this.bt_installRelease.Visible = false;   //installing the original would remove the patches
            this.linkLabelGithub.Text = "AITool on GitHub";
            this.linkLabelGithub.LinkClicked -= this.linkLabelGithub_LinkClicked;
            this.linkLabelGithub.LinkClicked += this.linkLabelGithub_LinkClicked;
            this.toolTip1.SetToolTip(this.bt_InstallBeta, "Downloads the installer to your Downloads folder");
            this.toolTip1.SetToolTip(this.linkLabelRelease, "VorlonCD's original AITool. Installing it would replace this version and remove its fixes.");
            this.AddAutoCheckChoice();
        }

        private void linkLabelGithub_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows(ForkUrl);
        }

        private async void bt_check_Click(object sender, EventArgs e)
        {
            try
            {
                this.SetUpLabels();
                this.ControlBox = false;

                Assembly CurAssm = Assembly.GetExecutingAssembly();
                string AssemVer = CurAssm.GetName().Version.Major + "." + CurAssm.GetName().Version.Minor + "." + CurAssm.GetName().Version.Build;
                CurrentVerTime = Global.RetrieveLinkerTimestamp();
                lbl_CurrentVersion.Text = $"{AssemVer} (built {CurrentVerTime.ToShortDateString()})";

                List<ReleaseNote> notes = new List<ReleaseNote>();

                using Global_GUI.CursorWait cw = new Global_GUI.CursorWait();
                bt_check.Enabled = false;
                bt_check.Text = "Checking...";

                if (client.IsNull())
                    client = new GitHubClient(new ProductHeaderValue("AITOOL-PATCHED"));

                Log("Getting Github rate limits...");
                var coreRateLimit = (await client.Miscellaneous.GetRateLimits()).Resources.Core;
                if (coreRateLimit != null && coreRateLimit.Remaining <= 3)
                {
                    string err = $"GitHub>> Please wait until after {coreRateLimit.Reset.ToLocalTime()} to check for updates again.\r\n\r\n(Limit={coreRateLimit.Limit}/hr, remaining={coreRateLimit.Remaining})";
                    Log(err);
                    MessageBox.Show(err, "GITHUB Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                //---- the patched version's releases ----
                Log($"Loading the releases from {ForkOwner}/{ForkRepo}...");
                releases = await client.Repository.Release.GetAll(ForkOwner, ForkRepo);
                List<Release> rels = releases.Where(r => !r.Draft && r.PublishedAt.HasValue).OrderByDescending(r => r.PublishedAt.Value).ToList();
                this.LatestPatched = rels.FirstOrDefault();

                if (this.LatestPatched == null)
                {
                    linkLabelBeta.Text = "none published yet";
                    lbl_message.Visible = false;
                }
                else
                {
                    DateTime pub = this.LatestPatched.PublishedAt.Value.LocalDateTime;
                    linkLabelBeta.Text = $"{this.LatestPatched.TagName} ({pub.ToShortDateString()})";
                    this.ShowUpToDate(CurAssm.GetName().Version, pub);
                }
                bt_InstallBeta.Enabled = SetupAsset(this.LatestPatched) != null;

                foreach (Release r in rels.Take(10))
                {
                    notes.Add(new ReleaseNote
                    {
                        Date = r.PublishedAt.Value.LocalDateTime,
                        Title = r.Name ?? "",
                        Body = r.Body ?? "",
                        Version = r.TagName,
                        Type = "Release"
                    });
                }

                //changes in the patched repository since its latest release (not released yet)
                DateTime since = this.LatestPatched?.PublishedAt?.LocalDateTime ?? DateTime.Now.AddDays(-60);
                var commits = await client.Repository.Commit.GetAll(ForkOwner, ForkRepo, new ApiOptions { PageSize = 30, PageCount = 1 });
                foreach (var c in commits)
                {
                    DateTime when = c.Commit.Author.Date.LocalDateTime;
                    string msg = (c.Commit.Message ?? "").Trim();
                    if (when <= since || msg.StartsWith("Merge ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!msg.StartsWith("-") && !msg.StartsWith("*"))
                        msg = "* " + msg;
                    notes.Add(new ReleaseNote { Date = when, Body = msg, Version = "not released yet", Type = "Commit" });
                }

                //---- the original, for information ----
                try
                {
                    var orig = await client.Repository.Release.GetLatest(OriginalOwner, RepoName);
                    linkLabelRelease.Text = $"{orig.TagName} ({orig.PublishedAt?.LocalDateTime.ToShortDateString()})";
                }
                catch (Exception ex)
                {
                    linkLabelRelease.Text = "Link";   //opens his releases page
                    Log("Debug: Original release check: " + ex.Msg());
                }

                notes = notes.OrderByDescending((d) => d.Date).ToList();
                StringBuilder Markup = new StringBuilder();
                if (notes.Count == 0)
                    Markup.AppendLine($"No releases have been published on {ForkUrl} yet.");
                foreach (var note in notes)
                {
                    Markup.AppendLine($"{note.Version} ({note.Date}) {note.Title}");
                    Markup.AppendLine("");
                    Markup.AppendLine($"{note.Body}");
                    Markup.AppendLine("");
                    Markup.AppendLine("");
                }
                webBrowser1.DocumentText = Markdig.Markdown.ToHtml(Markup.ToString());
            }
            catch (NotFoundException)
            {
                string err = $"Couldn't find {ForkUrl} on GitHub.\r\n\r\nIf the releases are somewhere else, change UpdateCheckGitHubRepo in the settings file (owner/repo).";
                Log("Error: " + err.Replace("\r\n", " "));
                MessageBox.Show(err, "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Msg());
                MessageBox.Show("Error: " + ex.Message, "GITHUB API Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                this.ControlBox = true;
                bt_check.Enabled = true;
                bt_check.Text = "Check";
            }
        }

        //The version in a release's installer name (AIToolSetup.3.3.21.exe), or null
        public static System.Version ReleaseVersion(Release r)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(SetupAsset(r)?.Name ?? "", @"(\d+)\.(\d+)\.(\d+)");
            return m.Success ? new System.Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;
        }

        //For the automatic check: the newest published release and its version (one lookup on GitHub)
        //The "What's new" part of a release's text (the release page), as plain text for a message box:
        //  "## What's new" up to the next heading or the "Every change so far" line, with the Markdown
        //  (**bold**, [links](...), "- " bullets) turned into plain text. Long lists are cut short.
        public static string WhatsNew(Octokit.Release release, int maxChars = 1200)
        {
            try
            {
                string body = (release?.Body ?? "").Replace("\r\n", "\n");
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(body,
                    @"(?ms)^##\s*What's new[^\n]*\n(.*?)(?=^#|^Every change so far|\z)");
                if (!m.Success)
                    return "";
                List<string> lines = new List<string>();
                foreach (string raw in m.Groups[1].Value.Split('\n'))
                {
                    string line = raw.TrimEnd();
                    if (line.Trim().Length == 0)
                        continue;
                    line = System.Text.RegularExpressions.Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");   //[text](link) -> text
                    line = line.Replace("**", "").Replace("`", "");
                    line = System.Text.RegularExpressions.Regex.Replace(line, @"^\s*[-*]\s+", "\u2022 ");          //bullets
                    lines.Add(line.Trim());
                }
                string ret = "";
                int shown = 0;
                foreach (string line in lines)
                {
                    if (ret.Length > 0 && ret.Length + line.Length > maxChars)
                    {
                        ret += $"\r\n\r\n(and {lines.Count - shown} more: see the release page)";
                        break;
                    }
                    ret += (ret.Length > 0 ? "\r\n\r\n" : "") + line;
                    shown++;
                }
                return ret;
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Debug: Update check: couldn't read the release's changes: {ex.Msg()}");
                return "";
            }
        }

        //What's new in every release newer than 'installed' (for someone who missed a few updates), newest first,
        //each under its version ("In 3.19:"). Falls back to just 'latest' if the list of releases can't be read.
        //A long list is cut short, with a note of how many earlier releases aren't shown.
        public static async Task<string> WhatsNewSinceAsync(System.Version installed, Release latest, int maxChars = 1800)
        {
            try
            {
                GitHubClient gh = new GitHubClient(new ProductHeaderValue("AITOOL-PATCHED"));
                IReadOnlyList<Release> all = await gh.Repository.Release.GetAll(ForkOwner, ForkRepo, new ApiOptions { PageSize = 30, PageCount = 1 });
                List<(Release rel, System.Version ver)> newer = all
                    .Where(r => !r.Draft && r.PublishedAt.HasValue)
                    .Select(r => (rel: r, ver: ReleaseVersion(r)))
                    .Where(x => x.ver != null && x.ver > installed)
                    .OrderByDescending(x => x.ver)
                    .ToList();

                if (newer.Count <= 1)
                    return WhatsNew(newer.Count == 1 ? newer[0].rel : latest, maxChars);

                string ret = "";
                for (int i = 0; i < newer.Count; i++)
                {
                    int room = maxChars - ret.Length;
                    if (ret.Length > 0 && room < 250)
                    {
                        int left = newer.Count - i;
                        ret += $"\r\n\r\n(and the changes in {left} earlier release{(left == 1 ? "" : "s")}: see the release pages)";
                        break;
                    }
                    string part = WhatsNew(newer[i].rel, Math.Max(250, room));
                    if (string.IsNullOrEmpty(part))
                        continue;
                    ret += (ret.Length > 0 ? "\r\n\r\n" : "") + $"In {newer[i].ver.Major}.{newer[i].ver.Minor}:\r\n" + part;
                }
                return ret;
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Debug: Update check: couldn't read the earlier releases' changes: {ex.Msg()}");
                return WhatsNew(latest, maxChars);
            }
        }

        public static async Task<(Release release, System.Version version)> GetLatestReleaseAsync()
        {
            GitHubClient gh = new GitHubClient(new ProductHeaderValue("AITOOL-PATCHED"));
            IReadOnlyList<Release> all = await gh.Repository.Release.GetAll(ForkOwner, ForkRepo, new ApiOptions { PageSize = 10, PageCount = 1 });
            Release latest = all.Where(r => !r.Draft && r.PublishedAt.HasValue).OrderByDescending(r => r.PublishedAt.Value).FirstOrDefault();
            return (latest, latest == null ? null : ReleaseVersion(latest));
        }

        //"Check automatically" (Off / Daily / Weekly / Monthly), added under the Check button
        private ComboBox cbAutoCheck = null;
        private void AddAutoCheckChoice()
        {
            if (this.cbAutoCheck != null)
                return;
            System.Windows.Forms.Label lbl = new System.Windows.Forms.Label { Text = "Check automatically:", AutoSize = true, Location = new System.Drawing.Point(this.bt_check.Left, this.bt_check.Bottom + 14) };
            this.cbAutoCheck = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90, Location = new System.Drawing.Point(this.bt_check.Left, lbl.Bottom + 4) };
            this.cbAutoCheck.Items.AddRange(new object[] { "Off", "Daily", "Weekly", "Monthly" });
            int d = AppSettings.Settings.UpdateAutoCheckDays;
            this.cbAutoCheck.SelectedIndex = d <= 0 ? 0 : d <= 1 ? 1 : d <= 7 ? 2 : 3;
            this.cbAutoCheck.SelectedIndexChanged += (o, a) =>
            {
                AppSettings.Settings.UpdateAutoCheckDays = new[] { 0, 1, 7, 30 }[this.cbAutoCheck.SelectedIndex];
                AppSettings.SaveAsync(true);
            };
            this.toolTip1.SetToolTip(this.cbAutoCheck, "How often AITool looks for a newer release by itself, and tells you if there is one");
            this.bt_check.Parent.Controls.Add(lbl);
            this.bt_check.Parent.Controls.Add(this.cbAutoCheck);
        }

        //Says whether this AITool is the latest release. The release's version comes from its installer's name
        //(AIToolSetup.3.3.21.exe); without one, the release date is compared with when this AITool was built.
        private void ShowUpToDate(System.Version current, DateTime published)
        {
            System.Version cur = new System.Version(current.Major, current.Minor, Math.Max(0, current.Build));
            System.Version rel = ReleaseVersion(this.LatestPatched);

            string msg;
            bool newer;
            if (cur.Build == 0)
            {
                //built on a PC (only GitHub builds stamp their build number in), so its number can't be compared
                msg = rel != null ? $"This is your own build ({cur}). The latest release is {rel}." : $"This is your own build ({cur}).";
                newer = false;
            }
            else if (rel != null)
            {
                if (cur == rel)
                {
                    msg = "You're running the latest version.";
                    newer = false;
                }
                else if (rel > cur)
                {
                    msg = $"A newer version is available ({rel}). Click Download.";
                    newer = true;
                }
                else
                {
                    msg = $"This build ({cur}) is newer than the latest release ({rel}).";
                    newer = false;
                }
            }
            else
            {
                //The release is published a few minutes after its build, so allow a day before calling it newer
                newer = published > CurrentVerTime.AddDays(1);
                msg = newer ? "A newer version is available. Click Download." : "You're running the latest version (going by its date).";
            }
            lbl_message.Text = msg;
            lbl_message.ForeColor = newer ? System.Drawing.Color.DarkOrange : System.Drawing.Color.Green;
            lbl_message.Visible = true;
        }

        //the installer in a release: AIToolSetup.<version>.exe (any .exe if it's named differently)
        private static ReleaseAsset SetupAsset(Release r)
        {
            if (r?.Assets == null)
                return null;
            return r.Assets.FirstOrDefault(a => a.Name.StartsWith("AIToolSetup", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ?? r.Assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        private void linkLabelRelease_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows($"https://github.com/{OriginalOwner}/{RepoName}/releases");
        }

        private void linkLabelBeta_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows(this.LatestPatched?.HtmlUrl ?? ForkUrl + "/releases");
        }

        private void bt_installRelease_Click(object sender, EventArgs e)
        {
            //not used: the button is hidden, because installing the original would remove the patches
            Global.OpenWithWindows($"https://github.com/{OriginalOwner}/{RepoName}/releases");
        }

        public bool ExploreFile(string filePath)
        {
            if (!System.IO.File.Exists(filePath))
            {
                return false;
            }
            //Clean up file path so it can be navigated OK
            filePath = System.IO.Path.GetFullPath(filePath);
            System.Diagnostics.Process.Start("explorer.exe", string.Format("/select,\"{0}\"", filePath));
            return true;
        }

        //Starts the installer once this AITool has closed, so the installer can replace its files. A hidden
        //PowerShell waits for this process to end (up to 2 minutes), then starts the installer, which asks
        //Windows for permission as usual. Returns false if that couldn't be started.
        //Downloads a release's installer to the Downloads folder (or Temp) and returns its full path. Used by the
        //Download button and by the automatic check's "Yes".
        public static async Task<string> DownloadSetupAsync(Octokit.Release release)
        {
            ReleaseAsset asset = SetupAsset(release);
            if (asset == null)
                throw new InvalidOperationException("This release has no installer.");
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(folder))
                folder = Path.GetTempPath();
            string filename = Path.Combine(folder, asset.Name);
            using (System.Net.Http.HttpClient http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(15) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("AITOOL-PATCHED");
                byte[] data = await http.GetByteArrayAsync(asset.BrowserDownloadUrl);
                System.IO.File.WriteAllBytes(filename, data);
            }
            AITOOL.Log($"Downloaded {asset.Name} ({asset.Size / 1024 / 1024} MB) to {folder}");
            return filename;
        }

        //After a download: remember it (the next start checks it was installed) and start the installer once AITool
        //has closed. Returns false if the installer couldn't be started.
        public static bool InstallAfterExit(string filename, System.Version newVersion)
        {
            if (!StartInstallerAfterExit(filename))
                return false;
            AppSettings.Settings.UpdatePendingInstaller = filename;
            AppSettings.Settings.UpdatePendingVersion = newVersion != null ? newVersion.ToString() : "";
            AITOOL.Log($"Closing AITool to run the installer {Path.GetFileName(filename)}.");
            return true;
        }

        public static bool StartInstallerAfterExit(string installer)
        {
            try
            {
                int pid = Environment.ProcessId;
                string path = installer.Replace("'", "''");
                string cmd = $"Wait-Process -Id {pid} -Timeout 120 -ErrorAction SilentlyContinue; Start-Process -FilePath '{path}'";
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{cmd}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                System.Diagnostics.Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Error: Couldn't start the installer {installer}: {ex.Msg()}");
                return false;
            }
        }

        //Downloads the latest patched installer to Downloads and shows it. It isn't run from here, because AITool
        //has to be closed first (tray icon > Exit) so the installer can replace its files.
        private async void bt_InstallBeta_Click(object sender, EventArgs e)
        {
            ReleaseAsset asset = SetupAsset(this.LatestPatched);
            if (asset == null)
            {
                MessageBox.Show(this, "This release has no installer. Opening its page instead.", "Download", MessageBoxButtons.OK, MessageBoxIcon.Information);
                this.linkLabelBeta_LinkClicked(null, null);
                return;
            }

            try
            {
                using Global_GUI.CursorWait cw = new Global_GUI.CursorWait();
                bt_InstallBeta.Enabled = false;
                bt_InstallBeta.Text = "Downloading";

                string filename = await DownloadSetupAsync(this.LatestPatched);

                //The message is owned by an invisible always-on-top window, so nothing else (such as the
                //Downloads folder) can cover it.
                using System.Windows.Forms.Form onTop = new System.Windows.Forms.Form
                {
                    TopMost = true,
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = this.Location,
                    Size = new System.Drawing.Size(1, 1),
                    Opacity = 0
                };
                onTop.Show();
                DialogResult answer = MessageBox.Show(onTop, $"Downloaded {asset.Name} to your Downloads folder.\r\n\r\n" +
                    "Click OK to close AITool and run the installer now.\r\n\r\n" +
                    "Click Cancel to keep AITool running.\r\n\r\n" +
                    $"To install later, close AITool first (tray icon > Exit), then run {asset.Name} from your Downloads folder.\r\n\r\n" +
                    "Your settings, cameras and history are kept.", "Download", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);

                if (answer == DialogResult.OK)
                {
                    if (InstallAfterExit(filename, ReleaseVersion(this.LatestPatched)))
                    {
                        //OK closes this window with OK, and Shell then closes AITool (saving its settings first)
                        this.DialogResult = DialogResult.OK;
                        this.Close();
                    }
                    else
                    {
                        ExploreFile(filename);
                        MessageBox.Show(onTop, $"The installer couldn't be started. Your Downloads folder is open with {asset.Name} selected.\r\n\r\n" +
                            "Close AITool (tray icon > Exit), then run the installer.", "Download", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                else
                {
                    //Installing later: show where the installer is
                    ExploreFile(filename);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error: " + ex.Message, "Error downloading", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                bt_InstallBeta.Text = "Download";
                bt_InstallBeta.Enabled = SetupAsset(this.LatestPatched) != null;
            }
        }

        private void linkLabelReportIssue_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows(ForkUrl + "/issues");
        }

        private void linkLabelIPCam_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            Global.OpenWithWindows("https://ipcamtalk.com/threads/tool-tutorial-free-ai-person-detection-for-blue-iris.37330/");
        }

        private void btn_Donate_Click(object sender, EventArgs e)
        {
            Global.OpenWithWindows("https://github.com/sponsors/VorlonCD");
        }

        private void webBrowser1_DocumentCompleted(object sender, WebBrowserDocumentCompletedEventArgs e)
        {

        }

        private void webBrowser1_Navigated(object sender, WebBrowserNavigatedEventArgs e)
        {
            //var doc = webBrowser1.Document;

            //if (doc != null)
            //{
            //    doc.ExecCommand("FontSize", false, 10);
            //    doc.ExecCommand("FontFamily", false, "consolas");
            //}
        }
    }
}
