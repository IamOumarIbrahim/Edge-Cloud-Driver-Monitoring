using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Material.Icons;

namespace Dashboard;

public partial class DashboardWindow : Window
{
    private bool _monitoring = false;
    private bool _muted = false;
    private bool _testRunning = false;

    // Configuration (loaded from repo root config.json)
    private readonly AppConfig _config;
    private int PreviewW => _config.Camera.PreviewWidth;
    private int PreviewH => _config.Camera.PreviewHeight;

    // Saving
    private bool _saveVideo = false;
    private bool _saveResults = false;
    private string _lastState = "";
    private readonly string _runtimeDir;   // src/runtime  (state.txt, results.csv)
    private readonly string _videosDir;    // Dashboard/videos   (event clips)
    private readonly string _detectorDir;  // src/detector (run_detector.py, .venv)
    private readonly string _soundsDir;    // assets/sounds (3-stage alert chimes)
    private readonly string _bufferDir = Path.Combine(Path.GetTempPath(), "glide_buffer");

    // 3-stage hybrid alert escalation (repeat occurrences in window + calm persistence step-up)
    private readonly List<DateTime> _recentAlerts = new();
    private DateTime _lastChimeAt = DateTime.MinValue;
    private int _currentStage = 0;
    private Process? _audioProc;

    // YOLO detector process
    private string? _modelPath;
    private Process? _detector;
    private volatile bool _detectorReady = false;
    private readonly object _frameLock = new();
    private byte[]? _latestFrame;
    private SemaphoreSlim? _frameSignal;
    private CancellationTokenSource? _detectorCts;

    // Camera preview
    private Process? _ffmpeg;
    private WriteableBitmap? _bitmap;

    // Only for the click-to-test on the status box
    private readonly string[] _testStates = { "Focused", "Distracted", "Drowsy" };
    private int _testIndex = 0;

