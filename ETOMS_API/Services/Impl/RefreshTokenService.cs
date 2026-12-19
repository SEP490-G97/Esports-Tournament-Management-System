using ETOMS_API.Models;
using ETOMS_API.Repositories;
using ETOMS_API.Services.Interface;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static ETOMS_API.DTOs.Auth.AuthDtos;

namespace ETOMS_API.Services.Impl
{
    public class RefreshTokenService(EtomsDbContext db, ITokenService tokens, IOptions<JwtOptions> options) : IRefreshTokenService {
        private readonly JwtOptions _o = options.Value;
        internal static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan RevokedBackdate = TimeSpan.FromMinutes(1);


        public async Task<ConsumeResult> ConsumeAsync(string rawToken, CancellationToken ct = default)
        {
            var hash = tokens.HashToken(rawToken);
            var rt = await db.AuthTokens.AsNoTracking()
                .FirstOrDefaultAsync(t => t.TokenHash == hash && t.TokenType == TokenTypes.Refresh, ct);

            // Token bị thu hồi (đăng xuất, đổi mật khẩu, bị khóa) thì ExpiresAt được đặt về lúc thu hồi → dừng ở đây.
            if (rt is null || rt.ExpiresAt <= DateTime.UtcNow)
                return ConsumeResult.Fail();

            var persistent = (rt.ExpiresAt - rt.CreatedAt) > TimeSpan.FromHours(_o.SessionRefreshHours) + TimeSpan.FromMinutes(1);
            var ok = new ConsumeResult(true, rt.AccountId, persistent);

            // Token đã đổi (xoay vòng) mà bị gửi lại:
            //  - Trong 60 giây (ReuseGrace): góp ý 19/12 "dùng được một lúc bị văng ra" — lượt làm mới trước bị bỏ dở (người dùng
            //    chuyển trang khi đang làm mới, mạng chập chờn; DB ở xa nên mỗi lượt ~1 giây): máy chủ đã đổi token nhưng trình
            //    duyệt không nhận được token mới, lần sau gửi lại token cũ. Trước đây từ chối nên người dùng bị đăng xuất;
            //    nay cấp token mới (khoảng ân hạn như các hệ thống đăng nhập lớn). Hai tab làm mới cùng lúc cũng vào đây.
            //  - Sau 60 giây: coi như token bị lộ → thu hồi mọi phiên của tài khoản (như cũ).
            if (rt.UsedAt is not null)
            {
                if (DateTime.UtcNow - rt.UsedAt.Value <= ReuseGrace) return ok;
                await RevokeAllAsync(rt.AccountId, ct);
                return ConsumeResult.Fail();
            }

            // Atomic: 2 request đến cùng lúc thì chỉ 1 request đánh dấu được; request kia vừa thua trong vài mili-giây,
            // vẫn nằm trong khoảng ân hạn nên cũng nhận token mới.
            await db.AuthTokens
                .Where(t => t.AuthTokenId == rt.AuthTokenId && t.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, DateTime.UtcNow), ct);
            return ok;
        }

        public async Task<(string Raw, DateTime ExpiresAt)> CreateAsync(int accountId, bool persistent, CancellationToken ct = default)
        {
            var raw = tokens.GenerateRefreshToken();
            var now = DateTime.UtcNow;
            var expires = now + (persistent
                ? TimeSpan.FromDays(_o.RefreshDays)
                : TimeSpan.FromHours(_o.SessionRefreshHours));

            db.AuthTokens.Add(new AuthToken
            {
                AccountId = accountId,
                TokenHash = tokens.HashToken(raw),
                TokenType = TokenTypes.Refresh,
                ExpiresAt = expires,
                CreatedAt = now,
            });
            await db.SaveChangesAsync(ct);
            return (raw, expires);
        }

        // Thu hồi = cho hết hạn ngay, để khác với "đã đổi" (chỉ có UsedAt) và không được hưởng khoảng ân hạn 60 giây của
        // ConsumeAsync. Đặt lùi 1 phút: cột DATETIME làm tròn tới giây (có thể tròn LÊN), đặt đúng "bây giờ" thì ngay sau
        // đó token vẫn có thể chưa hết hạn.
        public async Task RevokeAsync(string rawToken, CancellationToken ct = default)
        {
            var hash = tokens.HashToken(rawToken);
            var now = DateTime.UtcNow;
            await db.AuthTokens
                .Where(t => t.TokenHash == hash && t.TokenType == TokenTypes.Refresh && t.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, t => t.UsedAt ?? now).SetProperty(t => t.ExpiresAt, now - RevokedBackdate), ct);
        }

        public async Task RevokeAllAsync(int accountId, CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            await db.AuthTokens
                .Where(t => t.AccountId == accountId && t.TokenType == TokenTypes.Refresh && t.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, t => t.UsedAt ?? now).SetProperty(t => t.ExpiresAt, now - RevokedBackdate), ct);
        }
    }
}
