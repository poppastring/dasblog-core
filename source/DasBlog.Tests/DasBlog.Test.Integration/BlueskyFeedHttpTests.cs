using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Test.Integration
{
	public class BlueskyFeedHttpTests
	{
		[Fact]
		public async Task FeedEndpoints_Enabled_ExposeDidDescriptionAndSkeleton()
		{
			const string feed = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/blog";
			const string post = "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/one";
			var meta = new MetaTags { BlueskyFeedUri = feed, BlueskyFeedServiceDid = "did:web:feeds.example.com" };
			var site = new SiteConfig { EnableBlueskyFeed = true };
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.MetaTags).Returns(meta);
			settings.SetupGet(value => value.SiteConfiguration).Returns(site);
			var data = new Mock<IBlogDataService>();
			data.Setup(value => value.GetEntries(false)).Returns(new EntryCollection { new Entry { IsPublic = true, CreatedUtc = DateTime.UtcNow.AddMinutes(-1), BlueskyPostUri = post } });
			using var server = new TestServer(new WebHostBuilder()
				.ConfigureServices(services =>
				{
					services.AddSingleton(settings.Object);
					services.AddSingleton(data.Object);
					services.AddControllers().AddApplicationPart(typeof(BlueskyFeedController).Assembly);
				})
				.Configure(app => { app.UseRouting(); app.UseEndpoints(endpoints => endpoints.MapControllers()); }));
			using var client = server.CreateClient();
			var did = await client.GetFromJsonAsync<JsonElement>("/.well-known/did.json");
			Assert.Equal("did:web:feeds.example.com", did.GetProperty("id").GetString());
			var description = await client.GetFromJsonAsync<JsonElement>("/xrpc/app.bsky.feed.describeFeedGenerator");
			Assert.Equal(feed, description.GetProperty("feeds")[0].GetProperty("uri").GetString());
			var skeleton = await client.GetFromJsonAsync<JsonElement>("/xrpc/app.bsky.feed.getFeedSkeleton?feed=" + Uri.EscapeDataString(feed));
			Assert.Equal(post, skeleton.GetProperty("feed")[0].GetProperty("post").GetString());
			site.EnableBlueskyFeed = false;
			Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/.well-known/did.json")).StatusCode);
		}
	}
}
