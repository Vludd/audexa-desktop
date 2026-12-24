using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Audexa.Backend.Security;

public sealed class AppSecurityService
{
    private const int Pbkdf2Iterations = 310_000;
    private readonly string _path;
    private readonly object _sync = new();
    private SecurityState _state;
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new();
    private readonly ConcurrentDictionary<string, AttemptEntry> _attempts = new();

    public AppSecurityService()
    {
        var data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Audexa");
        Directory.CreateDirectory(data);
        _path = Path.Combine(data, "security.json");
        _state = Load();
    }

    public bool IsConfigured { get { lock (_sync) return _state.Salt is not null; } }

    public void ConfigurePin(string pin)
    {
        ValidatePin(pin);
        lock (_sync)
        {
            if (_state.Salt is not null)
                throw new InvalidOperationException("PIN is already configured.");
            SavePin(pin);
        }
    }

    public void ChangePin(string currentPin, string newPin)
    {
        ValidatePin(newPin);
        lock (_sync)
        {
            if (_state.Salt is null || !VerifyPin(currentPin))
                throw new UnauthorizedAccessException("Current PIN is incorrect.");
            SavePin(newPin);
            _sessions.Clear();
        }
    }

    public void DisablePin(string currentPin)
    {
        lock (_sync)
        {
            if (_state.Salt is null || !VerifyPin(currentPin))
                throw new UnauthorizedAccessException("Current PIN is incorrect.");
            _state = new SecurityState();
            Persist();
            _sessions.Clear();
        }
    }

    public string Unlock(string pin, string clientId, string remoteAddress)
    {
        var key = $"{clientId}:{remoteAddress}";
        var now = DateTimeOffset.UtcNow;
        var attempt = _attempts.GetOrAdd(key, _ => new AttemptEntry());
        lock (attempt)
        {
            if (attempt.BlockedUntil > now)
                throw new InvalidOperationException($"Too many attempts. Try again in {(int)Math.Ceiling((attempt.BlockedUntil-now).TotalSeconds)} seconds.");
            if (!VerifyPin(pin))
            {
                attempt.Failures++;
                if (attempt.Failures >= 5)
                {
                    attempt.Failures = 0;
                    attempt.BlockedUntil = now.AddMinutes(1);
                }
                throw new UnauthorizedAccessException("Invalid PIN.");
            }
            attempt.Failures = 0;
            attempt.BlockedUntil = DateTimeOffset.MinValue;
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var hash = Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(token)));
        _sessions[hash] = new SessionEntry(clientId, now.AddHours(12));
        return token;
    }

    public bool ValidateSession(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(token); } catch { return false; }
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!_sessions.TryGetValue(hash, out var entry)) return false;
        if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _sessions.TryRemove(hash, out _);
            return false;
        }
        return true;
    }


    public bool HasValidSession(string? token) => ValidateSession(token);

    public void Revoke(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        try
        {
            var hash = Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(token)));
            _sessions.TryRemove(hash, out _);
        }
        catch { }
    }

    private bool VerifyPin(string pin)
    {
        if (_state.Salt is null || _state.Hash is null) return false;
        var salt = Convert.FromBase64String(_state.Salt);
        var expected = Convert.FromBase64String(_state.Hash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private void SavePin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        _state = new SecurityState(Convert.ToBase64String(salt), Convert.ToBase64String(hash), Pbkdf2Iterations);
        Persist();
    }

    private void Persist()
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state));
        File.Move(temp, _path, true);
    }

    private SecurityState Load()
    {
        string json;
        try { json = File.ReadAllText(_path); }
        catch (FileNotFoundException) { return new(); }

        var state = JsonSerializer.Deserialize<SecurityState>(json);
        if (state?.Salt is null || state.Hash is null)
            throw new InvalidDataException("Saved application security settings are invalid.");
        return state;
    }

    private static void ValidatePin(string pin)
    {
        if (pin is null || pin.Length < 4 || pin.Length > 12 || !pin.All(char.IsDigit))
            throw new ArgumentException("PIN must contain 4 to 12 digits.");
    }

    private sealed record SecurityState(string? Salt = null, string? Hash = null, int Iterations = Pbkdf2Iterations);
    private sealed record SessionEntry(string ClientId, DateTimeOffset ExpiresAt);
    private sealed class AttemptEntry { public int Failures; public DateTimeOffset BlockedUntil; }
}
