using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.RobotsTxt.Benchmarks;

// What a crawler does before fetching each URL of a site: find the group of its user-agent, then match every rule of the group
[MemoryDiagnoser]
public class IsAllowedBenchmark
{
    private const string Content = """
        # A robots.txt in the style of a large e-commerce site
        User-agent: Googlebot
        User-agent: Bingbot
        Allow: /
        Disallow: /cart
        Disallow: /checkout/
        Disallow: /account/
        Disallow: /*?sessionid=
        Disallow: /*&sessionid=
        Disallow: /search?*sort=
        Allow: /search?q=
        Disallow: /*.pdf$
        Disallow: /*/print$
        Allow: /catalog/*/reviews
        Disallow: /catalog/*/reviews?page=
        Disallow: /caf%C3%A9/menu
        Crawl-delay: 1

        User-agent: AdsBot-Google
        Disallow: /checkout/
        Allow: /

        User-agent: GPTBot
        User-agent: CCBot
        Disallow: /

        User-agent: *
        Disallow: /admin/
        Disallow: /api/
        Disallow: /cgi-bin/
        Disallow: /tmp/
        Disallow: /private
        Disallow: /*?
        Disallow: /*.json$
        Disallow: /*.xml$
        Disallow: /*/edit
        Disallow: /users/*/settings
        Allow: /api/public/
        Allow: /private/press-kit/
        Allow: /*.css$
        Allow: /*.js$
        Disallow: /search
        Allow: /search/about$

        Sitemap: https://www.example.com/sitemap.xml
        """;

    private RobotsFile _robots = null!;

    [Params(
        "/",
        "/products/shoes/running", // short, no rule matches
        "/catalog/electronics/phones/reviews?page=2", // wildcard rules and a query
        "/users/12345/settings", // wildcard rule of the * group
        "/caf%C3%A9/menu/dessert", // percent-encoded
        "/café/menu/dessert", // non-ASCII
        "/blog/2026/12/08/how-we-rebuilt-our-search-engine-to-handle-ten-times-more-traffic-without-adding-servers?utm_source=newsletter&utm_medium=email&utm_campaign=december&utm_content=hero-image&ref=homepage-carousel-slot-3", // long
        "/catalog/%E3%82%AB%E3%83%86%E3%82%B4%E3%83%AA/%E3%83%91%E3%82%BD%E3%82%B3%E3%83%B3/%E3%83%8E%E3%83%BC%E3%83%88%E3%83%91%E3%82%BD%E3%82%B3%E3%83%B3/reviews?page=12&sort=rating", // long, percent-encoded
        "/catalog/カテゴリ/パソコン/ノートパソコン/ゲーミング/高性能モデル/2026年モデル/レビュー一覧/reviews?page=12&sort=rating&filter=verified-purchases-only&lang=ja")] // long, non-ASCII
    public string Path { get; set; } = null!;

    [Params("Googlebot", "SomeCrawler")]
    public string UserAgent { get; set; } = null!;

    [GlobalSetup]
    public void Setup() => _robots = RobotsFile.Parse(Content);

    [Benchmark]
    public bool IsAllowed() => _robots.IsAllowed(UserAgent, Path);
}
