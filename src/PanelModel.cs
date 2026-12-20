using System;
using System.Globalization;
using System.Text;

namespace WceHardBan
{
    internal static class PanelModel
    {
        internal const int PageSize = 6;
        internal const float Width = 1188f, Height = 752f;

        internal static float Fit(int width,int height)
        {
            float space = Math.Min(Math.Max(1,width-24) / Width,Math.Max(1,height-24) / Height);
            float usual = Math.Max(.9f,Math.Min(width / 1560f,height / 940f));
            return Math.Max(.01f,Math.Min(space,usual));
        }

        internal static string Line(string value,int max = 90)
        {
            if (string.IsNullOrEmpty(value) || max <= 0) return "";
            var b = new StringBuilder(Math.Min(value.Length,max));
            for (int i=0;i<value.Length;i++)
            {
                char c=value[i];
                if (char.IsControl(c)) c=' ';
                if (c=='\u200B' || c=='\uFEFF' || c=='\u200E' || c=='\u200F'
                    || (c>='\u202A' && c<='\u202E') || (c>='\u2066' && c<='\u2069')) continue;
                if (b.Length >= max) { b.Append('…'); break; }
                if (char.IsHighSurrogate(c))
                {
                    if (i+1<value.Length && char.IsLowSurrogate(value[i+1])) b.Append(c).Append(value[++i]);
                    continue;
                }
                if (!char.IsLowSurrogate(c)) b.Append(c);
            }
            return b.ToString().Trim();
        }

        internal static bool Match(string query, string a, string b=null, string c=null, string d=null)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            query=query.Trim();
            return Has(a,query) || Has(b,query) || Has(c,query) || Has(d,query);
        }
        static bool Has(string value,string query) => value != null && value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        internal static int Pages(int count) => Math.Max(1,(count+PageSize-1)/PageSize);
        internal static int Page(int index,int count) => Math.Min(Math.Max(0,index),Pages(count)-1);
        internal static bool TryNumber(string text,out float number)
        {
            string v=(text ?? "").Trim().Replace('，','.').Replace(',','.').Replace('。','.');
            return float.TryParse(v,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out number)
                && !float.IsInfinity(number) && !float.IsNaN(number) && number>=0;
        }

        internal sealed class Confirmation
        {
            internal readonly string Title, Detail, Label;
            internal readonly bool Danger;
            readonly float _opened;
            readonly Func<bool> _valid;
            readonly Action _action;
            bool _used;

            internal Confirmation(string title, string detail, string label, float now, Func<bool> valid, Action action, bool danger)
            {
                Title=title;Detail=detail;Label=label;_opened=now;_valid=valid;_action=action;Danger=danger;
            }

            internal bool Expired(float now) => _used || now<_opened || now-_opened>=20f;
            internal bool Confirm(float now)
            {
                if (Expired(now) || now-_opened<.2f) return false;
                _used=true;
                if (_valid == null || !_valid() || _action == null) return false;
                _action();
                return true;
            }
        }
    }
}
