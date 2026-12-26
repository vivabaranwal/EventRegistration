using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;

namespace EventRegistration.Models;

/// <summary>What a visitor submits on the register form.</summary>
public class RegistrationForm
{
    [Required(ErrorMessage = "Name is required")]
    [StringLength(100, ErrorMessage = "Name cannot exceed 100 characters")]
    [SingleLine]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email is required")]
    [EmailAddress(ErrorMessage = "Invalid email format")]
    [StringLength(150, ErrorMessage = "Email cannot exceed 150 characters")]
    [SingleLine]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Phone number is required")]
    [StringLength(20, ErrorMessage = "Phone number cannot exceed 20 characters")]
    [RegularExpression(@"^\+?[0-9][0-9 \-]{6,18}$", ErrorMessage = "Invalid phone number format")]
    [Display(Name = "Phone number")]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "College name is required")]
    [StringLength(200, ErrorMessage = "College name cannot exceed 200 characters")]
    [SingleLine]
    public string College { get; set; } = string.Empty;

    [Required(ErrorMessage = "Department is required")]
    [StringLength(100, ErrorMessage = "Department cannot exceed 100 characters")]
    [SingleLine]
    public string Department { get; set; } = string.Empty;

    [Required(ErrorMessage = "Year is required")]
    [Range(1, 4, ErrorMessage = "Year must be between 1 and 4")]
    public int? Year { get; set; }

    /// <summary>Honeypot. Hidden from people; bots that fill every field fill this too.</summary>
    [StringLength(200)]
    public string? Website { get; set; }
}

/// <summary>A saved registration.</summary>
public class Registration
{
    public long Id { get; set; }
    public int EventId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string College { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public int Year { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Random, unguessable code in the attendee's confirmation link (/registrations/{code}).
    /// Whoever has the link can see and cancel this one registration, nothing else.
    /// </summary>
    public string ConfirmationCode { get; set; } = string.Empty;
}

public static class ConfirmationCodes
{
    public const int MinLength = 22;
    public const int MaxLength = 32;

    /// <summary>128 random bits as URL-safe base64 (22 characters).</summary>
    public static string New() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// True for anything that could be a code: new ones are 22 URL-safe base64 characters,
    /// codes back-filled by the database for older rows are 32 hex characters.
    /// </summary>
    public static bool LooksValid(string? code) =>
        code is { Length: >= MinLength and <= MaxLength } &&
        code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
