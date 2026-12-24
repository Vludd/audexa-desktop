using System.Security.Cryptography;
using System.Text;
using Audexa.Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Audexa.Backend.Security;

public sealed class AppIdentityService(AppDbContext db)
{
    private const int Iterations = 310_000;
    public Task<bool> HasUsersAsync(CancellationToken ct = default) => db.AppUsers.AnyAsync(ct);

    public async Task<(AppUser User, string Token)> RegisterFirstAdminAsync(string username, string displayName, string password, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        if (await db.AppUsers.AnyAsync(ct)) throw new InvalidOperationException("Первоначальная регистрация уже завершена.");
        Validate(username, displayName, password);
        var user = new AppUser { Username = username.Trim(), DisplayName = displayName.Trim(), Role = AppRoles.Administrator };
        SetPassword(user, password);
        db.AppUsers.Add(user);
        await db.SaveChangesAsync(ct);
        var token = await CreateSessionAsync(user, "desktop-bootstrap", ct);
        await transaction.CommitAsync(ct);
        return (user, token);
    }

    public async Task<(AppUser User, string Token)> LoginAsync(string username, string password, string clientId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(username) || password is null || password.Length > 128)
            throw new UnauthorizedAccessException("Неверный логин или пароль.");
        var normalized = username.Trim().ToUpperInvariant();
        var user = await db.AppUsers.SingleOrDefaultAsync(x => x.Username.ToUpper() == normalized, ct);
        if (user is null || !user.IsActive || !VerifyPassword(user, password))
            throw new UnauthorizedAccessException("Неверный логин или пароль.");
        user.LastLoginAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return (user, await CreateSessionAsync(user, clientId, ct));
    }

    public async Task<AppUser> CreateUserAsync(string username, string displayName, string password, string role, CancellationToken ct)
    {
        Validate(username, displayName, password);
        if (!AppRoles.All.Contains(role)) throw new ArgumentException("Недопустимая роль.");
        if (await db.AppUsers.AnyAsync(x => x.Username.ToUpper() == username.Trim().ToUpper(), ct))
            throw new InvalidOperationException("Пользователь с таким логином уже существует.");
        var user = new AppUser { Username = username.Trim(), DisplayName = displayName.Trim(), Role = role };
        SetPassword(user, password);
        db.AppUsers.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    public async Task<List<AppUser>> ListUsersAsync(CancellationToken ct) =>
        await db.AppUsers.OrderBy(x => x.Username).ToListAsync(ct);

    public async Task UpdateUserAsync(Guid id, string displayName, string role, bool isActive, CancellationToken ct)
    {
        if (!AppRoles.All.Contains(role)) throw new ArgumentException("Недопустимая роль.");
        var user = await db.AppUsers.FindAsync([id], ct) ?? throw new KeyNotFoundException("Пользователь не найден.");
        if (user.Role == AppRoles.Administrator && (role != AppRoles.Administrator || !isActive) &&
            await db.AppUsers.CountAsync(x => x.Role == AppRoles.Administrator && x.IsActive, ct) <= 1)
            throw new InvalidOperationException("Нельзя отключить или понизить последнего активного администратора.");
        user.DisplayName = displayName.Trim();
        user.Role = role;
        user.IsActive = isActive;
        if (!isActive || role != AppRoles.Administrator)
            await RevokeUserSessionsAsync(id, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ChangePasswordAsync(Guid id, string password, CancellationToken ct)
    {
        if (password.Length < 12 || password.Length > 128) throw new ArgumentException("Пароль должен содержать от 12 до 128 символов.");
        var user = await db.AppUsers.FindAsync([id], ct) ?? throw new KeyNotFoundException("Пользователь не найден.");
        SetPassword(user, password);
        await RevokeUserSessionsAsync(id, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AppUser?> ValidateSessionAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var session = await db.AppUserSessions.Include(x => x.User)
            .SingleOrDefaultAsync(x => x.TokenHash == hash && x.ExpiresAtUtc > DateTime.UtcNow, ct);
        return session?.User is { IsActive: true } user ? user : null;
    }

    public async Task RevokeSessionAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var session = await db.AppUserSessions.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (session is not null) { db.AppUserSessions.Remove(session); await db.SaveChangesAsync(ct); }
    }

    private async Task<string> CreateSessionAsync(AppUser user, string clientId, CancellationToken ct)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        db.AppUserSessions.Add(new AppUserSession {
            UserId = user.Id, TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
            ClientId = clientId, ExpiresAtUtc = DateTime.UtcNow.AddHours(12)
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    private async Task RevokeUserSessionsAsync(Guid id, CancellationToken ct)
    {
        var sessions = await db.AppUserSessions.Where(x => x.UserId == id).ToListAsync(ct);
        db.AppUserSessions.RemoveRange(sessions);
    }

    private static void Validate(string username, string displayName, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length is < 3 or > 64 ||
            !username.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
            throw new ArgumentException("Логин: 3–64 символа, допустимы буквы, цифры, точка, дефис и подчёркивание.");
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 120)
            throw new ArgumentException("Укажите отображаемое имя (до 120 символов).");
        if (string.IsNullOrEmpty(password) || password.Length < 12 || password.Length > 128)
            throw new ArgumentException("Пароль должен содержать от 12 до 128 символов.");
    }

    private static void SetPassword(AppUser user, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        user.PasswordSalt = Convert.ToBase64String(salt);
        user.PasswordHash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32));
    }

    private static bool VerifyPassword(AppUser user, string password)
    {
        try {
            var expected = Convert.FromBase64String(user.PasswordHash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(user.PasswordSalt), Iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        } catch { return false; }
    }
}
