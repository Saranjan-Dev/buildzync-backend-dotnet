using BuildZync.Application.Identity.Onboarding;
using BuildZync.Domain.Modules.Identity;
using BuildZync.Domain.Modules.Projects;
using BuildZync.Infrastructure.Identity;
using BuildZync.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuildZync.IntegrationTests;

[Trait("Stakeholder", "Owner")]
[Trait("Stakeholder", "Contractor")]
[Trait("Stakeholder", "Shared")]
public sealed class AccountLifecycleTests
{
    private sealed class CapturingOtpSink : IOtpNotificationSink
    {
        public string? LastEmail { get; private set; }
        public string? LastCode { get; private set; }
        public int Count { get; private set; }

        public Task DeliverRegistrationOtpAsync(
            string email,
            string fullName,
            string code,
            DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
        {
            Count++;
            LastEmail = email;
            LastCode = code;
            return Task.CompletedTask;
        }
    }

    private sealed class DevTestEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "BuildZync.Api";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static (BuildZyncDbContext Db, AccountLifecycleService Service, CapturingOtpSink OtpSink, Pbkdf2ContractorPasswordHasher Hasher) CreateHarness(
        string? name = null)
    {
        var dbName = name ?? $"bz_lifecycle_{Guid.NewGuid():N}";
        var db = new BuildZyncDbContext(
            new DbContextOptionsBuilder<BuildZyncDbContext>().UseInMemoryDatabase(dbName).Options);
        var hasher = new Pbkdf2ContractorPasswordHasher();
        var otpSink = new CapturingOtpSink();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BuildZync:Email:StrictDeliverabilityCheck"] = "false"
            })
            .Build();
        var emailValidator = new DnsAndApiEmailDeliverabilityValidator(
            cfg,
            new DevTestEnv(),
            NullLogger<DnsAndApiEmailDeliverabilityValidator>.Instance);
        var service = new AccountLifecycleService(
            db,
            hasher,
            emailValidator,
            otpSink,
            NullLogger<AccountLifecycleService>.Instance);

