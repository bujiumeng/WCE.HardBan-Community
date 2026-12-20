using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

namespace WceHardBan
{
    internal static class LocalFile
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        // 在原文件同目录完成写入。写入或替换失败时保留原文件，由调用方记录并处理异常。
        static void Commit(string path, Action<string> write)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                write(temp);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        internal static void WriteAllLines(string path, IEnumerable<string> lines)
        {
            Commit(path, temp => File.WriteAllLines(temp, lines, Utf8));
        }
        internal static void WriteAllText(string path, string text)
        {
            Commit(path, temp => File.WriteAllText(temp, text, Utf8));
        }
        internal static void Copy(string source, string destination)
        {
            Commit(destination, temp => File.Copy(source, temp, false));
        }
        internal static string OneLine(string s)
        {
            return (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        }
    }
}
