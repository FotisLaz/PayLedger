using System.ComponentModel.DataAnnotations;

using PayLedger.Core.Users;

namespace PayLedger.Api.Auth;

public sealed record TokenRequest(
    [Required, MaxLength(User.MaxUserNameLength)] string UserName,
    [Required, MaxLength(128)] string Password);