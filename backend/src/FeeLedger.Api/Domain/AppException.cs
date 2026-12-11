namespace FeeLedger.Api.Domain;

/// <summary>
/// An expected, user-facing failure. Turned into an RFC 7807 problem response with a stable
/// machine-readable <see cref="Code"/> (the UI maps codes to Bangla messages).
/// </summary>
public class AppException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public IDictionary<string, string[]>? Errors { get; }
    public IDictionary<string, object?>? Extra { get; }

    public AppException(int status, string code, string message,
        IDictionary<string, string[]>? errors = null, IDictionary<string, object?>? extra = null) : base(message)
    {
        Status = status;
        Code = code;
        Errors = errors;
        Extra = extra;
    }

    public static AppException NotFound(string what, object id) =>
        new(StatusCodes.Status404NotFound, "not_found", $"{what} {id} was not found.");

    public static AppException Conflict(string code, string message, IDictionary<string, object?>? extra = null) =>
        new(StatusCodes.Status409Conflict, code, message, extra: extra);

    public static AppException Unprocessable(string code, string message, IDictionary<string, object?>? extra = null) =>
        new(StatusCodes.Status422UnprocessableEntity, code, message, extra: extra);
}

/// <summary>Collects field errors and throws one 422 with all of them, so the UI can show every problem at once.</summary>
public class Validator
{
    private readonly Dictionary<string, List<string>> _errors = new();

    public Validator Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list)) _errors[field] = list = new List<string>();
        list.Add(message);
        return this;
    }

    public Validator Check(bool ok, string field, string message) => ok ? this : Add(field, message);

    public bool IsValid => _errors.Count == 0;

    public void ThrowIfInvalid()
    {
        if (IsValid) return;
        throw new AppException(StatusCodes.Status422UnprocessableEntity, "validation_failed",
            "Some fields are invalid.", _errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));
    }
}
