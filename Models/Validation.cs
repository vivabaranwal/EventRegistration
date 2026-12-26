using System.ComponentModel.DataAnnotations;

namespace EventRegistration.Models;

/// <summary>
/// Rejects control characters (CR, LF, tab, NUL...). Used on every single-line
/// field so a value can never break an email header or a CSV row.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SingleLineAttribute : ValidationAttribute
{
    public SingleLineAttribute() : base("{0} must be a single line of text.") { }

    public override bool IsValid(object? value) =>
        value is not string s || !s.Any(char.IsControl);
}

/// <summary>Allows newlines and tabs (for message bodies) but no other control characters.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PlainTextAttribute : ValidationAttribute
{
    public PlainTextAttribute() : base("{0} contains characters that are not allowed.") { }

    public override bool IsValid(object? value) =>
        value is not string s || !s.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
}

public static class ModelValidator
{
    public static IReadOnlyList<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }
}
