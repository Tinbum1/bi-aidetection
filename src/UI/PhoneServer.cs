using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json;

using static AITool.AITOOL;

namespace AITool
{
    //Phone page (optional extra): a small web server inside AITool, so a phone (or any browser) on your home
    //network can look through History with its pictures (boxes drawn) and pause or resume cameras.
    //Switched on in Other settings > Phone page, with a password. It answers only these addresses:
    //   /                    the page itself
    //   /api/history         the latest History rows (JSON)
    //   /api/image?k=...     one History picture, with its boxes drawn (JPEG)
    //   /api/cameras         the cameras and whether each is on / paused (JSON)
    //   /api/pause?cam=...&minutes=...   and   /api/resume?cam=...   (cam=* for all cameras; POST)
    //   /api/detail?k=...                the objects in one History picture
    //   /api/mark?k=...&i=<n|all|none>   mark / unmark an object (or the whole picture) as wrongly relevant (POST)
    //   /api/mask?k=...&i=<n>            make a static mask where that object is (POST)
    //   /api/settings?scope=...          one settings page (see PhoneSettings)
    //   /api/set?scope=...&id=...&value=...   change one setting (POST)
    //Every request needs a user name and password (the browser asks once; Other settings > Phone page > Users...).
    //View-only users can't pause cameras or change settings. Pictures are only served for rows that are in History,
    //so nothing else on the PC can be fetched.
    //A phone page user (Other settings > Phone page > Users...). The password is kept only as a salted hash.
    public class PhoneUser
    {
        public string Name { get; set; } = "";
        public string PasswordHash { get; set; } = "";     //"salt:hash" (base64, PBKDF2-SHA256)
        public bool CanChange { get; set; } = true;        //false = view only: History and cameras, no pausing or settings

        public void SetPassword(string password)
        {
            byte[] salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
            byte[] hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(password, salt, 50000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
            this.PasswordHash = Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash);
        }

        public bool CheckPassword(string password)
        {
            try
            {
                string[] parts = (this.PasswordHash ?? "").Split(':');
                if (parts.Length != 2)
                    return false;
                byte[] salt = Convert.FromBase64String(parts[0]);
                byte[] want = Convert.FromBase64String(parts[1]);
                byte[] got = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(password ?? "", salt, 50000, System.Security.Cryptography.HashAlgorithmName.SHA256, want.Length);
                return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(got, want);
            }
            catch
            {
                return false;
            }
        }
    }

    public static class PhoneServer
    {
        //Set by AITool's window (Shell): mark one object as wrongly relevant (the History menu's own code, so the
        //size stats, Stats and training data follow), and which objects of a picture are the relevant ones.
        public static Action<History, int> ToggleObjectMark = null;
        public static Func<History, List<int>> RelevantIndexes = null;

        private static TcpListener Listener = null;
        private static CancellationTokenSource CTS = null;
        private static readonly object StartLock = new object();
        public static string Status { get; private set; } = "Off";

        public static void Restart()
        {
            Stop();
            Start();
        }

        public static void Start()
        {
            lock (StartLock)
            {
                try
                {
                    if (Listener != null)
                        return;
                    if (AppSettings.Settings == null || !AppSettings.Settings.PhonePageEnabled)
                    {
                        Status = "Off";
                        return;
                    }
                    int port = AppSettings.Settings.PhonePagePort;
                    if (port < 1024 || port > 65535)
                        port = 8095;
                    CTS = new CancellationTokenSource();
                    Listener = new TcpListener(IPAddress.Any, port);
                    Listener.Start();
                    Status = $"On, port {port}";
                    Log($"Phone page: listening on port {port} ({string.Join(", ", Addresses(port))})");
                    CancellationToken token = CTS.Token;
                    TcpListener l = Listener;
                    Task.Run(() => AcceptLoop(l, token));
                }
                catch (Exception ex)
                {
                    Status = "Couldn't start: " + ex.Message;
                    Log($"Error: Phone page couldn't start on port {AppSettings.Settings.PhonePagePort}: {ex.Msg()}");
                    try { Listener?.Stop(); } catch { }
                    Listener = null;
                }
            }
        }

        public static void Stop()
        {
            lock (StartLock)
            {
                try
                {
                    CTS?.Cancel();
                    Listener?.Stop();
                }
                catch { }
                Listener = null;
                CTS = null;
                Status = "Off";
            }
        }

