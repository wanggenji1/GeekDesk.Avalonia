using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using GeekDesk.ViewModel;
using SkiaSharp;

namespace GeekDesk.App.Services
{
    /// <summary>远程/本地图标库中的一项：Name 为图标名，Path 为 SVG path 的 d 数据，Category 为用户自定义分类。</summary>
    public sealed class CustomIconEntry
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Category { get; set; }
    }

    /// <summary>
    /// 自定义图标源加载器：支持多个源（URL 或本地 svg/js/json 字体文件），
    /// 每个源由用户自定义 Category 分类；iconfont.js 用 symbol+path，直接 JSON 用 name/path。
    /// </summary>
    public static class CustomIconLoader
    {
        /// <summary>兼容旧版：单一 URL 对（svg + json）。</summary>
        public static async Task<List<CustomIconEntry>> LoadAsync(
            string svgUrl, string jsonUrl, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(svgUrl))
                throw new ArgumentException("SVG 图标地址不能为空", nameof(svgUrl));

            string svgJs = await ReadTextAsync(svgUrl, ct);
            string json = null;
            if (!string.IsNullOrWhiteSpace(jsonUrl))
                json = await ReadTextAsync(jsonUrl, ct);
            return Parse(svgJs, json, null);
        }

        /// <summary>新接口：按用户配置的多个源加载，每个源带自定义分类。</summary>
        public static async Task<List<CustomIconEntry>> LoadAllAsync(
            IEnumerable<CustomIconSource> sources, CancellationToken ct = default)
        {
            var result = new List<CustomIconEntry>();
            if (sources == null) return result;
            foreach (var src in sources)
            {
                if (src == null || !src.Enabled || string.IsNullOrWhiteSpace(src.Location)) continue;
                try
                {
                    string location = src.Location.Trim();
                    // ttf/otf 字体文件：SkiaSharp 可提取字形轮廓（woff/woff2 不支持）。
                    // NameMap 可填 CSS（.xxx::before{content:"\fxxx"}）或 iconfont.json 做名字→码点映射；
                    // 没有映射时扫描私有区 E000-F8FF，按 U+Fxxx 命名。
                    if (IsFontLocation(location))
                    {
                        byte[] fontBytes = await ReadBytesAsync(location, ct);
                        string mapText = null;
                        if (!string.IsNullOrWhiteSpace(src.NameMap))
                            mapText = await ReadTextAsync(src.NameMap, ct);
                        result.AddRange(ParseFont(fontBytes, mapText, src.Category));
                        continue;
                    }
                    // CSS 字体样式表（bootstrap-icons.min.css 等）本身没有 <path>，
                    // 但同包通常提供 <symbol><path> 的 SVG sprite，自动切换过去复用现有解析。
                    if (IsCssLocation(location))
                    {
                        string css = await ReadTextAsync(location, ct);
                        string sprite = ResolveIconFontSpriteUrl(location, css);
                        if (sprite == null)
                            throw new FormatException("该 CSS 是字体定义（无图标 path），不是图标字体样式表，无法提取图标");
                        location = sprite;
                    }
                    string main = await ReadTextAsync(location, ct);
                    string names = null;
                    if (!string.IsNullOrWhiteSpace(src.NameMap))
                        names = await ReadTextAsync(src.NameMap, ct);
                    result.AddRange(Parse(main, names, src.Category));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[CustomIconLoader] 源 " + src.Location + " 加载失败: " + ex.Message);
                }
            }
            return result;
        }

        private static bool IsCssLocation(string location) =>
            location.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
            || location.IndexOf(".css?", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsFontLocation(string location) =>
            location.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
            || location.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)
            || location.IndexOf(".ttf?", StringComparison.OrdinalIgnoreCase) >= 0
            || location.IndexOf(".otf?", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// 从 ttf/otf 字体提取图标轮廓。SkiaSharp 的 GetGlyphPath 输出已是 y 向下的屏幕坐标系，
        /// ToSvgPathData 可直接交给 Avalonia StreamGeometry（无需翻转）。
        /// NameMap 提供名字→码点映射（CSS ::before 或 iconfont JSON）时按名字命名；
        /// 否则扫描私有区 E000-F8FF，按 U+Fxxx 命名（上限 3000 个）。
        /// </summary>
        internal static List<CustomIconEntry> ParseFont(byte[] fontBytes, string nameMap, string category)
        {
            if (fontBytes == null || fontBytes.Length == 0)
                throw new FormatException("字体文件为空");
            using var ms = new MemoryStream(fontBytes);
            using var typeface = SKTypeface.FromStream(ms);
            if (typeface == null)
                throw new FormatException("无法加载字体：仅支持 ttf/otf，woff/woff2 不受 SkiaSharp 支持");
            using var font = new SKFont(typeface, 1000);
            var list = new List<CustomIconEntry>();
            var map = ParseCodePointMap(nameMap);
            if (map.Count > 0)
            {
                foreach (var kv in map.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string d = GlyphPath(font, kv.Value);
                    if (d != null)
                        list.Add(new CustomIconEntry { Name = kv.Key, Path = d, Category = category });
                }
            }
            else
            {
                for (int cp = 0xE000; cp <= 0xF8FF && list.Count < 3000; cp++)
                {
                    string d = GlyphPath(font, cp);
                    if (d != null)
                        list.Add(new CustomIconEntry { Name = "U+" + cp.ToString("X4"), Path = d, Category = category });
                }
            }
            if (list.Count == 0)
                throw new FormatException("字体中没有可提取的图标轮廓（私有区 E000-F8FF）");
            return list;
        }

        private static string GlyphPath(SKFont font, int codePoint)
        {
            try
            {
                ushort glyph = font.GetGlyph(codePoint);
                if (glyph == 0) return null;
                using var p = font.GetGlyphPath(glyph);
                if (p == null) return null;
                string d = p.ToSvgPathData();
                return string.IsNullOrWhiteSpace(d) ? null : d;
            }
            catch { return null; }
        }

        /// <summary>解析 CSS（.xxx::before{content:"\f030"} 或 Font Awesome 6 .xxx{--fa:"\f030"}）及 iconfont JSON 为 名字→码点。</summary>
        internal static Dictionary<string, int> ParseCodePointMap(string text)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return map;
            foreach (Match m in Regex.Matches(text, @"\.([A-Za-z][\w-]*)\s*::?before\s*\{([^}]*)\}"))
            {
                Match c = Regex.Match(m.Groups[2].Value, @"content\s*:\s*""\\([0-9a-fA-F]{4,6})");
                if (!c.Success) continue;
                map[m.Groups[1].Value] = Convert.ToInt32(c.Groups[1].Value, 16);
            }
            // Font Awesome 6/7 风格：.fa-camera{--fa:"\f030"}（不用 ::before content）
            foreach (Match m in Regex.Matches(text, @"\.([A-Za-z][\w-]*)\s*\{[^}]*--fa\s*:\s*""\\([0-9a-fA-F]{2,6})"))
            {
                map[m.Groups[1].Value] = Convert.ToInt32(m.Groups[2].Value, 16);
            }
            if (map.Count > 0) return map;
            try
            {
                using var doc = JsonDocument.Parse(text);
                JsonElement arr = doc.RootElement;
                if (arr.ValueKind == JsonValueKind.Object && arr.TryGetProperty("glyphs", out var g)) arr = g;
                if (arr.ValueKind != JsonValueKind.Array) return map;
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    string name = null;
                    string code = null;
                    if (el.TryGetProperty("name", out var n1) && n1.ValueKind == JsonValueKind.String) name = n1.GetString();
                    else if (el.TryGetProperty("font_class", out var n2) && n2.ValueKind == JsonValueKind.String) name = n2.GetString();
                    if (el.TryGetProperty("unicode", out var u1)) code = U1AsString(u1);
                    else if (el.TryGetProperty("codepoint", out var u2)) code = U1AsString(u2);
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code)) continue;
                    if (code.StartsWith("\\")) code = code.Substring(1);
                    if (int.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                        map[name] = cp;
                }
            }
            catch { }
            return map;
        }

        private static string U1AsString(JsonElement el) =>
            el.ValueKind == JsonValueKind.Number ? el.GetInt32().ToString("X") : el.GetString();

        /// <summary>
        /// CSS 图标字体（如 bootstrap-icons.min.css）本身只有 @font-face + 码点映射，
        /// 没有可绘制的 <path>。同包通常提供同名 SVG sprite（bootstrap-icons.svg），
        /// 里面是 &lt;symbol id="..."&gt;&lt;path d="..."&gt;，可直接走现有解析。
        /// 返回 null 表示这是普通文字字体 CSS（如 Roboto），不能当图标源。
        /// </summary>
        internal static string ResolveIconFontSpriteUrl(string cssUrl, string css)
        {
            if (string.IsNullOrWhiteSpace(css)) return null;
            if (css.IndexOf("bootstrap-icons", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var uri = cssUrl.Split('?')[0];
                // .../font/bootstrap-icons.min.css -> .../bootstrap-icons.svg（包根 sprite）
                int slash = uri.LastIndexOf('/');
                if (slash < 0) return null;
                string baseUrl = uri.Substring(0, slash + 1);
                if (baseUrl.EndsWith("/font/", StringComparison.OrdinalIgnoreCase))
                    baseUrl = baseUrl.Substring(0, baseUrl.Length - "/font/".Length) + "/";
                return baseUrl + "bootstrap-icons.svg";
            }
            // 其它图标字体 CSS（如 iconfont.css）若同目录有同名 .svg sprite 也可尝试
            if (css.IndexOf("@font-face", StringComparison.OrdinalIgnoreCase) >= 0
                && css.IndexOf("::before", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var uri = cssUrl.Split('?')[0];
                int slash = uri.LastIndexOf('/');
                if (slash < 0) return null;
                string name = System.IO.Path.GetFileNameWithoutExtension(uri);
                if (name.EndsWith(".min", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - 4);
                return uri.Substring(0, slash + 1) + name + ".svg";
            }
            return null;
        }

        private static async Task<string> ReadTextAsync(string location, CancellationToken ct)
        {
            if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile)
                return File.ReadAllText(uri.LocalPath);
            if (location.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
                return await http.GetStringAsync(location, ct);
            }
            // 本地路径：svg/js/json 字体文件
            return File.ReadAllText(location);
        }

        private static async Task<byte[]> ReadBytesAsync(string location, CancellationToken ct)
        {
            if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile)
                return File.ReadAllBytes(uri.LocalPath);
            if (location.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
                return await http.GetByteArrayAsync(location, ct);
            }
            return File.ReadAllBytes(location);
        }

        public static List<CustomIconEntry> Parse(string svgJs, string json, string category)
        {
            if (string.IsNullOrWhiteSpace(svgJs))
                throw new FormatException("图标源内容为空");

            int start = svgJs.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
            int end = start < 0 ? -1 : svgJs.IndexOf("</svg>", start, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end < 0)
                throw new FormatException("内容中未找到 <svg>...</svg> 节点");

            string svg = svgJs.Substring(start, end + "</svg>".Length - start);
            XDocument doc;
            try { doc = XDocument.Parse(svg); }
            catch (Exception ex) { throw new FormatException("SVG 解析失败：" + ex.Message, ex); }

            XNamespace ns = doc.Root.Name.Namespace;
            var symbols = doc.Descendants(ns + "symbol").ToList();
            List<string> names = ParseNames(json);
            var list = new List<CustomIconEntry>();

            if (symbols.Count > 0)
            {
                for (int i = 0; i < symbols.Count; i++)
                {
                    string d = string.Concat(symbols[i].Descendants(ns + "path")
                        .Select(p => (string)p.Attribute("d") ?? ""));
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    string name = i < names.Count ? names[i]
                        : ((string)symbols[i].Attribute("id") ?? ("图标" + (i + 1)));
                    list.Add(new CustomIconEntry { Name = name, Path = d, Category = category });
                }
            }
            else
            {
                // 纯 <svg><path .../></svg>（单个图标）
                string d = string.Concat(doc.Descendants(ns + "path")
                    .Select(p => (string)p.Attribute("d") ?? ""));
                if (!string.IsNullOrWhiteSpace(d))
                    list.Add(new CustomIconEntry
                    {
                        Name = names.Count > 0 ? names[0] : (category ?? "自定义"),
                        Path = d,
                        Category = category
                    });
            }

            // 直接 JSON 数组格式：[{name,path}] 或 glyphs
            if (list.Count == 0 && !string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    using var jd = JsonDocument.Parse(json);
                    if (jd.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in jd.RootElement.EnumerateArray())
                        {
                            string n = el.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                            string p = el.TryGetProperty("path", out var pe) ? pe.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(p))
                                list.Add(new CustomIconEntry { Name = n ?? ("图标" + (list.Count + 1)), Path = p, Category = category });
                        }
                    }
                }
                catch { }
            }

            if (list.Count == 0)
                throw new FormatException("图标源中没有可用的 <path d=...> 数据");
            return list;
        }

        private static List<string> ParseNames(string json)
        {
            var names = new List<string>();
            if (string.IsNullOrWhiteSpace(json)) return names;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("glyphs", out var glyphs)
                    && glyphs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in glyphs.EnumerateArray())
                        names.Add(ReadName(g) ?? ("图标" + (names.Count + 1)));
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in root.EnumerateArray())
                        names.Add(ReadName(g) ?? ("图标" + (names.Count + 1)));
                }
            }
            catch { }
            return names;
        }

        private static string ReadName(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.String) return el.GetString();
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("name", out var n))
                return n.GetString();
            return null;
        }
    }
}
