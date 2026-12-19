using ETOMS_API.Models;
using ETOMS_API.Repositories;
using ETOMS_API.Repositories.Impl;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ETOMS_API.Tests.Services;

// Database ảo trong bộ nhớ cho unit test của service: mỗi test một database riêng, không cần MySQL.
// Mặc định dùng EF InMemory. Service có giao dịch / câu UPDATE trực tiếp (vd so khớp báo cáo) thì dùng sqlite: true —
// SQLite chạy trong bộ nhớ, có khóa ngoại và NOT NULL như database thật.
// Chỉ thêm đúng những dòng mà test cần (tài khoản, tựa game, đội, giải, trận, đơn đăng ký).
public sealed class InMemoryDb : IDisposable
{
    public EtomsDbContext Db { get; }
    public UnitOfWork Uow { get; }
    private readonly SqliteConnection? _conn;
    private int _nextId = 100;

    public InMemoryDb(bool sqlite = false)
    {
        var builder = new DbContextOptionsBuilder<EtomsDbContext>();
        if (sqlite)
        {
            _conn = new SqliteConnection("DataSource=:memory:");
            _conn.Open();
            builder.UseSqlite(_conn);
        }
        else
        {
            builder.UseInMemoryDatabase("ut-" + Guid.NewGuid(), b => b.EnableNullChecks(false))
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
        }
        Db = new EtomsDbContext(builder.Options);
        if (sqlite) Db.Database.EnsureCreated();
        Uow = new UnitOfWork(Db);
    }

    // Đọc lại từ database (bỏ bộ nhớ đệm của DbContext) để kiểm điều service đã lưu thật.
    public void Forget() => Db.ChangeTracker.Clear();

    // Ảnh chụp toàn bộ dữ liệu đang có (mọi bảng, mọi cột). Test trường hợp lỗi so ảnh trước và sau lời gọi
    // để chứng minh service không lưu gì khi từ chối.
    public string Snapshot()
    {
        Forget();
        var sb = new System.Text.StringBuilder();
        var dump = typeof(InMemoryDb).GetMethod(nameof(DumpTable), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var et in Db.Model.GetEntityTypes().Where(e => e.FindPrimaryKey() != null && e.GetViewName() == null).OrderBy(e => e.Name))
            dump.MakeGenericMethod(et.ClrType).Invoke(this, [et, sb]);
        return sb.ToString();
    }

    private void DumpTable<T>(Microsoft.EntityFrameworkCore.Metadata.IEntityType et, System.Text.StringBuilder sb) where T : class
    {
        var props = et.GetProperties().Where(p => p.PropertyInfo != null).ToList();
        foreach (var row in Db.Set<T>().AsNoTracking().ToList())
            sb.Append(et.ClrType.Name).Append(": ").AppendJoin(" | ", props.Select(p => p.Name + "=" + p.PropertyInfo!.GetValue(row))).AppendLine();
    }

    public Account Player(string name, string role = "PLAYER", string status = "ACTIVE")
    {
        var a = new Account
        {
            AccountId = _nextId++, Email = $"{_nextId}@test.etoms.vn", FullName = name, Role = role, Status = status,
            OrganizerRequestStatus = "NONE", NotifyInApp = true, NotifyEmail = false, EmailVerifiedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow
        };
        Db.Accounts.Add(a); Db.SaveChanges();
        return a;
    }

    public Game Game(int maxStarters = 3, int maxSubs = 1, string status = "ACTIVE")
    {
        var g = new Game
        {
            GameId = _nextId++, Title = "FC Online " + _nextId, ShortCode = "FCO" + _nextId, Status = status,
            MinStarters = 1, MaxStarters = maxStarters, MaxSubstitutes = maxSubs, DefaultFormat = "SINGLE_ELIMINATION",
            AllowedEvidenceTypes = "IMAGE", MaxEvidenceFileSizeMb = 10
        };
        Db.Games.Add(g); Db.SaveChanges();
        return g;
    }