        return (db, service, otpSink, hasher);
    }

    [Fact]
    public async Task ChangeGmail_ValidatesStrictGmailAndOtp_AndUpdatesEmail()
    {
        var (db, service, otpSink, hasher) = CreateHarness();
        await using var _ = db;
        var now = DateTimeOffset.UtcNow;

        var user = new User
        {
            Id = "usr_email_chg_1",
            FullName = "Nimal Perera",
            Email = "nimal.old@gmail.com",
            Phone = "+94771234567",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-10)
        };
        var otherUser = new User
        {
            Id = "usr_email_chg_2",
            FullName = "Kamal Silva",
            Email = "kamal.taken@gmail.com",
            Phone = "+94771234568",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-10)
        };
        db.Users.AddRange(user, otherUser);
        db.Set<UserExternalIdentity>().Add(new UserExternalIdentity
        {
            Id = "ext_1",
            UserId = user.Id,
            ProviderCode = "Google",
            Issuer = "https://accounts.google.com",
            Subject = "sub_123",
            EmailAtLink = "nimal.old@gmail.com",
            LinkMethod = "SignIn",
            LinkStatus = "Active",
            LinkedAt = now.AddDays(-5)
        });
        await db.SaveChangesAsync();

        var wrongPw = await service.RequestEmailChangeAsync(user.Id, "nimal.new@gmail.com", "WrongPass!", now);
        Assert.False(wrongPw.Success);
        Assert.Contains("Current password is incorrect", wrongPw.ErrorMessage);

        var typoDomain = await service.RequestEmailChangeAsync(user.Id, "nimal.new@gmil.com", "Pass@1234", now);
        Assert.False(typoDomain.Success);
        Assert.Contains("gmail.com", typoDomain.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var nonGmail = await service.RequestEmailChangeAsync(user.Id, "nimal@lankabuild.lk", "Pass@1234", now);
        Assert.False(nonGmail.Success);
        Assert.Contains("@gmail.com", nonGmail.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var duplicate = await service.RequestEmailChangeAsync(user.Id, "kamal.taken@gmail.com", "Pass@1234", now);
        Assert.False(duplicate.Success);
        Assert.Equal(AccountLifecycleFailure.Conflict, duplicate.Failure);

        var reqOk = await service.RequestEmailChangeAsync(user.Id, "nimal.updated@gmail.com", "Pass@1234", now);
        Assert.True(reqOk.Success);
        Assert.Equal("nimal.updated@gmail.com", otpSink.LastEmail);
        Assert.Equal(6, otpSink.LastCode?.Length);

        var badOtp = await service.ConfirmEmailChangeAsync(user.Id, "nimal.updated@gmail.com", "000000", now);
        Assert.False(badOtp.Success);

        var confirmOk = await service.ConfirmEmailChangeAsync(user.Id, "nimal.updated@gmail.com", otpSink.LastCode!, now);
        Assert.True(confirmOk.Success);

        var reloaded = await db.Users.SingleAsync(u => u.Id == user.Id);
        Assert.Equal("nimal.updated@gmail.com", reloaded.Email);
        Assert.Empty(await db.Set<UserExternalIdentity>().Where(x => x.UserId == user.Id).ToListAsync());
    }

    [Fact]
    public async Task ChangePassword_VerifiesCurrentAndRevokesOtherSessionsOnly()
    {
        var (db, service, _, hasher) = CreateHarness();
        await using var _ = db;
        var now = DateTimeOffset.UtcNow;

        var user = new User
        {
            Id = "usr_pw_chg_1",
            FullName = "Kasun Fernando",
            Email = "kasun.fernando@gmail.com",
            Phone = "+94772223344",
            PasswordHash = hasher.HashPassword("OldPass@123"),
            AccountCategory = AccountCategories.ContractorPm,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-15)
        };
        db.Users.Add(user);
        db.Set<AuthSession>().AddRange(
            new AuthSession
            {
                Id = "sess_current",
                UserId = user.Id,
                RefreshTokenHash = "h1",
                FamilyId = "fam_current",
                CreatedAt = now.AddHours(-1),
                ExpiresAt = now.AddDays(7),
                FamilyExpiresAt = now.AddDays(30)
            },
            new AuthSession
            {
                Id = "sess_other",
                UserId = user.Id,
                RefreshTokenHash = "h2",
                FamilyId = "fam_other",
                CreatedAt = now.AddDays(-2),
                ExpiresAt = now.AddDays(7),
                FamilyExpiresAt = now.AddDays(30)
            });
        await db.SaveChangesAsync();

        var wrongCurrent = await service.ChangePasswordAsync(user.Id, "Wrong@123", "NewPass@999", "fam_current", now);
        Assert.False(wrongCurrent.Success);

        var samePw = await service.ChangePasswordAsync(user.Id, "OldPass@123", "OldPass@123", "fam_current", now);
        Assert.False(samePw.Success);

        var ok = await service.ChangePasswordAsync(user.Id, "OldPass@123", "NewPass@999", "fam_current", now);
        Assert.True(ok.Success);

        var updated = await db.Users.SingleAsync(u => u.Id == user.Id);
        Assert.True(hasher.VerifyPassword("NewPass@999", updated.PasswordHash!));
        Assert.Null((await db.Set<AuthSession>().SingleAsync(s => s.Id == "sess_current")).RevokedAt);
        Assert.NotNull((await db.Set<AuthSession>().SingleAsync(s => s.Id == "sess_other")).RevokedAt);
    }

    [Fact]
    public async Task DeleteAccount_BlocksWithActiveProject_AndAnonymizesWhenSafe()
    {
        var (db, service, _, hasher) = CreateHarness();
        await using var _ = db;
        var now = DateTimeOffset.UtcNow;

        var ownerWithActive = new User
        {
            Id = "usr_del_active",
            FullName = "Owner Busy",
            Email = "owner.busy@gmail.com",
            Phone = "+94771112233",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-30)
        };
        var ownerCompletedOnly = new User
        {
            Id = "usr_del_safe",
            FullName = "Owner Free",
            Email = "owner.free@gmail.com",
            Phone = "+94774445566",
            Address = "Colombo",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-30)
        };
        var admin = new User
        {
            Id = "usr_admin",
            FullName = "Admin User",
            Email = "admin@buildzync.lk",
            Phone = "+94770000001",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.PlatformAdmin,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-90)
        };
        db.Users.AddRange(ownerWithActive, ownerCompletedOnly, admin);
        db.Projects.AddRange(
            new Project
            {
                Id = "proj_active_1",
                OwnerUserId = ownerWithActive.Id,
                Title = "Villa Build",
                ProjectCode = "PRJ-001",
                ProjectType = "Residential",
                Location = "Kandy",
                District = "Kandy",
                Status = "InProgress",
                CreatedAt = now.AddDays(-20),
                UpdatedAt = now
            },
            new Project
            {
                Id = "proj_done_1",
                OwnerUserId = ownerCompletedOnly.Id,
                Title = "Old Build",
                ProjectCode = "PRJ-002",
                ProjectType = "Residential",
                Location = "Galle",
                District = "Galle",
                Status = "COMPLETED",
                CreatedAt = now.AddDays(-200),
                UpdatedAt = now.AddDays(-10)
            });
        db.Set<AuthSession>().Add(new AuthSession
        {
            Id = "sess_del_safe",
            UserId = ownerCompletedOnly.Id,
            RefreshTokenHash = "h_del",
            FamilyId = "fam_del",
            CreatedAt = now.AddDays(-1),
            ExpiresAt = now.AddDays(7),
            FamilyExpiresAt = now.AddDays(30)
        });
        await db.SaveChangesAsync();

        var blocked = await service.DeleteAccountAsync(ownerWithActive.Id, "Pass@1234", null, false, now);
        Assert.False(blocked.Success);
        Assert.Equal(AccountLifecycleFailure.Conflict, blocked.Failure);

        var adminBlocked = await service.DeleteAccountAsync(admin.Id, "Pass@1234", null, false, now);
        Assert.False(adminBlocked.Success);
        Assert.Equal(AccountLifecycleFailure.Forbidden, adminBlocked.Failure);

        var wrongPw = await service.DeleteAccountAsync(ownerCompletedOnly.Id, "WrongPass", null, false, now);
        Assert.False(wrongPw.Success);

        var deletedOk = await service.DeleteAccountAsync(ownerCompletedOnly.Id, "Pass@1234", null, false, now);
        Assert.True(deletedOk.Success);

        var anonymized = await db.Users.SingleAsync(u => u.Id == ownerCompletedOnly.Id);
        Assert.Equal(AccountStates.Deactivated, anonymized.AccountState);
        Assert.Null(anonymized.PasswordHash);
        Assert.Equal("Deleted User", anonymized.FullName);
        Assert.StartsWith("deleted_", anonymized.Email);
        Assert.NotNull((await db.Set<AuthSession>().SingleAsync(s => s.Id == "sess_del_safe")).RevokedAt);
    }

    [Fact]
    public async Task PurgeInactiveAccounts_DeletesOnly180DayInactiveNonAdminWithoutActiveProjects()
    {
        var (db, service, _, hasher) = CreateHarness();
        await using var _ = db;
        var now = DateTimeOffset.UtcNow;

        var staleUser = new User
        {
            Id = "usr_stale_185d",
            FullName = "Inactive User",
            Email = "stale.user@gmail.com",
            Phone = "+94771110000",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-250),
            LastLoginAt = now.AddDays(-185)
        };
        var activeViaSession = new User
        {
            Id = "usr_recent_session",
            FullName = "Session Active",
            Email = "recent.sess@gmail.com",
            Phone = "+94771110001",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.ProjectOwner,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-250),
            LastLoginAt = now.AddDays(-190)
        };
        var staleAdmin = new User
        {
            Id = "usr_stale_admin",
            FullName = "Stale Admin",
            Email = "admin.stale@buildzync.lk",
            Phone = "+94771110002",
            PasswordHash = hasher.HashPassword("Pass@1234"),
            AccountCategory = AccountCategories.PlatformAdmin,
            AccountState = AccountStates.Active,
            RegisteredAt = now.AddDays(-300),
            LastLoginAt = now.AddDays(-200)
        };
        db.Users.AddRange(staleUser, activeViaSession, staleAdmin);
        db.Set<AuthSession>().Add(new AuthSession
        {
            Id = "sess_recent_token",
            UserId = activeViaSession.Id,
            RefreshTokenHash = "h_rec",
            FamilyId = "fam_rec",
            CreatedAt = now.AddDays(-20),
            LastUsedAt = now.AddDays(-5),
            ExpiresAt = now.AddDays(10),
            FamilyExpiresAt = now.AddDays(30)
        });
        await db.SaveChangesAsync();

        var purge = await service.PurgeInactiveAccountsAsync(180, now);
        Assert.Equal(1, purge.DeletedCount);
        Assert.Equal(1, purge.SkippedAdminCount);

        Assert.Equal(AccountStates.Deactivated, (await db.Users.SingleAsync(u => u.Id == staleUser.Id)).AccountState);
        Assert.Equal(AccountStates.Active, (await db.Users.SingleAsync(u => u.Id == activeViaSession.Id)).AccountState);
        Assert.Equal(AccountStates.Active, (await db.Users.SingleAsync(u => u.Id == staleAdmin.Id)).AccountState);
    }
}
