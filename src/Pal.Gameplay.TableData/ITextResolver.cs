namespace Pal.Gameplay.TableData;

/// <summary>Resolves player-facing localized copy from Stable Text Keys backed by l10n.TbText.</summary>
public interface ITextResolver
{
    string ResolveText(string key, string lang);
}
