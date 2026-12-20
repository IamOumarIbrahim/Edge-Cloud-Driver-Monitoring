using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dashboard;

public sealed class AppConfig
{
    [JsonPropertyName("detector")]
    public DetectorConfig Detector { get; set; } = new();

    [JsonPropertyName("alerts")]
    public AlertsConfig Alerts { get; set; } = new();

    [JsonPropertyName("camera")]
    public CameraConfig Camera { get; set; } = new();

    [JsonPropertyName("polling")]
    public PollingConfig Polling { get; set; } = new();

    public static AppConfig Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg is not null) return cfg;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[config] Failed to read {path}, using defaults: {ex.Message}");
        }
        return new AppConfig();
    }
}

public sealed class DetectorConfig
{
    [JsonPropertyName("confidence_threshold")]
    public double ConfidenceThreshold { get; set; } = 0.35;

    [JsonPropertyName("image_size")]
    public int ImageSize { get; set; } = 640;

    [JsonPropertyName("state_hold_seconds")]
    public double StateHoldSeconds { get; set; } = 0.8;
}

public sealed class AlertsConfig
{
    [JsonPropertyName("window_seconds")]
    public double WindowSeconds { get; set; } = 60.0;

    [JsonPropertyName("min_gap_seconds")]
    public double MinGapSeconds { get; set; } = 2.0;

    [JsonPropertyName("persist_step_seconds")]
    public double PersistStepSeconds { get; set; } = 5.0;

    [JsonPropertyName("repeat_cooldown_seconds")]
    public double RepeatCooldownSeconds { get; set; } = 8.0;

    [JsonPropertyName("max_stage_distracted")]
    public int MaxStageDistracted { get; set; } = 2;

    [JsonPropertyName("max_stage_drowsy")]
    public int MaxStageDrowsy { get; set; } = 3;

    [JsonPropertyName("test_button_duration_ms")]
    public int TestButtonDurationMs { get; set; } = 2000;
}

public sealed class CameraConfig
{
    [JsonPropertyName("preview_width")]
    public int PreviewWidth { get; set; } = 960;

    [JsonPropertyName("preview_height")]
    public int PreviewHeight { get; set; } = 540;

    [JsonPropertyName("clip_seconds")]
    public int ClipSeconds { get; set; } = 5;

    [JsonPropertyName("buffer_segments")]
    public int BufferSegments { get; set; } = 10;

    [JsonPropertyName("buffer_segment_seconds")]
    public int BufferSegmentSeconds { get; set; } = 1;
}

public sealed class PollingConfig
{
    [JsonPropertyName("signal_poll_ms")]
    public int SignalPollMs { get; set; } = 50;

    [JsonPropertyName("camera_check_seconds")]
    public double CameraCheckSeconds { get; set; } = 2.0;
}
