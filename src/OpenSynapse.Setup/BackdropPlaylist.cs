using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OpenSynapse.Setup;

internal sealed class BackdropPlaylist : IDisposable
{
    private const double FadeSeconds = 1.5d;
    private const double ImageSeconds = 4.0d;
    // The sources are full-range video without a range tag; posters use the same interpretation as playback.
    private const double PosterSeconds = 0.25d;
    private const double PosterMaxHoldSeconds = 0.75d;
    private static readonly string[] ResourceNames =
    {
        "Backdrops.console-kv.mp4",
        "Backdrops.blade-family-kv.mp4",
        "Backdrops.main-kv-v002.mp4",
        "Backdrops.headset-kv.mp4",
        "Backdrops.hero-desktop.png"
    };
    private static readonly string[] FileNames =
    {
        "console-kv.mp4",
        "blade-family-kv.mp4",
        "main-kv-v002.mp4",
        "headset-kv.mp4",
        "hero-desktop.png"
    };
    private static readonly bool[] VideoSlides = { true, true, true, true, false };
    // blade-family (3.97 s) and headset (3.0 s) are two seamless repetitions of their source loops.
    private static readonly string[] PosterNames =
    {
        "Backdrops.console-poster.png",
        "Backdrops.blade-family-poster.png",
        "Backdrops.main-poster.png",
        "Backdrops.headset-poster.png",
        null
    };

    private sealed class Slide
    {
        internal string Path;
        internal bool IsVideo;
        internal BitmapSource Picture;
        internal BitmapSource Poster;
    }

    private readonly Image _fallback;
    private readonly Grid[] _channels;
    private readonly MediaElement[] _videos;
    private readonly Image[] _images;
    private readonly DispatcherTimer _timer = new DispatcherTimer(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };
    private readonly Stopwatch _clock = new Stopwatch();
    private readonly List<Slide> _slides = new List<Slide>();
    private readonly HashSet<int> _failed = new HashSet<int>();
    private string _tempDirectory;
    private int _activeSlot = -1;
    private int _activeSlide = -1;
    private int _incomingSlot = -1;
    private int _incomingSlide = -1;
    private double _activeVideoSeconds;
    private double _incomingVideoSeconds;
    private double _activeStarted;
    private double _fadeStarted;
    private double _playStarted;
    private bool _activeReady;
    private bool _incomingReady;
    private bool _fadingIn;
    private bool _transitioning;
    private bool _guardingPlayback;
    private bool _disposed;

    private double Now => _clock.Elapsed.TotalSeconds;

    internal BackdropPlaylist(
        Grid[] channels, MediaElement[] videos, Image[] images, Image fallback)
    {
        _channels = channels;
        _videos = videos;
        _images = images;
        _fallback = fallback;
        for (var i = 0; i < _videos.Length; i++)
        {
            _videos[i].MediaOpened += OnMediaOpened;
            _videos[i].MediaEnded += OnMediaEnded;
            _videos[i].MediaFailed += OnMediaFailed;
        }
        _timer.Tick += OnTick;
    }

    internal void Start()
    {
        if (_disposed || _slides.Count > 0 || !Prepare()) return;
        _clock.Restart();
        var first = FindNextAfter(-1);
        if (first < 0) return;
        _timer.Start();
        StartActive(0, first);
    }

    private bool Prepare()
    {
        var folder = Path.Combine(
            Path.GetTempPath(), "OpenSynapseSetupMedia-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var assembly = typeof(BackdropPlaylist).Assembly;
            for (var i = 0; i < ResourceNames.Length; i++)
            {
                using (var resource = assembly.GetManifestResourceStream(ResourceNames[i]))
                {
                    if (resource == null) continue;
                    var path = Path.Combine(folder, FileNames[i]);
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        resource.CopyTo(file);
                    BitmapSource poster = null;
                    if (VideoSlides[i] && PosterNames[i] != null)
                    {
                        using (var stream = assembly.GetManifestResourceStream(PosterNames[i]))
                            if (stream != null) poster = LoadPicture(stream);
                    }
                    _slides.Add(new Slide
                    {
                        Path = path,
                        IsVideo = VideoSlides[i],
                        Picture = VideoSlides[i] ? null : LoadPicture(path),
                        Poster = poster
                    });
                }
            }
            if (_slides.Count == 0)
            {
                TryDelete(folder);
                return false;
            }
            _tempDirectory = folder;
            return true;
        }
        catch (Exception)
        {
            TryDelete(folder);
            return false;
        }
    }

