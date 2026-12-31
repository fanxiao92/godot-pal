using System.Collections.ObjectModel;
using System.Globalization;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Supported strongly-typed value kinds for Release 2.0 exploration persistence schemas.
/// Value <c>0</c> is reserved as invalid to enforce fail-closed validation.
/// </summary>
public enum PersistenceValueKind
{
    Bool = 1,
    Int32 = 2,
}

/// <summary>
/// Structured error codes returned by exploration persistence schema validation and store operations.
/// </summary>
public enum PersistenceErrorCode
{
    None = 0,
    NullCollection = 1,
    NullEntry = 2,
    InvalidKey = 3,
    DuplicateKey = 4,
    UnknownKey = 5,
    InvalidValueKind = 6,
    InvalidValue = 7,
    TypeMismatch = 8,
    InvalidBounds = 9,
    BoundsNotAllowedForBool = 10,
    ValueOutOfRange = 11,
    InvalidPlacementId = 12,
    DuplicatePlacementId = 13,
    EmptyPatch = 14,
}

/// <summary>
/// Structured diagnostic entry produced by schema construction or bulk replacement validation.
/// </summary>
public sealed record PersistenceValidationError(
    PersistenceErrorCode Code,
    string FieldPath,
    string Detail);

/// <summary>
/// Result of validating a schema input or candidate replacement payload without side effects.
/// </summary>
public sealed class PersistenceValidationResult
{
    private PersistenceValidationResult(IReadOnlyList<PersistenceValidationError> errors)
    {
        Errors = errors;
    }

    public static PersistenceValidationResult Valid { get; } =
        new(ReadOnlyCollection<PersistenceValidationError>.Empty);

    public bool IsValid => Errors.Count == 0;

    public bool IsFailure => Errors.Count > 0;

    public IReadOnlyList<PersistenceValidationError> Errors { get; }

    public static PersistenceValidationResult Failure(IEnumerable<PersistenceValidationError> errors)
    {
        IReadOnlyList<PersistenceValidationError> frozen = PersistenceCollectionHelper.FreezeList(errors);
        if (frozen.Count == 0)
        {
            throw new ArgumentException("Failure validation result must include at least one error.", nameof(errors));
        }

        return new PersistenceValidationResult(frozen);
    }

    public static PersistenceValidationResult Failure(PersistenceErrorCode code, string fieldPath, string detail)
        => new(Array.AsReadOnly([new PersistenceValidationError(code, fieldPath, detail)]));
}

/// <summary>
/// Strongly-typed tagged value supporting <see cref="PersistenceValueKind.Bool"/> and
/// <see cref="PersistenceValueKind.Int32"/> without boxing or weakly-typed object storage.
/// </summary>
public readonly record struct PersistenceValue
{
    private readonly PersistenceValueKind _kind;
    private readonly int _rawValue;

    private PersistenceValue(PersistenceValueKind kind, int rawValue)
    {
        _kind = kind;
        _rawValue = rawValue;
    }

    public static PersistenceValue Invalid => default;

    public PersistenceValueKind Kind => _kind;

    public bool IsValid => _kind is PersistenceValueKind.Bool or PersistenceValueKind.Int32;

    public static PersistenceValue FromBool(bool value) => new(PersistenceValueKind.Bool, value ? 1 : 0);

    public static PersistenceValue FromInt32(int value) => new(PersistenceValueKind.Int32, value);

    public bool TryGetBool(out bool value)
    {
        if (_kind == PersistenceValueKind.Bool)
        {
            value = _rawValue != 0;
            return true;
        }

        value = false;
        return false;
    }

    public bool TryGetInt32(out int value)
    {
        if (_kind == PersistenceValueKind.Int32)
        {
            value = _rawValue;
            return true;
        }

        value = 0;
        return false;
    }

    public override string ToString()
        => _kind switch
        {
            PersistenceValueKind.Bool => _rawValue != 0 ? "Bool(true)" : "Bool(false)",
            PersistenceValueKind.Int32 => $"Int32({_rawValue})",
            _ => "PersistenceValue(Invalid)",
        };
}

