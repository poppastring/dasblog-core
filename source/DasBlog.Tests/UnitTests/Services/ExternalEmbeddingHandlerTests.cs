using System;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.Site;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class ExternalEmbeddingHandlerTests
	{
		[Fact]
		public async Task InjectCategoryLinksAsync_SettingDisabled_ReturnsContentUnchanged()
		{
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var handler = CreateHandler(cache, false);
			const string content = "<p>#DotNet</p>";

			Assert.Equal(content, await handler.InjectCategoryLinksAsync(content));
		}

		[Theory]
		[InlineData("<p>Try #DotNet, #Visual_Studio and #2024!</p>", "<p>Try <a href=\"/blog/category/dotnet\">#DotNet</a>, <a href=\"/blog/category/visualstudio\">#Visual_Studio</a> and #2024!</p>")]
		[InlineData("<p>Use #Café and #开发.</p>", "<p>Use <a href=\"/blog/category/caf%c3%a9\">#Café</a> and <a href=\"/blog/category/%e5%bc%80%e5%8f%91\">#开发</a>.</p>")]
		[InlineData("<p>Not a&#35;tag or word#tag; use #WebDev.</p>", "<p>Not a&#35;tag or word#tag; use <a href=\"/blog/category/webdev\">#WebDev</a>.</p>")]
		public async Task InjectCategoryLinksAsync_SocialStyleTags_LinksToNormalizedCategoryUrls(string content, string expected)
		{
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var handler = CreateHandler(cache, true);

			Assert.Equal(expected, await handler.InjectCategoryLinksAsync(content));
		}

		[Fact]
		public async Task InjectCategoryLinksAsync_HtmlAndBareUrls_OnlyLinksVisibleProse()
		{
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var handler = CreateHandler(cache, true);
			const string content = "<p title=\"#attribute\"><a href=\"/x#fragment\">#linked</a> <code>#code</code> <pre>#sample</pre> https://example.com/#fragment #real</p><script>var x = '#script';</script>";
			const string expected = "<p title=\"#attribute\"><a href=\"/x#fragment\">#linked</a> <code>#code</code> <pre>#sample</pre> https://example.com/#fragment <a href=\"/blog/category/real\">#real</a></p><script>var x = '#script';</script>";

			var result = await handler.InjectCategoryLinksAsync(content);

			Assert.Equal(expected, result);
			Assert.Equal(result, await handler.InjectCategoryLinksAsync(result));
		}

		private static ExternalEmbeddingHandler CreateHandler(IMemoryCache cache, bool enabled)
		{
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig { EnableRewritingHashtagsToCategoryLinks = enabled });
			settings.Setup(value => value.CompressTitle(It.IsAny<string>()))
				.Returns((string value) => Entry.InternalCompressTitle(value, "-").ToLowerInvariant());
			settings.Setup(value => value.GetCategoryViewUrl(It.IsAny<string>()))
				.Returns((string value) => "/blog/category/" + value);
			return new ExternalEmbeddingHandler(settings.Object, cache, NullLogger<IExternalEmbeddingHandler>.Instance);
		}
	}
}
