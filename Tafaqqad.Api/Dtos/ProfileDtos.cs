using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class ProfileDto
{
    public Guid Id { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;        // read only
    public string FullName { get; set; } = string.Empty;
    public string? Nickname { get; set; }
    public string? Phone { get; set; }
    public string? Bio { get; set; }
    public bool HasAvatar { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class UpdateProfileRequest
{
    [Required, StringLength(150, MinimumLength = 2)]
    public string FullName { get; set; } = string.Empty;

    [StringLength(50)]
    public string? Nickname { get; set; }

    [StringLength(30)]
    public string? Phone { get; set; }

    [StringLength(500)]
    public string? Bio { get; set; }
}

public class ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, RegularExpression(@"^(?=.*[A-Za-z])(?=.*\d).{8,100}$",
        ErrorMessage = "Password must be 8+ characters with at least one letter and one number.")]
    public string NewPassword { get; set; } = string.Empty;
}

public class UploadAvatarForm
{
    [Required] public IFormFile File { get; set; } = null!;
}

public class FavoriteOfficeDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }
    public decimal RatingAvg { get; set; }
    public int RatingCount { get; set; }
    public bool IsAvailable { get; set; }        // false when the office is no longer Active
    public DateTime AddedAt { get; set; }
}

public class MyReviewDto
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; }
}
