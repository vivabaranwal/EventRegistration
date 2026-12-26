using EventRegistration.Models;

namespace EventRegistration.Tests;

public class RegistrationValidationTests
{
    internal static RegistrationForm ValidForm(string email = "asha@example.com") => new()
    {
        Name = "Asha Rao",
        Email = email,
        PhoneNumber = "+91 98765 43210",
        College = "DEI",
        Department = "Computer Science",
        Year = 2,
    };

    [Fact]
    public void Valid_form_passes() => Assert.Empty(ModelValidator.Validate(ValidForm()));

    [Theory]
    [InlineData(nameof(RegistrationForm.Name), "")]
    [InlineData(nameof(RegistrationForm.Email), "not-an-email")]
    [InlineData(nameof(RegistrationForm.PhoneNumber), "call me")]
    [InlineData(nameof(RegistrationForm.College), "")]
    [InlineData(nameof(RegistrationForm.Department), "")]
    public void Invalid_field_is_rejected(string property, string value)
    {
        var form = ValidForm();
        typeof(RegistrationForm).GetProperty(property)!.SetValue(form, value);
        Assert.Contains(ModelValidator.Validate(form), r => r.MemberNames.Contains(property));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(null)]
    public void Year_must_be_1_to_4(int? year)
    {
        var form = ValidForm();
        form.Year = year;
        Assert.Contains(ModelValidator.Validate(form), r => r.MemberNames.Contains(nameof(RegistrationForm.Year)));
    }

    [Fact]
    public void Overlong_fields_are_rejected()
    {
        var form = ValidForm();
        form.Name = new string('a', 101);
        form.College = new string('b', 201);
        var errors = ModelValidator.Validate(form);
        Assert.Contains(errors, r => r.MemberNames.Contains(nameof(RegistrationForm.Name)));
        Assert.Contains(errors, r => r.MemberNames.Contains(nameof(RegistrationForm.College)));
    }

    [Theory]
    [InlineData("Asha\r\nBcc: victim@example.com")]
    [InlineData("Asha\nRao")]
    public void Newlines_in_name_are_rejected(string name)
    {
        var form = ValidForm();
        form.Name = name;
        Assert.Contains(ModelValidator.Validate(form), r => r.MemberNames.Contains(nameof(RegistrationForm.Name)));
    }

    [Fact]
    public void Newline_in_email_is_rejected()
    {
        var form = ValidForm("asha@example.com\r\nBcc: x@example.com");
        Assert.Contains(ModelValidator.Validate(form), r => r.MemberNames.Contains(nameof(RegistrationForm.Email)));
    }

    [Fact]
    public void Contact_message_allows_newlines_but_not_other_control_chars()
    {
        var ok = new ContactForm { Name = "A", Email = "a@example.com", Message = "line 1\nline 2" };
        Assert.Empty(ModelValidator.Validate(ok));
        var bad = new ContactForm { Name = "A", Email = "a@example.com", Message = "bad\u0007bell" };
        Assert.NotEmpty(ModelValidator.Validate(bad));
    }
}
