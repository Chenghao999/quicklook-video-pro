using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using LibVLCSharp.WPF;
using MediaPreview.Core;

namespace QuickLook.Plugin.VideoPro
{
    /// <summary>
    /// Video Pro viewer: LibVLC playback (the same FFmpeg-grade engine family used by IINA/mpv-style
    /// players, here via LibVLC), a metadata panel shown by default (H toggles), playback speed,
    /// frame histogram, external/embedded subtitle and audio-track selection.
    /// </summary>
    public sealed class VideoProPanel : Grid, IDisposable
    {
        private string _path;
        private readonly UiLanguage _language;
        private IList<SubtitleFile> _externalSubtitles;
        private readonly List<string> _playlist = new List<string>();
        private int _playlistIndex = -1;
        private TextBlock _fileLabel;

        private LibVLC _libvlc;
        private LibVLCSharp.Shared.MediaPlayer _player;
        private Media _media;
        private VideoView _videoView;

        private Border _infoPanel;
        private StackPanel _infoStack;
        private TextBlock _placeholder;
        private ThumbnailExtractor _thumbs;
        private Popup _thumbPopup;
        private Image _thumbImage;
        private TextBlock _thumbTimeLabel;
        private DispatcherTimer _hoverTimer;
        private long _hoverMs;
        private Border _subtitleBar;
        private TextBlock _subtitleOverlay;
        private IList<SubtitleCue> _externalCues = new List<SubtitleCue>();
        private SubtitleFile _preferredSubtitle;
        private TextBlock _timeLabel;
        private TextBlock _titleLabel;
        private Button _playButton;
        private Slider _position;
        private Slider _volume;
        private ComboBox _speedBox;
        private ComboBox _subtitleBox;
        private ComboBox _audioBox;
        private HistogramView _histogram;

        private long _lengthMs;
        private double _frameSeconds = 1.0 / 30.0;
        private double _rate = 1.0;
        private bool _syncingPosition;
        private bool _panelVisible;
        private bool _tracksLoaded;
        private bool _externalSubtitleAdded;
        private bool _disposed;
        private DispatcherTimer _snapshotTimer;
        private string _pendingSnapshot;

        private static readonly Brush DarkBackground = Freeze(Color.FromRgb(0x0B, 0x0B, 0x0D));
        private static readonly Brush DarkPanel = Freeze(Color.FromRgb(0x15, 0x15, 0x19));
        private static readonly Brush DarkText = Freeze(Color.FromRgb(0xD8, 0xD4, 0xCC));
        private static readonly Brush DarkMuted = Freeze(Color.FromRgb(0x8A, 0x87, 0x80));
        private static readonly Brush LightBackground = Freeze(Color.FromRgb(0xFA, 0xF9, 0xF6));
        private static readonly Brush LightPanel = Freeze(Color.FromRgb(0xEF, 0xEC, 0xE4));
        private static readonly Brush LightText = Freeze(Color.FromRgb(0x26, 0x24, 0x1F));
        private static readonly Brush LightMuted = Freeze(Color.FromRgb(0x6E, 0x6A, 0x63));
        private static readonly Brush Accent = Freeze(Color.FromRgb(0xE6, 0xC8, 0x4F));

        private Brush _textBrush;
        private Brush _mutedBrush;
        private Brush _accentBrush;
        private Brush _controlBrush;
        private Brush _borderBrush;

