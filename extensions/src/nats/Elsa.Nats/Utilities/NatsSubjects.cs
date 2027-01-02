namespace Elsa.Nats.Utilities;

/// <summary>
/// Helpers for NATS subjects and subject patterns.
/// A subject is a dot-separated sequence of tokens. In a subscription pattern, a <c>*</c> token
/// matches exactly one token and a <c>&gt;</c> token (only allowed as the last token) matches
/// one or more remaining tokens.
/// </summary>
internal static class NatsSubjects
{
    /// <summary>
    /// Returns <c>true</c> when <paramref name="subject"/> matches the subscription <paramref name="pattern"/>.
    /// </summary>
    public static bool IsMatch(string pattern, string subject)
    {
        if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(subject))
        {
            return false;
        }

        var patternTokens = pattern.Split('.');
        var subjectTokens = subject.Split('.');

        if (patternTokens.Any(static t => t.Length == 0) || subjectTokens.Any(static t => t.Length == 0))
        {
            return false;
        }

        for (var i = 0; i < patternTokens.Length; i++)
        {
            var patternToken = patternTokens[i];

            if (patternToken == ">")
            {
                // Matches one or more remaining subject tokens.
                return subjectTokens.Length > i;
            }

            if (i >= subjectTokens.Length)
            {
                return false;
            }

            if (patternToken != "*" && !string.Equals(patternToken, subjectTokens[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return patternTokens.Length == subjectTokens.Length;
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="subject"/> is a valid subject that can be published to.
    /// Published subjects may not contain wildcards.
    /// </summary>
    public static bool IsValidPublishSubject(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return subject
            .Split('.')
            .All(token => token.Length > 0 && !token.Contains('*') && !token.Contains('>'));
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="pattern"/> is a valid subscription pattern.
    /// </summary>
    public static bool IsValidPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var tokens = pattern.Split('.');

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];

            if (token.Length == 0)
            {
                return false;
            }

            if (token == ">")
            {
                // The multi-token wildcard is only allowed as the final token.
                if (i != tokens.Length - 1)
                {
                    return false;
                }
            }
            else if (token != "*" && (token.Contains('*') || token.Contains('>')))
            {
                return false;
            }
        }

        return true;
    }
}
