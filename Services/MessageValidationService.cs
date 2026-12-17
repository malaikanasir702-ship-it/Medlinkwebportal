using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MedLinkPortal.Services
{
    public interface IMessageValidationService
    {
        (bool IsValid, string ErrorMessage) ValidateMessage(string? message);
    }

    public class MessageValidationService : IMessageValidationService
    {
        public const string DefaultBlockedMessage =
            "Sharing phone numbers or personal contact details is not allowed for your safety and privacy.";

        private static readonly Regex MessagingLinkRegex = new(
            @"(?:https?://)?(?:www\.)?(?:wa\.me|api\.whatsapp\.com|chat\.whatsapp\.com|whatsapp\.com|t\.me|telegram\.me)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DateLikeRegex = new(
            @"^(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{2,4})$",
            RegexOptions.Compiled);

        // Matches candidate digit sequences separated by spaces, dashes, dots, underscores, parentheses, commas, pipes, asterisks
        private static readonly Regex CandidateDigitSpanRegex = new(
            @"(?:\+|00)?\d(?:[\s\-\.\(\)_,*|]*\d){6,}",
            RegexOptions.Compiled);

        // Matches explicit mobile prefixes with 7+ digits even if slash-separated
        private static readonly Regex ExplicitPhonePrefixRegex = new(
            @"(?:\+92|0092|92|03)\s*[-./()]?\s*\d{2,3}\s*[-./()]?\s*\d{4,}",
            RegexOptions.Compiled);

        private static readonly Dictionary<string, string> NumberWords = new(StringComparer.OrdinalIgnoreCase)
        {
            // English
            ["zero"] = "0",
            ["one"] = "1",
            ["two"] = "2",
            ["three"] = "3",
            ["four"] = "4",
            ["five"] = "5",
            ["six"] = "6",
            ["seven"] = "7",
            ["eight"] = "8",
            ["nine"] = "9",
            // Roman Urdu
            ["sifar"] = "0",
            ["sifr"] = "0",
            ["ek"] = "1",
            ["aik"] = "1",
            ["do"] = "2",
            ["teen"] = "3",
            ["chaar"] = "4",
            ["char"] = "4",
            ["paanch"] = "5",
            ["panch"] = "5",
            ["chay"] = "6",
            ["che"] = "6",
            ["chhe"] = "6",
            ["saat"] = "7",
            ["sat"] = "7",
            ["aath"] = "8",
            ["ath"] = "8",
            ["nau"] = "9",
            ["no"] = "9"
        };

        public (bool IsValid, string ErrorMessage) ValidateMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return (true, string.Empty);
            }

            var normalized = NormalizeUnicodeDigits(message);

            // 1. Block WhatsApp / Telegram contact links
            if (MessagingLinkRegex.IsMatch(normalized))
            {
                return (false, DefaultBlockedMessage);
            }

            // 2. Explicit phone prefixes (+92, 0092, 03xx, etc.)
            if (ExplicitPhonePrefixRegex.IsMatch(normalized))
            {
                return (false, DefaultBlockedMessage);
            }

            // 3. Obfuscated / spaced / dotted / dashed digit sequences
            foreach (Match match in CandidateDigitSpanRegex.Matches(normalized))
            {
                var raw = match.Value.Trim();
                if (DateLikeRegex.IsMatch(raw))
                {
                    continue;
                }

                var digitsOnly = ExtractDigits(raw);
                if (digitsOnly.Length >= 8)
                {
                    return (false, DefaultBlockedMessage);
                }

                // 7 digits starting with 03, +, 00 or 3xx
                if (digitsOnly.Length == 7 &&
                    (raw.StartsWith("+") || digitsOnly.StartsWith("03") || digitsOnly.StartsWith("00")))
                {
                    return (false, DefaultBlockedMessage);
                }
            }

            // 4. Spoken / word-based numbers (e.g. "zero three zero zero one two three..." or "03 double zero...")
            if (ContainsSpokenPhoneNumber(normalized))
            {
                return (false, DefaultBlockedMessage);
            }

            return (true, string.Empty);
        }

        private static string NormalizeUnicodeDigits(string input)
        {
            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                if (ch >= '\u0660' && ch <= '\u0669')
                {
                    sb.Append((char)('0' + (ch - '\u0660')));
                }
                else if (ch >= '\u06F0' && ch <= '\u06F9')
                {
                    sb.Append((char)('0' + (ch - '\u06F0')));
                }
                else
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }

        private static string ExtractDigits(string input)
        {
            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                if (char.IsDigit(ch))
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }

        private static bool ContainsSpokenPhoneNumber(string input)
        {
            var tokens = Regex.Split(input.ToLowerInvariant(), @"[\s\-,.;:!?/\\()\[\]{}'""]+");
            int currentDigits = 0;
            int wordTokenCount = 0;
            int pendingMultiplier = 1;

            foreach (var token in tokens)
            {
                if (string.IsNullOrEmpty(token)) continue;

                if (token == "double")
                {
                    pendingMultiplier = 2;
                    continue;
                }
                if (token == "triple")
                {
                    pendingMultiplier = 3;
                    continue;
                }

                if (NumberWords.TryGetValue(token, out _))
                {
                    currentDigits += pendingMultiplier;
                    wordTokenCount++;
                    pendingMultiplier = 1;
                }
                else if (token == "oh" && currentDigits > 0)
                {
                    currentDigits += pendingMultiplier;
                    wordTokenCount++;
                    pendingMultiplier = 1;
                }
                else if (IsAllDigits(token))
                {
                    currentDigits += token.Length * pendingMultiplier;
                    pendingMultiplier = 1;
                }
                else
                {
                    if (currentDigits >= 7 && wordTokenCount >= 2)
                    {
                        return true;
                    }
                    currentDigits = 0;
                    wordTokenCount = 0;
                    pendingMultiplier = 1;
                }

                if (currentDigits >= 7 && wordTokenCount >= 2)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsAllDigits(string token)
        {
            foreach (var ch in token)
            {
                if (!char.IsDigit(ch)) return false;
            }
            return token.Length > 0;
        }
    }
}

