using System.Text.Json.Serialization;
using Pal.Core.Events;

namespace Pal.Core.Audio;

/// <summary>Script-owned music words, independent of the host's playback clock and gain.</summary>
public sealed record AudioScriptState(TriggerMusicState? Music, int BattleMusicId);

[JsonConverter(typeof(JsonStringEnumConverter<ScriptAudioKind>))]
public enum ScriptAudioKind { SetMusic, SetBattleMusic, PlaySound, StopMusic, PlayCdMusic }

/// <summary>The original operands of one audio command. Hosts apply the existing audio rules once.</summary>
public sealed record ScriptAudioIntent(ScriptAudioKind Kind, int Value, int Parameter = 0)
{
    public void ApplyTo(AudioStateMachine audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        switch (Kind)
        {
            case ScriptAudioKind.SetMusic: audio.ApplySetMusic(Value, Parameter); break;
            case ScriptAudioKind.SetBattleMusic: audio.ApplySetBattleMusic(Value); break;
            case ScriptAudioKind.PlaySound: audio.PlaySound(Value, AudioSoundSource.Script, "0x0047"); break;
            case ScriptAudioKind.StopMusic: audio.ApplyStopMusic(Value); break;
            case ScriptAudioKind.PlayCdMusic: audio.ApplyPlayCdMusic(Value, Parameter); break;
            default: throw new InvalidDataException($"Unknown script audio intent {Kind}.");
        }
    }

    internal static ScriptAudioIntent? FromCommand(TriggerCommand command) => command.Op switch
    {
        "setMusic" => new(ScriptAudioKind.SetMusic, command.MusicId, command.MusicMode),
        "setBattleMusic" => new(ScriptAudioKind.SetBattleMusic, command.MusicId),
        "playSound" => new(ScriptAudioKind.PlaySound, command.Value),
        "stopMusic" => new(ScriptAudioKind.StopMusic, command.Frames),
        "playCdMusic" => new(ScriptAudioKind.PlayCdMusic, command.Amount, command.MusicId),
        _ => null
    };
}
