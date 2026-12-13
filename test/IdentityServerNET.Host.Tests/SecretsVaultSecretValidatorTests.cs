using IdentityServerNET.Services.Validators;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// <see cref="SecretsVaultSecretValidator.SecretEquals"/> must behave like an ordinal string
/// comparison (it is implemented with a constant-time byte comparison) and must never treat a
/// missing secret as a match.
/// </summary>
public class SecretsVaultSecretValidatorTests
{
    [Theory]
    [InlineData("s3cr3t", "s3cr3t", true)]
    [InlineData("s3cr3t", "s3cr3T", false)]
    [InlineData("s3cr3t", "s3cr3", false)]
    [InlineData("", "", true)]
    [InlineData("ä€😀", "ä€😀", true)]
    [InlineData(null, "s3cr3t", false)]
    [InlineData("s3cr3t", null, false)]
    [InlineData(null, null, false)]
    public void SecretEquals_MatchesOrdinalEquality_AndRejectsNull(string? provided, string? expected, bool result)
    {
        Assert.Equal(result, SecretsVaultSecretValidator.SecretEquals(provided, expected));
    }
}
