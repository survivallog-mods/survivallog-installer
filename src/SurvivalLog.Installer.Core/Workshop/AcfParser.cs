using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using SurvivalLog.Installer.Core.Steam;

namespace SurvivalLog.Installer.Core.Workshop
{
    public static class AcfParser
    {
        private enum TokenKind { End, Error, OpenBrace, CloseBrace, Text }

        public static Dictionary<string, AcfWorkshopItem> ParseInstalledItems(
            string acfContent,
            IList<string> warnings = null)
        {
            var result = new Dictionary<string, AcfWorkshopItem>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(acfContent))
            {
                return result;
            }

            var cursor = new Cursor(acfContent, warnings);
            while (true)
            {
                var kind = cursor.NextToken(out var key);
                if (kind == TokenKind.End || kind == TokenKind.Error)
                {
                    break;
                }

                if (kind != TokenKind.Text)
                {
                    cursor.Warn($"ACF 文件根节点存在意外的符号 '{(kind == TokenKind.OpenBrace ? "{" : "}")}'。");
                    if (kind == TokenKind.OpenBrace && !cursor.SkipBlock())
                    {
                        break;
                    }

                    continue;
                }

                var valKind = cursor.NextToken(out _);
                if (valKind == TokenKind.OpenBrace)
                {
                    var ok = string.Equals(key, "AppWorkshop", StringComparison.OrdinalIgnoreCase)
                        ? ParseAppWorkshop(cursor, result)
                        : cursor.SkipBlock();
                    if (!ok)
                    {
                        break;
                    }
                }
                else if (valKind != TokenKind.Text)
                {
                    if (valKind != TokenKind.Error)
                    {
                        cursor.Warn($"ACF 文件根节点键 '{key}' 缺少块或值。");
                    }

                    break;
                }
            }

            return result;
        }

        public static Dictionary<string, AcfWorkshopItem> TryReadFromWorkshopContentDir(
            string workshopAppContentDir,
            IList<string> warnings = null)
        {
            var empty = new Dictionary<string, AcfWorkshopItem>(StringComparer.OrdinalIgnoreCase);
            if (!SteamLocator.TryNormalizePath(workshopAppContentDir, out var normalizedDir))
            {
                return empty;
            }

            var appId = Path.GetFileName(normalizedDir);
            var contentDir = Path.GetDirectoryName(normalizedDir);
            var workshopDir = string.IsNullOrEmpty(contentDir) ? null : Path.GetDirectoryName(contentDir);
            if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(workshopDir))
            {
                return empty;
            }

            var acfPath = Path.Combine(workshopDir, $"appworkshop_{appId}.acf");
            if (!File.Exists(acfPath))
            {
                return empty;
            }

