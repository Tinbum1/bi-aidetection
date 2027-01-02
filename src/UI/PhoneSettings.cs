using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

using Newtonsoft.Json;

using static AITool.AITOOL;

namespace AITool
{
    //Phone page settings: what the Settings tab on the phone shows and changes.
    //Each page ("scope") is: the everyday settings with clear names (made by hand below), then "Advanced": every
    //other simple setting (text, number or tick) of the same thing, listed automatically under its settings-file name.
    //Scopes: "main" (AITool's own settings), "cameras", "camera:<name>", "object:<camera>|<object>", "servers", "server:<n>".
    public static class PhoneSettings
    {
        //Something was changed from the phone: AITool's window refreshes its Settings and Cameras tabs
        public static event Action Changed;

        private class Field
        {
            public string Id;
            public string Label;
            public string Help = "";
            public string Kind;            //bool | int | double | text | password | list
            public Func<object> Get;
            public Action<string> Set;
            public double Min = double.NaN, Max = double.NaN;
            public string[] Choices = null;
        }

        private class Group
        {
            public string Name;
            public List<Field> Fields = new List<Field>();
            public List<(string label, string scope, string note)> Links = new List<(string, string, string)>();
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---------- building blocks ----------
        private static Field B(string id, string label, Func<bool> get, Action<bool> set, string help = "")
            => new Field { Id = id, Label = label, Help = help, Kind = "bool", Get = () => get(), Set = v => set(ParseBool(v)) };
        private static Field I(string id, string label, Func<int> get, Action<int> set, double min, double max, string help = "")
            => new Field { Id = id, Label = label, Help = help, Kind = "int", Get = () => get(), Set = v => set((int)Clamp(ParseNum(v), min, max)), Min = min, Max = max };
        private static Field D(string id, string label, Func<double> get, Action<double> set, double min, double max, string help = "")
            => new Field { Id = id, Label = label, Help = help, Kind = "double", Get = () => get(), Set = v => set(Clamp(ParseNum(v), min, max)), Min = min, Max = max };
        private static Field T(string id, string label, Func<string> get, Action<string> set, string help = "")
            => new Field { Id = id, Label = label, Help = help, Kind = "text", Get = () => get() ?? "", Set = v => set((v ?? "").Trim()) };
        private static Field P(string id, string label, Func<string> get, Action<string> set, string help = "")
            => new Field { Id = id, Label = label, Help = help, Kind = "password", Get = () => string.IsNullOrEmpty(get()) ? "" : "(set)", Set = v => set((v ?? "").Trim()) };

        private static bool ParseBool(string v) => v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        private static double ParseNum(string v)
        {
            if (!double.TryParse((v ?? "").Trim().Replace(',', '.'), NumberStyles.Float, Inv, out double d))
                throw new FormatException("Not a number: " + v);
            return d;
        }
        private static double Clamp(double v, double min, double max) => Math.Max(double.IsNaN(min) ? v : min, Math.Min(double.IsNaN(max) ? v : max, v));

        // ---------- pages ----------
        //The Settings tab's first page is a menu (no settings on it). Each part then has tabs across the top for its
        //sections; "Advanced" is a tab of its own with every other simple setting of that thing.
        private class Page
        {
            public string Title;
            public List<Group> Groups = new List<Group>();
            public object Target;                 //what the settings belong to (for Advanced)
            public string Back = "";
            public List<(string label, string scope)> Tabs = new List<(string, string)>();
            public bool AdvancedOnly = false;     //the Advanced tab: every simple setting not on the other tabs
            public HashSet<string> Curated = new HashSet<string>();   //ids shown on the other tabs (left out of Advanced)
        }

        private static readonly string[] MainSections = { "general", "history", "telegram", "pushover", "mqtt" };
        private static readonly string[] MainLabels = { "General", "History", "Telegram", "Pushover", "MQTT" };
        private static readonly string[] CamSections = { "general", "alerts", "objects" };
        private static readonly string[] CamLabels = { "General", "Alerts", "Objects" };

