using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <summary>What the labels in app.email_outbox.last_error mean. They are written by safe_error in worker/verity_worker/notify.py.</summary>
public static partial class EmailFailure
{
    /// <returns>Kind: temporary, permanent, needs_fix or unknown.</returns>
    public static (string Kind, string Reason) Explain(string lastError)
    {
        var label = lastError.Split(" | ")[^1]; // an email whose worker stopped keeps the label from before in front
        if (label.StartsWith("lock expired", StringComparison.Ordinal))
            return ("unknown", "The worker stopped while it was sending, so the email may or may not have gone out.");
        var code = Code().Match(label) is { Success: true } m ? m.Groups[1].Value[0] : ' ';
        return (Code().Replace(label, "").Trim(), code) switch
        {
            ("smtp_auth_failed", _) => ("needs_fix", "The mail server didn't accept Verity's sign-in. Its mail settings need to be corrected first."),
            ("recipient_refused", '5') => ("permanent", "The mail server refused this address for good."),
            ("recipient_refused", _) => ("temporary", "The mail server refused this address for now."),
            ("smtp_timeout", _) => ("temporary", "The mail server took too long to answer."),
            ("smtp_unreachable", _) => ("temporary", "The mail server couldn't be reached."),
            ("smtp_tls_failed", _) => ("temporary", "A secure connection to the mail server couldn't be made."),
            ("smtp_error", '5') => ("permanent", "The mail server refused this email for good."),
            ("smtp_error", _) => ("temporary", "The mail server had a problem with this email."),
            _ => ("unknown", "Something unexpected went wrong while sending."),
        };
    }

    [GeneratedRegex(@"\((\d{3})\)")]
    private static partial Regex Code();
}
