using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

public class PasswordHashTests
{
    [Fact]
    public void PasswordHash_Verify_Argon2id_Matches()
    {
        // Arrange
        var hasher = new FakeArgon2Hasher();
        var password = "MySecureP@ssw0rd!";
        var hash = hasher.Hash(password);
        var passwordHash = PasswordHash.CreateFromHash(hash);

        // Act
        var result = passwordHash.Verify(password, hasher);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void PasswordHash_Verify_WrongPassword_Fails()
    {
        // Arrange
        var hasher = new FakeArgon2Hasher();
        var password = "MySecureP@ssw0rd!";
        var hash = hasher.Hash(password);
        var passwordHash = PasswordHash.CreateFromHash(hash);

        // Act
        var result = passwordHash.Verify("WrongPassword123!", hasher);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void PasswordHash_CreateFromHash_PreservesHash()
    {
        // Arrange
        var hash = "$argon2id$v=19$m=65536,t=3,p=4$c29tZXNhbHQ$hashvalue";

        // Act
        var passwordHash = PasswordHash.CreateFromHash(hash);

        // Assert
        passwordHash.Value.Should().Be(hash);
    }

    private sealed class FakeArgon2Hasher : IPasswordHasher
    {
        private readonly Dictionary<string, string> _hashes = [];

        public string Hash(string password)
        {
            var hash = $"fake-hash-{password.GetHashCode()}";
            _hashes[hash] = password;
            return hash;
        }

        public bool Verify(string password, string hash)
        {
            return _hashes.TryGetValue(hash, out var stored) && stored == password;
        }
    }
}