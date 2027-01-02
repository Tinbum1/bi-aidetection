using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace AITool
{
    /// <summary>
    /// Which notification services (Telegram, Pushover, MQTT) are set up.
    /// A service that isn't set up is hidden from the camera screens, and its
    /// per-camera object lists aren't saved, which keeps the settings file smaller.
    /// A service counts as set up when everything it needs to send has been entered (Telegram: token AND chat ID;
    /// Pushover: API key AND user key; MQTT: server), or when any camera already has it turned on (so nobody loses
    /// settings they use). MQTT's user and password aren't needed: many brokers don't use them.
    /// </summary>
    public static class NotifyServices
    {
        public const string MqttDefaultServer = "mqtt:1883";

        /// <summary>Raised when the MQTT server settings are changed, so the Settings page can show the new values.</summary>
        public static event Action MqttChanged;
        public static void RaiseMqttChanged()
        {
            try { MqttChanged?.Invoke(); } catch { }
        }

        private static bool AnyCamera(Func<Camera, bool> test)
        {
            try
            {
                List<Camera> cams = AppSettings.Settings?.CameraList;
                return cams != null && cams.ToList().Any(c => c != null && test(c));
            }
            catch { return false; }
        }

        public static bool TelegramInUse
        {
            get
            {
                if (AppSettings.Settings == null) return true;
                bool chat = AppSettings.Settings.telegram_chatids != null && AppSettings.Settings.telegram_chatids.Any(x => !string.IsNullOrWhiteSpace(x));
                return (!string.IsNullOrWhiteSpace(AppSettings.Settings.telegram_token) && chat) || AnyCamera(c => c.telegram_enabled);
            }
        }

        public static bool PushoverInUse
        {
            get
            {
                if (AppSettings.Settings == null) return true;
                return (!string.IsNullOrWhiteSpace(AppSettings.Settings.pushover_APIKey) && !string.IsNullOrWhiteSpace(AppSettings.Settings.pushover_UserKey)) || AnyCamera(c => c.Action_pushover_enabled);
            }
        }

        public static bool MqttInUse
        {
            get
            {
                if (AppSettings.Settings == null) return true;
                string server = (AppSettings.Settings.mqtt_serverandport ?? "").Trim();
                if (server.Length == 0)
                    return AnyCamera(c => c.Action_mqtt_enabled);
                //"mqtt:1883" is only the example AITool starts with, so it doesn't count on its own
                return !server.Equals(MqttDefaultServer, StringComparison.OrdinalIgnoreCase) || AnyCamera(c => c.Action_mqtt_enabled);
            }
        }

        /// <summary>
        /// True when two object lists have the same settings for every object (hit counts and sizes seen are ignored).
        /// </summary>
        public static bool SameObjects(ClsRelevantObjectManager a, ClsRelevantObjectManager b)
        {
            try
            {
                if (a?.ObjectList == null || b?.ObjectList == null)
                    return false;
                string Sig(ClsRelevantObjectManager m) => string.Join("|", m.ObjectList.ToList()
                    .Where(o => o != null)
                    .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.ActiveTimeRange)
                    .Select(o => $"{o.Name.ToLower()};{o.Enabled};{o.Trigger};{o.Threshold_lower};{o.Threshold_upper};{o.ActiveTimeRange};{o.IgnoreImageMask};{o.IgnoreDynamicMask};{o.PredSizeMinPercentOfImage};{o.PredSizeMaxPercentOfImage}"));
                return Sig(a) == Sig(b);
            }
            catch { return false; }
        }

        /// <summary>
        /// Hides controls that sit one above another in a panel (like the group boxes on the Actions window)
        /// and moves everything below each one up, so no gap is left.
        /// </summary>
        public static void HideAndClose(Control container, params Control[] hide)
        {
            try
            {
                container.SuspendLayout();
                //Visible can't be used here: it reads false for everything until the window is on screen
                foreach (Control h in hide.Where(x => x != null).Distinct().OrderByDescending(x => x.Top))
                {
                    int gap = 6;
                    int shift = h.Height + gap;
                    int bottom = h.Bottom;
                    h.Visible = false;
                    foreach (Control c in container.Controls)
                    {
                        if (c != h && c.Top >= bottom)
                            c.Top -= shift;
                    }
                }
            }
            catch (Exception ex)
            {
                AITOOL.Log($"Error: {ex.Message}");
            }
            finally
            {
                container.ResumeLayout();
            }
        }
    }
}
