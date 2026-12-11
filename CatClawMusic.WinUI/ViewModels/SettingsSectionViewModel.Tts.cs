using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CatClawMusic.Core.Settings;
using CatClawMusic.Core.Abstractions;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>
/// AI 设置的「朗读」部分（对齐 Android TtsSettings）：系统音色、语速、音量与开关。
/// </summary>
public sealed partial class SettingsSectionViewModel
{
    private readonly ITtsService _ttsService = null!;
    private bool _ttsEnabled;
    private string _ttsVoice = "";
    private double _ttsRate = TtsRules.DefaultRate;
    private double _ttsVolume = TtsRules.DefaultVolume;
    private string _ttsStatus = "";

    public IReadOnlyList<string> TtsVoices =>
        _ttsService.Voices.Select(voice => voice.DisplayName).ToList();

    public string TtsVoiceHint => _ttsService.Voices.Count > 0
        ? ""
        : "系统未安装语音包：Windows 设置 → 时间和语言 → 语音 → 添加语音，安装后重启应用生效。";

    public bool TtsEnabled
    {
        get => _ttsEnabled;
        set { if (_ttsEnabled == value) return; _ttsEnabled = value; OnPropertyChanged(); }
    }

    public string TtsVoice
    {
        get => _ttsVoice;
        set { if (_ttsVoice == value) return; _ttsVoice = value ?? ""; OnPropertyChanged(); }
    }

    public double TtsRate
    {
        get => _ttsRate;
        set
        {
            double clamped = TtsRules.NormalizeRate(value);
            if (Math.Abs(_ttsRate - clamped) < 0.001) return;
            _ttsRate = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TtsRateText));
        }
    }

    public double TtsVolume
    {
        get => _ttsVolume;
        set
        {
            double clamped = TtsRules.NormalizeVolume(value);
            if (Math.Abs(_ttsVolume - clamped) < 0.001) return;
            _ttsVolume = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TtsVolumeText));
        }
    }

    public string TtsRateText => $"{_ttsRate:0.0}x";
    public string TtsVolumeText => $"{(int)Math.Round(_ttsVolume * 100)}%";

    public string TtsStatus
    {
        get => _ttsStatus;
        private set
        {
            if (_ttsStatus == value) return;
            _ttsStatus = value;
            OnPropertyChanged();
        }
    }

    internal void OnTtsSettingsLoaded()
    {
        TtsSettings tts = (_settings.Tts ?? new TtsSettings()).Normalize();
        _ttsEnabled = tts.Enabled;
        _ttsVoice = tts.VoiceName;
        _ttsRate = tts.Rate;
        _ttsVolume = tts.Volume;
        OnPropertyChanged(nameof(TtsEnabled));
        OnPropertyChanged(nameof(TtsVoice));
        OnPropertyChanged(nameof(TtsRate));
        OnPropertyChanged(nameof(TtsVolume));
        OnPropertyChanged(nameof(TtsRateText));
        OnPropertyChanged(nameof(TtsVolumeText));
        OnPropertyChanged(nameof(TtsVoices));
        OnPropertyChanged(nameof(TtsVoiceHint));
    }

    [RelayCommand]
    private async Task SaveTtsAsync()
    {
        try
        {
            _settings = _settings with
            {
                Tts = new TtsSettings
                {
                    Enabled = _ttsEnabled,
                    VoiceName = _ttsVoice,
                    Rate = _ttsRate,
                    Volume = _ttsVolume,
                }.Normalize(),
            };
            await _settingsStore.SaveAsync(_settings).ConfigureAwait(true);
            TtsStatus = _ttsEnabled
                ? $"已保存：{(_ttsVoice.Length > 0 ? _ttsVoice : "系统默认音色")} · {_ttsRate:0.0}x"
                : "已关闭助手朗读。";
        }
        catch (Exception ex)
        {
            TtsStatus = "保存失败：" + ex.Message;
        }
    }

    /// <summary>试听：用当前草稿参数念一句示例。</summary>
    [RelayCommand]
    private async Task PreviewTtsAsync()
    {
        try
        {
            var settings = new TtsSettings
            {
                Enabled = true,
                VoiceName = _ttsVoice,
                Rate = _ttsRate,
                Volume = _ttsVolume,
            };
            TtsStatus = "正在试听…";
            await _ttsService.SpeakAsync("你好，我是 Yuki。这是当前音色和语速的试听。", settings).ConfigureAwait(true);
            TtsStatus = "试听中；如果没声音请检查系统输出设备。";
        }
        catch (Exception ex)
        {
            TtsStatus = "试听失败：" + ex.Message;
        }
    }
}
