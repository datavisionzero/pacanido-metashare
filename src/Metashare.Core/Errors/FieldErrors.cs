namespace Metashare.Core.Errors;

/// <summary>Collects field errors under a common path prefix and throws once at the end.</summary>
public sealed class FieldErrors
{
    private readonly List<FieldError> _errors = [];

    public IReadOnlyList<FieldError> Items => _errors;

    public bool Any => _errors.Count > 0;

    public void Add(string field, string code, string message) => _errors.Add(new FieldError(field, code, message));

    public void AddRange(string prefix, IEnumerable<FieldError> errors)
    {
        foreach (var e in errors)
        {
            _errors.Add(e with { Field = string.IsNullOrEmpty(prefix) ? e.Field : $"{prefix}.{e.Field}" });
        }
    }

    public void ThrowIfAny()
    {
        if (Any)
        {
            throw MetashareException.Validation(_errors);
        }
    }
}
