using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Configuration;

namespace IdentityServerProject.Admin.UnitTests.Accounts;

public sealed class EmailOptionsTests
{
    [Fact]
    public void Should_BeValidAndOff_When_NothingIsConfigured()
    {
        var options = new EmailOptions();
        Assert.False(options.IsConfigured);
        Assert.Empty(Validate(options));
    }

    [Theory]
    [InlineData("a@example.com", null, null, EmailSecurity.None, null)]
    [InlineData("a@example.com", "user", "secret", EmailSecurity.StartTls, null)]
    [InlineData("a@example.com", "user", "secret", EmailSecurity.Tls, null)]
    [InlineData(null, null, null, EmailSecurity.StartTls, "Email:FromAddress")]
    [InlineData("not-an-address", null, null, EmailSecurity.StartTls, "FromAddress")]
    [InlineData("a@example.com", "user", null, EmailSecurity.StartTls, "Email:Password")]
    [InlineData("a@example.com", "user", "secret", EmailSecurity.None, "Email:Security")]
    public void Should_NameTheWrongSetting_When_HostIsSet(
        string? from, string? username, string? password, EmailSecurity security, string? expected)
    {
        List<ValidationResult> errors = Validate(new EmailOptions
        {
            Host = "smtp.example.com",
            FromAddress = from,
            Username = username,
            Password = password,
            Security = security
        });

        if (expected is null)
            Assert.Empty(errors);
        else
            Assert.Contains(expected, Assert.Single(errors).ErrorMessage);
    }

    private static List<ValidationResult> Validate(EmailOptions options)
    {
        List<ValidationResult> errors = [];
        Validator.TryValidateObject(options, new ValidationContext(options), errors, validateAllProperties: true);
        return errors;
    }
}
