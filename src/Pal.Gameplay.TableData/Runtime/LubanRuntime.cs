using System.Text;

namespace Luban;

public interface ITypeId
{
    int GetTypeId();
}

public abstract class BeanBase : ITypeId
{
    public abstract int GetTypeId();
}

public sealed class SerializationException : Exception
{
    public SerializationException()
    {
    }

    public SerializationException(string message)
        : base(message)
    {
    }

    public SerializationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class StringUtil
{
    public static string ArrayToString<T>(T[] arr) => "[" + string.Join(",", arr) + "]";

    public static string CollectionToString<T>(IEnumerable<T> arr) => "[" + string.Join(",", arr) + "]";

    public static string CollectionToString<TK, TV>(IDictionary<TK, TV> dic)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        foreach (var e in dic)
        {
            sb.Append(e.Key).Append(':').Append(e.Value).Append(',');
        }

        sb.Append('}');
        return sb.ToString();
    }
}
