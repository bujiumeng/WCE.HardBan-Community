using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 房间名富文本工具：逐字颜色插值渐变 + 标签剥离。
    /// UOS 的 Name 字段仍只收纯文本，颜色写进 customProperties["roomName"]，所以这里不再受 60 字节限制；
    /// 但如果 customProperties 也有长度上限，仍按 UTF-8 字节预算自动降级：逐字渐变 → 分段渐变 → 整名单色 → 纯文本。
    /// </summary>
    internal static class RoomNameText
    {
        // 明亮、显眼、在浅色和深色底上都够跳的七色循环
        static readonly string[] Palette =
        {
            "FF3B30", // 红
            "FF9F0A", // 橙
            "FFE81A", // 黄
            "37E86B", // 绿
            "00E5FF", // 青
            "2E7BFF", // 蓝
            "C24DFF", // 紫
        };

        // 颜色写 customProperties 而不是 UOS Name，给逐字标签留出空间；9 个字约 214 字节。
        const int MaxPublishedBytes = 400;

        static readonly Regex TagRegex = new Regex(
            @"</?(?:color|b|i|size|material|quad)(?:=[^>]*)?>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static string Strip(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return TagRegex.Replace(s, string.Empty).Trim();
        }

        internal static string Limit(string name, int length)
        {
            if (string.IsNullOrEmpty(name) || length <= 0) return "";
            name = name.Replace("\r", "").Replace("\n", "").Replace("\t", " ").Trim();
            var sb = new StringBuilder(System.Math.Min(length, name.Length));
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(name);
            while (e.MoveNext())
            {
                var part = e.GetTextElement();
                if (sb.Length + part.Length > length) break;
                if (part.Length == 1 && (char.IsSurrogate(part[0]) || char.IsControl(part[0]))) continue;
                sb.Append(part);
            }
            return sb.ToString().Trim();
        }

        internal static string Decorate(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;

            var elements = SplitTextElements(plain);
            if (elements.Count == 0) return plain;

            // 1) 逐字彩色：短名字仍然保留原来的逐字渐变观感
            string perChar = BuildPerChar(elements);
            string perCharBold = "<b>" + perChar + "</b>";
            if (Bytes(perCharBold) <= MaxPublishedBytes) return perCharBold;
            if (Bytes(perChar) <= MaxPublishedBytes) return perChar;

            // 2) 分段彩色：把名字尽量均分成 N 段，每段一个颜色
            int maxGroups = System.Math.Min(elements.Count, Palette.Length);
            for (int groups = maxGroups; groups >= 2; groups--)
            {
                string grouped = BuildGroups(elements, groups);
                string groupedBold = "<b>" + grouped + "</b>";
                if (Bytes(groupedBold) <= MaxPublishedBytes) return groupedBold;
                if (Bytes(grouped) <= MaxPublishedBytes) return grouped;
            }

            // 3) 整名单色 + 粗体
            string color = PickColor(plain);
            string singleBold = "<b><color=#" + color + ">" + plain + "</color></b>";
            if (Bytes(singleBold) <= MaxPublishedBytes) return singleBold;

            // 4) 整名单色，不加粗
            string single = "<color=#" + color + ">" + plain + "</color>";
            if (Bytes(single) <= MaxPublishedBytes) return single;

            // 5) 名字太长，彩色标签一定超限；宁可保留完整纯文本，也不能让建房被拒
            return plain;
        }

        static List<string> SplitTextElements(string plain)
        {
            var list = new List<string>();
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(plain);
            while (e.MoveNext())
            {
                string el = e.Current as string ?? e.GetTextElement();
                if (el == "\n" || el == "\r") continue;
                list.Add(el);
            }
            return list;
        }

        static string BuildPerChar(List<string> elements)
        {
            var sb = new StringBuilder(elements.Count * 24 + 8);
            for (int i = 0; i < elements.Count; i++)
            {
                sb.Append("<color=#").Append(Palette[i % Palette.Length]).Append('>');
                sb.Append(elements[i]);
                sb.Append("</color>");
            }
            return sb.ToString();
        }

        static string BuildGroups(List<string> elements, int groups)
        {
            var sb = new StringBuilder(elements.Count * 8 + groups * 24);
            int total = elements.Count;
            for (int g = 0; g < groups; g++)
            {
                int start = g * total / groups;
                int end = (g + 1) * total / groups;
                if (start >= end) continue;
                sb.Append("<color=#").Append(Palette[g % Palette.Length]).Append('>');
                for (int i = start; i < end; i++) sb.Append(elements[i]);
                sb.Append("</color>");
            }
            return sb.ToString();
        }

        static string PickColor(string plain)
        {
            // 稳定选色：同一个房名每次都是同一个颜色，不会来回跳
            uint h = 2166136261u;
            foreach (char c in plain)
            {
                h ^= c;
                h *= 16777619u;
            }
            return Palette[h % (uint)Palette.Length];
        }

        static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);
    }
}

