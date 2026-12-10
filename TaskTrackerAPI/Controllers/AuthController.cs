using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using TaskTrackerAPI.Data;
using TaskTrackerAPI.Models;
using TaskTrackerAPI.Security;

namespace TaskTrackerAPI.Controllers
{
    [Route("api/auth")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IPasswordHasher<User> _passwordHasher;
        private readonly SymmetricSecurityKey _jwtSigningKey;
        private readonly AccountEmailSender _emailSender;
        private readonly ILogger<AuthController> _logger;

        public AuthController(AppDbContext context, IPasswordHasher<User> passwordHasher, SymmetricSecurityKey jwtSigningKey,
            AccountEmailSender emailSender, ILogger<AuthController> logger)
        {
            _context = context;
            _passwordHasher = passwordHasher;
            _jwtSigningKey = jwtSigningKey;
            _emailSender = emailSender;
            _logger = logger;
        }

        [HttpPost("login")]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> Login([FromBody] UserLoginDto request)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == request.Username && u.PasswordIsHashed);
            if (user is null)
                return InvalidCredentials();

            PasswordVerificationResult verification;
            try
            {
                verification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
            }
            catch (FormatException)
            {
                return InvalidCredentials();
            }

            if (verification == PasswordVerificationResult.Failed)
                return InvalidCredentials();

            if (user.EmailVerificationRequired && !user.EmailVerified)
                return StatusCode(403, new { Code = "email_unverified", Message = "Giriş için e-posta adresinizi doğrulayın." });

