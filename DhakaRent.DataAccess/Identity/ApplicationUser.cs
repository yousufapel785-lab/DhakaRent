
using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace DhakaRent.DataAccess.Identity
{
    public class ApplicationUser : IdentityUser
    {
        public DateTime? NotificationsReadThroughUtc { get; set; }
        public DateTime? OwnerVerifiedUtc { get; set; }
        public bool IsSuspended { get; set; }
        public DateTime? RegistrationConsentUtc { get; set; }
        public string? RegistrationConsentVersion { get; set; }

        [Required]
        [StringLength(100)]
        public string FullName { get; set; } = string.Empty;
    }
}
