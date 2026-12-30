using System;
using DasBlog.Web.Services;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class AtProtoRecordKeysTests
	{
		[Fact]
		public void Announcement_SameEntryAndSite_IsStableTid()
		{
			var site = new Uri("https://example.com/blog/");
			var created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
			var first = AtProtoRecordKeys.Announcement(site, "46fa37da-5bc5-4ec4-a989-6e5a8e6a1d0c", created);
			var second = AtProtoRecordKeys.Announcement(new Uri("https://example.com/blog"), "46FA37DA5BC54EC4A9896E5A8E6A1D0C", created);

			Assert.Equal(first, second);
			Assert.Matches("^[234567abcdefghij][234567abcdefghijklmnopqrstuvwxyz]{12}$", first);
			Assert.NotEqual(first, AtProtoRecordKeys.Announcement(site, "c644b29e-c2bb-490f-92ad-fa5e87e61b87", created));
		}

		[Fact]
		public void Document_DifferentSites_HaveDifferentStableTidKeys()
		{
			const string id = "46fa37da-5bc5-4ec4-a989-6e5a8e6a1d0c";
			var created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
			var first = AtProtoRecordKeys.Document(new Uri("https://example.com/a"), id, created);
			Assert.True(AtProtoRecordKeys.IsTid(first));
			Assert.Equal(first, AtProtoRecordKeys.Document(new Uri("https://example.com/a"), id, created));
			Assert.NotEqual(first, AtProtoRecordKeys.Document(new Uri("https://example.com/b"), id, created));
		}

		[Fact]
		public void Publication_CreatesUniqueTidKeys()
		{
			var site = new Uri("https://example.com/");
			var created = DateTime.UtcNow;
			var first = AtProtoRecordKeys.Publication(site, created);
			var second = AtProtoRecordKeys.Publication(site, created);

			Assert.True(AtProtoRecordKeys.IsTid(first));
			Assert.True(AtProtoRecordKeys.IsTid(second));
			Assert.NotEqual(first, second);
		}

		[Theory]
		[InlineData("3jzfcijpj2z2a", true)]
		[InlineData("blog", false)]
		[InlineData("3JZFCIJPJ2Z2A", false)]
		[InlineData("zzzzzzzzzzzzz", false)]
		public void IsTid_RecordKey_ValidatesAtProtocolSyntax(string key, bool expected)
		{
			Assert.Equal(expected, AtProtoRecordKeys.IsTid(key));
		}
	}
}
