using System;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DasBlog.Web.Services;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class AtProtoRecordFactoryTests
	{
		[Fact]
		public void CreateAnnouncement_UnicodeAndLongSummary_UsesUtf8FacetAndLimitsText()
		{
			var entry = CreateEntry();
			entry.Title = "Emoji \U0001f600 title";
			entry.Description = new string('x', 500);
			entry.BlueskySummary = "Legacy override";
			var url = new Uri("https://example.com/blog/post");

			var result = AtProtoRecordFactory.CreateAnnouncement(entry, url);

			var text = result["text"].GetValue<string>();
			var index = result["facets"][0]["index"];
			var bytes = Encoding.UTF8.GetBytes(text);
			var start = index["byteStart"].GetValue<int>();
			var end = index["byteEnd"].GetValue<int>();
			Assert.True(StringInfo.ParseCombiningCharacters(text).Length <= 300);
			Assert.True(bytes.Length <= 3000);
			Assert.Equal(url.AbsoluteUri, Encoding.UTF8.GetString(bytes, start, end - start));
			Assert.Equal(url.AbsoluteUri, result["facets"][0]["features"][0]["uri"].GetValue<string>());
			Assert.Equal(url.AbsoluteUri, result["embed"]["external"]["uri"].GetValue<string>());
			Assert.Equal(new string('x', 300), result["embed"]["external"]["description"].GetValue<string>());
		}

		[Fact]
		public void CreateDocument_PathBasedSite_ProducesMetadataWithoutArticleContent()
		{
			var entry = CreateEntry();
			entry.Categories = "one;#two;one";
			entry.Description = "A short description";
			entry.Content = "<p>Full article content</p>";
			var publication = "at://did:plc:abc/site.standard.publication/blog";
			var announcement = new AtProtoRecordReference("at://did:plc:abc/app.bsky.feed.post/key", "cid");

			var result = AtProtoRecordFactory.CreateDocument(entry, new Uri("https://example.com/blog/"),
				new Uri("https://example.com/blog/post"), publication, announcement);

			Assert.Equal(publication, result["site"].GetValue<string>());
			Assert.Equal("/post", result["path"].GetValue<string>());
			Assert.Equal("A short description", result["description"].GetValue<string>());
			Assert.Equal(entry.CreatedUtc.ToString("O"), result["publishedAt"].GetValue<string>());
			Assert.Null(result["content"]);
			Assert.Null(result["textContent"]);
			Assert.Null(result["coverImage"]);
			Assert.Equal(2, result["tags"].AsArray().Count);
			Assert.Equal("two", result["tags"][1].GetValue<string>());
			Assert.Equal(announcement.Cid, result["bskyPostRef"]["cid"].GetValue<string>());
		}

		[Fact]
		public void CreateDocument_CoverImage_IncludesIndependentBlob()
		{
			var blob = new JsonObject
			{
				["$type"] = "blob",
				["mimeType"] = "image/png",
				["size"] = 9,
				["ref"] = new JsonObject { ["$link"] = "test-cid" }
			};
			var entry = CreateEntry();
			var document = AtProtoRecordFactory.CreateDocument(entry, new Uri("https://example.com/"),
				new Uri("https://example.com/post"), "at://did:plc:abc/site.standard.publication/blog", null, blob);
			var announcement = AtProtoRecordFactory.CreateAnnouncement(entry, new Uri("https://example.com/post"), blob);

			Assert.True(JsonNode.DeepEquals(blob, document["coverImage"]));
			Assert.True(JsonNode.DeepEquals(blob, announcement["embed"]["external"]["thumb"]));
			Assert.NotSame(blob, document["coverImage"]);
		}

		[Fact]
		public void CreateDocument_DifferentPublicationPath_RejectsCanonicalUrl()
		{
			var entry = CreateEntry();
			Assert.Throws<ArgumentException>(() => AtProtoRecordFactory.CreateDocument(entry,
				new Uri("https://example.com/blog"), new Uri("https://example.com/blog-other/post"),
				"at://did:plc:abc/site.standard.publication/blog", null));
		}

		private static Entry CreateEntry()
		{
			var entry = new Entry { Title = "A post", Content = "<p>Body</p>" };
			entry.Initialize();
			entry.CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
			entry.ModifiedUtc = entry.CreatedUtc;
			return entry;
		}
	}
}
