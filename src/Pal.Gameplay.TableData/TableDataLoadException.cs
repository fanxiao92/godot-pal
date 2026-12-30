namespace Pal.Gameplay.TableData;

/// <summary>Thrown when TableData JSON loading or runtime schema/reference validation fails closed.</summary>
public sealed class TableDataLoadException : Exception
{
    public TableDataLoadException(string message)
        : base(message)
    {
    }

    public TableDataLoadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
