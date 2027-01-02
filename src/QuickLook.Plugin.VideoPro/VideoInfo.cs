using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MediaPreview.Core;
using QuickLook.MediaInfo;
using QuickLook.MediaInfo.Core;

namespace QuickLook.Plugin.VideoPro
{
    /// <summary>
    /// One-line metadata snapshot of a video file, read with the same MediaInfoLib wrapper
    /// QuickLook's built-in VideoViewer uses (runtimes\win-{x64,x86,arm64}\native\MediaInfo.dll).
    /// </summary>
    internal sealed class VideoInfo
    {
        public string Format = "—";
        public string Duration = "—";
        public string FileSize = "—";
        public string OverallBitRate = "—";
        public string VideoCodec = "—";
        public string Resolution = "—";
        public string FrameRate = "—";
        public double FrameRateValue;
        public string VideoBitRate = "—";
        public string BitDepth = "—";
        public string ColorSpace = "—";
        public string Hdr = "—";
        public string Rotation = "—";
        public string CreationTime = "—";
        public string Location = "—";
        public readonly List<string> AudioTracks = new List<string>();
        public readonly List<string> SubtitleTracks = new List<string>();

        /// <summary>UI language used for Chinese place names in the location row (set by the panel).</summary>
        public static QuickLookPro.Geo.GeoLanguage PhotoLanguageOverride = QuickLookPro.Geo.GeoLanguage.English;

        public static string NativeDirectory()
        {
            string baseDir = Path.GetDirectoryName(typeof(VideoInfo).Assembly.Location) ?? ".";
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? string.Empty;
            string archW6432 = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? string.Empty;
            bool arm64 = arch.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0
                         || archW6432.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0;
            string rid = arm64 ? "win-arm64" : (Environment.Is64BitProcess ? "win-x64" : "win-x86");
            return Path.Combine(baseDir, "runtimes", rid, "native");
        }

        public static VideoInfo Read(string path)
        {
            var info = new VideoInfo();
            try
            {
                using (var media = new MediaInfoNative(NativeDirectory()))
                {
                    if (media.Open(path) == 0)
                        return info;
                    string format = media.Get(StreamKind.General, 0, "Format");
                    string profile = media.Get(StreamKind.General, 0, "Format_Profile");
                    info.Format = Combine(format, profile);
                    info.Duration = FormatDuration(media.Get(StreamKind.General, 0, "Duration"));
                    info.FileSize = FormatSize(media.Get(StreamKind.General, 0, "FileSize"));
                    info.OverallBitRate = FormatRate(media.Get(StreamKind.General, 0, "OverallBitRate"));
                    info.CreationTime = FirstNonEmpty(
                        media.Get(StreamKind.General, 0, "Recorded_Date"),
                        media.Get(StreamKind.General, 0, "Encoded_Date"),
                        media.Get(StreamKind.General, 0, "Tagged_Date"));
                    info.Location = FirstNonEmpty(
                        media.Get(StreamKind.General, 0, "Recorded_Location"),
                        media.Get(StreamKind.General, 0, "com.apple.quicktime.location.ISO6709"),
                        media.Get(StreamKind.General, 0, "Location"));
                    // GPS coordinates → offline place names (same GeoNames dataset as Photo Pro).
                    double latitude, longitude;
                    if (GeoCoordinates.TryParse(info.Location, out latitude, out longitude))
                    {
                        string coordinates = GeoCoordinates.Format(latitude, longitude);
                        info.Location = coordinates;
                        try
                        {
                            QuickLookPro.Geo.GeoPlace place = QuickLookPro.Geo.GeoGeocoder.Shared?.Lookup(latitude, longitude, PhotoLanguageOverride);
                            if (place != null && place.HasAny)
                                info.Location = place.DisplayName + " · " + coordinates;
                        }
                        catch (Exception)
                        {
                        }
                    }

                    int videoCount = media.CountGet(StreamKind.Video);
                    if (videoCount > 0)
                    {
                        string codec = media.Get(StreamKind.Video, 0, "Format");
                        string codecProfile = media.Get(StreamKind.Video, 0, "Format_Profile");
                        info.VideoCodec = Combine(codec, codecProfile);
                        string width = media.Get(StreamKind.Video, 0, "Width");
                        string height = media.Get(StreamKind.Video, 0, "Height");
                        info.Resolution = string.IsNullOrEmpty(width) || string.IsNullOrEmpty(height) ? "—" : width + " × " + height;
                        string fps = media.Get(StreamKind.Video, 0, "FrameRate");
                        info.FrameRate = string.IsNullOrEmpty(fps) ? "—" : fps + " fps";
                        double fpsValue;
                        if (double.TryParse(fps, NumberStyles.Float, CultureInfo.InvariantCulture, out fpsValue) && fpsValue > 0)
                            info.FrameRateValue = fpsValue;
                        info.VideoBitRate = FormatRate(media.Get(StreamKind.Video, 0, "BitRate"));
                        string depth = media.Get(StreamKind.Video, 0, "BitDepth");
                        info.BitDepth = string.IsNullOrEmpty(depth) ? "—" : depth + " bit";
                        info.ColorSpace = FirstNonEmpty(media.Get(StreamKind.Video, 0, "ColorSpace"), media.Get(StreamKind.Video, 0, "ChromaSubsampling"));
                        info.Hdr = FirstNonEmpty(media.Get(StreamKind.Video, 0, "HDR_Format"), media.Get(StreamKind.Video, 0, "transfer_characteristics"));
                        string rotation = media.Get(StreamKind.Video, 0, "Rotation");
                        info.Rotation = string.IsNullOrEmpty(rotation) || rotation == "0" ? "—" : rotation + "°";
                    }

                    int audioCount = media.CountGet(StreamKind.Audio);
                    for (int i = 0; i < audioCount; i++)
                    {
                        var parts = new List<string>();
                        Add(parts, media.Get(StreamKind.Audio, i, "Format"));
                        string channels = media.Get(StreamKind.Audio, i, "ChannelLayout");
                        string channelCount = media.Get(StreamKind.Audio, i, "Channels");
                        Add(parts, string.IsNullOrEmpty(channels) ? (channelCount.Length > 0 ? channelCount + "ch" : string.Empty) : channels);
                        string rate = media.Get(StreamKind.Audio, i, "SamplingRate");
                        if (rate.Length > 0)
                            parts.Add(double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz) ? (hz / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " kHz" : rate);
                        string bitrate = media.Get(StreamKind.Audio, i, "BitRate");
                        if (bitrate.Length > 0)
                            parts.Add(FormatRate(bitrate));
                        string language = media.Get(StreamKind.Audio, i, "Language");
                        if (language.Length > 0)
                            parts.Add(language);
                        info.AudioTracks.Add(string.Join(" · ", parts));
                    }

                    int textCount = media.CountGet(StreamKind.Text);
                    for (int i = 0; i < textCount; i++)
                    {
                        var parts = new List<string>();
                        Add(parts, media.Get(StreamKind.Text, i, "Format"));
                        Add(parts, media.Get(StreamKind.Text, i, "Language"));
                        Add(parts, media.Get(StreamKind.Text, i, "Title"));
                        info.SubtitleTracks.Add(string.Join(" · ", parts));
                    }
                    media.Close();
                }
            }
            catch (Exception)
            {
                // MediaInfo unavailable for this build / architecture: keep the basic info.
            }
            return info;
        }

