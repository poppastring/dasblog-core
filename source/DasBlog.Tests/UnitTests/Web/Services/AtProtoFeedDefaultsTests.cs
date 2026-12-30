using DasBlog.Web.Services;
using Xunit;

namespace DasBlog.Tests.UnitTests.Web.Services
{
	public class AtProtoFeedDefaultsTests
	{
		[Fact]
		public void GetServiceDid_HttpsRoot_UsesPublicHost()
		{
			Assert.Equal("did:web:www.example.com", AtProtoFeedDefaults.GetServiceDid("https://www.example.com/"));
		}

		[Fact]
		public void GetServiceDid_NonDefaultPort_EncodesPort()
		{
			Assert.Equal("did:web:example.com%3A8443", AtProtoFeedDefaults.GetServiceDid("https://example.com:8443/"));
		}

		[Fact]
		public void GetServiceDid_NonHttpsRoot_ReturnsNull()
		{
			Assert.Null(AtProtoFeedDefaults.GetServiceDid("http://example.com/"));
		}

		[Fact]
		public void GetFeedUri_AccountAndRoot_UsesStableSiteRecordKey()
		{
			var uri = AtProtoFeedDefaults.GetFeedUri("did:plc:ewvi7nxzyoun6zhxrhs64oiz", "https://www.example.com/");

			Assert.Equal("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/dasblog-www-example-com", uri);
		}

		[Theory]
		[InlineData("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/dasblog-thedasblog-com", "https://bsky.app/profile/did:plc:ewvi7nxzyoun6zhxrhs64oiz/feed/dasblog-thedasblog-com")]
		[InlineData("at://did:web:example.com%3A8443/app.bsky.feed.generator/blog:posts", "https://bsky.app/profile/did:web:example.com%253A8443/feed/blog%3Aposts")]
		public void TryGetFeedUrl_ValidFeedUri_ReturnsBlueskyLink(string uri, string expected)
		{
			Assert.True(AtProtoFeedDefaults.TryGetFeedUrl(uri, out var url));
			Assert.Equal(expected, url);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/one")]
		[InlineData("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/../other")]
		public void TryGetFeedUrl_InvalidFeedUri_DoesNotReturnLink(string uri)
		{
			Assert.False(AtProtoFeedDefaults.TryGetFeedUrl(uri, out var url));
			Assert.Null(url);
		}

		[Fact]
		public void GetFeedName_UsesTrimmedSiteTitle()
		{
			Assert.Equal("My blog", AtProtoFeedDefaults.GetFeedName(" My blog "));
		}

		[Fact]
		public void GetFeedName_TitleExceedsBlueskyLimit_TruncatesAt24Graphemes()
		{
			Assert.Equal("Mark Downie - PoppaStrin", AtProtoFeedDefaults.GetFeedName("Mark Downie - PoppaString"));
			Assert.Equal(new string('a', 23) + "e\u0301", AtProtoFeedDefaults.GetFeedName(new string('a', 23) + "e\u0301x"));
		}

		[Fact]
		public void GetFeedName_OversizedGrapheme_DoesNotExceedUtf8Limit()
		{
			Assert.Equal("Blog", AtProtoFeedDefaults.GetFeedName("Blog" + "e" + new string('\u0301', 120)));
		}

		[Fact]
		public void GetFeedDescription_UsesTrimmedSiteDescription()
		{
			Assert.Equal("Recent posts", AtProtoFeedDefaults.GetFeedDescription(" Recent posts "));
		}

		[Fact]
		public void GetFeedDescription_OversizedGrapheme_DoesNotExceedUtf8Limit()
		{
			Assert.Equal("Blog", AtProtoFeedDefaults.GetFeedDescription("Blog" + "e" + new string('\u0301', 1500)));
		}
	}
}
