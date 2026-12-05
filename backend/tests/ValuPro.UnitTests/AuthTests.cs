using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ValuPro.Application.Abstractions;
using ValuPro.Application.Auth;
using ValuPro.Application.Common;
using ValuPro.Application.Settings;
using ValuPro.Application.Users;
using ValuPro.Domain.Security;
using ValuPro.Domain.Tenancy;
using ValuPro.Infrastructure.Auth;
using ValuPro.Infrastructure.Identity;
using ValuPro.Infrastructure.Persistence;

namespace ValuPro.UnitTests;

public class AuthTests : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private const string Password = "Valuer@2026x";
    private static readonly ClientInfo Browser = new("test-browser", "127.0.0.1");

    private sealed class FixedTenant : ITenantContext { public Guid TenantId => Tenant; }

    private sealed class FakeUser : ICurrentUser
    {
        public Guid? UserId { get; set; }
        public bool IsAuthenticated => UserId is not null;
        public string? Email => null;
        public bool HasPermission(string permission) => true;
    }

    private sealed class Outbox : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public Task<bool> IsReadyAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task SendAsync(EmailMessage message, CancellationToken ct = default) { Sent.Add(message); return Task.CompletedTask; }
    }

    private readonly FakeUser _me = new();
    private readonly Outbox _outbox = new();
    private ServiceProvider _sp = null!;
    private IServiceScope _scope = null!;
    private Guid _valuerId, _adminId;

    private IAuthService Auth => _scope.ServiceProvider.GetRequiredService<IAuthService>();
    private ITwoFactorService TwoFactor => _scope.ServiceProvider.GetRequiredService<ITwoFactorService>();
    private AppDbContext Db => _scope.ServiceProvider.GetRequiredService<AppDbContext>();
    private UserManager<AppUser> Users => _scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    public async Task InitializeAsync()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["App:WebUrl"] = "https://valupro.example/" }).Build());
        services.AddSingleton<ITenantContext, FixedTenant>();
        services.AddSingleton<ICurrentUser>(_me);
        services.AddSingleton<IEmailSender>(_outbox);
        services.AddScoped<AuditingInterceptor>();
        services.AddDbContext<AppDbContext>((sp, o) => o.UseInMemoryDatabase(dbName)
            .AddInterceptors(sp.GetRequiredService<AuditingInterceptor>()));
        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true; o.Password.RequiredLength = 10; o.Password.RequireNonAlphanumeric = false;
                o.Lockout.MaxFailedAccessAttempts = 5;
            })
            .AddRoles<AppRole>().AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
        services.Configure<JwtOptions>(o => o.SigningKey = new string('k', 48));
        // The firm can require two-factor for admins (off by default); these tests cover the rule switched on.
        services.Configure<SecurityOptions>(o => o.RequireAdminTwoFactor = true);
        services.AddSingleton<JwtTokenService>();
        services.AddMemoryCache();
        services.AddSingleton<UserAccessCache>();
        services.AddScoped<RefreshTokenStore>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ITwoFactorService, TwoFactorService>();
        _sp = services.BuildServiceProvider();
        _scope = _sp.CreateScope();

        Db.Tenants.Add(new Tenant { Id = Tenant, Name = "Patel & Associates", Slug = "patel" });
        await Db.SaveChangesAsync();

        var roles = _scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        foreach (var name in new[] { Roles.Admin, Roles.SeniorValuer })
        {
            var role = new AppRole(name);
            await roles.CreateAsync(role);
            foreach (var p in Permissions.DefaultsFor(name))
                await roles.AddClaimAsync(role, new Claim(Permissions.ClaimType, p));
        }

        _valuerId = await AddUserAsync("Sneha Kulkarni", "sneha@x.in", Roles.SeniorValuer);
        _adminId = await AddUserAsync("Rajesh Patel", "admin@x.in", Roles.Admin);
    }

    public async Task DisposeAsync()
    {
        _scope.Dispose();
        await _sp.DisposeAsync();
    }

    private async Task<Guid> AddUserAsync(string name, string email, string role)
    {
        var user = new AppUser { FullName = name, Email = email, UserName = email, TenantId = Tenant };
        Assert.True((await Users.CreateAsync(user, Password)).Succeeded);
        await Users.AddToRoleAsync(user, role);
        return user.Id;
    }

    private async Task<Session> SignInAsync(string email = "sneha@x.in")
    {
        var r = await Auth.LoginAsync(new LoginRequest(email, Password), Browser);
        Assert.Equal(AuthStatus.SignedIn, r.Status);
        return r.Session!;
    }

    // ------------------------------------------------------------------ refresh tokens

    [Fact]
    public async Task Sign_in_gives_a_short_access_token_and_a_hashed_refresh_token()
    {
        var s = await SignInAsync();

        Assert.True(s.Response.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(16));
        Assert.True(s.Refresh.ExpiresAt > DateTimeOffset.UtcNow.AddDays(13));
        var row = await Db.Set<RefreshToken>().SingleAsync();
        Assert.Equal(RefreshTokenStore.Hash(s.Refresh.Token), row.TokenHash);
        Assert.DoesNotContain(s.Refresh.Token, row.TokenHash);
        Assert.Equal("test-browser", row.UserAgent);
    }

    [Fact]
    public async Task Wrong_password_fails_and_counts_towards_lockout()
    {
        var r = await Auth.LoginAsync(new LoginRequest("sneha@x.in", "wrong-password"), Browser);
        Assert.Equal(AuthStatus.Failed, r.Status);
        Assert.Equal(1, (await Users.FindByIdAsync(_valuerId.ToString()))!.AccessFailedCount);
        Assert.Empty(Db.Set<RefreshToken>());
    }

    [Fact]
    public async Task Refresh_rotates_the_token()
    {
        var first = await SignInAsync();

        var second = await Auth.RefreshAsync(first.Refresh.Token, Browser);

        Assert.Equal(AuthStatus.SignedIn, second.Status);
        Assert.NotEqual(first.Refresh.Token, second.Session!.Refresh.Token);
        var old = await Db.Set<RefreshToken>().SingleAsync(t => t.TokenHash == RefreshTokenStore.Hash(first.Refresh.Token));
        Assert.Equal(RefreshTokenStore.Rotated, old.RevokedReason);
        Assert.NotNull(old.ReplacedById);
    }

    [Fact]
    public async Task Reusing_a_replaced_token_after_the_grace_ends_the_whole_session()
    {
        var first = await SignInAsync();
        var second = (await Auth.RefreshAsync(first.Refresh.Token, Browser)).Session!;

        // Someone replays the old token a minute later.
        var old = await Db.Set<RefreshToken>().SingleAsync(t => t.TokenHash == RefreshTokenStore.Hash(first.Refresh.Token));
        old.RevokedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync();

        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(first.Refresh.Token, Browser)).Status);
        // ...and the genuine holder's newer token stops working too.
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(second.Refresh.Token, Browser)).Status);
        Assert.Contains(Db.Set<RefreshToken>(), t => t.RevokedReason == RefreshTokenStore.Reused);
    }

    [Fact]
    public async Task Two_tabs_refreshing_at_once_both_succeed()
    {
        var first = await SignInAsync();
        var tabA = await Auth.RefreshAsync(first.Refresh.Token, Browser);
        var tabB = await Auth.RefreshAsync(first.Refresh.Token, Browser); // within the grace period

        Assert.Equal(AuthStatus.SignedIn, tabA.Status);
        Assert.Equal(AuthStatus.SignedIn, tabB.Status);
    }

    [Fact]
    public async Task Unknown_or_expired_tokens_fail()
    {
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync("not-a-token", Browser)).Status);

        var s = await SignInAsync();
        var row = await Db.Set<RefreshToken>().SingleAsync();
        row.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await Db.SaveChangesAsync();
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(s.Refresh.Token, Browser)).Status);
    }

    [Fact]
    public async Task Session_ends_at_the_absolute_limit_however_active()
    {
        var s = await SignInAsync();
        var row = await Db.Set<RefreshToken>().SingleAsync();
        row.FamilyStartedAt = DateTimeOffset.UtcNow.AddDays(-31);
        await Db.SaveChangesAsync();

        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(s.Refresh.Token, Browser)).Status);
    }

    [Fact]
    public async Task Sign_out_ends_the_session()
    {
        var s = await SignInAsync();
        var next = (await Auth.RefreshAsync(s.Refresh.Token, Browser)).Session!;

        await Auth.LogoutAsync(next.Refresh.Token);

        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(next.Refresh.Token, Browser)).Status);
        Assert.All(Db.Set<RefreshToken>(), t => Assert.NotNull(t.RevokedAt));
    }

    [Fact]
    public async Task Changing_password_ends_other_sessions_but_keeps_this_one()
    {
        var phone = await SignInAsync();
        var laptop = await SignInAsync();

        var changed = await Auth.ChangePasswordAsync(_valuerId, new ChangePasswordRequest(Password, "Another@2026x"), Browser);

        Assert.True(changed.IsSuccess);
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(phone.Refresh.Token, Browser)).Status);
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(laptop.Refresh.Token, Browser)).Status);
        Assert.Equal(AuthStatus.SignedIn, (await Auth.RefreshAsync(changed.Value!.Refresh.Token, Browser)).Status);
    }

    [Fact]
    public async Task Deactivated_user_cannot_refresh()
    {
        var s = await SignInAsync();
        var user = (await Users.FindByIdAsync(_valuerId.ToString()))!;
        user.Status = UserStatus.Inactive;
        await Users.UpdateAsync(user);

        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(s.Refresh.Token, Browser)).Status);
    }

    // ------------------------------------------------------------------ forgot / reset password

    [Fact]
    public async Task Forgot_password_emails_a_link_that_resets_it_once()
    {
        var old = await SignInAsync();
        var user = (await Users.FindByIdAsync(_valuerId.ToString()))!;
        await Users.AccessFailedAsync(user);

        await Auth.ForgotPasswordAsync(new ForgotPasswordRequest("SNEHA@x.in"));

        var mail = Assert.Single(_outbox.Sent);
        Assert.Equal(["sneha@x.in"], mail.To);
        var token = Uri.UnescapeDataString(Regex.Match(mail.HtmlBody, @"https://valupro\.example/reset-password\?email=[^&]+&amp;token=([^""]+)").Groups[1].Value);
        Assert.NotEmpty(token);

        var reset = await Auth.ResetPasswordAsync(new ResetPasswordRequest("sneha@x.in", token, "Brand-new@2026"));
        Assert.True(reset.IsSuccess);

        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(old.Refresh.Token, Browser)).Status);
        Assert.Equal(AuthStatus.SignedIn, (await Auth.LoginAsync(new LoginRequest("sneha@x.in", "Brand-new@2026"), Browser)).Status);
        Assert.Equal(0, (await Users.FindByIdAsync(_valuerId.ToString()))!.AccessFailedCount);

        // The link works once.
        var again = await Auth.ResetPasswordAsync(new ResetPasswordRequest("sneha@x.in", token, "Third-one@2026"));
        Assert.Equal("token", again.Error!.Field);
    }

    [Fact]
    public async Task Forgot_password_for_an_unknown_address_sends_nothing()
    {
        await Auth.ForgotPasswordAsync(new ForgotPasswordRequest("nobody@x.in"));
        Assert.Empty(_outbox.Sent);
    }

    [Fact]
    public async Task Reset_with_a_made_up_token_fails()
    {
        var r = await Auth.ResetPasswordAsync(new ResetPasswordRequest("sneha@x.in", "bm90LWEtdG9rZW4", "Brand-new@2026"));
        Assert.Equal(ErrorKind.Validation, r.Error!.Kind);
        Assert.Equal("token", r.Error.Field);
    }

    // ------------------------------------------------------------------ two-factor

    private async Task<(string Key, IReadOnlyList<string> Recovery)> EnableTwoFactorAsync(Guid userId)
    {
        var setup = await TwoFactor.BeginSetupAsync(userId);
        Assert.True(setup.IsSuccess);
        Assert.StartsWith("data:image/png;base64,", setup.Value!.QrCodeDataUri);
        Assert.StartsWith("otpauth://totp/ValuPro:", setup.Value.AuthenticatorUri);
        var key = setup.Value.SharedKey.Replace(" ", "").ToUpperInvariant();

        var enabled = await TwoFactor.EnableAsync(userId, Totp(key));
        Assert.True(enabled.IsSuccess);
        Assert.Equal(10, enabled.Value!.Codes.Count);
        return (key, enabled.Value.Codes);
    }

    [Fact]
    public async Task Two_factor_sign_in_needs_the_code_after_the_password()
    {
        var (key, _) = await EnableTwoFactorAsync(_valuerId);

        var step1 = await Auth.LoginAsync(new LoginRequest("sneha@x.in", Password), Browser);
        Assert.Equal(AuthStatus.TwoFactorRequired, step1.Status);
        Assert.Null(step1.Session);

        var wrong = await Auth.LoginTwoFactorAsync(new TwoFactorLoginRequest(step1.Challenge!, "000000"), Browser);
        Assert.Equal(AuthStatus.Failed, wrong.Status);

        var ok = await Auth.LoginTwoFactorAsync(new TwoFactorLoginRequest(step1.Challenge!, Totp(key)), Browser);
        Assert.Equal(AuthStatus.SignedIn, ok.Status);
        Assert.True(ok.Session!.Response.User.TwoFactorEnabled);
    }

    [Fact]
    public async Task A_forged_challenge_is_rejected()
    {
        var (key, _) = await EnableTwoFactorAsync(_valuerId);
        var r = await Auth.LoginTwoFactorAsync(new TwoFactorLoginRequest($"{_valuerId:N}|stamp", Totp(key)), Browser);
        Assert.Equal(AuthStatus.Failed, r.Status);
    }

    [Fact]
    public async Task A_recovery_code_works_once()
    {
        var (_, recovery) = await EnableTwoFactorAsync(_valuerId);
        var code = recovery[0].Replace("-", "").ToLowerInvariant(); // typed without the dash, in lower case

        var c1 = (await Auth.LoginAsync(new LoginRequest("sneha@x.in", Password), Browser)).Challenge!;
        Assert.Equal(AuthStatus.SignedIn, (await Auth.LoginTwoFactorAsync(new TwoFactorLoginRequest(c1, code), Browser)).Status);

        var c2 = (await Auth.LoginAsync(new LoginRequest("sneha@x.in", Password), Browser)).Challenge!;
        Assert.Equal(AuthStatus.Failed, (await Auth.LoginTwoFactorAsync(new TwoFactorLoginRequest(c2, code), Browser)).Status);
        Assert.Equal(9, (await TwoFactor.GetStatusAsync(_valuerId)).RecoveryCodesLeft);
    }

    [Fact]
    public async Task Enable_rejects_a_wrong_code()
    {
        await TwoFactor.BeginSetupAsync(_valuerId);
        var r = await TwoFactor.EnableAsync(_valuerId, "123456");
        Assert.Equal("code", r.Error!.Field);
        Assert.False((await TwoFactor.GetStatusAsync(_valuerId)).Enabled);
    }

    [Fact]
    public async Task Turning_two_factor_on_ends_other_sessions()
    {
        var other = await SignInAsync();
        await EnableTwoFactorAsync(_valuerId);
        Assert.Equal(AuthStatus.Failed, (await Auth.RefreshAsync(other.Refresh.Token, Browser)).Status);
        Assert.NotNull(await Auth.ReissueAsync(_valuerId, other.Refresh.Token, Browser));
    }

    [Fact]
    public async Task Admin_without_two_factor_gets_no_permissions_until_set_up()
    {
        var before = (await SignInAsync("admin@x.in")).Response.User;
        Assert.True(before.MustSetUpTwoFactor);
        Assert.Empty(before.Permissions);

        await EnableTwoFactorAsync(_adminId);

        var after = (await Auth.GetProfileAsync(_adminId))!;
        Assert.False(after.MustSetUpTwoFactor);
        Assert.Contains(Permissions.Users.Manage, after.Permissions);
    }

    [Fact]
    public async Task Valuers_may_use_two_factor_but_need_not()
    {
        var p = (await SignInAsync()).Response.User;
        Assert.False(p.MustSetUpTwoFactor);
        Assert.NotEmpty(p.Permissions);
        Assert.False((await TwoFactor.GetStatusAsync(_valuerId)).Required);
    }

    [Fact]
    public async Task Admin_cannot_turn_two_factor_off_but_a_valuer_can()
    {
        await EnableTwoFactorAsync(_adminId);
        Assert.Equal(ErrorKind.Forbidden, (await TwoFactor.DisableAsync(_adminId, Password)).Error!.Kind);

        await EnableTwoFactorAsync(_valuerId);
        Assert.Equal("password", (await TwoFactor.DisableAsync(_valuerId, "wrong")).Error!.Field);
        Assert.True((await TwoFactor.DisableAsync(_valuerId, Password)).IsSuccess);
        Assert.Equal(AuthStatus.SignedIn, (await Auth.LoginAsync(new LoginRequest("sneha@x.in", Password), Browser)).Status);
    }

    [Fact]
    public async Task Admin_can_reset_another_users_two_factor_but_not_their_own()
    {
        await EnableTwoFactorAsync(_valuerId);
        _me.UserId = _adminId;

        Assert.Equal(ErrorKind.Forbidden, (await TwoFactor.ResetForUserAsync(_adminId)).Error!.Kind);
        Assert.True((await TwoFactor.ResetForUserAsync(_valuerId)).IsSuccess);
        Assert.False((await TwoFactor.GetStatusAsync(_valuerId)).Enabled);
    }

    [Fact]
    public async Task Two_factor_is_optional_for_admins_by_default()
    {
        Assert.False(new SecurityOptions().RequireAdminTwoFactor);
        var cache = new UserAccessCache(new Microsoft.Extensions.Caching.Memory.MemoryCache(
            new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), Options.Create(new SecurityOptions()));
        var access = (await cache.GetAsync(_adminId, Db))!;
        Assert.False(access.MustSetUpTwoFactor);
        Assert.NotEmpty(access.Permissions);
    }

    /// <summary>RFC 6238 code for the current 30-second step, as an authenticator app shows it.</summary>
    private static string Totp(string base32Key)
    {
        var key = Base32(base32Key);
        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var bin = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    private static byte[] Base32(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0; var value = 0; var output = new List<byte>();
        foreach (var c in s.TrimEnd('='))
        {
            value = (value << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { output.Add((byte)(value >> (bits - 8))); bits -= 8; }
        }
        return [.. output];
    }
}
