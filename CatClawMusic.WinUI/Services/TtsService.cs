using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Settings;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace CatClawMusic.WinUI.Services;

/// <summary>
/// 系统 TTS 朗读，对齐 Android <c>SystemTtsEngine</c> 的最小实现：
/// 用系统音色合成语音后交给 MediaPlayer 播放，支持音色/语速/音量。
/// </summary>
public sealed class TtsService : ITtsService, IDisposable
{
    private readonly MediaPlayer _player = new();
    private SpeechSynthesizer? _speaking;

    public IReadOnlyList<TtsVoiceOption> Voices { get; } = LoadVoices();

    public bool IsSpeaking
    {
        get
        {
            try { return _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing; }
            catch { return false; }
        }
    }

    public async Task SpeakAsync(string text, TtsSettings settings)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(text)) return;

        try
        {
            var synth = new SpeechSynthesizer();
            VoiceInformation? voice = ResolveVoice(settings.VoiceName);
            if (voice is not null) synth.Voice = voice;
            try { synth.Options.SpeakingRate = (float)Math.Clamp(settings.Rate, 0.5, 3.0); } catch { }

            SpeechSynthesisStream stream = await synth.SynthesizeTextToStreamAsync(text);
            _speaking = synth;
            _player.Volume = Math.Clamp(settings.Volume, 0.0, 1.0);
            _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            _player.Play();
        }
        catch
        {
            Stop();
        }
    }

    public void Stop()
    {
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch
        {
            // 播放器状态异常时忽略：朗读失败不影响聊天。
        }

        _speaking?.Dispose();
        _speaking = null;
    }

    public void Dispose()
    {
        Stop();
        _player.Dispose();
    }

    private static VoiceInformation? ResolveVoice(string name)
    {
        IReadOnlyList<VoiceInformation> all = SpeechSynthesizer.AllVoices;
        if (all.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(name))
        {
            VoiceInformation? exact = all.FirstOrDefault(v =>
                string.Equals(v.DisplayName, name, StringComparison.Ordinal) ||
                string.Equals(v.Id, name, StringComparison.Ordinal));
            if (exact is not null) return exact;
        }

        return all.FirstOrDefault(v => v.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            ?? all[0];
    }

    private static IReadOnlyList<TtsVoiceOption> LoadVoices()
    {
        try
        {
            return SpeechSynthesizer.AllVoices
                .Select(v => new TtsVoiceOption(v.DisplayName, v.Language, v.Id))
                .OrderBy(v => v.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(v => v.DisplayName, StringComparer.Ordinal)
                .ToList();
        }
        catch
        {
            return Array.Empty<TtsVoiceOption>();
        }
    }
}