            try
            {
                return ParseInstalledItems(File.ReadAllText(acfPath, Encoding.UTF8), warnings);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                warnings?.Add($"读取工坊 ACF 文件失败 '{acfPath}': {ex.Message}");
                return empty;
            }
        }

        private static bool ParseAppWorkshop(Cursor cursor, Dictionary<string, AcfWorkshopItem> result) =>
            cursor.ReadBlock(
                "AppWorkshop 块",
                key => string.Equals(key, "WorkshopItemsInstalled", StringComparison.OrdinalIgnoreCase)
                    ? ParseInstalledItemsBlock(cursor, result)
                    : cursor.SkipBlock(),
                (_, __) => { });

        private static bool ParseInstalledItemsBlock(Cursor cursor, Dictionary<string, AcfWorkshopItem> result) =>
            cursor.ReadBlock(
                "WorkshopItemsInstalled 块",
                workshopId =>
                {
                    var item = new AcfWorkshopItem { WorkshopId = workshopId.Trim() };
                    var ok = cursor.ReadBlock(
                        $"条目 '{workshopId}'",
                        _ => cursor.SkipBlock(),
                        (propKey, propVal) => ApplyItemField(item, propKey, propVal, cursor));
                    if (ok && !string.IsNullOrWhiteSpace(item.WorkshopId)) result[item.WorkshopId] = item;
                    return ok;
                },
                (workshopId, _) => cursor.Warn($"ACF 文件 WorkshopItemsInstalled 项 '{workshopId}' 不是对象块。"));

        private static void ApplyItemField(AcfWorkshopItem item, string key, string value, Cursor cursor)
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (string.Equals(key, "manifest", StringComparison.OrdinalIgnoreCase)) item.Manifest = trimmed;
            else if (string.Equals(key, "timeupdated", StringComparison.OrdinalIgnoreCase)) item.TimeUpdated = ParseLongField(item.WorkshopId, "timeupdated", trimmed, cursor);
            else if (string.Equals(key, "size", StringComparison.OrdinalIgnoreCase)) item.Size = ParseLongField(item.WorkshopId, "size", trimmed, cursor);
        }

        private static long ParseLongField(string workshopId, string fieldName, string raw, Cursor cursor)
        {
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            if (raw.Length > 0) cursor.Warn($"ACF 条目 '{workshopId}' 的 {fieldName} 无效：'{raw}'。");
            return 0;
        }

        private sealed class Cursor
        {
            private readonly string _content;
            private readonly IList<string> _warnings;
            private int _pos;

            public Cursor(string content, IList<string> warnings)
            {
                _content = content;
                _warnings = warnings;
            }

            public void Warn(string message) => _warnings?.Add(message);

            public bool ReadBlock(string label, Func<string, bool> onSubBlock, Action<string, string> onPair)
            {
                while (true)
                {
                    var kind = NextToken(out var key);
                    if (kind == TokenKind.CloseBrace) return true;
                    if (kind == TokenKind.Error) return false;
                    if (kind == TokenKind.End)
                    {
                        Warn($"ACF 文件 {label} 缺少右花括号 '}}'。");
                        return false;
                    }

                    if (kind != TokenKind.Text)
                    {
                        Warn($"ACF 文件 {label} 存在意外的 '{{'。");
                        if (!SkipBlock()) return false;
                        continue;
                    }

                    var valKind = NextToken(out var val);
                    if (valKind == TokenKind.OpenBrace)
                    {
                        if (!onSubBlock(key)) return false;
                    }
                    else if (valKind == TokenKind.Text)
                    {
                        onPair(key, val);
                    }
                    else if (valKind == TokenKind.CloseBrace)
                    {
                        Warn($"ACF 文件 {label} 键 '{key}' 缺少值。");
                        return false;
                    }
                    else
                    {
                        if (valKind == TokenKind.End) Warn($"ACF 文件 {label} 在键 '{key}' 处意外结束。");
                        return false;
                    }
                }
            }

            public bool SkipBlock()
            {
                var depth = 1;
                while (depth > 0)
                {
                    var kind = NextToken(out _);
                    if (kind == TokenKind.Error) return false;
                    if (kind == TokenKind.End)
                    {
                        Warn("ACF 文件嵌套块缺少右花括号 '}'。");
                        return false;
                    }

                    if (kind == TokenKind.OpenBrace) depth++;
                    else if (kind == TokenKind.CloseBrace) depth--;
                }

                return true;
            }

            public TokenKind NextToken(out string value)
            {
                value = null;
                var len = _content.Length;
                while (_pos < len)
                {
                    var c = _content[_pos];
                    if (char.IsWhiteSpace(c)) { _pos++; continue; }
                    if (c == '/' && _pos + 1 < len && _content[_pos + 1] == '/')
                    {
                        _pos += 2;
                        while (_pos < len && _content[_pos] != '\n' && _content[_pos] != '\r') _pos++;
                        continue;
                    }

                    break;
                }

                if (_pos >= len) return TokenKind.End;
                var ch = _content[_pos];
                if (ch == '{') { _pos++; return TokenKind.OpenBrace; }
                if (ch == '}') { _pos++; return TokenKind.CloseBrace; }
                if (ch == '"') return ReadQuotedToken(out value);

                var start = _pos;
                while (_pos < len
                    && !char.IsWhiteSpace(_content[_pos])
                    && _content[_pos] != '{'
                    && _content[_pos] != '}'
                    && _content[_pos] != '"'
                    && !(_content[_pos] == '/' && _pos + 1 < len && _content[_pos + 1] == '/'))
                {
                    _pos++;
                }

                value = _content.Substring(start, _pos - start);
                return TokenKind.Text;
            }

            private TokenKind ReadQuotedToken(out string value)
            {
                value = null;
                _pos++;
                var sb = new StringBuilder();
                while (_pos < _content.Length)
                {
                    var cur = _content[_pos++];
                    if (cur == '"') { value = sb.ToString(); return TokenKind.Text; }
                    if (cur == '\\')
                    {
                        if (_pos >= _content.Length)
                        {
                            Warn("ACF 文件中存在未闭合的转义序列。");
                            return TokenKind.Error;
                        }

                        var next = _content[_pos++];
                        if (next != '\\' && next != '"') sb.Append('\\');
                        sb.Append(next);
                        continue;
                    }

                    sb.Append(cur);
                }

                Warn("ACF 文件中存在未闭合的引号。");
                return TokenKind.Error;
            }
        }
    }
}
