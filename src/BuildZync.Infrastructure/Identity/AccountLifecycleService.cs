using System.Security.Cryptography;
using System.Text;
using BuildZync.Application.Identity.Onboarding;
using BuildZync.Domain.Modules.Identity;
using BuildZync.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BuildZync.Infrastructure.Identity;

public enum AccountLifecycleFailure
{
    None,
    InvalidInput,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    TooManyAttempts
}

public sealed record AccountLifecycleResult(
    bool Success,
    AccountLifecycleFailure Failure = AccountLifecycleFailure.None,
    string? ErrorMessage = null,
    string? TargetEmail = null,
    DateTimeOffset? ExpiresAt = null,
    User? UpdatedUser = null)
{
    public static AccountLifecycleResult Ok(
        string? targetEmail = null,
        DateTimeOffset? expiresAt = null,
        User? updatedUser = null) =>
        new(true, AccountLifecycleFailure.None, null, targetEmail, expiresAt, updatedUser);

    public static AccountLifecycleResult Fail(AccountLifecycleFailure failure, string errorMessage) =>
        new(false, failure, errorMessage);
}

public sealed record AccountPurgeResult(int DeletedCount, int SkippedActiveProjectCount, int SkippedAdminCount);

/// <summary>
/// Manages authenticated user self-service account security and lifecycle operations:
/// OTP-verified Gmail changes, password updates, safe account deletion (anonymize + revoke),
/// and 180-day inactive account cleanup.
/// </summary>
public sealed class AccountLifecycleService(
    BuildZyncDbContext dbContext,
    IContractorPasswordHasher passwordHasher,
    IEmailDeliverabilityValidator emailValidator,
    IOtpNotificationSink otpSink,
    ILogger<AccountLifecycleService> logger)
{
    public const string EmailChangeOtpPurpose = "EmailChangeOtp";
    public const int DefaultInactiveDeleteDays = 180;
    private const int OtpExpiryMinutes = 10;
    private const int MaxOtpAttempts = 5;

    private static readonly HashSet<string> ActiveProjectStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACTIVE",
        "INPROGRESS",
        "IN_PROGRESS",
        "EXECUTION",
        "AWARDED",
        "HANDOVER",
        "ONGOING"
    };

    public async Task<AccountLifecycleResult> RequestEmailChangeAsync(
        string userId,
        string newEmail,
        string? currentPassword,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);

        if (user is null || !string.Equals(user.AccountState, AccountStates.Active, StringComparison.Ordinal))
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.Unauthorized, "Canonical account could not be resolved.");
        }

        if (!string.IsNullOrWhiteSpace(user.PasswordHash))
        {
            if (string.IsNullOrEmpty(currentPassword) || !passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
            {
                return AccountLifecycleResult.Fail(AccountLifecycleFailure.InvalidInput, "Current password is incorrect.");
            }
        }

        var normalizedNewEmail = (newEmail ?? string.Empty).Trim().ToLowerInvariant();
        var syntaxCheck = DnsAndApiEmailDeliverabilityValidator.ValidateStrictGmailSyntax(normalizedNewEmail);
        if (!syntaxCheck.IsDeliverable)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.InvalidInput,
                syntaxCheck.ErrorMessage ?? "Only @gmail.com email addresses are allowed.");
        }

        var deliverability = await emailValidator.ValidateAsync(normalizedNewEmail, cancellationToken).ConfigureAwait(false);
        if (!deliverability.IsDeliverable)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.InvalidInput,
                deliverability.ErrorMessage ?? "Please enter a valid deliverable @gmail.com address.");
        }

        if (string.Equals(user.Email.Trim(), normalizedNewEmail, StringComparison.OrdinalIgnoreCase))
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.InvalidInput,
                "New Gmail address must be different from your current email.");
        }

        var emailInUse = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id != user.Id && u.Email.ToLower() == normalizedNewEmail, cancellationToken)
            .ConfigureAwait(false);
        if (emailInUse)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.Conflict,
                "This Gmail address is already registered to another account.");
        }

        var priorChallenges = await dbContext.Set<AuthChallenge>()
            .Where(c => c.UserId == user.Id && c.Purpose == EmailChangeOtpPurpose && c.ConsumedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var prior in priorChallenges)
        {
            prior.ConsumedAt = now;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var expiresAt = now.AddMinutes(OtpExpiryMinutes);
        dbContext.Set<AuthChallenge>().Add(new AuthChallenge
        {
            Id = $"chg_{Guid.NewGuid():N}",
            UserId = user.Id,
            Purpose = EmailChangeOtpPurpose,
            SecretHash = HashEmailChangeOtp(normalizedNewEmail, code),
            AttemptCount = 0,
            ExpiresAt = expiresAt,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await otpSink.DeliverRegistrationOtpAsync(
            normalizedNewEmail,
            user.FullName,
            code,
            expiresAt,
            cancellationToken).ConfigureAwait(false);

        return AccountLifecycleResult.Ok(targetEmail: normalizedNewEmail, expiresAt: expiresAt);
    }

    public async Task<AccountLifecycleResult> ConfirmEmailChangeAsync(
        string userId,
        string newEmail,
        string code,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);

        if (user is null || !string.Equals(user.AccountState, AccountStates.Active, StringComparison.Ordinal))
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.Unauthorized, "Canonical account could not be resolved.");
        }

        var normalizedNewEmail = (newEmail ?? string.Empty).Trim().ToLowerInvariant();
        var trimmedCode = (code ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedNewEmail) || trimmedCode.Length != 6)
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.InvalidInput, "Enter the 6-digit verification code sent to your new Gmail.");
        }

        var pending = await dbContext.Set<AuthChallenge>()
            .Where(c => c.UserId == user.Id && c.Purpose == EmailChangeOtpPurpose && c.ConsumedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var challenge = pending.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
        if (challenge is null || challenge.ExpiresAt < now)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.InvalidInput,
                "Verification code has expired or is missing. Request a new code.");
        }

        if (challenge.AttemptCount >= MaxOtpAttempts)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.TooManyAttempts,
                "Too many invalid verification attempts. Request a new code.");
        }

        if (!VerifyEmailChangeOtp(normalizedNewEmail, trimmedCode, challenge.SecretHash))
        {
            challenge.AttemptCount++;
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.InvalidInput, "Invalid verification code.");
        }

        var emailInUse = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id != user.Id && u.Email.ToLower() == normalizedNewEmail, cancellationToken)
            .ConfigureAwait(false);
        if (emailInUse)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.Conflict,
                "This Gmail address is already registered to another account.");
        }

        challenge.ConsumedAt = now;
        user.Email = normalizedNewEmail;

        // Remove stale external identity links that no longer match the updated Gmail address.
        var mismatchedLinks = await dbContext.Set<UserExternalIdentity>()
            .Where(x => x.UserId == user.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var link in mismatchedLinks)
        {
            if (!string.Equals(link.EmailAtLink?.Trim(), normalizedNewEmail, StringComparison.OrdinalIgnoreCase))
            {
                dbContext.Set<UserExternalIdentity>().Remove(link);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Updated account email for user {UserId}.", user.Id);
        return AccountLifecycleResult.Ok(targetEmail: normalizedNewEmail, updatedUser: user);
    }

    public async Task<AccountLifecycleResult> ChangePasswordAsync(
        string userId,
        string? currentPassword,
        string newPassword,
        string? currentSessionFamilyId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);

        if (user is null || !string.Equals(user.AccountState, AccountStates.Active, StringComparison.Ordinal))
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.Unauthorized, "Canonical account could not be resolved.");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8 || newPassword.Length > 128)
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.InvalidInput,
                "New password must be between 8 and 128 characters.");
        }

        if (!string.IsNullOrWhiteSpace(user.PasswordHash))
        {
            if (string.IsNullOrEmpty(currentPassword) || !passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
            {
                return AccountLifecycleResult.Fail(AccountLifecycleFailure.InvalidInput, "Current password is incorrect.");
            }

            if (passwordHasher.VerifyPassword(newPassword, user.PasswordHash))
            {
                return AccountLifecycleResult.Fail(
                    AccountLifecycleFailure.InvalidInput,
                    "New password must be different from your current password.");
            }
        }

        user.PasswordHash = passwordHasher.HashPassword(newPassword);
        user.MustChangePassword = false;

        // Revoke other active sessions so old devices must sign in again while preserving the active session.
        var otherSessions = await dbContext.Set<AuthSession>()
            .Where(s => s.UserId == user.Id && s.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var session in otherSessions)
        {
            if (string.IsNullOrWhiteSpace(currentSessionFamilyId)
                || !string.Equals(session.FamilyId, currentSessionFamilyId, StringComparison.Ordinal))
            {
                session.RevokedAt = now;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Changed password for user {UserId}.", user.Id);
        return AccountLifecycleResult.Ok();
    }

    public async Task<AccountLifecycleResult> DeleteAccountAsync(
        string userId,
        string? currentPassword,
        string? confirmationText,
        bool isSystemAutoDelete,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);

        if (user is null)
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.NotFound, "Account not found.");
        }

        if (string.Equals(user.AccountState, AccountStates.Deactivated, StringComparison.Ordinal))
        {
            return AccountLifecycleResult.Fail(AccountLifecycleFailure.InvalidInput, "Account is already deleted.");
        }

        if (string.Equals(user.AccountCategory, AccountCategories.PlatformAdmin, StringComparison.Ordinal))
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.Forbidden,
                "Platform administrator accounts cannot be deleted through self-service.");
        }

        if (!isSystemAutoDelete)
        {
            if (!string.IsNullOrWhiteSpace(user.PasswordHash))
            {
                if (string.IsNullOrEmpty(currentPassword) || !passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
                {
                    return AccountLifecycleResult.Fail(
                        AccountLifecycleFailure.InvalidInput,
                        "Enter your current password to confirm permanent account deletion.");
                }
            }
            else if (!string.Equals(confirmationText?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                return AccountLifecycleResult.Fail(
                    AccountLifecycleFailure.InvalidInput,
                    "Type DELETE to confirm permanent account deletion.");
            }
        }

        if (await HasBlockingActiveProjectAsync(user, cancellationToken).ConfigureAwait(false))
        {
            return AccountLifecycleResult.Fail(
                AccountLifecycleFailure.Conflict,
                "You have an active project in progress. Complete or hand over the project before deleting your account.");
        }

        // Safe Anonymize + Deactivate: frees the original Gmail for re-registration, revokes all sessions/links,
        // and preserves referential integrity on historical projects/agreements/claims.
        user.AccountState = AccountStates.Deactivated;
        user.PasswordHash = null;
        user.Email = $"deleted_{user.Id}@deleted.buildzync.local";
        user.FullName = "Deleted User";
        user.Phone = string.Empty;
        user.Address = null;
        user.NicNumber = null;
        user.AvatarUrl = null;
        user.MfaEnabled = false;
        user.TokenVersion++;

        var sessions = await dbContext.Set<AuthSession>()
            .Where(s => s.UserId == user.Id && s.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var session in sessions)
        {
            session.RevokedAt = now;
        }

        var externalLinks = await dbContext.Set<UserExternalIdentity>()
            .Where(x => x.UserId == user.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (externalLinks.Count > 0)
        {
            dbContext.Set<UserExternalIdentity>().RemoveRange(externalLinks);
        }

        var unconsumedChallenges = await dbContext.Set<AuthChallenge>()
            .Where(c => c.UserId == user.Id && c.ConsumedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var challenge in unconsumedChallenges)
        {
            challenge.ConsumedAt = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "Deactivated and anonymized account {UserId} (AutoInactivePurge={Auto}).",
            user.Id,
            isSystemAutoDelete);

        return AccountLifecycleResult.Ok();
    }

    public async Task<AccountPurgeResult> PurgeInactiveAccountsAsync(
        int inactiveDays,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var safeDays = Math.Max(1, inactiveDays);
        var cutoff = now.AddDays(-safeDays);

        var candidates = await dbContext.Users
            .Where(u => u.AccountState != AccountStates.Deactivated)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var deleted = 0;
        var skippedActive = 0;
        var skippedAdmin = 0;

        foreach (var user in candidates)
        {
            if (string.Equals(user.AccountCategory, AccountCategories.PlatformAdmin, StringComparison.Ordinal))
            {
                skippedAdmin++;
                continue;
            }

            var lastLoginOrReg = user.LastLoginAt ?? user.RegisteredAt;
            if (lastLoginOrReg > cutoff)
            {
                continue;
            }

            var userSessions = await dbContext.Set<AuthSession>()
                .AsNoTracking()
                .Where(s => s.UserId == user.Id)
                .Select(s => s.LastUsedAt ?? s.CreatedAt)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var latestSessionActivity = userSessions.Count > 0 ? userSessions.Max() : (DateTimeOffset?)null;
            var effectiveLastActive = latestSessionActivity.HasValue && latestSessionActivity.Value > lastLoginOrReg
                ? latestSessionActivity.Value
                : lastLoginOrReg;

            if (effectiveLastActive > cutoff)
            {
                continue;
            }

            var res = await DeleteAccountAsync(
                user.Id,
                currentPassword: null,
                confirmationText: null,
                isSystemAutoDelete: true,
                now,
                cancellationToken).ConfigureAwait(false);

            if (res.Success)
            {
                deleted++;
            }
            else if (res.Failure == AccountLifecycleFailure.Conflict)
            {
                skippedActive++;
            }
        }

        return new AccountPurgeResult(deleted, skippedActive, skippedAdmin);
    }

    private async Task<bool> HasBlockingActiveProjectAsync(User user, CancellationToken cancellationToken)
    {
        var ownedProjects = await dbContext.Projects
            .AsNoTracking()
            .Where(p => p.OwnerUserId == user.Id)
            .Select(p => p.Status)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (ownedProjects.Any(s => ActiveProjectStatuses.Contains(s ?? string.Empty)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(user.OrganisationId)
            && string.Equals(user.AccountCategory, AccountCategories.ContractorPm, StringComparison.Ordinal))
        {
            var orgProjects = await dbContext.Projects
                .AsNoTracking()
                .Where(p => p.AwardedContractorOrgId == user.OrganisationId)
                .Select(p => p.Status)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (orgProjects.Any(s => ActiveProjectStatuses.Contains(s ?? string.Empty)))
            {
                var hasAnotherActivePm = await dbContext.Users
                    .AsNoTracking()
                    .AnyAsync(
                        u => u.Id != user.Id
                             && u.OrganisationId == user.OrganisationId
                             && u.AccountCategory == AccountCategories.ContractorPm
                             && u.AccountState == AccountStates.Active,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!hasAnotherActivePm)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string HashEmailChangeOtp(string normalizedEmail, string code)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{normalizedEmail}|{code}"));
        return Convert.ToHexString(bytes);
    }

    private static bool VerifyEmailChangeOtp(string normalizedEmail, string code, string storedHash)
    {
        var expectedHex = HashEmailChangeOtp(normalizedEmail, code);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedHex);
        var actualBytes = Encoding.UTF8.GetBytes(storedHash ?? string.Empty);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