            if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            {
                var updatedHash = _passwordHasher.HashPassword(user, request.Password);
                await _context.Users.Where(account => account.Id == user.Id && account.PasswordHash == user.PasswordHash)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(account => account.PasswordHash, updatedHash));
            }

            var tokenHandler = new JwtSecurityTokenHandler();
            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                    new Claim(ClaimTypes.Name, user.Username),
                    new Claim("tokenVersion", user.TokenVersion.ToString())
                }),
                Expires = DateTime.UtcNow.AddDays(7),
                SigningCredentials = new SigningCredentials(_jwtSigningKey, SecurityAlgorithms.HmacSha256Signature)
            };

            var token = tokenHandler.CreateToken(tokenDescriptor);
            return Ok(new
            {
                token = tokenHandler.WriteToken(token),
                username = user.Username,
                userId = user.Id
            });
        }
        private IActionResult InvalidCredentials() =>
            Unauthorized(new { Message = "Kullanıcı adı veya şifre hatalı." });

        [HttpPost("register")]
        [EnableRateLimiting("account-recovery")]
        public async Task<IActionResult> Register([FromBody] UserRegisterDto request)
        {
            var email = request.Email.Trim();
            var username = request.Username.Trim();
            if (!HasValidEmailFormat(email))
                return BadRequest(new { Message = "Geçerli bir e-posta adresi girin." });
            if (string.IsNullOrWhiteSpace(username))
                return BadRequest(new { Message = "Kullanıcı adı zorunludur." });
            if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 8 or > 32)
                return BadRequest(new { Message = "Şifre 8–32 karakter olmalı." });
            if (!_emailSender.IsConfigured)
                return StatusCode(503, new { Message = "E-posta gönderimi yapılandırılmamış." });

            if (await _context.Users.AnyAsync(user => (user.Username == username || user.Email == email) &&
                (user.EmailVerified || !user.EmailVerificationRequired || user.Username != username || user.Email != email)))
                return Conflict(new { Message = "Kullanıcı adı veya e-posta zaten kullanılıyor." });

            var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            var pending = new PendingRegistration
            {
                Id = HashToken(token),
                Username = username,
                Email = email,
                PasswordHash = _passwordHasher.HashPassword(new User { Username = username, Email = email }, request.Password),
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            };
            _context.PendingRegistrations.Add(pending);
            await _context.SaveChangesAsync();

            try
            {
                await _emailSender.SendAsync(email, "TaskTracker+ kayıt onayı",
                    $"{username} hesabı için başlattığınız kaydı onaylayın. Bağlantı 24 saat geçerlidir. Bu isteği siz yapmadıysanız mesajı yok sayın.",
                    "Kaydı onayla", _emailSender.Link("verify", token));
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Registration email could not be sent");
                await _context.PendingRegistrations.Where(item => item.Id == pending.Id).ExecuteDeleteAsync();
                return StatusCode(503, new { Message = "Onay e-postası gönderilemedi. Kaydı tekrar deneyin." });
            }

            return Ok(new { Message = "Kaydı tamamlamak için e-posta gelen kutunuzu kontrol edin." });
        }

        [HttpPost("verify-email")]
        public async Task<IActionResult> VerifyEmail([FromBody] TokenRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 256)
                return BadRequest(new { Message = "Bağlantı geçersiz veya süresi dolmuş." });

            var now = DateTime.UtcNow;
            var hash = HashToken(request.Token);
            await using (var registration = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
            {
                var pending = await _context.PendingRegistrations.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.Id == hash && item.ExpiresAt > now);
                if (pending is not null)
                {
                    var matchingUsers = await _context.Users
                        .Where(user => user.Username == pending.Username || user.Email == pending.Email).ToListAsync();
                    var user = matchingUsers.FirstOrDefault(account =>
                        string.Equals(account.Username, pending.Username, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(account.Email, pending.Email, StringComparison.OrdinalIgnoreCase) &&
                        account.EmailVerificationRequired && !account.EmailVerified);
                    if (matchingUsers.Count > (user is null ? 0 : 1))
                        return Conflict(new { Message = "Kullanıcı adı veya e-posta zaten kullanılıyor." });

                    if (user is null)
                    {
                        user = new User { Username = pending.Username, Email = pending.Email, EmailVerificationRequired = true };
                        _context.Users.Add(user);
                    }
                    user.PasswordHash = pending.PasswordHash;
                    user.PasswordIsHashed = true;
                    user.EmailVerified = true;
                    await _context.PendingRegistrations.Where(item => item.Id == hash).ExecuteDeleteAsync();
                    await _context.SaveChangesAsync();
                    await registration.CommitAsync();
                    return Ok(new { Message = "Hesap oluşturuldu. Giriş yapabilirsiniz." });
                }
            }

            var token = await FindToken(request.Token, "verify", now);
            if (token is null || token.User.EmailVerified)
                return BadRequest(new { Message = "Bağlantı geçersiz veya süresi dolmuş." });

            await using var transaction = await _context.Database.BeginTransactionAsync();
            if (await ConsumeToken(token.Id, now) == 0)
                return BadRequest(new { Message = "Bağlantı zaten kullanılmış." });
            token.User.EmailVerified = true;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { Message = "E-posta doğrulandı. Giriş yapabilirsiniz." });
        }

        [HttpPost("forgot-password")]
        [EnableRateLimiting("account-recovery")]
        public async Task<IActionResult> ForgotPassword([FromBody] EmailRequest request)
        {
            var email = request.Email?.Trim() ?? "";
            if (!HasValidEmailFormat(email))
                return BadRequest(new { Message = "Geçerli bir e-posta adresi girin." });

            if (!_emailSender.IsConfigured)
                return StatusCode(503, new { Message = "E-posta gönderimi yapılandırılmamış." });

            var user = await _context.Users.FirstOrDefaultAsync(account => account.Email == email);
            if (user is not null && user.EmailVerified &&
                !await _context.AccountTokens.AnyAsync(token => token.UserId == user.Id && token.Purpose == "reset" &&
                    token.CreatedAt > DateTime.UtcNow.AddMinutes(-2)))
            {
                var token = CreateToken(user, "reset", TimeSpan.FromMinutes(30));
                await _context.SaveChangesAsync();
                try
                {
                    await _emailSender.SendAsync(user.Email, "TaskTracker+ şifre sıfırlama",
                        "Bağlantı 30 dakika geçerlidir. Bu isteği siz yapmadıysanız mesajı yok sayın.",
                        "Şifreni yenile", _emailSender.Link("reset", token));
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Password reset email failed for user {UserId}", user.Id);
                    await _context.AccountTokens.Where(item => item.Hash == HashToken(token)).ExecuteDeleteAsync();
                }
            }
            return Ok(new { Message = "Bu adres doğrulanmış bir hesaba aitse gelen kutunuza bir sıfırlama bağlantısı ulaşır." });
        }

        [HttpPost("reset-password")]
        [EnableRateLimiting("account-recovery")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 8 or > 32)
                return BadRequest(new { Message = "Şifre 8–32 karakter olmalı." });

            var now = DateTime.UtcNow;
            var token = await FindToken(request.Token, "reset", now);
            if (token is null || !token.User.EmailVerified)
                return BadRequest(new { Message = "Bağlantı geçersiz veya süresi dolmuş." });

            await using var transaction = await _context.Database.BeginTransactionAsync();
            if (await ConsumeToken(token.Id, now) == 0)
                return BadRequest(new { Message = "Bağlantı zaten kullanılmış." });
            token.User.PasswordHash = _passwordHasher.HashPassword(token.User, request.Password);
            token.User.TokenVersion++;
            await _context.SaveChangesAsync();
            await _context.AccountTokens.Where(other => other.UserId == token.UserId && other.Purpose == "reset" && other.UsedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(other => other.UsedAt, now));
            await transaction.CommitAsync();
            try
            {
                await _emailSender.SendAsync(token.User.Email, "TaskTracker+ şifreniz değiştirildi",
                    "Hesabınızın şifresi değiştirildi. Bu işlemi siz yapmadıysanız hesabınızı kontrol edin.");
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Password change notice failed for user {UserId}", token.UserId);
            }
            return Ok(new { Message = "Şifre değiştirildi. Yeni şifrenizle giriş yapın." });
        }

        private string CreateToken(User user, string purpose, TimeSpan lifetime)
        {
            var rawToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            var now = DateTime.UtcNow;
            var token = new AccountToken
            {
                Id = Guid.NewGuid(), UserId = user.Id, User = user, Purpose = purpose,
                Hash = HashToken(rawToken), CreatedAt = now, ExpiresAt = now.Add(lifetime)
            };
            _context.AccountTokens.Add(token);
            return rawToken;
        }

        private async Task<AccountToken?> FindToken(string rawToken, string purpose, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 256)
                return null;
            var hash = HashToken(rawToken);
            return await _context.AccountTokens.Include(token => token.User)
                .FirstOrDefaultAsync(token => token.Hash == hash && token.Purpose == purpose &&
                    token.UsedAt == null && token.ExpiresAt > now);
        }

        private Task<int> ConsumeToken(Guid id, DateTime now) =>
            _context.AccountTokens.Where(token => token.Id == id && token.UsedAt == null && token.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.UsedAt, now));

        private static bool HasValidEmailFormat(string email) =>
            email.Length <= 254 && new EmailAddressAttribute().IsValid(email) &&
            System.Net.Mail.MailAddress.TryCreate(email, out var address) && address.Address == email &&
            address.User.Length <= 64 && !address.User.StartsWith('.') && !address.User.EndsWith('.') &&
            !address.User.Contains("..") && Uri.CheckHostName(address.Host) == UriHostNameType.Dns &&
            System.Text.RegularExpressions.Regex.IsMatch(address.Host, @"\.(?:[A-Za-z]{2,63}|[Xx][Nn]--[A-Za-z0-9-]{1,59})\z");

        private static string HashToken(string token) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

        [Authorize]
        [HttpGet("search")]
        public async Task<IActionResult> SearchUser([FromQuery] string email)
        {
            var user = await _context.Users
                .Where(u => u.Email.ToLower() == email.ToLower())
                .Select(u => new { u.Id, u.Username, u.Email })
                .FirstOrDefaultAsync();

            if (user == null)
                return NotFound(new { Message = "Bu e-posta adresine sahip kayıtlı bir kullanıcı bulunamadı." });

            return Ok(user);
        }
    }

    public record UserLoginDto(string Username, string Password);
    public record UserRegisterDto(string Username, string Email, string Password);
    public record EmailRequest(string Email);
    public record TokenRequest(string Token);
    public record ResetPasswordRequest(string Token, string Password);
}
