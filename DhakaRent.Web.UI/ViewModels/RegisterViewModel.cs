
using System.ComponentModel.DataAnnotations;

namespace DhakaRent.Web.UI.ViewModels
{
    public class RegisterViewModel
    {
        public bool RegistrationConsent { get; set; }
        public string? ReturnUrl { get; set; }

        [Required(ErrorMessage = "Full name is required.")]
        [StringLength(100, MinimumLength = 3,
            ErrorMessage = "Name must be between 3 and 100 characters.")]
        [Display(Name = "Full Name")]
        public string FullName { get; set; } = string.Empty;


        [Required(ErrorMessage = "Email address is required.")]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [Display(Name = "Email Address")]
        public string Email { get; set; } = string.Empty;


        [Required(ErrorMessage = "Mobile number is required.")]
        [RegularExpression(@"^(?:\+?88)?01[3-9][0-9]{8}$",
            ErrorMessage = "Enter a Bangladesh mobile number, for example 01712345678 or +8801712345678.")]
        [Display(Name = "Mobile Number")]
        public string MobileNumber { get; set; } = string.Empty;

        [Required(ErrorMessage = "Password is required.")]
        [StringLength(100, MinimumLength = 6,
            ErrorMessage = "Password must be at least 6 characters.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;


        [Required(ErrorMessage = "Please confirm your password.")]
        [DataType(DataType.Password)]
        [Compare("Password",
            ErrorMessage = "Password and Confirm Password do not match.")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = string.Empty;



        [Required(ErrorMessage = "Please select an account type.")]
        [RegularExpression("^(Tenant|PropertyOwner)$",
    ErrorMessage = "Invalid account type selected.")]
        [Display(Name = "I want to register as")]
        public string AccountType { get; set; } = "Tenant";
    }
}
