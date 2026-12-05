using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Format rules of the game's license plates.
    /// <para>
    /// 规则逆向自社区工具 <c>TS-SE-Tool</c> 的 <c>CustomClasses/SCSLicensePlate.cs</c>：
    /// 车牌由「文本部分 + '|' + 国家码」组成；HTML 占位车牌只允许 12 个标签；
    /// <c>&lt;/align&gt;</c>、<c>&lt;/font&gt;</c> 等是状态复位标签，改坏它们会让游戏
    /// 解析车牌失败（game.log: "Failed to decompose license plate:"）。
    /// </para>
    /// </summary>
    public static class LicensePlateRules
    {
        /// <summary>
        /// The tag names the game uses in license plate placeholders.
        /// <para>
        /// 闭合标签与自闭合标签都在列；未列出的标签名一律视为非法标记。
        /// </para>
        /// </summary>
        public static readonly string[] AllowedTags =
        {
            "offset", "img", "font", "/font", "color", "align", "/align",
            "ret", "sup", "/sup", "sub", "/sub"
        };

        /// <summary>Tags that must appear in matching pairs.</summary>
        private static readonly string[] PairedTags = { "align", "font", "sup", "sub" };

        private static readonly Regex TagRegex = new Regex("</?([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);

        /// <summary>
        /// Whether the plate can be read by the game: exactly one <c>|</c>, a
        /// non-empty country code, only known tags and balanced tag pairs.
        /// </summary>
        public static bool IsValidLicensePlate(string plate)
        {
            if (string.IsNullOrEmpty(plate)) return false;

            int first = plate.IndexOf('|');
            int last = plate.LastIndexOf('|');
            if (first < 0 || first != last) return false;

            string country = plate.Substring(first + 1).Trim();
            if (country.Length == 0) return false;

            string body = plate.Substring(0, first);
            if (!HasOnlyAllowedTags(body)) return false;
            if (!HasPairedTags(body)) return false;

            return true;
        }

        /// <summary>Whether every tag of the body is one of the allowed tags.</summary>
        public static bool HasOnlyAllowedTags(string body)
        {
            if (string.IsNullOrEmpty(body)) return true;

            foreach (Match match in TagRegex.Matches(body))
            {
                string name = match.Groups[1].Value;
                bool allowed = false;
                foreach (string tag in AllowedTags)
                {
                    if (string.Equals(name, tag, StringComparison.OrdinalIgnoreCase))
                    {
                        allowed = true;
                        break;
                    }
                }
                if (!allowed) return false;
            }

            return true;
        }

        /// <summary>Whether the closing tags have their opening counterpart.</summary>
        public static bool HasPairedTags(string body)
        {
            if (string.IsNullOrEmpty(body)) return true;

            foreach (string tag in PairedTags)
            {
                // 开标签可能带属性（如 <align right=148>），闭标签没有属性。
                int open = Regex.Matches(body, "<" + tag + "(\\s[^>]*)?>").Count;
                int close = Regex.Matches(body, "</" + tag + ">").Count;
                if (open != close) return false;
            }

            return true;
        }

        /// <summary>
        /// The readable text of a plate — everything outside the HTML tags and
        /// before the country separator.
        /// <para>
        /// 可见文字的位置不固定：卢森堡型在标签之间，法国型在标签之前。
        /// </para>
        /// </summary>
        public static string GetVisibleText(string plate)
        {
            if (string.IsNullOrEmpty(plate)) return string.Empty;

            int pipe = plate.IndexOf('|');
            string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;

            var sb = new System.Text.StringBuilder();
            bool inTag = false;
            foreach (char c in body)
            {
                if (c == '<')
                {
                    inTag = true;
                    continue;
                }
                if (c == '>')
                {
                    inTag = false;
                    continue;
                }
                if (!inTag) sb.Append(c);
            }

            return sb.ToString().Trim();
        }

        /// <summary>
        /// Produces a plate that differs from <paramref name="plate"/> only in
        /// its visible text: every byte inside the tags and the country code is
        /// kept.
        /// </summary>
        /// <param name="plate">The plate to change.</param>
        /// <param name="isTaken">Predicate telling whether a candidate is already used.</param>
        /// <returns>The new plate, or null when no unique variant could be built.</returns>
        public static string MutateVisibleText(string plate, Func<string, bool> isTaken)
        {
            if (!IsValidLicensePlate(plate)) return null;

            int pipe = plate.IndexOf('|');
            string body = plate.Substring(0, pipe);
            string suffix = plate.Substring(pipe);

            // 可见文字里的最后一个字母/数字（标签内与国家码都不动）。
            int position = -1;
            bool inTag = false;
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (c == '<')
                {
                    inTag = true;
                    continue;
                }
                if (c == '>')
                {
                    inTag = false;
                    continue;
                }
                if (!inTag && IsAsciiAlphaNumeric(c)) position = i;
            }

            if (position < 0) return null; // 纯图片车牌没有可改的文字

            char original = body[position];
            for (int delta = 1; delta < 36; delta++)
            {
                char candidate = NextAlphanumeric(original, delta);
                if (candidate == original) continue;

                string newBody = body.Substring(0, position) + candidate + body.Substring(position + 1);
                string newPlate = newBody + suffix;
                if (isTaken == null || !isTaken(newPlate)) return newPlate;
            }

            return null;
        }

        /// <summary>Whether the character is an ASCII letter or digit.</summary>
        private static bool IsAsciiAlphaNumeric(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'z') ||
                   (c >= 'A' && c <= 'Z');
        }

        /// <summary>The next letter or digit in the editor's ordering.</summary>
        private static char NextAlphanumeric(char c, int delta)
        {
            if (c >= '0' && c <= '9') return (char)('0' + ((c - '0' + delta) % 10));
            if (c >= 'a' && c <= 'z') return (char)('a' + ((c - 'a' + delta) % 26));
            if (c >= 'A' && c <= 'Z') return (char)('A' + ((c - 'A' + delta) % 26));
            return c;
        }
    }
}