/// <summary>
/// Result of a single fail-closed write operation against an exploration persistence store.
/// </summary>
public readonly record struct PersistenceWriteResult
{
    private PersistenceWriteResult(bool isSuccess, bool changed, PersistenceErrorCode errorCode, string? detail)
    {
        IsSuccess = isSuccess;
        Changed = changed;
        ErrorCode = errorCode;
        Detail = detail;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public bool Changed { get; }

    public PersistenceErrorCode ErrorCode { get; }

    public string? Detail { get; }

    public static PersistenceWriteResult Success(bool changed)
        => new(true, changed, PersistenceErrorCode.None, null);

    public static PersistenceWriteResult Failure(PersistenceErrorCode errorCode, string detail)
    {
        if (errorCode == PersistenceErrorCode.None)
        {
            throw new ArgumentException("Failure error code cannot be None.", nameof(errorCode));
        }

        return new PersistenceWriteResult(false, false, errorCode, detail);
    }
}

/// <summary>
/// Result of a fail-closed read operation returning a strongly-typed value.
/// </summary>
public readonly record struct PersistenceReadResult<T>
{
    private PersistenceReadResult(bool isSuccess, T value, PersistenceErrorCode errorCode, string? detail)
    {
        IsSuccess = isSuccess;
        Value = value;
        ErrorCode = errorCode;
        Detail = detail;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public T Value { get; }

    public PersistenceErrorCode ErrorCode { get; }

    public string? Detail { get; }

    public static PersistenceReadResult<T> Success(T value)
        => new(true, value, PersistenceErrorCode.None, null);

    public static PersistenceReadResult<T> Failure(PersistenceErrorCode errorCode, string detail)
    {
        if (errorCode == PersistenceErrorCode.None)
        {
            throw new ArgumentException("Failure error code cannot be None.", nameof(errorCode));
        }

        return new PersistenceReadResult<T>(false, default!, errorCode, detail);
    }
}

/// <summary>
/// Result of a fail-closed sparse field read against a scene object state store.
/// Distinguishes schema/argument failures (<see cref="IsFailure"/>) from valid unpatched fields
/// (<see cref="IsSuccess"/> with <see cref="HasValue"/> equal to <c>false</c>).
/// </summary>
public readonly record struct SceneObjectFieldReadResult<T>
{
    private SceneObjectFieldReadResult(
        bool isSuccess,
        bool hasValue,
        T value,
        PersistenceErrorCode errorCode,
        string? detail)
    {
        IsSuccess = isSuccess;
        HasValue = hasValue;
        Value = value;
        ErrorCode = errorCode;
        Detail = detail;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public bool HasValue { get; }

    public T Value { get; }

    public PersistenceErrorCode ErrorCode { get; }

    public string? Detail { get; }

    public static SceneObjectFieldReadResult<T> Found(T value)
        => new(true, true, value, PersistenceErrorCode.None, null);

    public static SceneObjectFieldReadResult<T> NotPatched()
        => new(true, false, default!, PersistenceErrorCode.None, null);

    public static SceneObjectFieldReadResult<T> Failure(PersistenceErrorCode errorCode, string detail)
    {
        if (errorCode == PersistenceErrorCode.None)
        {
            throw new ArgumentException("Failure error code cannot be None.", nameof(errorCode));
        }

        return new SceneObjectFieldReadResult<T>(false, false, default!, errorCode, detail);
    }
}

internal static class PersistenceKeyValidation
{
    internal static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static string ValidateIdentifierOrThrow(string? value, string paramName)
    {
        if (!IsValidIdentifier(value))
        {
            throw new ArgumentException(
                "Identifier must be non-empty, without leading/trailing whitespace or control characters.",
                paramName);
        }

        return value!;
    }
}

internal static class PersistenceValueValidation
{
    internal static bool IsWithinBounds(int value, int? minValue, int? maxValue)
        => (!minValue.HasValue || value >= minValue.Value)
            && (!maxValue.HasValue || value <= maxValue.Value);

    internal static string FormatBounds(int? minValue, int? maxValue)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"[{minValue?.ToString(CultureInfo.InvariantCulture) ?? "-inf"}, {maxValue?.ToString(CultureInfo.InvariantCulture) ?? "+inf"}]");

    internal static PersistenceWriteResult ValidateValueAgainstDefinition(
        string subjectLabel,
        string keyName,
        PersistenceValueKind expectedKind,
        int? minValue,
        int? maxValue,
        PersistenceValue value)
    {
        if (!value.IsValid)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.InvalidValue,
                $"Value for {subjectLabel} '{keyName}' is invalid.");
        }

        if (value.Kind != expectedKind)
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.TypeMismatch,
                $"{char.ToUpperInvariant(subjectLabel[0])}{subjectLabel[1..]} '{keyName}' expects {expectedKind} but received {value.Kind}.");
        }

        if (value.TryGetInt32(out int intValue)
            && !IsWithinBounds(intValue, minValue, maxValue))
        {
            return PersistenceWriteResult.Failure(
                PersistenceErrorCode.ValueOutOfRange,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Value {intValue} for {subjectLabel} '{keyName}' is outside declared bounds {FormatBounds(minValue, maxValue)}."));
        }

        return PersistenceWriteResult.Success(changed: false);
    }
}

internal static class PersistenceCollectionHelper
{
    internal static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        T[] copy = source.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }

    internal static IReadOnlyList<T> FreezeList<T>(List<T>? list)
        => list is null || list.Count == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(list.ToArray());

    internal static IReadOnlyDictionary<TKey, TValue> FreezeDictionary<TKey, TValue>(
        Dictionary<TKey, TValue> source)
        where TKey : notnull
        => new ReadOnlyDictionary<TKey, TValue>(new Dictionary<TKey, TValue>(source, source.Comparer));
}