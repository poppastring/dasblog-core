using System;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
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
			var meta = new MetaTags { EnableBlueskyFeed = true, BlueskyFeedUri = feed, BlueskyFeedServiceDid = "did:web:feeds.example.com" };
			var settings = DispatchProxy.Create<IDasBlogSettings, ResultProxy>();
			((ResultProxy)settings).Result = meta;
			var data = DispatchProxy.Create<IBlogDataService, ResultProxy>();
			((ResultProxy)data).Result = new EntryCollection { new Entry { IsPublic = true, CreatedUtc = DateTime.UtcNow.AddMinutes(-1), BlueskyPostUri = post } };
			using var server = new TestServer(new WebHostBuilder()
				.ConfigureServices(services =>
				{
					services.AddSingleton(settings);
					services.AddSingleton(data);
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
			meta.EnableBlueskyFeed = false;
			Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/.well-known/did.json")).StatusCode);
		}

		public class ResultProxy : DispatchProxy
		{
			public object Result { get; set; }
			protected override object Invoke(MethodInfo targetMethod, object[] args) => Result;
		}
	}
}
