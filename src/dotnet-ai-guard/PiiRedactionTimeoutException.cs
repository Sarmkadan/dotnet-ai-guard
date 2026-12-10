using System.Text.RegularExpressions;

namespace AiGuard;

/// <summary>
/// Thrown by <see cref="RegexPiiRedactor"/> when a <see cref="PiiPattern"/> exceeds its regex match timeout.
/// The middleware does not catch it, so the request fails instead of being forwarded with unredacted text.
/// </summary>
public sealed class PiiRedactionTimeoutException : Exception
{
    /// <summary>
    /// Creates a new exception for a timed-out PII recognizer.
    /// </summary>
    /// <param name="category">The category of the recognizer that timed out.</param>
    /// <param name="innerException">The <see cref="RegexMatchTimeoutException"/> raised by the regex engine.</param>
    public PiiRedactionTimeoutException(PiiCategory category, Exception innerException)
        : base($"PII recognizer for category {category} exceeded its regex match timeout; redaction was aborted.", innerException)
    {
        Category = category;
    }

    /// <summary>Category of the <see cref="PiiPattern"/> whose match attempt timed out.</summary>
    public PiiCategory Category { get; }
}