    // Đội có đội trưởng (STARTER) và các thành viên chính thức / dự bị đã ACTIVE.
    public Team Team(Game game, Account captain, Account[]? starters = null, Account[]? subs = null, string status = "ACTIVE")
    {
        var t = new Team
        {
            TeamId = _nextId++, GameId = game.GameId, CaptainAccountId = captain.AccountId,
            Name = "Đội " + _nextId, Tag = "T" + _nextId, Status = status, CreatedAt = DateTime.UtcNow
        };
        Db.Teams.Add(t);
        Member(t, captain, "STARTER");
        foreach (var a in starters ?? []) Member(t, a, "STARTER");
        foreach (var a in subs ?? []) Member(t, a, "SUBSTITUTE");
        Db.SaveChanges();
        return t;
    }

    public TeamMember Member(Team team, Account who, string slot, string status = "ACTIVE", string direction = "JOIN_BY_CODE")
    {
        var m = new TeamMember
        {
            TeamMemberId = _nextId++, TeamId = team.TeamId, GameId = team.GameId, AccountId = who.AccountId,
            Slot = slot, Direction = direction, Status = status,
            JoinedAt = status == "ACTIVE" ? DateTime.UtcNow : null, CreatedAt = DateTime.UtcNow
        };
        Db.TeamMembers.Add(m); Db.SaveChanges();
        return m;
    }

    public Tournament Tournament(int gameId, int organizerAccountId, string status = "ONGOING", string format = "SINGLE_ELIMINATION")
    {
        var tour = new Tournament
        {
            TournamentId = _nextId++, GameId = gameId, OrganizerAccountId = organizerAccountId, Name = "Giải " + _nextId,
            Format = format, MaxTeams = 8, StarterCount = 3, MaxSubstitutes = 1, Status = status,
            RegOpenAt = DateTime.UtcNow.AddDays(-10), RegCloseAt = DateTime.UtcNow.AddDays(-5), StartAt = DateTime.UtcNow.AddDays(-1),
            CreatedAt = DateTime.UtcNow,
            // Giải đang/đã diễn ra thì nhánh đã khóa (góp ý 19/12: trận chỉ chơi được khi nhánh đã khóa).
            BracketLockedAt = status is "ONGOING" or "COMPLETED" ? DateTime.UtcNow.AddDays(-2) : null
        };
        Db.Tournaments.Add(tour); Db.SaveChanges();
        return tour;
    }

    public BracketNode Node(Tournament tour, int round = 1, int position = 1, BracketNode? parent = null)
    {
        var n = new BracketNode
        {
            BracketNodeId = _nextId++, TournamentId = tour.TournamentId, StageNo = 1, StageType = "KNOCKOUT", NodeType = "MATCH_SLOT",
            RoundNo = round, PositionInRound = position, ParentNodeId = parent?.BracketNodeId, IsBye = false,
            SeedingMethod = "MANUAL", Status = "LOCKED"
        };
        Db.BracketNodes.Add(n); Db.SaveChanges();
        return n;
    }

    public Match Match(Tournament tour, BracketNode node, Team? a, Team? b, string status = "READY", int bestOf = 3,
        DateTime? scheduledAt = null, DateTime? reportDeadlineAt = null, int? refereeAccountId = null)
    {
        var m = new Match
        {
            MatchId = _nextId++, TournamentId = tour.TournamentId, BracketNodeId = node.BracketNodeId, TeamAid = a?.TeamId, TeamBid = b?.TeamId,
            BestOf = bestOf, CheckInMode = "SELF", Status = status, ScheduledAt = scheduledAt ?? DateTime.UtcNow.AddHours(-1),
            ReportDeadlineAt = reportDeadlineAt, RefereeAccountId = refereeAccountId
        };
        Db.Matches.Add(m); Db.SaveChanges();
        return m;
    }

    // Đội có đơn đăng ký ở một giải với trạng thái cho trước (dùng để khóa đội hình / chặn giải tán).
    public void RegisterIn(Team team, string tournamentStatus, string registrationStatus = "APPROVED", bool bracketLocked = false)
    {
        var tour = Tournament(team.GameId, team.CaptainAccountId, tournamentStatus);
        tour.BracketLockedAt = bracketLocked ? DateTime.UtcNow.AddDays(-2) : null;
        Db.Registrations.Add(new Registration
        {
            RegistrationId = _nextId++, TournamentId = tour.TournamentId, TeamId = team.TeamId,
            SubmittedByAccountId = team.CaptainAccountId, Status = registrationStatus
        });
        Db.SaveChanges();
    }

    public void Dispose() { Db.Dispose(); _conn?.Dispose(); }
}
