using CatClawMusic.Core.Settings;

namespace CatClawMusic.Core.Abstractions;

/// <summary>系统 TTS 音色（下拉框展示用）。</summary>
public sealed record TtsVoiceOption(string DisplayName, string Language, string Id);

/// <summary>
/// 助手朗读服务抽象：ViewModel 只依赖它，具体实现（Windows 系统语音）在 WinUI 层。
/// </summary>
public interface ITtsService
{
    IReadOnlyList<TtsVoiceOption> Voices { get; }
    bool IsSpeaking { get; }
    Task SpeakAsync(string text, TtsSettings settings);
    void Stop();
}
