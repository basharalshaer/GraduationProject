using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;
using Microsoft.AspNetCore.RateLimiting;

namespace Tafaqqad.Api.Controllers.Accounts;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly IAuthTokenService _tokens;
    private readonly IOtpService _otp;
    private readonly IAppEmailSender _email;
    private readonly IConfiguration _config;
    private readonly LoginGuard _guard;
    private readonly PasswordHasher<User> _hasher = new();

    // Task 7: checked when the email has no account, so the answer takes the same time as for a real one
    private static readonly string DummyHash =
        new PasswordHasher<User>().HashPassword(new User(), Guid.NewGuid().ToString());

    public AuthController(AppDbContext db, IJwtTokenService jwt, IAuthTokenService tokens,
                          IOtpService otp, IAppEmailSender email, IConfiguration config, LoginGuard guard)
    {
        _db = db;
        _jwt = jwt;
        _tokens = tokens;
        _otp = otp;
        _email = email;
        _config = config;
        _guard = guard;
    }

    private string Link(string path, string token) =>
        $"{_config["App:FrontendBaseUrl"]!.TrimEnd('/')}/{path}?token={Uri.EscapeDataString(token)}";

    private AuthResponse BuildAuthResponse(User user) => new()
    {
        Token = _jwt.CreateToken(user),
        User = new AuthUserDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role.ToString(),
            Nickname = user.Nickname,
            HasAvatar = user.AvatarUrl != null
        }
    };

    // POST api/auth/register  (clients only)
    [HttpPost("register")]
    [EnableRateLimiting("send-code")]
    public async Task<IActionResult> Register(RegisterRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();

        if (await _db.Users.AnyAsync(u => u.Email == email))
            return Conflict(new { message = "This email is already registered." });

        var user = new User
        {
            Id = Guid.NewGuid(),
            Role = UserRole.Client,
            Email = email,
            FullName = req.FullName.Trim(),
            Phone = req.Phone?.Trim(),
            Status = UserStatus.PendingActivation      // becomes active after the OTP is verified
        };
        user.PasswordHash = _hasher.HashPassword(user, req.Password);
        _db.Users.Add(user);

        var code = (await _otp.CreateAsync(user))!;

        try
        {
            await _db.SaveChangesAsync();              // user + code saved together
        }
        catch (DbUpdateException)
        {
            return Conflict(new { message = "This email is already registered." });
        }

        await _email.SendAsync(user.Email, "رمز التحقق من تفقّد",
            $"أهلاً {user.FullName}،{Environment.NewLine}رمز التحقق الخاص بك هو: {code}{Environment.NewLine}الرمز صالح لمدة 10 دقائق.");

        return StatusCode(StatusCodes.Status201Created,
            new { user.Id, user.Email, message = "Account created. Enter the 6-digit code we emailed you." });
    }

    // POST api/auth/verify-otp  (client enters the 6-digit code)
    [HttpPost("verify-otp")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> VerifyOtp(VerifyOtpRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email && u.Role == UserRole.Client);

        if (user is null || user.Status != UserStatus.PendingActivation)
            return BadRequest(new { message = "Invalid or expired code." });

        var result = await _otp.VerifyAsync(user, req.Code);

        if (result == OtpResult.TooManyAttempts)
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { message = "Too many wrong attempts. Please request a new code." });

        if (result != OtpResult.Success)
            return BadRequest(new { message = "Invalid or expired code." });

        user.Status = UserStatus.Active;
        user.EmailVerifiedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();                  // saves the user change and the used code

        return Ok(BuildAuthResponse(user));            // logged in right after verification
    }

    // POST api/auth/resend-otp
    [HttpPost("resend-otp")]
    [EnableRateLimiting("send-code")]
    public async Task<IActionResult> ResendOtp(EmailRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);

        if (user is not null && user.Role == UserRole.Client && user.Status == UserStatus.PendingActivation)
        {
            var code = await _otp.CreateAsync(user, respectCooldown: true);
            if (code is not null)
            {
                await _db.SaveChangesAsync();
                await _email.SendAsync(user.Email, "رمز التحقق من تفقّد",
                    $"رمز التحقق الجديد هو: {code}{Environment.NewLine}الرمز صالح لمدة 10 دقائق.");
            }
        }

        // always the same answer, so nobody can discover which emails exist
        return Ok(new { message = "If the account is waiting for verification, a new code was sent." });
    }

    // Task 7: 429 with retryAfterSeconds, the same shape as the rate limiter, so the login page already shows it
    private IActionResult Locked(int seconds)
    {
        Response.Headers.RetryAfter = seconds.ToString();
        return StatusCode(StatusCodes.Status429TooManyRequests, new
        {
            message = "Too many wrong passwords. Try again later, or reset your password.",
            code = "ACCOUNT_LOCKED",
            retryAfterSeconds = seconds
        });
    }

    /// <summary>Logs in with email and password (all roles).</summary>
    /// <remarks>
    /// 5 wrong passwords in a row lock the email for 15 minutes: 429 ACCOUNT_LOCKED with retryAfterSeconds.
    /// An email with no account gets exactly the same answers.
    /// </remarks>
    [HttpPost("login")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var key = LoginGuard.KeyFor(email);

        // One login at a time per email: a burst of parallel guesses can't get past the limit
        await using var tx = await _db.Database.BeginTransactionAsync();
        if (!await SqlLocks.TryAcquireAsync(_db, $"login:{key}")) return Locked(seconds: 10);

        // While it is locked even the right password is refused, or an attacker could go on guessing
        if (await _guard.LockedForAsync(key) is int wait) return Locked(wait);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);

        // same answer, and the same work, for "no such user" and "wrong password"
        var hasPassword = user is not null && !string.IsNullOrEmpty(user.PasswordHash);
        var result = _hasher.VerifyHashedPassword(user ?? new User(), hasPassword ? user!.PasswordHash! : DummyHash, req.Password);

        if (user is null || !hasPassword || result == PasswordVerificationResult.Failed)
        {
            var lockedFor = await _guard.RecordFailureAsync(key);
            await tx.CommitAsync();
            return lockedFor is int seconds
                ? Locked(seconds)
                : Unauthorized(new { message = "Invalid email or password." });
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _hasher.HashPassword(user, req.Password);
            await _db.SaveChangesAsync();
        }

        await _guard.ClearAsync(email);
        await tx.CommitAsync();

        if (user.Status == UserStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "This account is suspended. Please contact support." });

        if (user.Status == UserStatus.PendingActivation)
            return StatusCode(StatusCodes.Status403Forbidden, user.Role == UserRole.Client
                ? new { code = "EMAIL_NOT_VERIFIED", message = "Please verify your email with the 6-digit code we sent you." }
                : new { code = "NOT_ACTIVATED", message = "This account is not activated yet. Use the link sent to your email." });

        return Ok(BuildAuthResponse(user));
    }

    // GET api/auth/me  (any logged-in user)
    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var id = HttpContext.User.FindFirst("sub")?.Value;
        if (!Guid.TryParse(id, out var userId))
            return Unauthorized();

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null || user.Status != UserStatus.Active)
            return Unauthorized();

        return Ok(new AuthUserDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role.ToString(),
            Nickname = user.Nickname,
            HasAvatar = user.AvatarUrl != null
        });
    }

    // POST api/auth/set-password  (office and engineer activation link)
    [HttpPost("set-password")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> SetPassword(TokenPasswordRequest req)
    {
        var t = await _tokens.ValidateAsync(req.Token, TokenType.SetPassword);
        if (t is null)
            return BadRequest(new { message = "This link is invalid or has expired." });

        var user = t.User;
        if (user.Status == UserStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "This account is suspended." });

        user.PasswordHash = _hasher.HashPassword(user, req.Password);
        user.Status = UserStatus.Active;
        user.EmailVerifiedAt ??= DateTime.UtcNow;
        t.UsedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _guard.ClearAsync(user.Email);

        // An engineer finishing activation can complete their office
        if (user.Role == UserRole.Engineer)
        {
            var office = await _db.Engineers.Where(e => e.UserId == user.Id).Select(e => e.Office).FirstOrDefaultAsync();
            if (office is not null)
                await HttpContext.RequestServices.GetRequiredService<OfficeStatusService>().RefreshAsync(office, user.Id);
        }

        return Ok(new { message = "Password saved. You can log in now." });
    }

    // POST api/auth/forgot-password
    [HttpPost("forgot-password")]
    [EnableRateLimiting("send-code")]
    public async Task<IActionResult> ForgotPassword(EmailRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);

        if (user is not null && user.Status == UserStatus.Active)
        {
            var raw = await _tokens.CreateAsync(user, TokenType.ResetPassword, TimeSpan.FromHours(1));
            await _db.SaveChangesAsync();
            await _email.SendAsync(user.Email, "إعادة تعيين كلمة المرور",
                $"لإعادة تعيين كلمة المرور استخدم الرابط التالي (صالح ساعة واحدة):{Environment.NewLine}{Link("reset-password", raw)}");
        }

        return Ok(new { message = "If the email exists, a reset link was sent." });
    }

    // POST api/auth/reset-password
    [HttpPost("reset-password")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ResetPassword(TokenPasswordRequest req)
    {
        var t = await _tokens.ValidateAsync(req.Token, TokenType.ResetPassword);
        if (t is null || t.User.Status != UserStatus.Active)
            return BadRequest(new { message = "This link is invalid or has expired." });

        t.User.PasswordHash = _hasher.HashPassword(t.User, req.Password);
        t.UsedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _guard.ClearAsync(t.User.Email);         // the owner proved who they are: open the lock

        return Ok(new { message = "Password changed. You can log in now." });
    }
}