        //The addresses to type on the phone, e.g. http://192.168.1.20:8095/ : real network adapters that are
        //connected, the one with a router (default gateway) first. Virtual ones (WSL, Hyper-V, VPN tunnels) are left out.
        public static List<string> Addresses(int port)
        {
            List<(string ip, bool gateway)> found = new List<(string, bool)>();
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                        continue;
                    string desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
                    if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vethernet") || desc.Contains("wsl") || desc.Contains("vmware") || desc.Contains("virtualbox") || desc.Contains("loopback"))
                        continue;
                    System.Net.NetworkInformation.IPInterfaceProperties props = ni.GetIPProperties();
                    bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                    foreach (System.Net.NetworkInformation.UnicastIPAddressInformation ua in props.UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address) && !ua.Address.ToString().StartsWith("169.254."))
                            found.Add((ua.Address.ToString(), gw));
                }
            }
            catch { }
            List<string> ret = found.OrderByDescending(f => f.gateway).Select(f => $"http://{f.ip}:{port}/").Distinct().ToList();
            if (ret.Count == 0)
                ret.Add($"http://{Environment.MachineName}:{port}/");
            return ret;
        }

        private static async Task AcceptLoop(TcpListener l, CancellationToken token)
        {
            int errorsInARow = 0;
            while (!token.IsCancellationRequested)
            {
                TcpClient client = null;
                try
                {
                    client = await l.AcceptTcpClientAsync().ConfigureAwait(false);
                    errorsInARow = 0;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested)
                        return;
                    errorsInARow++;
                    Log($"Phone page: couldn't accept a connection ({errorsInARow}): {ex.Msg()}");
                    await Task.Delay(Math.Min(5000, 250 * errorsInARow)).ConfigureAwait(false);
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await HandleClient(client).ConfigureAwait(false); }
                    catch (Exception ex) { Log($"Phone page: request failed: {ex.Msg()}"); }
                });
            }
            Log("Phone page: stopped listening.");
        }

        private static async Task HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 30000;
                    NetworkStream ns = client.GetStream();

                    //read the request head (up to 16 KB)
                    byte[] buf = new byte[16384];
                    int len = 0;
                    string head = null;
                    using CancellationTokenSource readCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));   //async reads ignore ReceiveTimeout
                    while (len < buf.Length)
                    {
                        int n;
                        try { n = await ns.ReadAsync(buf, len, buf.Length - len, readCts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                        if (n <= 0)
                            break;
                        len += n;
                        head = Encoding.ASCII.GetString(buf, 0, len);
                        if (head.Contains("\r\n\r\n"))
                            break;
                    }
                    if (head == null || !head.Contains("\r\n"))
                        return;

                    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] first = lines[0].Split(' ');
                    if (first.Length < 2)
                        return;
                    string method = first[0].ToUpperInvariant();
                    string target = first[1];
                    string path = target, query = "";
                    int q = target.IndexOf('?');
                    if (q >= 0)
                    {
                        path = target.Substring(0, q);
                        query = target.Substring(q + 1);
                    }
                    Dictionary<string, string> args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string pair in query.Split('&'))
                    {
                        if (pair.Length == 0)
                            continue;
                        int eq = pair.IndexOf('=');
                        string k = Uri.UnescapeDataString((eq >= 0 ? pair.Substring(0, eq) : pair).Replace('+', ' '));
                        string v = eq >= 0 ? Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' ')) : "";
                        args[k] = v;
                    }
                    string auth = lines.FirstOrDefault(h => h.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));

                    //user name and password
                    if (AppSettings.Settings.PhonePageUsers == null || AppSettings.Settings.PhonePageUsers.Count == 0)
                    {
                        await Send(ns, 403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Add a user for the phone page in AITool: Settings tab > Other settings > Phone page > Users...")).ConfigureAwait(false);
                        return;
                    }
                    PhoneUser user = CheckUser(auth);
                    if (user == null)
                    {
                        await Send(ns, 401, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("AITool phone page: password needed."), "WWW-Authenticate: Basic realm=\"AITool\", charset=\"UTF-8\"\r\n").ConfigureAwait(false);
                        return;
                    }

                    string lp = path.ToLowerInvariant();
                    if (!user.CanChange && (lp == "/api/set" || lp == "/api/pause" || lp == "/api/resume" || lp == "/api/settings" || lp == "/api/mark" || lp == "/api/mask"))
                    {
                        await SendJson(ns, JsonConvert.SerializeObject(new { result = "Your user is view only.", error = "Your user is view only." })).ConfigureAwait(false);
                        return;
                    }

                    switch (lp)
                    {
                        case "/api/me":
                            await SendJson(ns, JsonConvert.SerializeObject(new { user = user.Name, canChange = user.CanChange })).ConfigureAwait(false);
                            break;
                        case "/":
                        case "/index.html":
                            await Send(ns, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PageHtml)).ConfigureAwait(false);
                            break;
                        case "/api/history":
                            await SendJson(ns, HistoryJson(args)).ConfigureAwait(false);
                            break;
                        case "/api/image":
                            byte[] jpg = ImageWithBoxes(args.TryGetValue("k", out string key) ? key : "", args.ContainsKey("noboxes"));
                            if (jpg == null)
                                await Send(ns, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Picture not found.")).ConfigureAwait(false);
                            else
                                await Send(ns, 200, "image/jpeg", jpg, "Cache-Control: max-age=3600\r\n").ConfigureAwait(false);
                            break;
                        case "/api/detail":
                            await SendJson(ns, DetailJson(args.TryGetValue("k", out string dk) ? dk : "")).ConfigureAwait(false);
                            break;
                        case "/api/mark":
                        case "/api/mask":
                            if (method != "POST")
                            {
                                await Send(ns, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Use POST.")).ConfigureAwait(false);
                                break;
                            }
                            string mk = args.TryGetValue("k", out string k2) ? k2 : "";
                            string markWhich = args.TryGetValue("i", out string i2) ? i2 : "";
                            string mres = lp == "/api/mark" ? MarkObjects(mk, markWhich, user.Name) : MaskObject(mk, markWhich, user.Name);
                            await SendJson(ns, JsonConvert.SerializeObject(new { result = mres })).ConfigureAwait(false);
                            break;
                        case "/api/cameras":
                            await SendJson(ns, CamerasJson()).ConfigureAwait(false);
                            break;
                        case "/api/settings":
                            try
                            {
                                await SendJson(ns, PhoneSettings.PageJson(args.TryGetValue("scope", out string sc) && sc.Length > 0 ? sc : "main")).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                await SendJson(ns, JsonConvert.SerializeObject(new { error = ex.Message })).ConfigureAwait(false);
                            }
                            break;
                        case "/api/set":
                            if (method != "POST")
                            {
                                await Send(ns, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Use POST.")).ConfigureAwait(false);
                                break;
                            }
                            string setResult = PhoneSettings.Set(args.TryGetValue("scope", out string ss) ? ss : "main", args.TryGetValue("id", out string sid) ? sid : "", args.TryGetValue("value", out string sv) ? sv : "", user.Name);
                            await SendJson(ns, JsonConvert.SerializeObject(new { result = setResult })).ConfigureAwait(false);
                            break;
                        case "/api/pause":
                        case "/api/resume":
                            if (method != "POST")
                            {
                                await Send(ns, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Use POST.")).ConfigureAwait(false);
                                break;
                            }
                            string cam = args.TryGetValue("cam", out string c) ? c : "";
                            int minutes = args.TryGetValue("minutes", out string m) && int.TryParse(m, out int mi) ? mi : 30;
                            string result = PauseResume(cam, path.EndsWith("pause", StringComparison.OrdinalIgnoreCase), minutes, user.Name);
                            await SendJson(ns, JsonConvert.SerializeObject(new { result })).ConfigureAwait(false);
                            break;
                        default:
                            await Send(ns, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found.")).ConfigureAwait(false);
                            break;
                    }
                }
                catch (IOException) { }               //the phone went away mid-answer (e.g. Back pressed): nothing to do
                catch (ObjectDisposedException) { }
                catch (Exception ex)
                {
                    Log($"Phone page: request failed: {ex.Msg()}");
                }
            }
        }

        //Checks "Authorization: Basic ..." against the users. Remembered for 10 minutes, so each picture doesn't
        //have to work out the password hash again.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string user, DateTime until)> GoodLogins = new System.Collections.Concurrent.ConcurrentDictionary<string, (string, DateTime)>();

        private static PhoneUser CheckUser(string authHeader)
        {
            try
            {
                if (string.IsNullOrEmpty(authHeader))
                    return null;
                string v = authHeader.Substring(authHeader.IndexOf(':') + 1).Trim();
                if (!v.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                    return null;
                string token = v.Substring(6).Trim();
                List<PhoneUser> users = AppSettings.Settings.PhonePageUsers ?? new List<PhoneUser>();

                if (GoodLogins.TryGetValue(token, out var known) && known.until > DateTime.Now)
                {
                    PhoneUser ku = users.FirstOrDefault(u => string.Equals(u.Name, known.user, StringComparison.OrdinalIgnoreCase));
                    if (ku != null)
                        return ku;
                }

                string userpass = Encoding.UTF8.GetString(Convert.FromBase64String(token));
                int colon = userpass.IndexOf(':');
                if (colon < 0)
                    return null;
                string name = userpass.Substring(0, colon).Trim();
                string pass = userpass.Substring(colon + 1);
                PhoneUser found = users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
                if (found == null || !found.CheckPassword(pass))
                {
                    Log($"Phone page: wrong user name or password (user '{name}').");
                    return null;
                }
                GoodLogins[token] = (found.Name, DateTime.Now.AddMinutes(10));
                return found;
            }
            catch
            {
                return null;
            }
        }

        //Users changed in Other settings: forget remembered logins
        public static void UsersChanged()
        {
            GoodLogins.Clear();
        }

        private static async Task Send(NetworkStream ns, int code, string type, byte[] body, string extraHeaders = "")
        {
            string reason = code == 200 ? "OK" : code == 401 ? "Unauthorized" : code == 403 ? "Forbidden" : code == 404 ? "Not Found" : code == 405 ? "Method Not Allowed" : "Error";
            string headers = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n{extraHeaders}\r\n";
            byte[] h = Encoding.ASCII.GetBytes(headers);
            await ns.WriteAsync(h, 0, h.Length).ConfigureAwait(false);
            await ns.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await ns.FlushAsync().ConfigureAwait(false);
        }

        private static Task SendJson(NetworkStream ns, string json)
        {
            return Send(ns, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
        }

        //Latest History rows, newest first, with the same filters as the History tab:
        //  cam=Name  show=rel|norel  people= / animals= / vehicles= ("" off, "any", or a type, e.g. "Car")
        //  skipped=1  masked=1  marked=hide|only  day=today|yesterday|last7|range (from=yyyy-MM-dd to=yyyy-MM-dd)
        //  tfrom=HH:mm tto=HH:mm (may cross midnight)  limit=100  before=<ticks> (older rows)
        private static bool HasWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word))
                return false;
            if (word.Equals("Truck", StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(text, @"\bpickup\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return true;
            if (word.Equals("Motorcycle", StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(text, @"\bmotorbike\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return true;
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"\b" + System.Text.RegularExpressions.Regex.Escape(word) + @"\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static IEnumerable<History> KindFilter(IEnumerable<History> rows, string value, Func<History, bool> isKind)
        {
            if (string.IsNullOrEmpty(value))
                return rows;
            if (value.Equals("any", StringComparison.OrdinalIgnoreCase))
                return rows.Where(isKind);
            return rows.Where(h => isKind(h) && HasWord(h.Detections, value));
        }

        private static int Minute(string hhmm)
        {
            return TimeSpan.TryParseExact(hhmm ?? "", @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out TimeSpan t) ? (int)t.TotalMinutes : -1;
        }

        private static string HistoryJson(Dictionary<string, string> args)
        {
            string A(string k) => args.TryGetValue(k, out string v) ? (v ?? "").Trim() : "";
            IEnumerable<History> rows = HistoryDB?.HistoryDic.Values ?? Enumerable.Empty<History>();
            string cam = A("cam");
            if (cam.Length > 0 && cam != "*")
                rows = rows.Where(h => string.Equals(h.Camera, cam, StringComparison.OrdinalIgnoreCase));
            if (A("show") == "rel" || A("relevant") == "1")
                rows = rows.Where(h => h.Success);
            else if (A("show") == "norel")
                rows = rows.Where(h => !h.Success);
            rows = KindFilter(rows, A("people"), h => h.IsPerson || h.IsFace);
            rows = KindFilter(rows, A("animals"), h => h.IsAnimal);
            rows = KindFilter(rows, A("vehicles"), h => h.IsVehicle);
            if (A("skipped") == "1")
                rows = rows.Where(h => h.WasSkipped);
            if (A("masked") == "1")
                rows = rows.Where(h => h.WasMasked);
            if (A("marked") == "hide")
                rows = rows.Where(h => !h.MarkedFalse);
            else if (A("marked") == "only")
                rows = rows.Where(h => h.MarkedFalse || h.HasMarkedObjects);
            DateTime today = DateTime.Today;
            switch (A("day"))
            {
                case "today": rows = rows.Where(h => h.Date.Date == today); break;
                case "yesterday": rows = rows.Where(h => h.Date.Date == today.AddDays(-1)); break;
                case "last7": rows = rows.Where(h => h.Date.Date >= today.AddDays(-6)); break;
                case "range":
                    if (DateTime.TryParseExact(A("from"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime d1) &&
                        DateTime.TryParseExact(A("to"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime d2))
                    {
                        if (d2 < d1) { DateTime x = d1; d1 = d2; d2 = x; }
                        rows = rows.Where(h => h.Date.Date >= d1 && h.Date.Date <= d2);
                    }
                    break;
            }
            int tf = Minute(A("tfrom")), tt = Minute(A("tto"));
            if (tf >= 0 && tt >= 0)
                rows = rows.Where(h => { int m = h.Date.Hour * 60 + h.Date.Minute; return tf <= tt ? (m >= tf && m <= tt) : (m >= tf || m <= tt); });
            if (args.TryGetValue("before", out string before) && long.TryParse(before, out long ticks))
                rows = rows.Where(h => h.Date.Ticks < ticks);
            int limit = args.TryGetValue("limit", out string l) && int.TryParse(l, out int li) ? Math.Max(1, Math.Min(500, li)) : 100;
            var list = rows.OrderByDescending(h => h.Date).Take(limit).Select(h => new
            {
                k = h.Filename.ToLowerInvariant(),
                t = h.Date.ToString("yyyy-MM-dd HH:mm:ss"),
                ticks = h.Date.Ticks,
                cam = h.Camera,
                det = h.Detections,
                rel = h.Success,
                masked = h.WasMasked,
                skipped = h.WasSkipped,
                marked = h.MarkedFalse
            }).ToList();
            List<string> cams = AppSettings.Settings.CameraList.Select(c => c.Name).OrderBy(n => n).ToList();
            return JsonConvert.SerializeObject(new { rows = list, cameras = cams });
        }

        //A History picture with its boxes drawn (as Telegram gets them), at most 1280 pixels wide
        private static byte[] ImageWithBoxes(string key, bool noBoxes)
        {
            try
            {
                if (string.IsNullOrEmpty(key) || HistoryDB == null || !HistoryDB.HistoryDic.TryGetValue(key.ToLowerInvariant(), out History hist))
                    return null;
                if (!File.Exists(hist.Filename))
                    return null;

                byte[] raw = File.ReadAllBytes(hist.Filename);
                using MemoryStream src = new MemoryStream(raw);
                using Bitmap img = new Bitmap(src);
                if (!noBoxes && !string.IsNullOrEmpty(hist.PredictionsJSON))
                {
                    using Graphics g = Graphics.FromImage(img);
                    List<ClsPrediction> preds = hist.Predictions();
                    for (int i = preds.Count - 1; i >= 0; i--)
                        AITOOL.DrawAnnotation(g, preds[i], img.Width, img.Height);
                }

                Bitmap outImg = img;
                Bitmap scaled = null;
                if (img.Width > 1280)
                {
                    int h = (int)Math.Round(img.Height * 1280.0 / img.Width);
                    scaled = new Bitmap(img, new Size(1280, h));
                    outImg = scaled;
                }
                using MemoryStream ms = new MemoryStream();
                ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);
                using EncoderParameters ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                if (jpeg != null)
                    outImg.Save(ms, jpeg, ep);
                else
                    outImg.Save(ms, ImageFormat.Jpeg);
                scaled?.Dispose();
                return ms.ToArray();
            }
            catch (Exception ex)
            {
                Log($"Debug: Phone page picture: {ex.Msg()}");
                return null;
            }
        }

        private static History FindHistory(string key)
        {
            if (string.IsNullOrEmpty(key) || HistoryDB == null)
                return null;
            return HistoryDB.HistoryDic.TryGetValue(key.ToLowerInvariant(), out History h) ? h : null;
        }

        //The objects the AI found in a picture: what each is, its confidence and result, and whether it's marked
        private static string DetailJson(string key)
        {
            History h = FindHistory(key);
            if (h == null)
                return JsonConvert.SerializeObject(new { error = "Picture not found." });
            List<int> rel = RelevantIndexes != null ? RelevantIndexes(h) : new List<int>();
            List<ClsPrediction> preds = h.Predictions();
            var objs = preds.Select((p, i) => new
            {
                i,
                label = p.Label,
                conf = Math.Round(p.Confidence, 0),
                result = p.Result.ToString(),
                relevant = rel.Contains(i),
                marked = rel.Contains(i) && h.IsObjectMarkedFalse(i),
                canMask = !string.IsNullOrEmpty(p.Camera) && p.ImageWidth > 0
            }).ToList();
            return JsonConvert.SerializeObject(new { objects = objs, markedWhole = h.MarkedFalse, anyMarked = h.MarkedFalse || h.HasMarkedObjects });
        }

        //i = an object's number, "all" (mark every relevant object, i.e. the whole picture) or "none" (unmark them all)
        private static string MarkObjects(string key, string which, string who)
        {
            History h = FindHistory(key);
            if (h == null)
                return "Picture not found.";
            if (ToggleObjectMark == null || RelevantIndexes == null)
                return "Not available.";
            List<int> rel = RelevantIndexes(h);
            if (rel.Count == 0)
                return "This picture has no relevant objects to mark.";
            List<int> toggle;
            if (which == "all")
                toggle = rel.Where(i => !h.IsObjectMarkedFalse(i)).ToList();
            else if (which == "none")
                toggle = rel.Where(i => h.IsObjectMarkedFalse(i)).ToList();
            else if (int.TryParse(which, out int one) && rel.Contains(one))
                toggle = new List<int> { one };
            else
                return "Only relevant objects can be marked.";
            if (toggle.Count == 0)
                return which == "none" ? "Nothing was marked." : "Already marked.";
            foreach (int i in toggle)
                ToggleObjectMark(h, i);
            Log($"Phone page ({who}): {(which == "none" ? "unmarked" : "marked")} {toggle.Count} object(s) in {Path.GetFileName(h.Filename)}.");
            return which == "none" ? "Unmarked." : which == "all" ? "Marked as wrongly relevant." : (h.IsObjectMarkedFalse(toggle[0]) ? "Marked as wrong." : "Unmarked.");
        }

        //A static mask where this object is, as Prediction Details > Add as static mask does on the PC
        private static string MaskObject(string key, string which, string who)
        {
            History h = FindHistory(key);
            if (h == null)
                return "Picture not found.";
            List<ClsPrediction> preds = h.Predictions();
            if (!int.TryParse(which, out int i) || i < 0 || i >= preds.Count)
                return "Object not found.";
            ClsPrediction p = preds[i];
            if (string.IsNullOrEmpty(p.Camera) || p.ImageWidth <= 0)
                return "This picture is too old to make a mask from.";
            Camera cam = AppSettings.Settings.CameraList.FirstOrDefault(c => string.Equals(c.Name, p.Camera, StringComparison.OrdinalIgnoreCase));
            if (cam == null)
                return $"Camera '{p.Camera}' not found.";
            ObjectPosition op = new ObjectPosition(p.XMin, p.XMax, p.YMin, p.YMax, p.Label, p.ImageWidth, p.ImageHeight, p.Camera, p.Filename);
            MaskResultInfo res = cam.maskManager.CreateDynamicMask(op, true);
            string msg;
            if (res.Result == MaskResult.New)
                msg = $"Static mask made for {p.Label} on {cam.Name}.";
            else if (res.Result == MaskResult.Found)
                msg = $"There was already a mask there for {p.Label} (updated).";
            else if (res.Result == MaskResult.Unwanted)
                msg = $"Not made: {p.Label} isn't in {cam.Name}'s mask objects (Dynamic Mask Details > Settings on the PC).";
            else
                msg = $"Not made ({res.Result}).";
            if (res.Result == MaskResult.New || res.Result == MaskResult.Found)
                AppSettings.SaveAsync(true);
            Log($"Phone page ({who}): {msg}");
            return msg;
        }

        private static string CamerasJson()
        {
            var list = AppSettings.Settings.CameraList.OrderBy(c => c.Name).Select(c => new
            {
                name = c.Name,
                on = c.enabled,
                paused = c.Paused,
                until = c.Paused && c.ResumeTime > DateTime.Now ? c.ResumeTime.ToString("HH:mm") : ""
            }).ToList();
            return JsonConvert.SerializeObject(new { cameras = list });
        }

        private static string PauseResume(string camName, bool pause, int minutes, string who)
        {
            minutes = Math.Max(1, Math.Min(7 * 24 * 60, minutes));
            List<Camera> cams = camName == "*"
                ? AppSettings.Settings.CameraList.ToList()
                : AppSettings.Settings.CameraList.Where(c => string.Equals(c.Name, camName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (cams.Count == 0)
                return "Camera not found.";
            foreach (Camera c in cams)
            {
                if (c.Paused)
                    c.Resume();
                if (pause)
                {
                    c.Pause();
                    c.ResumeTime = DateTime.Now.AddMinutes(minutes);
                }
            }
            string what = camName == "*" ? "All cameras" : cams[0].Name;
            string msg = pause ? $"{what} paused until {DateTime.Now.AddMinutes(minutes):HH:mm}." : $"{what} resumed.";
            Log($"Phone page ({who}): {msg}");
            return msg;
        }

        private const string PageHtml = @"<!DOCTYPE html>
<html lang=""en""><head><meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1"">
<meta name=""apple-mobile-web-app-capable"" content=""yes"">
<meta name=""mobile-web-app-capable"" content=""yes"">
<meta name=""theme-color"" content=""#1f2937"">
<title>AITool</title>
<style>
*{box-sizing:border-box}
html{overflow-x:hidden}body{max-width:100%}
html.vopen,html.vopen body{overflow:hidden}
body{margin:0;font-family:-apple-system,Segoe UI,Roboto,sans-serif;background:#111827;color:#e5e7eb}
header{position:sticky;top:0;background:#1f2937;padding:8px 10px;z-index:5}
h1{font-size:17px;margin:0 0 6px}
.tabs{display:flex;gap:6px}
.tabs button,.bar select,.bar label,.btn{background:#374151;color:#e5e7eb;border:0;border-radius:8px;padding:8px 12px;font-size:15px}
.tabs button.on{background:#2563eb}
.btn.pri{background:#2563eb;color:#fff;font-weight:600}
.bar{display:flex;gap:6px;align-items:center;flex-wrap:wrap;margin-top:6px}
.bar select{flex:1;min-width:0}
.row{display:flex;gap:10px;padding:10px;border-bottom:1px solid #1f2937;align-items:center}
.row:active{background:#1f2937}
.dot{width:10px;height:10px;border-radius:50%;flex:none;background:#6b7280}
.dot.rel{background:#22c55e}.dot.mask{background:#a855f7}.dot.skip{background:#f59e0b}
.t{font-size:13px;color:#9ca3af}.c{font-weight:600}.d{font-size:14px;word-break:break-word}
.marked .d{text-decoration:line-through;color:#fb923c}
#more{display:block;margin:12px auto}
#viewer{position:fixed;inset:0;background:#000;display:none;flex-direction:column;z-index:10}
#viewer img{flex:1;min-height:0;object-fit:contain;width:100%}
#vinfo{padding:8px 10px;font-size:14px}
#vobj{max-height:34vh;overflow:auto}
.ob{display:flex;align-items:center;gap:6px;padding:6px 10px;border-top:1px solid #1f2937;font-size:14px;flex-wrap:wrap}
.ob .n{flex:1;min-width:120px}.ob .r{font-size:12px;color:#9ca3af}
.ob.mk .n{text-decoration:line-through;color:#fb923c}
.sbtn{background:#374151;color:#e5e7eb;border:0;border-radius:8px;padding:6px 10px;font-size:14px}
.sbtn.on{background:#c2410c}
.vbar{display:flex;gap:6px;padding:8px}
.vbar .btn{flex:1}
.cam{padding:10px;border-bottom:1px solid #1f2937}
.cam .top{display:flex;align-items:baseline;gap:8px}
.cam .n{flex:1;font-weight:600;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.cam .acts{display:grid;grid-template-columns:repeat(3,1fr);gap:6px;margin-top:8px}
.cam .acts .btn{width:100%;padding:10px 4px}
.cam .acts .one{grid-column:1/-1}
.st{font-size:13px;color:#9ca3af;flex:none}
.st.p{color:#f59e0b}.st.off{color:#6b7280}
.sh{display:flex;align-items:center;gap:8px;padding:10px}
.sh h2{font-size:17px;margin:0;flex:1}
.gh{font-size:13px;text-transform:uppercase;color:#9ca3af;padding:14px 10px 4px}
.f{display:flex;align-items:center;gap:8px;padding:8px 10px;border-bottom:1px solid #1f2937;flex-wrap:wrap}
.f label{flex:1;min-width:150px}
.f input[type=text],.f input[type=number],.f input[type=password]{background:#374151;color:#e5e7eb;border:1px solid #4b5563;border-radius:6px;padding:7px;font-size:15px;width:160px}
.f input[type=checkbox]{width:24px;height:24px}
.f .hp{width:100%;font-size:12px;color:#9ca3af}
.lk{display:flex;padding:12px 10px;border-bottom:1px solid #1f2937;align-items:center;gap:8px}
.lk .n{flex:1;font-weight:600}.lk .nt{font-size:13px;color:#9ca3af}
#fpanel{padding:4px 0 6px;max-height:calc(100vh - 120px);overflow-y:auto}
.fr{display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-top:6px}
.fr span{min-width:70px;color:#9ca3af;font-size:14px}
.fr select,.fr input[type=date],.fr input[type=time]{background:#374151;color:#e5e7eb;border:0;border-radius:8px;padding:7px;font-size:15px}
.fr select{flex:1;min-width:0}
#fbtn.on{background:#2563eb}
.stabs{display:flex;gap:6px;overflow-x:auto;padding:0 10px 8px;-webkit-overflow-scrolling:touch}
.stabs button{flex:none;background:#374151;color:#e5e7eb;border:0;border-radius:16px;padding:8px 14px;font-size:14px}
.stabs button.on{background:#2563eb}
details{margin-top:10px}summary{padding:12px 10px;color:#93c5fd}
#msg{position:fixed;bottom:12px;left:12px;right:12px;background:#2563eb;color:#fff;padding:10px;border-radius:8px;display:none;z-index:20}
</style></head><body>
<header><h1>AITool</h1>
<div class=""tabs""><button id=""tH"" class=""on"" onclick=""tab('h')"">History</button><button id=""tC"" onclick=""tab('c')"">Cameras</button><button id=""tS"" onclick=""tab('s')"">Settings</button></div>
<div class=""bar"" id=""hbar""><select id=""cam"" onchange=""load(true)""><option value=""*"">All cameras</option></select>
<button class=""btn"" id=""fbtn"" onclick=""toggleF()"">Filters</button>
<button class=""btn"" onclick=""load(true)"">&#8635;</button></div>
<div id=""fpanel"" style=""display:none"">
<div class=""fr""><span>Show</span><select id=""f_show""><option value="""">All</option><option value=""rel"">Only relevant</option><option value=""norel"">Only false / irrelevant</option></select></div>
<div class=""fr""><span>People</span><select id=""f_people""><option value="""">Off</option><option value=""any"">Any</option><option>Person</option><option>Face</option></select></div>
<div class=""fr""><span>Animals</span><select id=""f_animals""><option value="""">Off</option><option value=""any"">Any</option><option>Dog</option><option>Cat</option><option>Bird</option><option>Fox</option><option>Deer</option><option>Rabbit</option><option>Squirrel</option><option>Hedgehog</option><option>Badger</option><option>Horse</option><option>Sheep</option><option>Cow</option><option>Pig</option></select></div>
<div class=""fr""><span>Vehicles</span><select id=""f_vehicles""><option value="""">Off</option><option value=""any"">Any</option><option>Vehicle</option><option>Car</option><option>Truck</option><option>Bus</option><option>Van</option><option>Motorcycle</option><option>Bicycle</option><option>Boat</option><option>Train</option><option>Airplane</option></select></div>
<div class=""fr""><label><input type=""checkbox"" id=""f_skipped""> Only skipped</label><label><input type=""checkbox"" id=""f_masked""> Only masked</label></div>
<div class=""fr""><span>Marked wrongly relevant</span><select id=""f_marked""><option value="""">Show</option><option value=""hide"">Hide</option><option value=""only"">Only these</option></select></div>
<div class=""fr""><span>Day</span><select id=""f_day"" onchange=""dayUI()""><option value="""">Any day</option><option value=""today"">Today</option><option value=""yesterday"">Yesterday</option><option value=""last7"">Last 7 days</option><option value=""range"">From - to</option></select></div>
<div class=""fr"" id=""f_rangerow"" style=""display:none""><input type=""date"" id=""f_from""><span>to</span><input type=""date"" id=""f_to""></div>
<div class=""fr""><label><input type=""checkbox"" id=""f_time""> Only between</label><input type=""time"" id=""f_tfrom"" value=""22:00""><span>and</span><input type=""time"" id=""f_tto"" value=""06:00""></div>
<div class=""fr""><button class=""btn pri"" onclick=""applyF()"">Apply</button><button class=""btn"" onclick=""clearF()"">Clear all</button></div>
</div>
<div class=""bar"" id=""cbar"" style=""display:none""><button class=""btn"" onclick=""pr('*',true,60)"">Pause all 1 h</button><button class=""btn"" onclick=""pr('*',false)"">Resume all</button></div>
</header>
<div id=""list""></div><button id=""more"" class=""btn"" onclick=""load(false)"" style=""display:none"">Older</button>
<div id=""cams"" style=""display:none""></div>
<div id=""sets"" style=""display:none""></div>
<div id=""viewer""><img id=""vimg"" alt=""""><div id=""vinfo""></div><div id=""vobj""></div>
<div class=""vbar""><button class=""btn"" onclick=""step(-1)"">&#9664; Newer</button><button class=""btn"" onclick=""closeV()"">Close</button><button class=""btn"" onclick=""step(1)"">Older &#9654;</button></div></div>
<div id=""msg""></div>
<script>
var rows=[],cur=-1,camsLoaded=false,canChange=true;
api('api/me').then(function(d){canChange=d.canChange;document.querySelector('h1').textContent='AITool \u00b7 '+d.user+(d.canChange?'':' (view only)');
 if(!canChange){document.getElementById('tS').style.display='none';document.getElementById('cbar').innerHTML=''}}).catch(function(){});
function esc(s){return (s||'').replace(/[&<>""]/g,function(c){return {'&':'&amp;','<':'&lt;','>':'&gt;','""':'&quot;'}[c]})}
function api(u){return fetch(u,{cache:'no-store'}).then(function(r){if(!r.ok)throw r.status;return r.json()})}
function post(u){return fetch(u,{method:'POST',cache:'no-store'}).then(function(r){if(!r.ok)throw r.status;return r.json()})}
function toast(t){var m=document.getElementById('msg');m.textContent=t;m.style.display='block';setTimeout(function(){m.style.display='none'},2500)}
var F={};
try{F=JSON.parse(localStorage.getItem('aitoolF')||'{}')}catch(e){F={}}
function $(id){return document.getElementById(id)}
function dayUI(){$('f_rangerow').style.display=$('f_day').value=='range'?'flex':'none'}
function putF(){['show','people','animals','vehicles','marked','day','from','to','tfrom','tto'].forEach(function(k){if(F[k]!=null)$('f_'+k).value=F[k]});
 $('f_skipped').checked=!!F.skipped;$('f_masked').checked=!!F.masked;$('f_time').checked=!!F.time;dayUI();markF()}
function markF(){var n=0;for(var k in F){if(F[k]&&k!='tfrom'&&k!='tto'&&k!='from'&&k!='to')n++}$('fbtn').textContent=n?'Filters ('+n+')':'Filters';$('fbtn').className='btn'+(n?' on':'')}
function toggleF(){var p=$('fpanel');p.style.display=p.style.display=='none'?'':'none'}
function applyF(){F={};['show','people','animals','vehicles','marked','day','from','to','tfrom','tto'].forEach(function(k){F[k]=$('f_'+k).value});
 F.skipped=$('f_skipped').checked;F.masked=$('f_masked').checked;F.time=$('f_time').checked;if(F.day!='range'){F.from='';F.to=''}
 try{localStorage.setItem('aitoolF',JSON.stringify(F))}catch(e){}markF();$('fpanel').style.display='none';load(true)}
function clearF(){F={};try{localStorage.removeItem('aitoolF')}catch(e){}putF();$('f_tfrom').value='22:00';$('f_tto').value='06:00';markF();$('fpanel').style.display='none';load(true)}
function fq(){var q='';['show','people','animals','vehicles','marked','day'].forEach(function(k){if(F[k])q+='&'+k+'='+encodeURIComponent(F[k])});
 if(F.day=='range'&&F.from&&F.to)q+='&from='+F.from+'&to='+F.to;if(F.skipped)q+='&skipped=1';if(F.masked)q+='&masked=1';
 if(F.time&&F.tfrom&&F.tto)q+='&tfrom='+F.tfrom+'&tto='+F.tto;return q}
function load(fresh){
 var cam=document.getElementById('cam').value;
 var u='api/history?limit=60&cam='+encodeURIComponent(cam)+fq();
 if(!fresh&&rows.length)u+='&before='+rows[rows.length-1].ticks;
 api(u).then(function(d){
  if(!camsLoaded){var s=document.getElementById('cam');d.cameras.forEach(function(c){var o=document.createElement('option');o.value=c;o.textContent=c;s.appendChild(o)});camsLoaded=true}
  if(fresh)rows=[];rows=rows.concat(d.rows);draw();
  document.getElementById('more').style.display=d.rows.length==60?'block':'none';
 }).catch(function(e){toast('Couldn\'t load History ('+e+')')})}
function draw(){
 document.getElementById('list').innerHTML=rows.map(function(r,i){
  var cls=r.rel?'rel':r.masked?'mask':r.skipped?'skip':'';
  return '<div class=""row'+(r.marked?' marked':'')+'"" onclick=""openV('+i+')""><span class=""dot '+cls+'""></span><div><div class=""t"">'+esc(r.t)+' &middot; <span class=""c"">'+esc(r.cam)+'</span></div><div class=""d"">'+esc(r.det)+'</div></div></div>'}).join('')||'<p style=""padding:10px"">Nothing in History for this choice.</p>'}
function detail(){var r=rows[cur];if(!r)return;var box=document.getElementById('vobj');box.innerHTML='';
 api('api/detail?k='+encodeURIComponent(r.k)).then(function(d){if(d.error){box.innerHTML='';return}
  var h='';d.objects.forEach(function(o){
   h+='<div class=""ob'+(o.marked?' mk':'')+'""><span class=""n"">'+esc(o.label)+' '+o.conf+'% <span class=""r"">'+esc(o.result)+'</span></span>';
   if(canChange&&o.relevant)h+='<button class=""sbtn'+(o.marked?' on':'')+'"" onclick=""act(\'mark\','+o.i+')"">'+(o.marked?'Marked wrong':'Wrong')+'</button>';
   if(canChange&&o.canMask)h+='<button class=""sbtn"" onclick=""act(\'mask\','+o.i+')"">Mask here</button>';
   h+='</div>'});
  if(canChange&&d.objects.some(function(o){return o.relevant}))h+='<div class=""ob""><button class=""sbtn"" onclick=""act(\'mark\',\'all\')"">Mark whole picture wrong</button>'+(d.anyMarked?'<button class=""sbtn"" onclick=""act(\'mark\',\'none\')"">Unmark all</button>':'')+'</div>';
  box.innerHTML=h;r.marked=d.markedWhole}).catch(function(){})}
function act(what,i){var r=rows[cur];if(what=='mask'&&!confirm('Make a static mask where this object is? Future detections of it at this spot will be masked.'))return;
 post('api/'+what+'?k='+encodeURIComponent(r.k)+'&i='+i).then(function(d){toast(d.result);setTimeout(detail,400)}).catch(function(e){toast('Didn\'t work ('+e+')')})}
function openV(i,noPush){if(!noPush&&document.getElementById('viewer').style.display!='flex')history.pushState({v:1},'');cur=i;var r=rows[i];document.getElementById('vimg').src='api/image?k='+encodeURIComponent(r.k);
 document.getElementById('vinfo').innerHTML=esc(r.t)+' &middot; <b>'+esc(r.cam)+'</b><br>'+esc(r.det);document.getElementById('viewer').style.display='flex';document.documentElement.classList.add('vopen');detail()}
function step(d){var i=cur+d;if(i<0){toast('This is the newest');return}if(i>=rows.length){toast('Tap Older in the list for more');return}openV(i,true)}
function hideV(){document.getElementById('viewer').style.display='none';document.documentElement.classList.remove('vopen');draw()}
function closeV(){if(history.state&&history.state.v)history.back();else hideV()}
window.addEventListener('popstate',function(e){if(document.getElementById('viewer').style.display=='flex'){hideV();return}
 if(document.getElementById('sets').style.display!='none')sset(e.state&&e.state.s?e.state.s:'main',true)});
function show(id,on,flex){document.getElementById(id).style.display=on?(flex?'flex':''):'none'}
function tab(t){['h','c','s'].forEach(function(x){document.getElementById('t'+x.toUpperCase()).className=x==t?'on':''});
 show('list',t=='h');show('hbar',t=='h',1);show('cams',t=='c');show('cbar',t=='c',1);show('sets',t=='s');
 document.getElementById('more').style.display='none';if(t=='h')load(true);else if(t=='c')cams();else sset(curScope||'main')}
var curScope='';
function sset(sc,noPush){if(!noPush&&curScope&&sc!=curScope)history.pushState({s:sc},'');api('api/settings?scope='+encodeURIComponent(sc)).then(function(d){if(d.error){toast(d.error);return}curScope=d.scope;renderS(d);window.scrollTo(0,0)}).catch(function(e){toast('Couldn\'t load settings ('+e+')')})}
function fld(f){var id=esc(f.id),v=f.value,h='<div class=""f""><label for=""s_'+id+'"">'+esc(f.label)+'</label>';
 if(f.kind=='bool')h+='<input type=""checkbox"" id=""s_'+id+'"" data-id=""'+id+'"" data-k=""bool""'+(v?' checked':'')+'>';
 else if(f.kind=='password')h+='<input type=""password"" id=""s_'+id+'"" data-id=""'+id+'"" data-k=""password"" placeholder=""'+(v?'(set) type to change':'(empty)')+'"" autocomplete=""new-password"">';
 else h+='<input type=""'+(f.kind=='text'?'text':'number')+'"" step=""any"" id=""s_'+id+'"" data-id=""'+id+'"" data-k=""'+f.kind+'"" value=""'+esc(v==null?'':String(v))+'""'+(f.min!=null?' min=""'+f.min+'""':'')+(f.max!=null?' max=""'+f.max+'""':'')+'>';
 if(f.help)h+='<div class=""hp"">'+esc(f.help)+'</div>';return h+'</div>'}
function goBack(b){if(history.state&&history.state.s)history.back();else sset(b,true)}
function stab(sc){try{history.replaceState({s:sc},'')}catch(e){}sset(sc,true)}
function renderS(d){var h='<div class=""sh"">'+(d.back?'<button class=""btn"" onclick=""goBack(\''+esc(d.back).replace(/'/g,'&#39;')+'\')"">&#9664;</button>':'')+'<h2>'+esc(d.title)+'</h2></div>';
 if(d.tabs&&d.tabs.length){var any=d.tabs.some(function(t){return t.scope==d.scope});
  h+='<div class=""stabs"">'+d.tabs.map(function(t,i){var on=t.scope==d.scope||(!any&&i==0);return '<button class=""'+(on?'on':'')+'"" data-tab=""'+esc(t.scope)+'"">'+esc(t.label)+'</button>'}).join('')+'</div>'}
 d.groups.forEach(function(g){h+='<div class=""gh"">'+esc(g.name)+'</div>';
  g.links.forEach(function(l){h+='<div class=""lk"" data-scope=""'+esc(l.scope)+'""><span class=""n"">'+esc(l.label)+'</span><span class=""nt"">'+esc(l.note)+'</span><span>&#9654;</span></div>'});
  g.fields.forEach(function(f){h+=fld(f)})});
 if(d.advanced&&d.advanced.length){h+='<details><summary>Advanced ('+d.advanced.length+' more settings, by their settings-file names)</summary>';d.advanced.forEach(function(f){h+=fld(f)});h+='</details>'}
 document.getElementById('sets').innerHTML=h}
document.addEventListener('click',function(e){var tb=e.target.closest('[data-tab]');if(tb){stab(tb.dataset.tab);return}var l=e.target.closest('.lk');if(l&&l.dataset.scope)sset(l.dataset.scope)});
document.addEventListener('change',function(e){var t=e.target;if(!t.dataset||!t.dataset.id||!curScope)return;
 var v=t.dataset.k=='bool'?(t.checked?'true':'false'):t.value;if(t.dataset.k=='password'&&v=='')return;
 post('api/set?scope='+encodeURIComponent(curScope)+'&id='+encodeURIComponent(t.dataset.id)+'&value='+encodeURIComponent(v)).then(function(d){toast(d.result);if(t.dataset.k=='password'){t.value='';t.placeholder='(set) type to change'}}).catch(function(e){toast('Not saved ('+e+')')})});
function cams(){api('api/cameras').then(function(d){document.getElementById('cams').innerHTML=d.cameras.map(function(c){
 var st=!c.on?'<span class=""st off"">Switched off</span>':c.paused?'<span class=""st p"">Paused'+(c.until?' until '+esc(c.until):'')+'</span>':'<span class=""st"">Watching</span>';
 var n=esc(c.name).replace(/'/g,'&#39;'),acts='';
 if(canChange)acts=c.paused?'<div class=""acts""><button class=""btn one"" onclick=""pr(\''+n+'\',false)"">Resume</button></div>'
  :'<div class=""acts""><button class=""btn"" onclick=""pr(\''+n+'\',true,30)"">30 min</button><button class=""btn"" onclick=""pr(\''+n+'\',true,60)"">1 h</button><button class=""btn"" onclick=""pr(\''+n+'\',true,240)"">4 h</button></div>';
 return '<div class=""cam""><div class=""top""><span class=""n"">'+esc(c.name)+'</span>'+st+'</div>'+acts+'</div>'}).join('')}).catch(function(e){toast('Couldn\'t load cameras ('+e+')')})}
function pr(c,p,m){post('api/'+(p?'pause':'resume')+'?cam='+encodeURIComponent(c)+(p?'&minutes='+m:'')).then(function(d){toast(d.result);cams()}).catch(function(e){toast('Didn\'t work ('+e+')')})}
putF();
setInterval(function(){if(document.getElementById('viewer').style.display!='flex'&&document.getElementById('list').style.display!='none'&&!document.hidden)load(true)},30000);
load(true);
</script></body></html>";
    }
}
