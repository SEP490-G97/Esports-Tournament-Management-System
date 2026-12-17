using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

public class PasswordServiceTests
{
    private readonly PasswordService _svc = new();

    [Fact]
    public void Hash_ReturnsNonNullBcryptString()
    {
        var hash = _svc.Hash("Demo@1234");
        Assert.NotNull(hash);
        Assert.StartsWith("$2", hash);
    }

    [Fact]
    public void Hash_SamePasswordProducesDifferentHashes()
    {
        var h1 = _svc.Hash("Demo@1234");
        var h2 = _svc.Hash("Demo@1234");
        Assert.NotEqual(h1, h2);
    }

    [Fact]
    public void Verify_CorrectPassword_ReturnsTrue()
    {
        var hash = _svc.Hash("Demo@1234");
        Assert.True(_svc.Verify("Demo@1234", hash));
    }

    [Fact]
    public void Verify_WrongPassword_ReturnsFalse()
    {
        var hash = _svc.Hash("Demo@1234");
        Assert.False(_svc.Verify("WrongPass1", hash));
    }

    [Fact]
    public void Verify_EmptyPassword_ReturnsFalse()
    {
        var hash = _svc.Hash("Demo@1234");
        Assert.False(_svc.Verify("", hash));
    }

    [Fact]
    public void Verify_InvalidHash_ReturnsFalse()
    {
        Assert.False(_svc.Verify("Demo@1234", "not-a-valid-hash"));
    }

    [Fact]
    public void Verify_NullHash_ReturnsFalse()
    {
        Assert.False(_svc.Verify("Demo@1234", null!));
    }
}