        public VideoProPanel(string path, UiLanguage language)
        {
            _path = path;
            _language = language ?? UiLanguage.English;
            _panelVisible = PluginSettings.ShowInfoPanel;
            _externalSubtitles = SubtitleSidecar.Discover(path) ?? new List<SubtitleFile>();
            BuildPlaylist(path);

            bool dark = UiTheme.IsDark();
            _textBrush = dark ? DarkText : LightText;
            _mutedBrush = dark ? DarkMuted : LightMuted;
            _accentBrush = dark ? Accent : Freeze(Color.FromRgb(0x9A, 0x7B, 0x16));
            _controlBrush = dark ? Freeze(Color.FromRgb(0x24, 0x24, 0x2B)) : Freeze(Color.FromRgb(0xE4, 0xDF, 0xD4));
            _borderBrush = dark ? Freeze(Color.FromRgb(0x3A, 0x3A, 0x42)) : Freeze(Color.FromRgb(0xC9, 0xC3, 0xB6));
            Background = dark ? DarkBackground : LightBackground;

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var stage = new Grid { Background = Brushes.Black };
            SetColumn(stage, 0);
            SetRow(stage, 0);
            Children.Add(stage);

            _placeholder = new TextBlock
            {
                Text = _language.Get(LocKeys.Loading),
                Foreground = _mutedBrush,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(24),
            };
            stage.Children.Add(_placeholder);

            _controls = BuildControls();
            _controls.Background = dark ? DarkPanel : LightPanel;
            SetColumn(_controls, 0);
            SetRow(_controls, 1);
            Children.Add(_controls);

            _infoPanel = BuildInfoPanel(dark ? DarkPanel : LightPanel);
            _infoPanel.Visibility = _panelVisible ? Visibility.Visible : Visibility.Collapsed;
            SetColumn(_infoPanel, 1);
            SetRow(_infoPanel, 0);
            SetRowSpan(_infoPanel, 2);
            Children.Add(_infoPanel);

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;

            // Fill the basic panel immediately; MediaInfoLib parsing runs off the UI thread.
            ShowPlaceholderInfo(Path.GetFileName(path));
            VideoInfo.PhotoLanguageOverride = _language.IsTraditionalChinese ? QuickLookPro.Geo.GeoLanguage.ChineseTraditional
                : _language.IsSimplifiedChinese ? QuickLookPro.Geo.GeoLanguage.Chinese
                : QuickLookPro.Geo.GeoLanguage.English;
            Task.Run(() =>
            {
                VideoInfo info = VideoInfo.Read(path);
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (_disposed) return;
                    PopulateInfo(info);
                }));
            });

            InitializePlayer();

            _subtitleOverlay = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = PluginSettings.SubtitleFontSize,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
            };
            _subtitleBar = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 6, 14, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(24, 0, 24, PluginSettings.SubtitleBottomMargin),
                MaxWidth = 1100,
                Child = _subtitleOverlay,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            stage.Children.Add(_subtitleBar);
        }

        private Grid _controls;

        private Grid BuildControls()
        {
            var grid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // play
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // time
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // position
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // speed
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // subtitle
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // audio
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // volume
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // info toggle

            _playButton = SmallButton(_language.Get(LocKeys.Play));
            _playButton.Click += (s, e) => TogglePause();
            SetColumn(_playButton, 0);
            grid.Children.Add(_playButton);

            _timeLabel = new TextBlock
            {
                Text = "0:00 / 0:00",
                Foreground = _mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                FontSize = 12,
            };
            SetColumn(_timeLabel, 1);
            grid.Children.Add(_timeLabel);

            _position = new Slider { Minimum = 0, Maximum = 1000, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
            _position.ValueChanged += (s, e) =>
            {
                if (_syncingPosition || _player == null || _lengthMs <= 0) return;
                _player.Time = (long)(_position.Value / 1000.0 * _lengthMs);
            };
            _position.MouseMove += OnPositionMouseMove;
            _position.MouseLeave += OnPositionMouseLeave;
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            _hoverTimer.Tick += (s, e) => { _hoverTimer.Stop(); RequestHoverThumb(); };
            _thumbImage = new Image { Width = 240, Height = 135, Stretch = Stretch.Uniform };
            _thumbTimeLabel = new TextBlock { Foreground = Brushes.White, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
            var thumbStack = new StackPanel();
            thumbStack.Children.Add(_thumbImage);
            thumbStack.Children.Add(_thumbTimeLabel);
            _thumbPopup = new Popup
            {
                PlacementTarget = _position,
                Placement = PlacementMode.Top,
                AllowsTransparency = true,
                StaysOpen = true,
                IsHitTestVisible = false,
                VerticalOffset = -8,
                Child = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x10, 0x10, 0x14)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(4, 4, 4, 2),
                    Child = thumbStack,
                },
            };
            SetColumn(_position, 2);
            grid.Children.Add(_position);

            // Presets 0.5× / 1× / 1.5× / 2× / 3×; editable so a custom speed such as 1.75 or 2.5× can be typed.
            _speedBox = new ComboBox { Width = 84, IsEditable = true, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = _language.Get(LocKeys.Speed) };
            foreach (string speed in new[] { "0.5×", "1×", "1.5×", "2×", "3×" })
                _speedBox.Items.Add(speed);
            _speedBox.Text = PluginSettings.PlaybackRate.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "×";
            _speedBox.SelectionChanged += (s, e) => ApplySpeed();
            _speedBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { ApplySpeed(); e.Handled = true; } };
            _speedBox.LostKeyboardFocus += (s, e) => ApplySpeed();
            SetColumn(_speedBox, 3);
            grid.Children.Add(_speedBox);

            _subtitleBox = new ComboBox { MinWidth = 120, MaxWidth = 220, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            _subtitleBox.SelectionChanged += (s, e) => ApplySubtitle();
            SetColumn(_subtitleBox, 4);
            grid.Children.Add(_subtitleBox);

            _audioBox = new ComboBox { MinWidth = 90, MaxWidth = 180, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            _audioBox.SelectionChanged += (s, e) => ApplyAudioTrack();
            SetColumn(_audioBox, 5);
            grid.Children.Add(_audioBox);

            _volume = new Slider { Minimum = 0, Maximum = 100, Value = PluginSettings.Volume, Width = 74, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            _volume.ValueChanged += (s, e) =>
            {
                int volume = (int)_volume.Value;
                if (_player != null)
                    _player.Volume = volume;
                PluginSettings.SetVolume(volume);
            };
            SetColumn(_volume, 6);
            grid.Children.Add(_volume);

            var infoButton = SmallButton("ℹ");
            infoButton.ToolTip = _language.Get(LocKeys.VideoInfo);
            infoButton.Click += (s, e) => ToggleInfoPanel();
            var prevButton = SmallButton("⏮");
            prevButton.ToolTip = _language.Get("T0031");
            prevButton.Click += (s, e) => StepFile(-1);
            var nextButton = SmallButton("⏭");
            nextButton.ToolTip = _language.Get("T0032");
            nextButton.Click += (s, e) => StepFile(1);
            var trailing = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            trailing.Children.Add(prevButton);
            trailing.Children.Add(infoButton);
            trailing.Children.Add(nextButton);
            SetColumn(trailing, 7);
            grid.Children.Add(trailing);

            foreach (Control control in new Control[] { _playButton, prevButton, infoButton, nextButton, _speedBox, _subtitleBox, _audioBox, _position, _volume })
                StyleControl(control);
            _titleLabel.Foreground = _accentBrush;
            _titleLabel.FontSize = 20;
            return grid;
        }

        private Border BuildInfoPanel(Brush background)
        {
            var panel = new Border
            {
                Width = 340,
                Background = background,
                Padding = new Thickness(14, 12, 12, 12),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)),
                BorderThickness = new Thickness(1, 0, 0, 0),
            };
            var dock = new DockPanel();
            _titleLabel = new TextBlock
            {
                Text = "Video Pro",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = Accent,
                Margin = new Thickness(0, 0, 0, 4),
            };
            var fileLabel = new TextBlock
            {
                Text = Path.GetFileName(_path),
                FontSize = 13,
                Foreground = _textBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            };
            var header = new StackPanel();
            header.Children.Add(_titleLabel);
            _fileLabel = fileLabel;
            header.Children.Add(fileLabel);
            header.Children.Add(new TextBlock
            {
                Text = _language.Get(LocKeys.Histogram),
                FontSize = 11,
                Foreground = _mutedBrush,
                Margin = new Thickness(0, 0, 0, 2),
            });
            _histogram = new HistogramView { Height = 70, Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(_histogram);
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            _infoStack = new StackPanel();
            var scroll = new ScrollViewer
            {
                Content = _infoStack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            dock.Children.Add(scroll);
            panel.Child = dock;
            return panel;
        }

        private void ShowPlaceholderInfo(string fileName)
        {
            _infoStack.Children.Clear();
            AddInfoLine(_language.Get(LocKeys.File), fileName);
            AddInfoLine(_language.Get(LocKeys.Loading), string.Empty);
        }

        private void PopulateInfo(VideoInfo info)
        {
            if (info.FrameRateValue > 0)
                _frameSeconds = 1.0 / info.FrameRateValue;
            _infoStack.Children.Clear();
            AddInfoLine(_language.Get(LocKeys.File), Path.GetFileName(_path));
            foreach (KeyValuePair<string, string> line in info.Lines(_language))
            {
                AddInfoLine(line.Key, line.Value);
            }
        }

        private void AddInfoLine(string key, string value)
        {
            _infoStack.Children.Add(new TextBlock
            {
                Text = key,
                FontSize = 11,
                Foreground = _mutedBrush,
                Margin = new Thickness(0, 6, 0, 0),
            });
            _infoStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                FontSize = 12.5,
                Foreground = _textBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        private void InitializePlayer()
        {
            try
            {
                string baseDir = Path.GetDirectoryName(typeof(VideoProPanel).Assembly.Location) ?? ".";
                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? string.Empty;
                string archW6432 = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? string.Empty;
                bool arm64 = arch.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0
                             || archW6432.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0;
                string rid = arm64 ? "win-arm64" : (Environment.Is64BitProcess ? "win-x64" : "win-x86");
                Core.Initialize(Path.Combine(baseDir, "libvlc", rid));

                _libvlc = new LibVLC("--no-video-title-show", "--no-snapshot-preview");
                _player = new LibVLCSharp.Shared.MediaPlayer(_libvlc);
                _player.SnapshotTaken += OnSnapshotTaken;
                _player.TimeChanged += (s, e) => Dispatcher.BeginInvoke((Action)(() => OnTimeChanged(e.Time)));
                _player.LengthChanged += (s, e) => Dispatcher.BeginInvoke((Action)(() => { _lengthMs = e.Length; UpdateTimeLabel(); }));
                _player.Playing += (s, e) => Dispatcher.BeginInvoke((Action)(() => { OnPlayingState(true); RefreshTracks(); }));
                _player.Paused += (s, e) => Dispatcher.BeginInvoke((Action)(() => OnPlayingState(false)));
                _player.Stopped += (s, e) => Dispatcher.BeginInvoke((Action)(() => OnPlayingState(false)));
                _player.EncounteredError += (s, e) => Dispatcher.BeginInvoke((Action)(() => ShowError(_language.Get(LocKeys.Error))));

                _videoView = new VideoView { MediaPlayer = _player };
                // Insert video under the placeholder text.
                var stage = (Grid)_placeholder.Parent;
                stage.Children.Insert(0, _videoView);

                _media = new Media(_libvlc, _path, FromType.FromPath);
                _preferredSubtitle = SubtitleSidecar.Preferred(_externalSubtitles, _language);
                _externalCues = new List<SubtitleCue>();
                if (_subtitleBar != null) _subtitleBar.Visibility = Visibility.Collapsed;
                _player.Play(_media);
                _player.Volume = (int)_volume.Value;
                ApplySpeed();

                _snapshotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                _snapshotTimer.Tick += (s, e) => RequestSnapshot();
                _snapshotTimer.Start();
            }
            catch (Exception)
            {
                ShowError(_language.Get(LocKeys.Error));
            }
        }

        private void BuildPlaylist(string path)
        {
            _playlist.Clear();
            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    foreach (string file in Directory.GetFiles(folder))
                    {
                        if (MediaFormats.IsVideo(file))
                            _playlist.Add(file);
                    }
                    _playlist.Sort(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception) { }
            if (_playlist.Count == 0)
                _playlist.Add(path);
            _playlistIndex = _playlist.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (_playlistIndex < 0)
            {
                _playlist.Add(path);
                _playlistIndex = _playlist.Count - 1;
            }
        }

        private void StepFile(int delta)
        {
            if (_playlist.Count < 2) return;
            int index = (_playlistIndex + delta + _playlist.Count) % _playlist.Count;
            OpenFile(_playlist[index]);
        }

        private void OpenFile(string path)
        {
            if (string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
            _path = path;
            _playlistIndex = Math.Max(0, _playlist.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)));
            _externalSubtitles = SubtitleSidecar.Discover(path) ?? new List<SubtitleFile>();
            _tracksLoaded = false;
            _lengthMs = 0;
            _frameSeconds = 1.0 / 30.0;
            if (_fileLabel != null) _fileLabel.Text = Path.GetFileName(path);
            _titleLabel.Text = "Video Pro";
            try { Window.GetWindow(this).Title = Path.GetFileName(path); } catch (Exception) { }
            _syncingPosition = true; _position.Value = 0; _syncingPosition = false;
            _timeLabel.Text = "0:00 / 0:00";
            _syncingSubtitle = true; _subtitleBox.Items.Clear(); _syncingSubtitle = false;
            _syncingAudio = true; _audioBox.Items.Clear(); _syncingAudio = false;
            _placeholder.Text = _language.Get(LocKeys.Loading);
            _placeholder.Visibility = Visibility.Visible;
            _histogram.Set(new double[64], new double[64], new double[64], new double[64]);
            if (_thumbPopup != null) _thumbPopup.IsOpen = false;
            if (_thumbImage != null) _thumbImage.Source = null;
            ShowPlaceholderInfo(Path.GetFileName(path));
            VideoInfo.PhotoLanguageOverride = _language.IsTraditionalChinese ? global::QuickLookPro.Geo.GeoLanguage.ChineseTraditional
                : _language.IsSimplifiedChinese ? global::QuickLookPro.Geo.GeoLanguage.Chinese
                : global::QuickLookPro.Geo.GeoLanguage.English;
            Task.Run(() =>
            {
                VideoInfo info = VideoInfo.Read(path);
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (_disposed || !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
                    PopulateInfo(info);
                }));
            });
            try
            {
                if (_player != null) _player.Stop();
                if (_media != null) { _media.Dispose(); _media = null; }
                if (_player != null && _libvlc != null)
                {
                    _media = new Media(_libvlc, path, FromType.FromPath);
                    _preferredSubtitle = SubtitleSidecar.Preferred(_externalSubtitles, _language);
                    _externalCues = new List<SubtitleCue>();
                    if (_subtitleBar != null) _subtitleBar.Visibility = Visibility.Collapsed;
                    _player.Play(_media);
                    _player.Volume = (int)_volume.Value;
                    ApplySpeed();
                    _placeholder.Visibility = Visibility.Visible;
                }
            }
            catch (Exception)
            {
                ShowError(_language.Get(LocKeys.Error));
            }
        }

        private void ShowError(string message)
        {
            _placeholder.Text = message + "\n" + _language.Get(LocKeys.Placeholder);
            _placeholder.Visibility = Visibility.Visible;
        }

        private void OnPlayingState(bool playing)
        {
            _playButton.Content = playing ? _language.Get(LocKeys.Pause) : _language.Get(LocKeys.Play);
            if (!playing && _placeholder.Text != _language.Get(LocKeys.Loading))
                return;
            // Video surface took over: hide the loading placeholder once playback starts.
            _placeholder.Visibility = Visibility.Collapsed;
        }

        private void TogglePause()
        {
            if (_player == null) return;
            _player.SetPause(_player.IsPlaying);
        }

        private void ApplySpeed()
        {
            if (_speedBox == null || _player == null) return;
            string text = (_speedBox.Text ?? _speedBox.SelectedItem as string ?? "1×").Replace("×", string.Empty).Replace("x", string.Empty).Replace("X", string.Empty).Trim();
            double rate;
            if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rate) || rate <= 0)
                rate = 1.0;
            _rate = rate;
            try { _player.SetRate((float)rate); } catch (Exception) { }
            PluginSettings.SetPlaybackRate(rate);
        }

        private void AdjustSubtitleSize(int delta)
        {
            int size = Math.Max(14, Math.Min(48, (int)_subtitleOverlay.FontSize + delta));
            _subtitleOverlay.FontSize = size;
            PluginSettings.SetSubtitleFontSize(size);
        }

        private void AdjustSubtitleMargin(int delta)
        {
            double bottom = Math.Max(0, Math.Min(320, _subtitleBar.Margin.Bottom + delta));
            _subtitleBar.Margin = new Thickness(_subtitleBar.Margin.Left, 0, _subtitleBar.Margin.Right, bottom);
            PluginSettings.SetSubtitleBottomMargin((int)bottom);
        }

        private void StepFrame(int direction)
        {
            if (_player == null) return;
            try
            {
                _player.SetPause(true);
                long step = Math.Max(1L, (long)Math.Round(_frameSeconds * 1000.0));
                long target = _player.Time + direction * step;
                if (target < 0) target = 0;
                if (_lengthMs > 0 && target > _lengthMs) target = _lengthMs;
                _player.Time = target;
            }
            catch (Exception) { }
        }

        private void OnTimeChanged(long time)
        {
            if (_lengthMs > 0)
            {
                _syncingPosition = true;
                _position.Value = Math.Max(0, Math.Min(1000, time * 1000.0 / _lengthMs));
                _syncingPosition = false;
            }
            UpdateTimeLabel(time);
            UpdateSubtitleOverlay(time);
        }

        private void UpdateTimeLabel(long time = -1)
        {
            if (time < 0 && _player != null)
            {
                try { time = Math.Max(0, _player.Time); } catch (Exception) { time = 0; }
            }
            if (time < 0) time = 0;
            _timeLabel.Text = FormatTime(time) + " / " + FormatTime(Math.Max(0, _lengthMs));
        }

        private static string FormatTime(long ms)
        {
            var span = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return span.TotalHours >= 1
                ? string.Format("{0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds)
                : string.Format("{0}:{1:00}", span.Minutes, span.Seconds);
        }

        private void RefreshTracks()
        {
            if (_player == null || _tracksLoaded) return;
            try
            {
                TrackDescription[] audio = _player.AudioTrackDescription ?? new TrackDescription[0];
                TrackDescription[] spu = _player.SpuDescription ?? new TrackDescription[0];
                if (audio.Length == 0 && spu.Length == 0) return;
                _tracksLoaded = true;

                _syncingSubtitle = true;
                _subtitleBox.Items.Clear();
                _subtitleBox.Items.Add(new ComboItem(_language.Get(LocKeys.SubtitlesOff), -1, null));
                foreach (SubtitleFile file in _externalSubtitles)
                    _subtitleBox.Items.Add(new ComboItem(file.DisplayName, 0, file.Path));
                foreach (TrackDescription track in spu)
                {
                    if (track.Id <= 0) continue;
                    string name = string.IsNullOrEmpty(track.Name) ? _language.Get(LocKeys.Subtitles) + " " + track.Id : track.Name;
                    _subtitleBox.Items.Add(new ComboItem(name, track.Id, null));
                }
                // Preselect the preferred external subtitle (rendered by our own overlay, not LibVLC).
                SubtitleFile preferred = _preferredSubtitle ?? SubtitleSidecar.Preferred(_externalSubtitles, _language);
                _subtitleBox.SelectedIndex = preferred != null ? 1 + _externalSubtitles.IndexOf(preferred) : 0;
                _syncingSubtitle = false;
                if (preferred != null)
                    LoadExternalSubtitle(preferred.Path);

                _syncingAudio = true;
                _audioBox.Items.Clear();
                foreach (TrackDescription track in audio)
                {
                    if (track.Id <= 0) continue;
                    string name = string.IsNullOrEmpty(track.Name) ? _language.Get(LocKeys.AudioTrack) + " " + track.Id : track.Name;
                    _audioBox.Items.Add(new ComboItem(name, track.Id, null));
                }
                int current = _player.AudioTrack;
                for (int i = 0; i < _audioBox.Items.Count; i++)
                    if (((ComboItem)_audioBox.Items[i]).Id == current)
                        _audioBox.SelectedIndex = i;
                _syncingAudio = false;
            }
            catch (Exception)
            {
            }
        }

        private bool _syncingSubtitle;
        private bool _syncingAudio;

        private void ApplySubtitle()
        {
            if (_player == null || _syncingSubtitle) return;
            var item = _subtitleBox.SelectedItem as ComboItem;
            if (item == null) return;
            try
            {
                if (item.ExternalPath != null)
                {
                    LoadExternalSubtitle(item.ExternalPath);
                    _player.SetSpu(-1);
                    return;
                }
                // Off (-1) or an embedded track: clear our external overlay and let LibVLC render embedded subtitles.
                _externalCues = new List<SubtitleCue>();
                if (_subtitleBar != null) _subtitleBar.Visibility = Visibility.Collapsed;
                _player.SetSpu(item.Id);
            }
            catch (Exception)
            {
            }
        }

        private void LoadExternalSubtitle(string path)
        {
            try
            {
                _externalCues = SubtitleSidecar.ParseFile(path) ?? new List<SubtitleCue>();
            }
            catch (Exception)
            {
                _externalCues = new List<SubtitleCue>();
            }
        }

        private void UpdateSubtitleOverlay(long timeMs)
        {
            if (_subtitleBar == null || _subtitleOverlay == null) return;
            if (_externalCues == null || _externalCues.Count == 0)
            {
                if (_subtitleBar.Visibility != Visibility.Collapsed)
                    _subtitleBar.Visibility = Visibility.Collapsed;
                return;
            }
            string text = SubtitleSidecar.CueTextAt(_externalCues, TimeSpan.FromMilliseconds(Math.Max(0, timeMs)));
            if (string.IsNullOrEmpty(text))
            {
                if (_subtitleBar.Visibility != Visibility.Collapsed)
                    _subtitleBar.Visibility = Visibility.Collapsed;
                return;
            }
            _subtitleOverlay.Text = text;
            if (_subtitleBar.Visibility != Visibility.Visible)
                _subtitleBar.Visibility = Visibility.Visible;
        }

        private void ApplyAudioTrack()
        {
            if (_player == null || _syncingAudio) return;
            var item = _audioBox.SelectedItem as ComboItem;
            if (item == null) return;
            try { _player.SetAudioTrack(item.Id); } catch (Exception) { }
        }

        private void ToggleInfoPanel()
        {
            _panelVisible = !_panelVisible;
            _infoPanel.Visibility = _panelVisible ? Visibility.Visible : Visibility.Collapsed;
            PluginSettings.SetShowInfoPanel(_panelVisible);
        }

        private void RequestSnapshot()
        {
            if (_player == null || !_player.IsPlaying || _pendingSnapshot != null) return;
            try
            {
                string file = Path.Combine(Path.GetTempPath(), "lumen-videopro-" + Guid.NewGuid().ToString("N") + ".png");
                if (_player.TakeSnapshot(0, file, 320, 180))
                    _pendingSnapshot = file;
            }
            catch (Exception)
            {
            }
        }

        private void OnSnapshotTaken(object sender, MediaPlayerSnapshotTakenEventArgs e)
        {
            string file = e?.Filename;
            if (string.IsNullOrEmpty(file)) file = _pendingSnapshot;
            if (string.IsNullOrEmpty(file)) return;
            if (file == _pendingSnapshot) _pendingSnapshot = null;
            Dispatcher.BeginInvoke((Action)(() => LoadHistogram(file)));
        }

        private void LoadHistogram(string file)
        {
            try
            {
                if (!File.Exists(file)) return;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(file);
                bitmap.EndInit();
                bitmap.Freeze();
                int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                var r = new double[64]; var g = new double[64]; var b = new double[64]; var l = new double[64];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                    r[pr >> 2]++; g[pg >> 2]++; b[pb >> 2]++;
                    l[(int)((0.2126 * pr + 0.7152 * pg + 0.0722 * pb) / 4)]++;
                }
                _histogram.Set(r, g, b, l);
            }
            catch (Exception)
            {
            }
            finally
            {
                try { File.Delete(file); } catch (Exception) { }
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Window window = Window.GetWindow(this);
            if (window != null)
                window.PreviewKeyDown += OnWindowKeyDown;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Window window = Window.GetWindow(this);
            if (window != null)
                window.PreviewKeyDown -= OnWindowKeyDown;
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (_player == null) return;
            switch (e.Key)
            {
                case Key.H:
                    ToggleInfoPanel();
                    e.Handled = true;
                    break;
                case Key.Space:
                    TogglePause();
                    e.Handled = true;
                    break;
                case Key.Left:
                    try { _player.Time = Math.Max(0, _player.Time - 5000); } catch (Exception) { }
                    e.Handled = true;
                    break;
                case Key.Right:
                    try { _player.Time = Math.Min(Math.Max(0, _lengthMs), _player.Time + 5000); } catch (Exception) { }
                    e.Handled = true;
                    break;
                case Key.Up:
                    if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
                        AdjustSubtitleMargin(16);
                    else
                        _volume.Value = Math.Min(100, _volume.Value + 5);
                    e.Handled = true;
                    break;
                case Key.Down:
                    if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
                        AdjustSubtitleMargin(-16);
                    else
                        _volume.Value = Math.Max(0, _volume.Value - 5);
                    e.Handled = true;
                    break;
                case Key.PageUp:
                    StepFile(-1);
                    e.Handled = true;
                    break;
                case Key.PageDown:
                    StepFile(1);
                    e.Handled = true;
                    break;
                case Key.OemOpenBrackets:
                    StepFrame(-1);
                    e.Handled = true;
                    break;
                case Key.OemCloseBrackets:
                    StepFrame(1);
                    e.Handled = true;
                    break;
                case Key.OemPlus:
                case Key.Add:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                        AdjustSubtitleSize(2);
                    else
                        ChangeSpeedIndex(1);
                    e.Handled = true;
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                        AdjustSubtitleSize(-2);
                    else
                        ChangeSpeedIndex(-1);
                    e.Handled = true;
                    break;
            }
        }

        private void ChangeSpeedIndex(int delta)
        {
            int index = Math.Max(0, Math.Min(_speedBox.Items.Count - 1, _speedBox.SelectedIndex + delta));
            _speedBox.SelectedIndex = index;
        }

        private void OnPositionMouseMove(object sender, MouseEventArgs e)
        {
            if (_lengthMs <= 0 || _position == null) return;
            double x = e.GetPosition(_position).X;
            double width = Math.Max(1, _position.ActualWidth);
            double ratio = Math.Max(0, Math.Min(1, x / width));
            _hoverMs = (long)(ratio * _lengthMs);
            _thumbTimeLabel.Text = FormatTime(_hoverMs);
            _thumbPopup.HorizontalOffset = x - 128;
            _thumbPopup.IsOpen = true;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        private void OnPositionMouseLeave(object sender, MouseEventArgs e)
        {
            if (_hoverTimer != null) _hoverTimer.Stop();
            if (_thumbPopup != null) _thumbPopup.IsOpen = false;
        }

        private void RequestHoverThumb()
        {
            if (_lengthMs <= 0 || string.IsNullOrEmpty(_path)) return;
            if (_thumbs == null)
                _thumbs = new ThumbnailExtractor();
            long timeMs = _hoverMs;
            _thumbs.Request(_path, timeMs, bitmap => Dispatcher.BeginInvoke((Action)(() =>
            {
                if (_disposed || _thumbPopup == null || !_thumbPopup.IsOpen) return;
                _thumbImage.Source = bitmap;
            })));
        }

        private void StyleControl(Control control)
        {
            control.Foreground = _textBrush;
            control.Background = _controlBrush;
            control.BorderBrush = _borderBrush;
            control.FontSize = 12.5;
            if (control is ComboBox combo)
                combo.BorderThickness = new Thickness(1);
            if (control is Slider slider)
            {
                slider.Foreground = _accentBrush;
                slider.Background = _controlBrush;
            }
            if (control is Button button)
            {
                button.BorderThickness = new Thickness(1);
                button.Background = _controlBrush;
                button.Foreground = _accentBrush;
                button.FontWeight = FontWeights.SemiBold;
            }
        }

        private static Button SmallButton(string text)
        {
            return new Button
            {
                Content = text,
                MinWidth = 34,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false,
            };
        }

        private static Brush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_hoverTimer != null) _hoverTimer.Stop(); } catch (Exception) { }
            try { if (_thumbPopup != null) _thumbPopup.IsOpen = false; } catch (Exception) { }
            try { if (_thumbs != null) _thumbs.Dispose(); } catch (Exception) { }
            _thumbs = null;
            try { if (_snapshotTimer != null) _snapshotTimer.Stop(); } catch (Exception) { }
            try { if (_player != null) { _player.SnapshotTaken -= OnSnapshotTaken; _player.Stop(); } } catch (Exception) { }
            try { if (_media != null) _media.Dispose(); } catch (Exception) { }
            try { if (_player != null) _player.Dispose(); } catch (Exception) { }
            try { if (_libvlc != null) _libvlc.Dispose(); } catch (Exception) { }
        }

        private sealed class ComboItem
        {
            private readonly string _text;
            public readonly int Id;
            public readonly string ExternalPath;

            public ComboItem(string text, int id, string externalPath)
            {
                _text = text;
                Id = id;
                ExternalPath = externalPath;
            }

            public override string ToString()
            {
                return _text;
            }
        }

        /// <summary>RGB + luminance histogram of the last captured video frame (drawn like Photo Pro's).</summary>
        private sealed class HistogramView : FrameworkElement
        {
            private double[] _r = new double[64], _g = new double[64], _b = new double[64], _l = new double[64];

            public void Set(double[] r, double[] g, double[] b, double[] l)
            {
                _r = r; _g = g; _b = b; _l = l;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                base.OnRender(drawingContext);
                double width = ActualWidth, height = ActualHeight;
                if (width <= 0 || height <= 0) return;
                double max = 1;
                for (int i = 0; i < 64; i++)
                    max = Math.Max(max, Math.Max(Math.Max(_r[i], _g[i]), Math.Max(_b[i], _l[i])));
                double bar = width / 64.0;
                var lumaBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xD8, 0xD4, 0xCC));
                for (int i = 0; i < 64; i++)
                {
                    double lh = _l[i] / max * height;
                    drawingContext.DrawRectangle(lumaBrush, null, new Rect(i * bar, height - lh, Math.Max(1, bar - 1), lh));
                }
                var rBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xE0, 0x50, 0x50));
                var gBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x50, 0xC0, 0x70));
                var bBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x50, 0x80, 0xE0));
                for (int i = 0; i < 64; i++)
                {
                    double rh = _r[i] / max * height, gh = _g[i] / max * height, bh = _b[i] / max * height;
                    drawingContext.DrawRectangle(rBrush, null, new Rect(i * bar, height - rh, Math.Max(1, bar - 1), rh));
                    drawingContext.DrawRectangle(gBrush, null, new Rect(i * bar, height - gh, Math.Max(1, bar - 1), gh));
                    drawingContext.DrawRectangle(bBrush, null, new Rect(i * bar, height - bh, Math.Max(1, bar - 1), bh));
                }
            }
        }
    }
}