        public List<KeyValuePair<string, string>> Lines(MediaPreview.Core.UiLanguage language)
        {
            var list = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(language.Get("T0017"), Format),
                new KeyValuePair<string, string>(language.Get("T0018"), Duration),
                new KeyValuePair<string, string>(language.Get(LocKeys.Location), Location),
                new KeyValuePair<string, string>(language.Get("T0020"), FileSize),
                new KeyValuePair<string, string>(language.Get("T0021"), OverallBitRate),
                new KeyValuePair<string, string>(language.Get("T0022"), VideoCodec),
                new KeyValuePair<string, string>(language.Get("T0023"), Resolution),
                new KeyValuePair<string, string>(language.Get("T0024"), FrameRate),
                new KeyValuePair<string, string>(language.Get("T0025"), VideoBitRate),
                new KeyValuePair<string, string>(language.Get("T0026"), BitDepth),
                new KeyValuePair<string, string>(language.Get("T0027"), ColorSpace),
                new KeyValuePair<string, string>(language.Get("T0028"), Hdr),
                new KeyValuePair<string, string>(language.Get("T0029"), Rotation),
                new KeyValuePair<string, string>(language.Get("T0030"), CreationTime),
            };
            if (AudioTracks.Count == 0)
                list.Add(new KeyValuePair<string, string>(language.Get(LocKeys.AudioTrack), "—"));
            else
                for (int i = 0; i < AudioTracks.Count; i++)
                    list.Add(new KeyValuePair<string, string>(language.Get(LocKeys.AudioTrack) + " " + (i + 1), AudioTracks[i]));
            if (SubtitleTracks.Count == 0)
                list.Add(new KeyValuePair<string, string>(language.Get(LocKeys.Subtitles), "—"));
            else
                for (int i = 0; i < SubtitleTracks.Count; i++)
                    list.Add(new KeyValuePair<string, string>(language.Get(LocKeys.Subtitles) + " " + (i + 1), SubtitleTracks[i]));
            return list;
        }

        private static void Add(List<string> parts, string value)
        {
            if (!string.IsNullOrEmpty(value))
                parts.Add(value);
        }

        private static string Combine(string a, string b)
        {
            if (string.IsNullOrEmpty(a))
                return string.IsNullOrEmpty(b) ? "—" : b;
            return string.IsNullOrEmpty(b) ? a : a + " (" + b + ")";
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
                if (!string.IsNullOrEmpty(value))
                    return value;
            return "—";
        }

        private static string FormatDuration(string milliseconds)
        {
            double ms;
            if (!double.TryParse(milliseconds, NumberStyles.Float, CultureInfo.InvariantCulture, out ms) || ms <= 0)
                return "—";
            var span = TimeSpan.FromMilliseconds(ms);
            return span.TotalHours >= 1 ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", span.Minutes, span.Seconds);
        }

        private static string FormatSize(string bytes)
        {
            double value;
            if (!double.TryParse(bytes, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value <= 0)
                return "—";
            if (value >= 1024 * 1024 * 1024)
                return (value / (1024 * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (value >= 1024 * 1024)
                return (value / (1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (value / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        }

        private static string FormatRate(string bitsPerSecond)
        {
            double value;
            if (!double.TryParse(bitsPerSecond, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value <= 0)
                return "—";
            if (value >= 1e6)
                return (value / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + " Mbps";
            if (value >= 1e3)
                return (value / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + " kbps";
            return value.ToString("0", CultureInfo.InvariantCulture) + " bps";
        }
    }
}