    public DashboardWindow()
    {
        InitializeComponent();

        var projectDir = FindProjectDir();
        var repoRoot = Path.GetFullPath(Path.Combine(projectDir, "..", ".."));
        _config = AppConfig.Load(Path.Combine(repoRoot, "config.json"));
        _runtimeDir = Path.GetFullPath(Path.Combine(projectDir, "..", "runtime"));
        _videosDir = Path.Combine(projectDir, "videos");
        _detectorDir = Path.GetFullPath(Path.Combine(projectDir, "..", "detector"));
        _soundsDir = Path.Combine(repoRoot, "assets", "sounds");

        ApplyGlow();
        SetDriverState("Focused");

        UpdateCameraStatus();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_config.Polling.CameraCheckSeconds) };
        timer.Tick += (_, _) => UpdateCameraStatus();
        timer.Start();

        var signalTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_config.Polling.SignalPollMs) };
        signalTimer.Tick += (_, _) => PollSignals();
        signalTimer.Start();

        Closing += (_, _) =>
        {
            StopPreview();
            StopDetector();
        };
    }

    // Finds the folder that contains Dashboard.csproj
    private static string FindProjectDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            if (d.GetFiles("Dashboard.csproj").Length > 0) return d.FullName;
            d = d.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    // ---------- Detector signals ----------

    // Reads src/runtime/state.txt ("drowsy=0 distracted=1") while monitoring is on.
    // If both are 1, Drowsy wins because it is more severe.
    private void PollSignals()
    {
        if (_testRunning) return;

        string state = "Focused";

        if (_monitoring)
        {
            try
            {
                using var fs = new FileStream(Path.Combine(_runtimeDir, "state.txt"),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                var text = sr.ReadToEnd();

                if (text.Contains("drowsy=1")) state = "Drowsy";
                else if (text.Contains("distracted=1")) state = "Distracted";
            }
            catch { return; } // file missing: keep the current state
        }

        var wasFocused = _lastState == "Focused" || string.IsNullOrEmpty(_lastState);
        if (state != _lastState)
            SetDriverState(state);                     // also logs CSV and saves the clip

        UpdateHybridAlert(state, wasFocused);
    }

    // Escalates by repeat occurrences within AlertWindowSeconds (1st->S1, 2nd->S2, 3rd+->S3),
    // and calmly steps up if the alert persists, with cooldowns to avoid nagging.
    private void UpdateHybridAlert(string state, bool wasFocused)
    {
        if (state == "Focused" || !_monitoring)
        {
            _currentStage = 0;
            return;
        }

        var now = DateTime.UtcNow;
        var sinceLastChime = (now - _lastChimeAt).TotalSeconds;
        var alerts = _config.Alerts;
        var maxStage = state == "Drowsy" ? alerts.MaxStageDrowsy : alerts.MaxStageDistracted;

        if (wasFocused)
        {
            if (sinceLastChime < alerts.MinGapSeconds) return;

            var stage = Math.Min(maxStage, RecordAlertAndGetStage(now));
            _currentStage = stage;
            _lastChimeAt = now;
            if (!_muted) PlayAlertSound(stage);
            return;
        }

        // Still continuously in an alert state: calmly step up without spamming.
        if (_currentStage < maxStage && sinceLastChime >= alerts.PersistStepSeconds)
        {
            var stage = Math.Max(_currentStage + 1, RecordAlertAndGetStage(now));
            _currentStage = Math.Min(maxStage, stage);
            _lastChimeAt = now;
            if (!_muted) PlayAlertSound(_currentStage);
        }
        else if (_currentStage >= maxStage && sinceLastChime >= alerts.RepeatCooldownSeconds)
        {
            _lastChimeAt = now;
            if (!_muted) PlayAlertSound(_currentStage);
        }
    }

    private int RecordAlertAndGetStage(DateTime now)
    {
        var cutoff = now.AddSeconds(-_config.Alerts.WindowSeconds);
        _recentAlerts.RemoveAll(t => t < cutoff);
        _recentAlerts.Add(now);
        return Math.Min(3, _recentAlerts.Count);
    }

    // ---------- Saving: checkboxes and buttons ----------

    private void OnSaveResultsChanged(object? sender, RoutedEventArgs e)
        => _saveResults = SaveResultsCheck.IsChecked == true;

    // Video saving needs the camera process to also write a rolling buffer, so restart it
    private void OnSaveVideoChanged(object? sender, RoutedEventArgs e)
    {
        _saveVideo = SaveVideoCheck.IsChecked == true;
        StopPreview();
        UpdateCameraStatus();
    }

    private void OnResetResults(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = Path.Combine(_runtimeDir, "results.csv");
            if (File.Exists(file)) File.Delete(file);
        }
        catch { }
    }

    private void OnDeleteVideos(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(_videosDir)) return;
            foreach (var f in Directory.GetFiles(_videosDir)) File.Delete(f);
        }
        catch { }
    }

    // Open results.csv in the default app (creates an empty one with a header if missing)
    private void OnOpenResults(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_runtimeDir);
            var file = Path.Combine(_runtimeDir, "results.csv");
            if (!File.Exists(file)) File.WriteAllText(file, "time,status\n");
            OpenWithSystem(file);
        }
        catch { }
    }

    // Open the videos folder in the file manager (creates it if missing)
    private void OnOpenVideos(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_videosDir);
            OpenWithSystem(_videosDir);
        }
        catch { }
    }

    private static void OpenWithSystem(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "xdg-open",
            ArgumentList = { path },
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    // Called every time the status CHANGES to Distracted or Drowsy
    private async void OnEvent(string state)
    {
        if (_saveResults)
        {
            try
            {
                Directory.CreateDirectory(_runtimeDir);
                var file = Path.Combine(_runtimeDir, "results.csv");
                if (!File.Exists(file)) File.WriteAllText(file, "time,status\n");
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss},{state}\n");
            }
            catch { }
        }

        if (_saveVideo)
        {
            try { await Task.Run(() => SaveClip(state)); } catch { }
        }
    }

    // Joins the last few finished 1-second pieces of the rolling buffer into one clip
    private void SaveClip(string state)
    {
        if (!Directory.Exists(_bufferDir)) return;

        var segs = new DirectoryInfo(_bufferDir).GetFiles("seg*.mp4")
            .OrderBy(f => f.LastWriteTime).ToList();
        if (segs.Count < 2) return;

        segs.RemoveAt(segs.Count - 1);                       // newest piece is still being written
        var take = segs.Skip(Math.Max(0, segs.Count - _config.Camera.ClipSeconds)).ToList();

        Directory.CreateDirectory(_videosDir);
        var list = Path.Combine(_bufferDir, $"list_{Guid.NewGuid():N}.txt");
        File.WriteAllLines(list, take.Select(f => $"file '{f.FullName}'"));

        var output = Path.Combine(_videosDir, $"{DateTime.Now:yyyyMMdd_HHmmss}_{state}.mp4");
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in new[] { "-loglevel", "quiet", "-y", "-f", "concat", "-safe", "0",
                                  "-i", list, "-c", "copy", output })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi);
        p?.WaitForExit();
        File.Delete(list);
    }

    // ---------- Existing features ----------

    private async void OnLoadModel(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load model",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("YOLO weights") { Patterns = new[] { "*.pt" } },
                FilePickerFileTypes.All
            }
        });

        if (files.Count == 0) return;

        var localPath = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(localPath))
        {
            ModelNameText.Text = "Invalid model path";
            return;
        }

        _modelPath = localPath;
        var displayName = files[0].Name;
        ModelNameText.Text = $"Loading {displayName}...";
        StartDetector(localPath, displayName);
    }

    private void StartDetector(string modelPath, string displayName)
    {
        StopDetector();

        var scriptPath = Path.Combine(_detectorDir, "run_detector.py");
        if (!File.Exists(scriptPath))
        {
            ModelNameText.Text = "Detector script missing";
            return;
        }

        var venvPython = Path.Combine(_detectorDir, ".venv", "bin", "python");
        var pythonExe = File.Exists(venvPython) ? venvPython : "python3";

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var a in new[]
        {
            scriptPath,
            "--model", modelPath,
            "--state", Path.Combine(_runtimeDir, "state.txt"),
            "--width", PreviewW.ToString(CultureInfo.InvariantCulture),
            "--height", PreviewH.ToString(CultureInfo.InvariantCulture),
            "--conf", _config.Detector.ConfidenceThreshold.ToString(CultureInfo.InvariantCulture),
            "--imgsz", _config.Detector.ImageSize.ToString(CultureInfo.InvariantCulture),
            "--hold-sec", _config.Detector.StateHoldSeconds.ToString(CultureInfo.InvariantCulture)
        })
        {
            psi.ArgumentList.Add(a);
        }

        Process proc;
        try
        {
            proc = Process.Start(psi)!;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to start detector: {ex.Message}");
            ModelNameText.Text = $"{displayName} (start failed)";
            return;
        }

        var cts = new CancellationTokenSource();
        var signal = new SemaphoreSlim(0, 1);
        _detector = proc;
        _detectorCts = cts;
        _frameSignal = signal;
        _detectorReady = false;

        // Drain stderr so the subprocess never blocks on stderr pipe buffer
        _ = Task.Run(async () =>
        {
            try
            {
                while (await proc.StandardError.ReadLineAsync() is { } errLine)
                    Console.Error.WriteLine($"[detector] {errLine}");
            }
            catch { }
        });

        _ = Task.Run(async () =>
        {
            var ct = cts.Token;
            try
            {
                var readyLine = await proc.StandardOutput.ReadLineAsync(ct);
                if (readyLine is null || !readyLine.StartsWith("READY", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"[detector] Unexpected startup output: {readyLine}");
                    Dispatcher.UIThread.Post(() => ModelNameText.Text = $"{displayName} (load failed)");
                    return;
                }

                _detectorReady = true;
                Dispatcher.UIThread.Post(() => ModelNameText.Text = $"{displayName} (ready)");

                var stdin = proc.StandardInput.BaseStream;
                while (!ct.IsCancellationRequested && !proc.HasExited)
                {
                    await signal.WaitAsync(ct);
                    if (!_monitoring) continue;

                    byte[]? frame;
                    lock (_frameLock)
                    {
                        frame = _latestFrame;
                        _latestFrame = null;
                    }
                    if (frame is null) continue;

                    await stdin.WriteAsync(frame, 0, frame.Length, ct);
                    await stdin.FlushAsync(ct);

                    var resp = await proc.StandardOutput.ReadLineAsync(ct);
                    if (resp is null) break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[detector] Loop error: {ex.Message}");
                if (!ct.IsCancellationRequested)
                    Dispatcher.UIThread.Post(() => ModelNameText.Text = $"{displayName} (stopped)");
            }
            finally
            {
                if (ReferenceEquals(_detector, proc))
                    _detectorReady = false;
            }
        });
    }

    private void StopDetector()
    {
        _detectorReady = false;
        try { _detectorCts?.Cancel(); } catch { }
        _detectorCts = null;

        try { _frameSignal?.Dispose(); } catch { }
        _frameSignal = null;

        try
        {
            if (_detector is { HasExited: false })
            {
                try { _detector.StandardInput.Close(); } catch { }
                if (!_detector.WaitForExit(500)) _detector.Kill();
            }
        }
        catch { }
        _detector = null;
    }

    private void OnStartStop(object? sender, RoutedEventArgs e)
    {
        _monitoring = !_monitoring;
        StartButton.Content = _monitoring ? "Stop monitoring" : "Start monitoring";
        ApplyGlow();

        if (!_monitoring)
        {
            _recentAlerts.Clear();
            _currentStage = 0;
            _lastChimeAt = DateTime.MinValue;
            try
            {
                Directory.CreateDirectory(_runtimeDir);
                File.WriteAllText(Path.Combine(_runtimeDir, "state.txt"), "drowsy=0 distracted=0\n");
            }
            catch { }
        }
        else if (_detectorReady)
        {
            var sig = _frameSignal;
            if (sig is not null && sig.CurrentCount == 0)
            {
                try { sig.Release(); } catch { }
            }
        }
    }

    private void OnMuteToggle(object? sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        MuteIcon.Kind = _muted ? MaterialIconKind.Bell : MaterialIconKind.BellOff;
    }

    private void OnTestDistracted(object? sender, RoutedEventArgs e) => RunTest("Distracted");
    private void OnTestDrowsy(object? sender, RoutedEventArgs e) => RunTest("Drowsy");

    private async void RunTest(string state)
    {
        _testRunning = true;
        TestDistractedButton.IsEnabled = false;
        TestDrowsyButton.IsEnabled = false;

        SetDriverState(state);
        if (!_muted) PlayAlertSound(state == "Drowsy" ? 3 : 1);

        await Task.Delay(_config.Alerts.TestButtonDurationMs);

        SetDriverState("Focused");
        TestDistractedButton.IsEnabled = true;
        TestDrowsyButton.IsEnabled = true;
        _testRunning = false;
    }

    private void PlayAlertSound(int stage = 1)
    {
        var filename = stage switch
        {
            1 => "stage1_gentle_nudge.wav",
            2 => "stage2_moderate_warning.wav",
            _ => "stage3_urgent_alert.wav"
        };

        var soundPath = Path.Combine(_soundsDir, filename);
        if (!File.Exists(soundPath))
            soundPath = "/usr/share/sounds/freedesktop/stereo/dialog-warning.oga";

        try
        {
            if (_audioProc is { HasExited: false })
            {
                try { _audioProc.Kill(); } catch { }
            }

            var psi = new ProcessStartInfo
            {
                FileName = "pw-play",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(soundPath);
            _audioProc = Process.Start(psi);
        }
        catch { }
    }

    private void ApplyGlow()
    {
        if (_monitoring)
        {
            StartGlow.BoxShadow = BoxShadows.Parse("0 0 18 3 #CCFF5252");
            StartButton.BorderBrush = Brushes.IndianRed;
        }
        else
        {
            StartGlow.BoxShadow = BoxShadows.Parse("0 0 18 3 #CC00E676");
            StartButton.BorderBrush = Brushes.LimeGreen;
        }
    }

    private void UpdateCameraStatus()
    {
        string? name = null;
        string? device = null;

        try
        {
            foreach (var dir in Directory.GetDirectories("/sys/class/video4linux", "video*").OrderBy(d => d))
            {
                var indexFile = Path.Combine(dir, "index");
                var index = File.Exists(indexFile) ? File.ReadAllText(indexFile).Trim() : "0";
                if (index != "0") continue;

                name = File.ReadAllText(Path.Combine(dir, "name")).Trim();
                device = "/dev/" + Path.GetFileName(dir);
                break;
            }
        }
        catch { }

        CameraDot.Fill = name is not null ? Brushes.LimeGreen : Brushes.IndianRed;
        CameraNameText.Text = name ?? "No camera";

        if (device is null)
        {
            StopPreview();
            PreviewText.Text = "No camera";
            PreviewText.IsVisible = true;
        }
        else if (_ffmpeg is null || _ffmpeg.HasExited)
        {
            StartPreview(device);
        }
    }

    // One ffmpeg process: output 1 = frames for the screen, output 2 (only if saving video)
    // = rolling buffer of 1-second pieces in a temp folder (the newest 10 are kept).
    private void StartPreview(string device)
    {
        StopPreview();

        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var filter = $"crop=iw:trunc(iw*9/16/2)*2,scale={PreviewW}:{PreviewH}";
        var args = new System.Collections.Generic.List<string>
        {
            "-loglevel", "quiet",
            "-f", "v4l2", "-i", device,
            "-vf", filter, "-pix_fmt", "bgra", "-f", "rawvideo", "-"
        };

        if (_saveVideo)
        {
            try
            {
                if (Directory.Exists(_bufferDir)) Directory.Delete(_bufferDir, true);
                Directory.CreateDirectory(_bufferDir);
            }
            catch { }

            args.AddRange(new[]
            {
                "-vf", filter, "-c:v", "libx264", "-preset", "ultrafast",
                "-pix_fmt", "yuv420p", "-an",
                "-f", "segment",
                "-segment_time", _config.Camera.BufferSegmentSeconds.ToString(CultureInfo.InvariantCulture),
                "-segment_wrap", _config.Camera.BufferSegments.ToString(CultureInfo.InvariantCulture),
                "-reset_timestamps", "1",
                Path.Combine(_bufferDir, "seg%03d.mp4")
            });
        }

        foreach (var a in args) psi.ArgumentList.Add(a);

        Process p;
        try
        {
            p = Process.Start(psi)!;
        }
        catch
        {
            PreviewText.Text = "Install ffmpeg to see the camera";
            PreviewText.IsVisible = true;
            return;
        }

        _ffmpeg = p;
        PreviewText.IsVisible = false;

        Task.Run(async () =>
        {
            var stream = p.StandardOutput.BaseStream;
            int frameBytes = PreviewW * PreviewH * 4;
            while (true)
            {
                var buf = new byte[frameBytes];
                int read = 0;
                while (read < frameBytes)
                {
                    int n = await stream.ReadAsync(buf, read, frameBytes - read);
                    if (n == 0) return;
                    read += n;
                }
                if (_monitoring && _detectorReady)
                {
                    lock (_frameLock)
                    {
                        _latestFrame = buf;
                    }
                    var sig = _frameSignal;
                    if (sig is not null && sig.CurrentCount == 0)
                    {
                        try { sig.Release(); } catch { }
                    }
                }
                Dispatcher.UIThread.Post(() => ShowFrame(buf));
            }
        });
    }

    private void StopPreview()
    {
        try
        {
            if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill();
        }
        catch { }
        _ffmpeg = null;
    }

    private void ShowFrame(byte[] buf)
    {
        if (_bitmap is null)
        {
            _bitmap = new WriteableBitmap(new PixelSize(PreviewW, PreviewH),
                new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            CameraImage.Source = _bitmap;
        }

        using (var fb = _bitmap.Lock())
        {
            int rowBytes = PreviewW * 4;
            if (fb.RowBytes == rowBytes)
            {
                Marshal.Copy(buf, 0, fb.Address, buf.Length);
            }
            else
            {
                for (int y = 0; y < PreviewH; y++)
                    Marshal.Copy(buf, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }
        CameraImage.InvalidateVisual();
    }

    // Call with "Focused", "Distracted", "Drowsy". Sets the word, color and glow,
    // and logs an event when the state changes to Distracted or Drowsy.
    public void SetDriverState(string state)
    {
        DriverStateText.Text = state;

        (IBrush color, string glow) = state switch
        {
            "Focused"    => (Brushes.LimeGreen, "0 0 18 3 #CC00E676"),
            "Distracted" => (Brushes.Orange,    "0 0 18 3 #CCFFA726"),
            "Drowsy"     => (Brushes.IndianRed, "0 0 18 3 #CCFF5252"),
            _            => (Brushes.Gray,      "0 0 18 3 #88808080")
        };

        DriverStateText.Foreground = color;
        StatusBox.BorderBrush = color;
        StatusBox.BoxShadow = BoxShadows.Parse(glow);

        if (state != _lastState && (state == "Distracted" || state == "Drowsy"))
            OnEvent(state);
        _lastState = state;
    }

    // TEMPORARY: click the status box to cycle through states.
    private void OnStatusClick(object? sender, PointerPressedEventArgs e)
    {
        _testIndex = (_testIndex + 1) % _testStates.Length;
        SetDriverState(_testStates[_testIndex]);
    }
}