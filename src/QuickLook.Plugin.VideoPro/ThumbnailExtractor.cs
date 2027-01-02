using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;

namespace QuickLook.Plugin.VideoPro
{
    /// <summary>
    /// Headless frame extractor for the seek-bar hover preview. A dedicated LibVLC player decodes
    /// into a small RV32 memory buffer through video callbacks (no window / airspace involved),
    /// seeks to the requested time with the media ":start-time=" option and hands one Bgr32
    /// BitmapSource back to the UI thread. Requests are debounced to the latest hover position.
    /// </summary>
    internal sealed class ThumbnailExtractor : IDisposable
    {
        private const int ThumbWidth = 240;
        private const int ThumbHeight = 135;

        private readonly LibVLC _libvlc;
        private readonly LibVLCSharp.Shared.MediaPlayer _player;
        private readonly object _gate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly AutoResetEvent _frameReady = new AutoResetEvent(false);
        private readonly Thread _worker;

        private IntPtr _buffer;
        private int _width, _height;
        private byte[] _lastFrame;
        private volatile bool _stop;
        private bool _hasFrame;

        private string _pendingPath;
        private long _pendingMs;
        private Action<BitmapSource> _pendingCallback;

        public ThumbnailExtractor()
        {
            _libvlc = new LibVLC("--no-audio", "--no-video-title-show", "--avcodec-hw=none", "--no-spu");
            _player = new LibVLCSharp.Shared.MediaPlayer(_libvlc);
            _player.SetVideoFormatCallbacks(Format, Cleanup);
            _player.SetVideoCallbacks(Lock, Unlock, Display);
            _worker = new Thread(Work) { IsBackground = true, Name = "lumen-video-thumb" };
            _worker.Start();
        }

        /// <summary>Requests a thumbnail of <paramref name="path"/> at <paramref name="timeMs"/>; replaces any pending request.</summary>
        public void Request(string path, long timeMs, Action<BitmapSource> callback)
        {
            if (_stop || string.IsNullOrEmpty(path)) return;
            lock (_gate)
            {
                _pendingPath = path;
                _pendingMs = Math.Max(0, timeMs);
                _pendingCallback = callback;
            }
            _wake.Set();
        }

        private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
        {
            uint w = ThumbWidth, h = ThumbHeight;
            width = w;
            height = h;
            pitches = w * 4;
            lines = h;
            _width = (int)w;
            _height = (int)h;
            _player.SetVideoFormat("RV32", w, h, w * 4);
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = Marshal.AllocHGlobal((int)(w * h * 4));
            return 1;
        }

        private void Cleanup(ref IntPtr opaque)
        {
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }

        private IntPtr Lock(IntPtr opaque, IntPtr planes)
        {
            if (_buffer != IntPtr.Zero)
                Marshal.WriteIntPtr(planes, 0, _buffer);
            return _buffer;
        }

        private void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
        {
        }

        private void Display(IntPtr opaque, IntPtr picture)
        {
            try
            {
                if (_buffer == IntPtr.Zero || _width <= 0 || _height <= 0) return;
                int length = _width * _height * 4;
                var copy = new byte[length];
                Marshal.Copy(_buffer, copy, 0, length);
                // RV32 from LibVLC is B, G, R, X in memory: identical to WPF Bgr32.
                _lastFrame = copy;
                _hasFrame = true;
                _frameReady.Set();
            }
            catch (Exception)
            {
            }
        }

        private void Work()
        {
            while (!_stop)
            {
                string path; long timeMs; Action<BitmapSource> callback;
                lock (_gate)
                {
                    path = _pendingPath;
                    timeMs = _pendingMs;
                    callback = _pendingCallback;
                    _pendingPath = null;
                    _pendingCallback = null;
                }
                if (path == null)
                {
                    _wake.WaitOne(100);
                    continue;
                }
                try
                {
                    Extract(path, timeMs, callback);
                }
                catch (Exception)
                {
                }
            }
        }

        private void Extract(string path, long timeMs, Action<BitmapSource> callback)
        {
            _hasFrame = false;
            _frameReady.Reset();
            try { _player.Stop(); } catch (Exception) { }
            Media media = null;
            try
            {
                media = new Media(_libvlc, path, FromType.FromPath);
                media.AddOption(":start-time=" + (timeMs / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                if (!_player.Play(media))
                    return;
                // Wait for a displayed frame, then stop; a newer hover request simply replaces the next extraction.
                if (!_frameReady.WaitOne(1500))
                    return;
                byte[] frame = _lastFrame;
                int width = _width, height = _height;
                if (frame == null || width <= 0 || height <= 0)
                    return;
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, frame, width * 4);
                bitmap.Freeze();
                if (callback != null)
                    callback(bitmap);
            }
            finally
            {
                try { _player.Stop(); } catch (Exception) { }
                if (media != null) media.Dispose();
            }
        }

        public void Dispose()
        {
            if (_stop) return;
            _stop = true;
            _wake.Set();
            try { _player.Stop(); } catch (Exception) { }
            try { _player.Dispose(); } catch (Exception) { }
            try { _libvlc.Dispose(); } catch (Exception) { }
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
    }
}
