namespace MedLinkPortal.Models
{
    /// <summary>
    /// Stores the active secret route key for admin panel access.
    /// Only one active record exists at a time (Id = 1).
    /// The key is a 32-byte cryptographically random hex string.
    /// Rotating the link updates this record, instantly invalidating the old URL.
    /// </summary>
    public class AdminRouteKey
    {
        public int Id { get; set; }

        /// <summary>64-char hex string (32 random bytes). Used in /sysgate/{Key}.</summary>
        public string Key { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? LastRotatedAt { get; set; }
    }
}
