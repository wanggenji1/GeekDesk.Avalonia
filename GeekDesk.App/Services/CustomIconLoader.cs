using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace GeekDesk.App.Services
{
    /// <summary>远程图标库中的一项：Name 为图标名，Path 为 SVG path 的 d 数据。</summary>
    public sealed class CustomIconEntry
    {
        public string Name { get; set; }
        public string Path { get; set; }
    }

    /// <summary>
    /// 对齐原版 SvgToGeometry.GetIconfonts：
    /// CustomIconUrl 指向 iconfont.js（内含 &lt;svg&gt;…&lt;symbol&gt;&lt;path d=…&gt;…&lt;/svg&gt;），
    /// CustomIconJsonUrl 指向 iconfont.json（glyphs[].name），两者按索引配对生成图标列表。
    /// JSON 也兼容直接的数组格式（每项 name/path）。
    /// </summary>
    public static class CustomIconLoader
    {
        public static async Task<List<CustomIconEntry>> LoadAsync(
            string svgUrl, string jsonUrl, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(svgUrl))
                throw new ArgumentException("SVG 图标地址不能为空", nameof(svgUrl));

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            string svgJs = await http.GetStringAsync(svgUrl, ct);
            string json = null;
            if (!string.IsNullOrWhiteSpace(jsonUrl))
                json = await http.GetStringAsync(jsonUrl, ct);
            return Parse(svgJs, json);
        }

        public static List<CustomIconEntry> Parse(string svgJs, string json)
        {
            if (string.IsNullOrWhiteSpace(svgJs))
                throw new FormatException("SVG 内容为空");

            int start = svgJs.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
            int end = start < 0 ? -1 : svgJs.IndexOf("</svg>", start, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end < 0)
                throw new FormatException("SVG 内容中未找到 <svg>...</svg> 节点");

            string svg = svgJs.Substring(start, end + "</svg>".Length - start);
            XDocument doc;
            try { doc = XDocument.Parse(svg); }
            catch (Exception ex) { throw new FormatException("SVG 解析失败：" + ex.Message, ex); }

            XNamespace ns = doc.Root.Name.Namespace;
            var symbols = doc.Descendants(ns + "symbol").ToList();
            if (symbols.Count == 0)
                throw new FormatException("SVG 中未找到 <symbol> 节点");

            List<string> names = ParseNames(json);
            var list = new List<CustomIconEntry>();
            for (int i = 0; i < symbols.Count; i++)
            {
                string d = string.Concat(symbols[i].Descendants(ns + "path")
                    .Select(p => (string)p.Attribute("d") ?? ""));
                if (string.IsNullOrWhiteSpace(d)) continue;
                string name = i < names.Count ? names[i]
                    : ((string)symbols[i].Attribute("id") ?? ("图标" + (i + 1)));
                list.Add(new CustomIconEntry { Name = name, Path = d });
            }
            if (list.Count == 0)
                throw new FormatException("SVG 中没有可用的 <path d=...> 数据");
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
