using System;
using System.IO;
using System.Windows;
using MediaPreview.Core;
using QuickLook.Common.Plugin;

namespace QuickLook.Plugin.VideoPro
{
    /// <summary>
    /// QuickLook viewer plugin: Video Pro — video metadata preview and playback.
    ///
    /// Priority 20 is above the built-in VideoViewer (Priority = -3) so this plugin wins for the
    /// video formats it claims. Playback runs on LibVLC (FFmpeg-grade format coverage), with a
    /// MediaInfo metadata panel shown by default, frame histogram, playback speed, external /
    /// embedded subtitle selection and audio-track selection.
    /// </summary>
    public sealed class Plugin : IViewer
    {
        private VideoProPanel _panel;
        private SpherePanel _spherePanel;
        private SphereMedia _sphereMedia;

        public int Priority
        {
            get { return 31; }   // above Photo Pro (30) for 360° spherical video (.insv)
        }

        public void Init()
        {
            TranslationLoader.ConfigPath = UiText.ConfigPath;
        }

        public bool CanHandle(string path)
        {
            // 360° spherical video: .insv is in MediaFormats; .lrv (Insta360 low-resolution proxy)
            // is also handled here since it moved from Photo Pro.
            if (!string.IsNullOrEmpty(path))
            {
                string extension = Path.GetExtension(path);
                if (extension.Equals(".lrv", StringComparison.OrdinalIgnoreCase))
                    return MediaDetector.Detect(path) != null;
            }
            return MediaFormats.CanHandle(path, MediaKind.Video);
        }

        public void Prepare(string path, ContextObject context)
        {
            _sphereMedia = MediaDetector.Detect(path);
            if (_sphereMedia != null)
            {
                context.Title = _sphereMedia.IsProxy
                    ? Path.GetFileName(path) + " (preview: " + Path.GetFileName(_sphereMedia.SourcePath) + ")"
                    : Path.GetFileName(path);
                try { context.Theme = UiTheme.IsDark() ? QuickLook.Common.Plugin.Themes.Dark : QuickLook.Common.Plugin.Themes.Light; } catch { }
                var area = SystemParameters.WorkArea;
                context.PreferredSize = new Size(Math.Min(1280, area.Width * 0.8), Math.Min(800, area.Height * 0.8));
                return;
            }
            context.Title = Path.GetFileName(path);
            context.SetPreferredSizeFit(new Size(1280, 760), 0.85);
            context.TitlebarOverlap = false;
            context.TitlebarBlurVisibility = false;
            context.TitlebarColourVisibility = false;
            context.CanResize = true;
            context.FullWindowDragging = false;
        }

        public void View(string path, ContextObject context)
        {
            if (_sphereMedia != null)
            {
                var sphere = new SpherePanel();
                _spherePanel = sphere;
                sphere.Finished += _ => context.IsBusy = false;
                context.ViewerContent = sphere;
                context.IsBusy = true;
                sphere.Load(_sphereMedia);
                return;
            }
            _panel = new VideoProPanel(path, UiText.DetectLanguage());
            context.ViewerContent = _panel;
            context.Title = Path.GetFileName(path);
        }

        public void Cleanup()
        {
            if (_spherePanel != null)
            {
                try { _spherePanel.Dispose(); } catch { }
            }
            _spherePanel = null;
            _sphereMedia = null;
            if (_panel != null)
            {
                try { _panel.Dispose(); } catch { }
            }
            _panel = null;
        }
    }
}