        private static List<Group> MainGroups(string section)
        {
            AppSettings.ClsSettings s = AppSettings.Settings;
            Group g = new Group();
            switch (section)
            {
                case "general":
                    g.Name = "General";
                    g.Fields.Add(I("MaxHistoryAgeDays", "Keep History for (days)", () => s.MaxHistoryAgeDays, v => s.MaxHistoryAgeDays = v, 1, 3650));
                    g.Fields.Add(D("LocalLatitude", "Latitude (for dusk and dawn)", () => s.LocalLatitude, v => s.LocalLatitude = v, -90, 90));
                    g.Fields.Add(D("LocalLongitude", "Longitude (west of Greenwich is minus)", () => s.LocalLongitude, v => s.LocalLongitude = v, -180, 180));
                    g.Fields.Add(B("Tick", "Tick sound when a picture arrives", () => s.Tick, v => s.Tick = v, "Takes effect after restarting AITool if it was off."));
                    g.Fields.Add(B("LogEachPicture", "Log one line per picture", () => s.LogEachPicture, v => s.LogEachPicture = v));
                    g.Fields.Add(B("close_instantly", "Ask before closing AITool", () => s.close_instantly <= 0, v => s.close_instantly = v ? 0 : 1));
                    g.Fields.Add(B("MinimizeToTray", "Minimise to tray", () => s.MinimizeToTray, v => s.MinimizeToTray = v));
                    break;
                case "history":
                    g.Name = "History";
                    g.Fields.Add(B("HistoryStoreFalseAlerts", "Store false alerts (nothing found)", () => s.HistoryStoreFalseAlerts, v => s.HistoryStoreFalseAlerts = v));
                    g.Fields.Add(B("HistoryStoreMaskedAlerts", "Store masked alerts", () => s.HistoryStoreMaskedAlerts, v => s.HistoryStoreMaskedAlerts = v));
                    g.Fields.Add(B("HistoryStoreUnknownObjects", "Store unknown objects", () => s.HistoryStoreUnknownObjects, v => s.HistoryStoreUnknownObjects = v));
                    g.Fields.Add(B("HistoryOnlyDisplayRelevantObjects", "Only show boxes of relevant objects", () => s.HistoryOnlyDisplayRelevantObjects, v => s.HistoryOnlyDisplayRelevantObjects = v));
                    break;
                case "telegram":
                    g.Name = "Telegram";
                    g.Fields.Add(new Field { Id = "telegram_chatids", Label = "Chat IDs (comma between)", Kind = "text", Get = () => string.Join(", ", s.telegram_chatids ?? new List<string>()), Set = v => s.telegram_chatids = (v ?? "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList() });
                    g.Fields.Add(P("telegram_token", "Bot token", () => s.telegram_token, v => s.telegram_token = v, "Takes effect after restarting AITool."));
                    g.Fields.Add(I("telegram_cooldown_seconds", "Cooldown (seconds)", () => s.telegram_cooldown_seconds, v => s.telegram_cooldown_seconds = v, 0, 86400));
                    g.Fields.Add(B("send_telegram_errors", "Send errors to Telegram", () => s.send_telegram_errors, v => s.send_telegram_errors = v));
                    break;
                case "pushover":
                    g.Name = "Pushover";
                    g.Fields.Add(P("pushover_APIKey", "API key", () => s.pushover_APIKey, v => s.pushover_APIKey = v));
                    g.Fields.Add(P("pushover_UserKey", "User key", () => s.pushover_UserKey, v => s.pushover_UserKey = v));
                    g.Fields.Add(I("pushover_cooldown_seconds", "Cooldown (seconds)", () => s.pushover_cooldown_seconds, v => s.pushover_cooldown_seconds = v, 0, 86400));
                    g.Fields.Add(B("send_pushover_errors", "Send errors to Pushover", () => s.send_pushover_errors, v => s.send_pushover_errors = v));
                    break;
                case "mqtt":
                    g.Name = "MQTT (takes effect after restarting AITool)";
                    g.Fields.Add(T("mqtt_serverandport", "Server and port", () => s.mqtt_serverandport, v => s.mqtt_serverandport = v));
                    g.Fields.Add(T("mqtt_username", "User name", () => s.mqtt_username, v => s.mqtt_username = v));
                    g.Fields.Add(P("mqtt_password", "Password", () => s.mqtt_password, v => s.mqtt_password = v));
                    g.Fields.Add(B("mqtt_UseTLS", "Use TLS", () => s.mqtt_UseTLS, v => s.mqtt_UseTLS = v));
                    break;
                default:
                    throw new ArgumentException("Unknown page.");
            }
            return new List<Group> { g };
        }

        private static List<Group> CameraGroups(Camera c, string section)
        {
            Group g = new Group();
            switch (section)
            {
                case "general":
                    g.Name = "General";
                    g.Fields.Add(B("enabled", "On (watching for pictures)", () => c.enabled, v => c.enabled = v));
                    g.Fields.Add(I("cooldown_time_seconds", "Cooldown between alerts (seconds)", () => c.cooldown_time_seconds, v => c.cooldown_time_seconds = v, 0, 86400));
                    g.Fields.Add(I("threshold_lower", "Lowest confidence (%)", () => c.threshold_lower, v => c.threshold_lower = v, 0, 100));
                    g.Fields.Add(I("threshold_upper", "Highest confidence (%)", () => c.threshold_upper, v => c.threshold_upper = v, 0, 100));
                    g.Fields.Add(D("PauseMinutes", "Pause length (minutes)", () => c.PauseMinutes, v => c.PauseMinutes = v, 1, 10080));
                    break;
                case "alerts":
                    g.Name = "Alerts";
                    //only the notification services that are set up (Settings > Telegram / Pushover / MQTT)
                    if (NotifyServices.TelegramInUse)
                    {
                        g.Fields.Add(B("telegram_enabled", "Telegram", () => c.telegram_enabled, v => c.telegram_enabled = v));
                        g.Fields.Add(T("telegram_caption", "Telegram caption", () => c.telegram_caption, v => c.telegram_caption = v));
                        g.Fields.Add(T("telegram_active_time_range", "Telegram times (e.g. 00:00:00-23:59:59)", () => c.telegram_active_time_range, v => c.telegram_active_time_range = v));
                    }
                    if (NotifyServices.PushoverInUse)
                    {
                        g.Fields.Add(B("Action_pushover_enabled", "Pushover", () => c.Action_pushover_enabled, v => c.Action_pushover_enabled = v));
                        g.Fields.Add(T("Action_pushover_active_time_range", "Pushover times", () => c.Action_pushover_active_time_range, v => c.Action_pushover_active_time_range = v));
                    }
                    if (NotifyServices.MqttInUse)
                        g.Fields.Add(B("Action_mqtt_enabled", "MQTT", () => c.Action_mqtt_enabled, v => c.Action_mqtt_enabled = v));
                    g.Fields.Add(B("Action_PlaySounds", "Play sounds", () => c.Action_PlaySounds, v => c.Action_PlaySounds = v));
                    g.Fields.Add(B("Action_TriggerURL_Enabled", "Trigger URLs", () => c.Action_TriggerURL_Enabled, v => c.Action_TriggerURL_Enabled = v));
                    break;
                case "objects":
                    g.Name = "Relevant objects (tap one for its confidence, sizes and times)";
                    if (c.DefaultTriggeringObjects != null)
                    {
                        //objects none of this camera's AI servers can find are left out, as in Relevant Objects (patch 46)
                        HashSet<string> findable = ServerLabels.FindableFor(c);
                        int hidden = 0;
                        foreach (ClsRelevantObject o in c.DefaultTriggeringObjects.ObjectList.OrderBy(o => o.Name))
                        {
                            if (ServerLabels.IsHidden(o, findable))
                            {
                                hidden++;
                                continue;
                            }
                            g.Links.Add((o.Name, "object:" + c.Name + "|" + o.Name, o.Enabled ? $"{o.Threshold_lower:0}-{o.Threshold_upper:0}%, size {o.PredSizeMinPercentOfImage:0.##}-{o.PredSizeMaxPercentOfImage:0.##}%" : "off"));
                        }
                        if (hidden > 0)
                            g.Name += $" - {hidden} hidden that no AI server for this camera can find";
                    }
                    break;
                default:
                    throw new ArgumentException("Unknown page.");
            }
            return new List<Group> { g };
        }

        private static List<Group> ServerGroups(ClsURLItem u)
        {
            Group g = new Group { Name = "General" };
            g.Fields.Add(new Field { Id = "Enabled", Label = "On", Kind = "bool", Get = () => (bool)u.Enabled, Set = v => u.Enabled = ParseBool(v) });
            g.Fields.Add(T("url", "Address (URL)", () => u.url, v => u.url = v, "Takes effect after restarting AITool."));
            g.Fields.Add(T("Cameras", "Only these cameras (comma between, empty = all)", () => u.Cameras, v => u.Cameras = v));
            g.Fields.Add(I("Threshold_Lower", "Lowest confidence (%)", () => u.Threshold_Lower, v => u.Threshold_Lower = v, 0, 100));
            g.Fields.Add(I("Threshold_Upper", "Highest confidence (%)", () => u.Threshold_Upper, v => u.Threshold_Upper = v, 0, 100));
            g.Fields.Add(I("MaxImagesPerMonth", "Max pictures per month (0 = no limit)", () => u.MaxImagesPerMonth, v => u.MaxImagesPerMonth = v, 0, 10000000));
            g.Fields.Add(B("UseAsRefinementServer", "Use as refinement server", () => u.UseAsRefinementServer, v => u.UseAsRefinementServer = v));
            g.Fields.Add(T("RefinementObjects", "Refinement objects", () => u.RefinementObjects, v => u.RefinementObjects = v));
            return new List<Group> { g };
        }

        private static HashSet<string> Ids(IEnumerable<Group> groups) => new HashSet<string>(groups.SelectMany(g => g.Fields).Select(f => f.Id));

        //scope "main" (menu), "main:<section>", "main:advanced", "cameras", "camera:<name>" (= its General tab),
        //"camera:<name>:<section>", "object:<camera>|<object>", "servers", "server:<n>", "server:<n>:advanced"
        private static Page Build(string scope)
        {
            AppSettings.ClsSettings s = AppSettings.Settings;
            Page pg = new Page();

            if (scope == "main")
            {
                pg.Title = "Settings";
                Group a = new Group { Name = "AITool" };
                for (int i = 0; i < MainSections.Length; i++)
                    a.Links.Add((MainLabels[i], "main:" + MainSections[i], ""));
                a.Links.Add(("Advanced", "main:advanced", "every other setting"));
                Group b = new Group { Name = "Cameras and AI servers" };
                b.Links.Add(("Cameras", "cameras", $"{s.CameraList.Count}"));
                b.Links.Add(("AI servers", "servers", $"{s.AIURLList.Count}"));
                pg.Groups.Add(a);
                pg.Groups.Add(b);
                return pg;
            }

            if (scope.StartsWith("main:"))
            {
                string sec = scope.Substring(5);
                for (int i = 0; i < MainSections.Length; i++)
                    pg.Tabs.Add((MainLabels[i], "main:" + MainSections[i]));
                pg.Tabs.Add(("Advanced", "main:advanced"));
                pg.Title = "AITool settings";
                pg.Back = "main";
                pg.Target = s;
                if (sec == "advanced")
                {
                    pg.AdvancedOnly = true;
                    foreach (string m in MainSections)
                        pg.Curated.UnionWith(Ids(MainGroups(m)));
                }
                else
                    pg.Groups = MainGroups(sec);
                return pg;
            }

            if (scope == "cameras")
            {
                pg.Title = "Cameras";
                pg.Back = "main";
                Group g = new Group { Name = "Pick a camera" };
                foreach (Camera c in s.CameraList.OrderBy(c => c.Name))
                    g.Links.Add((c.Name, "camera:" + c.Name, !c.enabled ? "off" : c.Paused ? "paused" : ""));
                pg.Groups.Add(g);
                return pg;
            }

            if (scope.StartsWith("camera:"))
            {
                //camera:<name> or camera:<name>:<section> (camera names can't contain ':' here, so the last ':' splits)
                string rest = scope.Substring(7);
                string sec = "general";
                int colon = rest.LastIndexOf(':');
                if (colon > 0 && (CamSections.Contains(rest.Substring(colon + 1)) || rest.Substring(colon + 1) == "advanced"))
                {
                    sec = rest.Substring(colon + 1);
                    rest = rest.Substring(0, colon);
                }
                Camera c = FindCamera(rest);
                for (int i = 0; i < CamSections.Length; i++)
                    pg.Tabs.Add((CamLabels[i], "camera:" + c.Name + ":" + CamSections[i]));
                pg.Tabs.Add(("Advanced", "camera:" + c.Name + ":advanced"));
                pg.Title = c.Name;
                pg.Back = "cameras";
                pg.Target = c;
                if (sec == "advanced")
                {
                    pg.AdvancedOnly = true;
                    foreach (string m in CamSections)
                        pg.Curated.UnionWith(Ids(CameraGroups(c, m)));
                }
                else
                    pg.Groups = CameraGroups(c, sec);
                return pg;
            }

            if (scope.StartsWith("object:"))
            {
                string rest = scope.Substring(7);
                int bar = rest.LastIndexOf('|');
                if (bar < 0)
                    throw new ArgumentException("Bad object.");
                Camera c = FindCamera(rest.Substring(0, bar));
                string oname = rest.Substring(bar + 1);
                ClsRelevantObject o = c.DefaultTriggeringObjects?.ObjectList.FirstOrDefault(x => string.Equals(x.Name, oname, StringComparison.OrdinalIgnoreCase));
                if (o == null)
                    throw new ArgumentException("Object not found: " + oname);
                Group g = new Group { Name = $"{o.Name} on {c.Name}" };
                g.Fields.Add(B("Enabled", "Relevant (ticked) on this camera", () => o.Enabled, v => o.Enabled = v));
                g.Fields.Add(B("Trigger", "Triggers alerts", () => o.Trigger, v => o.Trigger = v));
                g.Fields.Add(D("Threshold_lower", "Lowest confidence (%)", () => o.Threshold_lower, v => o.Threshold_lower = v, 0, 100));
                g.Fields.Add(D("Threshold_upper", "Highest confidence (%)", () => o.Threshold_upper, v => o.Threshold_upper = v, 0, 100));
                g.Fields.Add(D("PredSizeMinPercentOfImage", "Min size (% of the picture)", () => o.PredSizeMinPercentOfImage, v => o.PredSizeMinPercentOfImage = v, 0, 100));
                g.Fields.Add(D("PredSizeMaxPercentOfImage", "Max size (% of the picture)", () => o.PredSizeMaxPercentOfImage, v => o.PredSizeMaxPercentOfImage = v, 0, 100));
                g.Fields.Add(T("ActiveTimeRange", "Active times (e.g. 00:00:00-23:59:59)", () => o.ActiveTimeRange, v => o.ActiveTimeRange = v));
                pg.Groups.Add(g);
                pg.Title = o.Name;
                pg.Back = "camera:" + c.Name + ":objects";
                pg.Target = o;
                return pg;
            }

            if (scope == "servers")
            {
                pg.Title = "AI servers";
                pg.Back = "main";
                Group g = new Group { Name = "Pick an AI server" };
                for (int i = 0; i < s.AIURLList.Count; i++)
                {
                    ClsURLItem u = s.AIURLList[i];
                    bool on = u.Enabled;
                    g.Links.Add(($"{(u.Name.Length > 0 ? u.Name : u.url)}", "server:" + i, on ? u.url : "off"));
                }
                pg.Groups.Add(g);
                return pg;
            }

            if (scope.StartsWith("server:"))
            {
                string rest = scope.Substring(7);
                bool adv = rest.EndsWith(":advanced", StringComparison.Ordinal);
                if (adv)
                    rest = rest.Substring(0, rest.Length - ":advanced".Length);
                if (rest.EndsWith(":general", StringComparison.Ordinal))
                    rest = rest.Substring(0, rest.Length - ":general".Length);
                if (!int.TryParse(rest, out int i) || i < 0 || i >= s.AIURLList.Count)
                    throw new ArgumentException("AI server not found.");
                ClsURLItem u = s.AIURLList[i];
                pg.Tabs.Add(("General", "server:" + i + ":general"));
                pg.Tabs.Add(("Advanced", "server:" + i + ":advanced"));
                pg.Title = u.Name.Length > 0 ? u.Name : u.url;
                pg.Back = "servers";
                pg.Target = u;
                if (adv)
                {
                    pg.AdvancedOnly = true;
                    pg.Curated = Ids(ServerGroups(u));
                }
                else
                    pg.Groups = ServerGroups(u);
                return pg;
            }

            throw new ArgumentException("Unknown page.");
        }

        private static Camera FindCamera(string name)
        {
            Camera c = AppSettings.Settings.CameraList.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (c == null)
                throw new ArgumentException("Camera not found: " + name);
            return c;
        }

        // ---------- Advanced: every other simple setting, found automatically ----------
        private static readonly string[] SkipNames = { "SettingsFileName", "SettingsValid", "HistoryFileName", "HistoryDBFileName", "Name", "LastHashCode", "LastRepair",
                                                       "UpdateLastAutoCheck", "UpdatePendingInstaller", "UpdatePendingVersion", "Hits", "Order", "IsValid", "IsOnline" };

        private static bool IsSensitive(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("password") || n.Contains("token") || n.Contains("apikey") || n.Contains("secret") || n.EndsWith("key") || n.Contains("keyid") || n.EndsWith("encrypted");
        }

        private static List<Field> Advanced(object target, HashSet<string> already)
        {
            List<Field> ret = new List<Field>();
            if (target == null)
                return ret;
            Type t = target.GetType();
            IEnumerable<MemberInfo> members = t.GetFields(BindingFlags.Public | BindingFlags.Instance).Cast<MemberInfo>()
                .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0));
            foreach (MemberInfo m in members.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (already.Contains(m.Name) || SkipNames.Contains(m.Name) || m.GetCustomAttribute<JsonIgnoreAttribute>() != null)
                    continue;
                string ln = m.Name.ToLowerInvariant();
                if (ln.StartsWith("phonepage") ||   //the phone page's own settings (and users) are only changed on the PC
                    ln.StartsWith("stats_") || ln.StartsWith("last_") || ln.StartsWith("lastused") || ln.Contains("filter"))
                    continue;
                Type mt = m is FieldInfo fi ? fi.FieldType : ((PropertyInfo)m).PropertyType;
                string kind = mt == typeof(bool) ? "bool" : (mt == typeof(int) || mt == typeof(long)) ? "int" : mt == typeof(double) ? "double" : mt == typeof(string) ? "text" : null;
                if (kind == null)
                    continue;
                MemberInfo mm = m;
                Func<object> get = () => mm is FieldInfo f2 ? f2.GetValue(target) : ((PropertyInfo)mm).GetValue(target);
                Action<object> setRaw = v => { if (mm is FieldInfo f3) f3.SetValue(target, v); else ((PropertyInfo)mm).SetValue(target, v); };
                bool sensitive = kind == "text" && IsSensitive(m.Name);
                bool encrypted = m.Name.EndsWith("Encrypted", StringComparison.Ordinal);
                Field f = new Field { Id = m.Name, Label = m.Name, Kind = sensitive ? "password" : kind };
                if (sensitive)
                    f.Get = () => string.IsNullOrEmpty(get() as string) ? "" : "(set)";
                else
                    f.Get = get;
                f.Set = v =>
                {
                    if (mt == typeof(bool)) setRaw(ParseBool(v));
                    else if (mt == typeof(int)) setRaw((int)ParseNum(v));
                    else if (mt == typeof(long)) setRaw((long)ParseNum(v));
                    else if (mt == typeof(double)) setRaw(ParseNum(v));
                    else setRaw(encrypted ? (v ?? "").Trim().Encrypt() : (v ?? ""));
                };
                ret.Add(f);
            }
            return ret;
        }

        // ---------- what the phone asks for ----------
        public static string PageJson(string scope)
        {
            Page pg = Build(string.IsNullOrEmpty(scope) ? "main" : scope);
            List<Field> adv = pg.AdvancedOnly ? Advanced(pg.Target, pg.Curated) : new List<Field>();
            var outGroups = pg.Groups.Select(g => new
            {
                name = g.Name,
                fields = g.Fields.Select(F).ToList(),
                links = g.Links.Select(l => new { label = l.label, scope = l.scope, note = l.note }).ToList()
            }).ToList();
            if (pg.AdvancedOnly)
                outGroups.Insert(0, new { name = $"Advanced: {adv.Count} more settings, by their settings-file names", fields = adv.Select(F).ToList(), links = new[] { new { label = "", scope = "", note = "" } }.Take(0).ToList() });
            return JsonConvert.SerializeObject(new
            {
                title = pg.Title,
                scope,
                back = pg.Back,
                tabs = pg.Tabs.Select(t => new { label = t.label, scope = t.scope }).ToList(),
                groups = outGroups
            });
        }

        private static object F(Field f)
        {
            object v;
            try { v = f.Get(); } catch { v = null; }
            if (v is double d)
                v = d.ToString("0.######", Inv);
            return new { id = f.Id, label = f.Label, help = f.Help, kind = f.Kind, value = v, min = double.IsNaN(f.Min) ? (double?)null : f.Min, max = double.IsNaN(f.Max) ? (double?)null : f.Max };
        }

        public static string Set(string scope, string id, string value, string who = "")
        {
            try
            {
                Page pg = Build(string.IsNullOrEmpty(scope) ? "main" : scope);
                Field f = pg.AdvancedOnly ? Advanced(pg.Target, pg.Curated).FirstOrDefault(x => x.Id == id)
                                          : pg.Groups.SelectMany(g => g.Fields).FirstOrDefault(x => x.Id == id);
                if (f == null)
                    return "That setting can't be changed here.";
                f.Set(value);
                if (pg.Target is Camera cam && id == "enabled")
                    cam.UpdateCamera();
                AppSettings.SaveAsync(true);
                Log($"Phone page ({who}): changed {pg.Title} > {f.Label}{(f.Kind == "password" ? "" : " to " + Shorten(value))}");
                try { Changed?.Invoke(); } catch { }
                return "Saved.";
            }
            catch (Exception ex)
            {
                return "Not saved: " + ex.Message;
            }
        }

        private static string Shorten(string v)
        {
            v = v ?? "";
            return v.Length > 60 ? v.Substring(0, 60) + "..." : v;
        }
    }
}
