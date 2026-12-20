% generate_chimes.m
% Generates the 3-stage automotive alert chimes for Glide Driver Monitoring:
%   Stage 1: 1 soft chime   (stage1_gentle_nudge.wav)
%   Stage 2: 3 chimes       (stage2_moderate_warning.wav)
%   Stage 3: 6 fast chimes  (stage3_urgent_alert.wav)
%
% Standard MATLAB / GNU Octave compatible (no toolboxes required).

function generate_chimes(outDir)
    if nargin < 1 || isempty(outDir)
        outDir = fileparts(mfilename('fullpath'));
        if isempty(outDir)
            outDir = pwd;
        end
    end
    if ~exist(outDir, 'dir')
        mkdir(outDir);
    end

    sr = 48000;

    % ------------------------------------------------------------------
    % Stage 1: 1 soft chime (single warm G5 chime hit)
    % ------------------------------------------------------------------
    hSoft = [ ...
        1.0, 1.00, 0.34; ...
        2.0, 0.28, 0.16; ...
        3.0, 0.08, 0.09; ...
        4.0, 0.03, 0.05  ...
    ];
    s1 = mixEvents({ ...
        0.00, synthTone(noteFreq(79), 0.85, hSoft, 0.012, 0.0, 2.5, sr) ... % G5
    }, 0.88, sr);
    s1 = addReverb(s1, 0.18, sr);
    saveWav(fullfile(outDir, 'stage1_gentle_nudge.wav'), s1, -3.5, sr);

    % ------------------------------------------------------------------
    % Stage 2: 3 chimes (clear 3-hit attentive chime: D5 -> F#5 -> A5)
    % ------------------------------------------------------------------
    hMed = [ ...
        1.0, 1.00, 0.26; ...
        2.0, 0.42, 0.15; ...
        3.0, 0.18, 0.09; ...
        4.0, 0.08, 0.05; ...
        5.0, 0.03, 0.03  ...
    ];
    s2 = mixEvents({ ...
        0.00, synthTone(noteFreq(74), 0.50, hMed, 0.006, -0.15, 3.5, sr); ... % D5
        0.15, synthTone(noteFreq(78), 0.50, hMed, 0.006,  0.00, 3.5, sr); ... % F#5
        0.30, synthTone(noteFreq(81), 0.75, hMed, 0.006,  0.15, 3.5, sr); ... % A5
        0.30, synthTone(noteFreq(93), 0.45, [1.0, 0.22, 0.14], 0.005, 0.0, 3.0, sr) ...
    }, 1.10, sr);
    s2 = addReverb(s2, 0.14, sr);
    saveWav(fullfile(outDir, 'stage2_moderate_warning.wav'), s2, -1.8, sr);

    % ------------------------------------------------------------------
    % Stage 3: 6 fast chimes (rapid 6-hit urgent harmonic chime)
    % ------------------------------------------------------------------
    hUrgent = [ ...
        1.0, 1.00, 0.12;  ...
        1.5, 0.35, 0.09;  ...
        2.0, 0.55, 0.08;  ...
        3.0, 0.28, 0.055; ...
        4.0, 0.14, 0.035  ...
    ];
    hSub = [1.0, 0.40, 0.13];

    stepSec = 0.135;
    eventsS3 = cell(6, 2);
    for i = 0:5
        if mod(i, 2) == 0
            pan = -0.12;
        else
            pan = 0.12;
        end
        hit = synthTone(noteFreq(81), 0.22, hUrgent, 0.004,  pan, 4.0, sr) ...      % A5
            + 0.65 * synthTone(noteFreq(88), 0.22, hUrgent, 0.004, -pan, 4.0, sr) ... % E6
            + synthTone(noteFreq(69), 0.22, hSub,    0.004,  0.0, 3.0, sr);          % A4 anchor
        eventsS3{i + 1, 1} = i * stepSec;
        eventsS3{i + 1, 2} = hit;
    end
    s3 = mixEvents(eventsS3, 5 * stepSec + 0.38, sr);
    s3 = addReverb(s3, 0.10, sr);
    saveWav(fullfile(outDir, 'stage3_urgent_alert.wav'), s3, -0.5, sr);
end

function f = noteFreq(midi)
    f = 440.0 * (2.0 ^ ((midi - 69.0) / 12.0));
end

function stereo = synthTone(freq, dur, harmonics, attack, pan, detuneCents, sr)
    n = floor(sr * dur);
    t = (0:n-1)' / sr;

    att = min(1.0, t / max(attack, 1e-4));
    att = 0.5 * (1.0 - cos(pi * att));

    fadeN = min(floor(sr * 0.03), n);
    tail = ones(n, 1);
    tail(end - fadeN + 1:end) = 0.5 * (1.0 + cos(pi * linspace(0, 1, fadeN)'));

    detuneRatio = 2.0 ^ (detuneCents / 1200.0);
    left = zeros(n, 1);
    right = zeros(n, 1);

    for k = 1:size(harmonics, 1)
        ratio = harmonics(k, 1);
        amp   = harmonics(k, 2);
        decay = harmonics(k, 3);
        env = exp(-t / decay) .* att .* tail;
        f = freq * ratio;
        left  = left  + amp * env .* sin(2.0 * pi * f * t);
        right = right + amp * env .* sin(2.0 * pi * (f * detuneRatio) * t);
    end

    angle = (pan + 1.0) * 0.25 * pi;
    stereo = [left * cos(angle), right * sin(angle)];
end

function out = addReverb(audio, wet, sr)
    taps = [ ...
        0.017, 0.45, -0.30; ...
        0.029, 0.35,  0.35; ...
        0.043, 0.25, -0.20; ...
        0.067, 0.18,  0.25; ...
        0.097, 0.12, -0.15  ...
    ];
    extra = floor(sr * 0.15);
    n = size(audio, 1);
    out = zeros(n + extra, 2);
    out(1:n, :) = audio;

    mono = 0.5 * (audio(:, 1) + audio(:, 2));
    for k = 1:size(taps, 1)
        d = floor(sr * taps(k, 1));
        gain = taps(k, 2);
        tapPan = taps(k, 3);
        angle = (tapPan + 1.0) * 0.25 * pi;
        out(d + 1:d + n, 1) = out(d + 1:d + n, 1) + wet * gain * cos(angle) * mono;
        out(d + 1:d + n, 2) = out(d + 1:d + n, 2) + wet * gain * sin(angle) * mono;
    end
end

function buf = mixEvents(events, totalDur, sr)
    totalN = floor(sr * totalDur);
    buf = zeros(totalN, 2);
    for k = 1:size(events, 1)
        startIdx = floor(sr * events{k, 1}) + 1;
        clip = events{k, 2};
        endIdx = min(totalN, startIdx + size(clip, 1) - 1);
        len = endIdx - startIdx + 1;
        if len > 0
            buf(startIdx:endIdx, :) = buf(startIdx:endIdx, :) + clip(1:len, :);
        end
    end
end

function saveWav(filePath, audio, targetDbfs, sr)
    peak = max(abs(audio(:)));
    if peak > 0
        audio = audio * ((10.0 ^ (targetDbfs / 20.0)) / peak);
    end
    audio = tanh(audio * 1.02) / tanh(1.02);
    audio = max(-1.0, min(1.0, audio));
    audiowrite(filePath, audio, sr, 'BitsPerSample', 16);
    [~, name, ext] = fileparts(filePath);
    fprintf('Saved %s%s: %.2fs, peak=%.1f dBFS\n', ...
        name, ext, size(audio, 1) / sr, 20 * log10(max(abs(audio(:))) + 1e-12));
end
