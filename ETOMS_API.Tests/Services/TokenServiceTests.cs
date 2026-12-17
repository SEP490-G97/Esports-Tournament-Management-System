using ETOMS_API.Models;
using ETOMS_API.Services.Impl;
using ETOMS_API.Utils;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace ETOMS_API.Tests.Services;

public class TokenServiceTests
{
    private static readonly JwtOptions TestJwtOptions = new()
    {
        Key = "ThisIsATestKeyThatIsAtLeast32Chars!!",
        Issuer = "ETOMS_Test",
        Audience = "ETOMS_Test_Audience",
        AccessMinutes = 15
    };

    private readonly TokenService _svc = new(Options.Create(TestJwtOptions));

    [Fact]
    public void CreateAccessToken_ReturnsValidJwt()
    {
        var account = new Account
        {
            AccountId = 1,
            Email = "admin@demo.etoms",
            Role = "ADMIN",
            FullName = "Test Admin",
            Status = "ACTIVE",
            OrganizerRequestStatus = "NONE"
        };

        var token = _svc.CreateAccessToken(account);

        Assert.NotNull(token);
        Assert.Contains(".", token);
    }

    [Fact]
    public async Task CreateAccessToken_ContainsCorrectClaims()
    {
        var account = new Account
        {
            AccountId = 42,
            Email = "player@demo.etoms",
            Role = "PLAYER",
            FullName = "Test Player",
            Status = "ACTIVE",
            OrganizerRequestStatus = "NONE"
        };

        var token = _svc.CreateAccessToken(account);

        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtOptions.Key));
        var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = TestJwtOptions.Issuer,
            ValidAudience = TestJwtOptions.Audience,
            IssuerSigningKey = key,
            ClockSkew = TimeSpan.FromMinutes(1)
        });

        Assert.True(result.IsValid);
        Assert.Equal("42", result.Claims["sub"].ToString());
        Assert.Equal("player@demo.etoms", result.Claims["email"].ToString());
        Assert.Equal("PLAYER", result.Claims["role"].ToString());
    }

    [Fact]
    public void GenerateRefreshToken_ReturnsNonEmptyString()
    {
        var token = _svc.GenerateRefreshToken();
        Assert.NotNull(token);
        Assert.True(token.Length > 10);
    }

    [Fact]
    public void GenerateRefreshToken_ProducesUniqueTokens()
    {
        var t1 = _svc.GenerateRefreshToken();
        var t2 = _svc.GenerateRefreshToken();
        Assert.NotEqual(t1, t2);
    }

    [Fact]
    public void HashToken_SameInput_SameOutput()
    {
        var h1 = _svc.HashToken("test-refresh-token");
        var h2 = _svc.HashToken("test-refresh-token");
        Assert.Equal(h1, h2);
    }

    [Fact]
    public void HashToken_DifferentInput_DifferentOutput()
    {
        var h1 = _svc.HashToken("token-a");
        var h2 = _svc.HashToken("token-b");
        Assert.NotEqual(h1, h2);
    }

    [Fact]
    public void HashToken_ReturnsHexString()
    {
        var hash = _svc.HashToken("any-token");
        Assert.Matches("^[0-9A-F]+$", hash);
    }
}