    private static BitmapSource LoadPicture(string path)
    {
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.UriSource = new Uri(path, UriKind.Absolute);
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    private static BitmapSource LoadPicture(Stream stream)
    {
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = stream;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    private int FindNextAfter(int from)
    {
        var count = _slides.Count;
        if (count == 0) return -1;
        if (from < 0)
        {
            for (var i = 0; i < count; i++)
                if (!_failed.Contains(i)) return i;
            return -1;
        }
        for (var step = 1; step < count; step++)
        {
            var i = (from + step) % count;
            if (!_failed.Contains(i)) return i;
        }
        return _failed.Contains(from) ? -1 : from;
    }

    private void StartActive(int slot, int slideIndex)
    {
        _activeSlot = slot;
        _activeSlide = slideIndex;
        _activeReady = false;
        _fadingIn = false;
        _transitioning = false;
        _incomingSlot = -1;
        _incomingSlide = -1;
        _incomingReady = false;
        _activeVideoSeconds = 0;
        _activeStarted = 0;
        _guardingPlayback = false;
        _channels[slot].Opacity = 0;

        var slide = _slides[slideIndex];
        var video = _videos[slot];
        var image = _images[slot];
        video.Stop();
        image.Visibility = Visibility.Collapsed;
        if (slide.IsVideo)
        {
            image.Source = slide.Poster;
            image.Visibility = slide.Poster == null ? Visibility.Collapsed : Visibility.Visible;
            video.Visibility = Visibility.Visible;
            video.Source = new Uri(slide.Path, UriKind.Absolute);
            video.Play();
            return;
        }

        video.Visibility = Visibility.Collapsed;
        image.Source = slide.Picture;
        image.Visibility = Visibility.Visible;
        _activeReady = true;
        _fadeStarted = Now;
        _fadingIn = true;
    }

    private void BeginTransition(int nextSlide, double now)
    {
        if (_activeSlot < 0 || nextSlide < 0) return;
        var slot = 1 - _activeSlot;
        _transitioning = true;
        _incomingSlot = slot;
        _incomingSlide = nextSlide;
        _incomingReady = false;
        _incomingVideoSeconds = 0;
        _channels[slot].Opacity = 0;

        var slide = _slides[nextSlide];
        var video = _videos[slot];
        var image = _images[slot];
        video.Stop();
        if (slide.IsVideo)
        {
            image.Source = slide.Poster;
            image.Visibility = slide.Poster == null ? Visibility.Collapsed : Visibility.Visible;
            video.Visibility = Visibility.Visible;
            video.Source = new Uri(slide.Path, UriKind.Absolute);
            video.Play();
            return;
        }

        video.Visibility = Visibility.Collapsed;
        image.Source = slide.Picture;
        image.Visibility = Visibility.Visible;
        _incomingReady = true;
        _fadeStarted = now;
    }

    private void CompleteTransition()
    {
        var oldSlot = _activeSlot;
        _videos[oldSlot].Stop();
        _videos[oldSlot].Visibility = Visibility.Collapsed;
        _images[oldSlot].Visibility = Visibility.Collapsed;
        _channels[oldSlot].Opacity = 0;

        _activeSlot = _incomingSlot;
        _activeSlide = _incomingSlide;
        _activeReady = true;
        _activeVideoSeconds = _incomingVideoSeconds;
        _activeStarted = Now;
        _channels[_activeSlot].Opacity = 1;
        _fadingIn = false;
        _transitioning = false;
        _incomingSlot = -1;
        _incomingSlide = -1;
        _incomingReady = false;
        BeginPlayback();
    }

    private void StartPlayback()
    {
        _fadingIn = false;
        _channels[_activeSlot].Opacity = 1;
        _fallback.Visibility = Visibility.Collapsed;
        _activeStarted = Now;
        BeginPlayback();
    }

    private void BeginPlayback()
    {
        var slide = _slides[_activeSlide];
        if (!slide.IsVideo) return;
        _guardingPlayback = slide.Poster != null;
        _playStarted = Now;
        try { _videos[_activeSlot].Play(); }
        catch (Exception) { }
    }

    private void ReleasePlaybackGuard(double now)
    {
        if (!_guardingPlayback) return;
        var elapsed = now - _playStarted;
        if (elapsed < PosterSeconds) return;
        double position;
        try { position = _videos[_activeSlot].Position.TotalSeconds; }
        catch (Exception) { position = 0; }
        if (position < PosterSeconds - 0.05d && elapsed < PosterMaxHoldSeconds) return;
        _guardingPlayback = false;
        _images[_activeSlot].Visibility = Visibility.Collapsed;
    }

    private void OnTick(object sender, EventArgs e)
    {
        if (_disposed) return;
        var now = Now;
        if (_transitioning)
        {
            if (!_incomingReady) return;
            var progress = Math.Min(1d, (now - _fadeStarted) / FadeSeconds);
            var blend = progress * progress * (3d - 2d * progress);
            _channels[_activeSlot].Opacity = 1d - blend;
            _channels[_incomingSlot].Opacity = blend;
            if (progress >= 1d) CompleteTransition();
            return;
        }
        if (_activeSlot < 0 || !_activeReady) return;
        if (_fadingIn)
        {
            var progress = Math.Min(1d, (now - _fadeStarted) / FadeSeconds);
            _channels[_activeSlot].Opacity = progress * progress * (3d - 2d * progress);
            if (progress >= 1d) StartPlayback();
            return;
        }
        ReleasePlaybackGuard(now);

        if (_slides[_activeSlide].IsVideo)
        {
            if (_activeVideoSeconds <= 0 || now - _activeStarted < _activeVideoSeconds - FadeSeconds)
                return;
        }
        else if (now - _activeStarted < ImageSeconds)
        {
            return;
        }

        var next = FindNextAfter(_activeSlide);
        if (next >= 0) BeginTransition(next, now);
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        var video = (MediaElement)sender;
        var duration = video.NaturalDuration.HasTimeSpan
            ? video.NaturalDuration.TimeSpan.TotalSeconds : 0d;
        if (_transitioning && _incomingSlot >= 0 && ReferenceEquals(video, _videos[_incomingSlot]))
        {
            try
            {
                video.Pause();
                video.Position = TimeSpan.Zero;
            }
            catch (Exception) { }
            _incomingVideoSeconds = duration;
            _incomingReady = true;
            _fadeStarted = Now;
            return;
        }
        if (!_transitioning && _activeSlot >= 0 && !_activeReady &&
            ReferenceEquals(video, _videos[_activeSlot]))
        {
            try
            {
                video.Pause();
                video.Position = TimeSpan.Zero;
            }
            catch (Exception) { }
            _activeVideoSeconds = duration;
            _activeReady = true;
            _fadeStarted = Now;
            _fadingIn = true;
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        if (_disposed || _transitioning || _activeSlot < 0 || !_activeReady || _fadingIn) return;
        if (!ReferenceEquals(sender, _videos[_activeSlot])) return;
        var next = FindNextAfter(_activeSlide);
        if (next >= 0) BeginTransition(next, Now);
    }

    private void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (_disposed) return;
        var video = (MediaElement)sender;
        var slot = ReferenceEquals(video, _videos[0]) ? 0 : 1;
        if (_transitioning && slot == _incomingSlot)
        {
            _failed.Add(_incomingSlide);
            video.Stop();
            video.Visibility = Visibility.Collapsed;
            _channels[slot].Opacity = 0;
            _transitioning = false;
            _incomingSlot = -1;
            _incomingSlide = -1;
            _incomingReady = false;
            _channels[_activeSlot].Opacity = 1;
            return;
        }
        if (slot != _activeSlot) return;

        _failed.Add(_activeSlide);
        video.Stop();
        _channels[slot].Opacity = 0;
        var previous = _activeSlide;
        _activeSlot = -1;
        _activeSlide = -1;
        _activeReady = false;
        _fadingIn = false;
        var next = FindNextAfter(previous);
        if (next >= 0)
        {
            StartActive(slot, next);
        }
        else
        {
            _timer.Stop();
            _fallback.Visibility = Visibility.Visible;
        }
    }

    private static void TryDelete(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        foreach (var video in _videos)
        {
            video.MediaOpened -= OnMediaOpened;
            video.MediaEnded -= OnMediaEnded;
            video.MediaFailed -= OnMediaFailed;
            try { video.Stop(); video.Close(); }
            catch (Exception) { }
        }
        _slides.Clear();
        TryDelete(_tempDirectory);
        _tempDirectory = null;
    }
}
