using System;
using QuickLook.Common.Helpers;

namespace QuickLook.Plugin.VideoPro
{
    /// <summary>
    /// Per-user plugin preferences kept through QuickLook's SettingHelper, stored in
    /// %AppData%\pooi.moe\QuickLook\QuickLook.Plugin.VideoPro.config (portable: UserData\).
    /// Same layout as Photo Pro; the info-panel toggle will be used once playback is implemented.
    /// </summary>
    internal static class PluginSettings
    {
        private const string Domain = "QuickLook.Plugin.VideoPro";
        private const string ShowInfoPanelKey = "ShowInfoPanel";

        /// <summary>Whether the metadata panel is shown; toggled with the H key.</summary>
        public static bool ShowInfoPanel
        {
            get
            {
                try
                {
                    return SettingHelper.Get(ShowInfoPanelKey, true, Domain);
                }
                catch
                {
                    return true;
                }
            }
        }

        private const string PlaybackRateKey = "PlaybackRate";
        private const string VolumeKey = "Volume";

        /// <summary>Last playback speed (1.0–16.0, default 1.0).</summary>
        public static double PlaybackRate
        {
            get
            {
                try
                {
                    double value = SettingHelper.Get(PlaybackRateKey, 1.0, Domain);
                    return value >= 0.1 && value <= 16.0 ? value : 1.0;
                }
                catch
                {
                    return 1.0;
                }
            }
        }

        public static void SetPlaybackRate(double value)
        {
            try { SettingHelper.Set(PlaybackRateKey, Math.Max(0.1, Math.Min(16.0, value)), Domain); } catch { }
        }

        /// <summary>Last volume 0–100 (default 80).</summary>
        public static int Volume
        {
            get
            {
                try
                {
                    int value = SettingHelper.Get(VolumeKey, 80, Domain);
                    return Math.Max(0, Math.Min(100, value));
                }
                catch
                {
                    return 80;
                }
            }
        }

        public static void SetVolume(int value)
        {
            try { SettingHelper.Set(VolumeKey, Math.Max(0, Math.Min(100, value)), Domain); } catch { }
        }

        public static void SetShowInfoPanel(bool value)
        {
            try
            {
                SettingHelper.Set(ShowInfoPanelKey, value, Domain);
            }
            catch
            {
                // Read-only profile or missing host helper: the toggle still works for this preview.
            }
        }
    }
}
