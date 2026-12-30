using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.AdminViewModels;
using Microsoft.AspNetCore.Mvc;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Web.Controllers
{
	public class BlueskyFeedControllerTests
	{
		private const string Feed = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/blog";
		private const string Prefix = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/";

		[Fact]
		public void Endpoints_Disabled_ReturnNotFound()
		{
			var controller = Create(Config(), new EntryCollection(), enabled: false);
			Assert.IsType<NotFoundResult>(controller.DidDocument());
			Assert.IsType<NotFoundResult>(controller.Describe());
			Assert.IsType<NotFoundResult>(controller.Skeleton(Feed, null, null));
		}

		[Fact]
		public void Endpoints_Enabled_ReturnProtocolDocuments()
		{
			var controller = Create(Config(), new EntryCollection());
			var did = Json(controller.DidDocument());
			Assert.Equal("https://www.w3.org/ns/did/v1", did.GetProperty("@context")[0].GetString());
			Assert.Equal("did:web:feeds.example.com", did.GetProperty("id").GetString());
			Assert.Equal("https://feeds.example.com", did.GetProperty("service")[0].GetProperty("serviceEndpoint").GetString());
			var description = Json(controller.Describe());
			Assert.Equal("did:web:feeds.example.com", description.GetProperty("did").GetString());
			Assert.Equal(Feed, description.GetProperty("feeds")[0].GetProperty("uri").GetString());
		}

		[Fact]
		public void Skeleton_PublicExistingUrisOnly_ReturnsStableKeysetPages()
		{
			var date = DateTime.UtcNow.AddDays(-1);
			var entries = new EntryCollection
			{
				Post("a", date), Post("b", date), Post("c", date.AddDays(-1)),
				Post("b", date.AddHours(-1)), Post("private", date, false),
				Post("future", DateTime.UtcNow.AddDays(1)),
				new Entry { IsPublic = true, CreatedUtc = date, BlueskyPostUri = "https://example.com" },
				new Entry { IsPublic = true, CreatedUtc = date }
			};
			var controller = Create(Config(), entries);
			var first = Json(controller.Skeleton(Feed, "1", null));
			Assert.Equal(Prefix + "a", first.GetProperty("feed")[0].GetProperty("post").GetString());
			var cursor = first.GetProperty("cursor").GetString();
			entries.RemoveAt(0);
			entries.Add(Post("new", date.AddHours(1)));
			var second = Json(controller.Skeleton(Feed, "1", cursor));
			Assert.Equal(Prefix + "b", second.GetProperty("feed")[0].GetProperty("post").GetString());
			var third = Json(controller.Skeleton(Feed, "1", second.GetProperty("cursor").GetString()));
			Assert.Equal(Prefix + "c", third.GetProperty("feed")[0].GetProperty("post").GetString());
			Assert.False(third.TryGetProperty("cursor", out _));
		}

		[Theory]
		[InlineData("0", null)]
		[InlineData("101", null)]
		[InlineData("abc", null)]
		[InlineData(null, "invalid!")]
		[InlineData(null, "YQ")]
		public void Skeleton_InvalidParameters_ReturnsBadRequest(string limit, string cursor)
		{
			var controller = Create(Config(), new EntryCollection());
			Assert.IsType<BadRequestObjectResult>(controller.Skeleton(Feed, limit, cursor));
			Assert.IsType<BadRequestObjectResult>(controller.Skeleton("unknown", null, null));
		}

		[Fact]
		public void Validate_EnabledInvalidConfiguration_ReturnsErrors()
		{
			var model = new DasBlogSettingsViewModel
			{
				SiteConfig = new SiteViewModel { EnableBlueskyFeed = true },
				MetaConfig = new MetaViewModel { BlueskyFeedServiceDid = "did:web:example.com:path", BlueskyFeedUri = "https://example.com" }
			};
			var errors = model.Validate(new ValidationContext(model)).ToArray();
			Assert.Equal(2, errors.Length);
			Assert.Contains(errors, error => error.MemberNames.Contains("MetaConfig.BlueskyFeedUri"));
			Assert.Contains(errors, error => error.MemberNames.Contains("MetaConfig.BlueskyFeedServiceDid"));
			model.SiteConfig.EnableBlueskyFeed = false;
			Assert.Empty(model.Validate(new ValidationContext(model)));
			var config = Config();
			config.BlueskyFeedServiceDid = model.MetaConfig.BlueskyFeedServiceDid;
			Assert.Equal(503, Assert.IsType<StatusCodeResult>(Create(config, new EntryCollection()).Describe()).StatusCode);
			config = Config();
			config.BlueskyFeedUri = model.MetaConfig.BlueskyFeedUri;
			Assert.Equal(503, Assert.IsType<StatusCodeResult>(Create(config, new EntryCollection()).Describe()).StatusCode);
		}

		private static MetaTags Config() => new MetaTags { BlueskyFeedUri = Feed, BlueskyFeedServiceDid = "did:web:feeds.example.com" };
		private static Entry Post(string key, DateTime date, bool isPublic = true) => new Entry { IsPublic = isPublic, CreatedUtc = date, BlueskyPostUri = Prefix + key };
		private static BlueskyFeedController Create(MetaTags meta, EntryCollection entries, bool enabled = true)
		{
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig { EnableBlueskyFeed = enabled });
			settings.SetupGet(value => value.MetaTags).Returns(meta);
			var data = new Mock<IBlogDataService>();
			data.Setup(value => value.GetEntries(false)).Returns(entries);
			return new BlueskyFeedController(settings.Object, data.Object);
		}
		private static JsonElement Json(IActionResult action) => JsonSerializer.SerializeToElement(Assert.IsType<JsonResult>(action).Value);
	}
}
